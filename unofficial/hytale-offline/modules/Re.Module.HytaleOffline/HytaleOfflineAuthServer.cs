using System.Buffers;
using System.Globalization;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Re.Module.HytaleOffline;

/// <summary>A minimal loopback HTTPS identity provider. It implements only the routes the client
/// uses during a local launch: JWKS, game sessions, grants, exchange, telemetry and presence.</summary>
internal sealed class HytaleOfflineAuthServer : IAsyncDisposable
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private const string ControlHeader = "X-Rook-Control";
    private readonly HytaleOfflineTokens _tokens;
    private readonly HytaleOfflineCertificates _certificates;
    private readonly TcpListener _listener;
    private readonly CancellationTokenSource _stop = new();
    private readonly List<Task> _connections = [];
    private readonly Lock _gate = new();
    private readonly string? _controlSecret;
    private readonly Action? _stopRequested;
    private Task? _accept;
    private bool _started;

    public HytaleOfflineAuthServer(
        HytaleOfflineTokens tokens,
        HytaleOfflineCertificates certificates,
        string? controlSecret = null,
        Action? stopRequested = null)
    {
        _tokens = tokens ?? throw new ArgumentNullException(nameof(tokens));
        _certificates = certificates ?? throw new ArgumentNullException(nameof(certificates));
        _listener = new TcpListener(IPAddress.Loopback, tokens.Port);
        _controlSecret = string.IsNullOrWhiteSpace(controlSecret) ? null : controlSecret;
        _stopRequested = stopRequested;
    }

    public string Issuer => _tokens.Issuer;

    /// <summary>Whether the control endpoint is available. The launch path leaves it null;
    /// an out-of-process node supplies a per-run secret.</summary>
    public bool ControlEnabled => _controlSecret is not null;

    public Task StartAsync(CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(_stop.IsCancellationRequested, this);
        if (_started)
            return Task.CompletedTask;

        try
        {
            _listener.Start(16);
        }
        catch (SocketException exception)
        {
            throw new HytaleOfflineException(
                $"The local Hytale authentication server could not listen on "
                + $"127.0.0.1:{_tokens.Port}. Close the process using that port and retry.",
                exception);
        }

        _started = true;
        _accept = AcceptAsync(_stop.Token);
        return Task.CompletedTask;
    }

    public async ValueTask DisposeAsync()
    {
        if (_stop.IsCancellationRequested)
            return;
        _stop.Cancel();
        _listener.Stop();

        if (_accept is not null)
        {
            try
            {
                await _accept.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
            catch (SocketException)
            {
            }
        }

        Task[] pending;
        lock (_gate)
            pending = [.. _connections];
        if (pending.Length > 0)
        {
            try
            {
                await Task.WhenAll(pending).ConfigureAwait(false);
            }
            catch (Exception exception) when (
                exception is OperationCanceledException or IOException
                or AuthenticationException or SocketException)
            {
            }
        }
        _stop.Dispose();
    }

    private const int MaxBodyBytes = 2 * 1024 * 1024;

    private async Task AcceptAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await _listener.AcceptTcpClientAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (SocketException) when (ct.IsCancellationRequested)
            {
                return;
            }

            var task = HandleAsync(client, ct);
            lock (_gate)
            {
                _connections.RemoveAll(connection => connection.IsCompleted);
                _connections.Add(task);
            }
        }
    }

    private async Task HandleAsync(TcpClient client, CancellationToken ct)
    {
        using (client)
        {
            try
            {
                await using var ssl = new SslStream(client.GetStream(), leaveInnerStreamOpen: false);
                await ssl.AuthenticateAsServerAsync(
                    new SslServerAuthenticationOptions
                    {
                        ServerCertificate = _certificates.ServerCertificate,
                        ClientCertificateRequired = false,
                        EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
                        CertificateRevocationCheckMode =
                            System.Security.Cryptography.X509Certificates.X509RevocationMode.NoCheck,
                    },
                    ct).ConfigureAwait(false);
                var request = await ReadRequestAsync(ssl, ct).ConfigureAwait(false);
                await RouteAsync(ssl, request, ct).ConfigureAwait(false);
            }
            catch (Exception exception) when (
                exception is IOException or AuthenticationException or SocketException
                or OperationCanceledException or JsonException or FormatException)
            {
                // The client owns this connection; a failed request is not a launcher failure.
            }
        }
    }

    private bool Controls(LocalRequest request)
    {
        if (_controlSecret is null
            || !request.Headers.TryGetValue(ControlHeader, out var supplied)
            || supplied.Length == 0)
        {
            return false;
        }
        var expectedBytes = Encoding.UTF8.GetBytes(_controlSecret);
        var suppliedBytes = Encoding.UTF8.GetBytes(supplied);
        return expectedBytes.Length == suppliedBytes.Length
            && CryptographicOperations.FixedTimeEquals(expectedBytes, suppliedBytes);
    }

    private bool AllowedHost(string? host)
    {
        if (string.IsNullOrWhiteSpace(host))
            return false;
        var value = host.Trim();
        return string.Equals(value, $"127.0.0.1:{_tokens.Port}", StringComparison.OrdinalIgnoreCase)
            || string.Equals(value, $"localhost:{_tokens.Port}", StringComparison.OrdinalIgnoreCase);
    }

    private async Task RouteAsync(
        Stream stream,
        LocalRequest request,
        CancellationToken ct)
    {
        if (!AllowedHost(request.Headers.GetValueOrDefault("Host")))
        {
            await WriteJsonAsync(stream, 400, new { error = "host not allowed" }, ct)
                .ConfigureAwait(false);
            return;
        }

        var path = request.Path.Split('?', 2)[0];
        if (request.Method == "GET"
            && (path == "/.well-known/jwks.json" || path == "/jwks.json"))
        {
            await WriteJsonAsync(stream, 200, new { keys = new[] { _tokens.PublicJwk } }, ct)
                .ConfigureAwait(false);
            return;
        }
        if (request.Method == "GET" && path == "/health")
        {
            await WriteJsonAsync(
                stream,
                200,
                new
                {
                    status = "ready",
                    issuer = _tokens.Issuer,
                    port = _tokens.Port,
                    control = ControlEnabled,
                },
                ct).ConfigureAwait(false);
            return;
        }
        if (request.Method == "POST" && path == "/control/stop")
        {
            if (!ControlEnabled)
            {
                await WriteJsonAsync(stream, 404, new { error = "control not enabled" }, ct)
                    .ConfigureAwait(false);
                return;
            }
            if (!Controls(request))
            {
                await WriteJsonAsync(stream, 401, new { error = "control secret required" }, ct)
                    .ConfigureAwait(false);
                return;
            }
            await WriteJsonAsync(stream, 200, new { status = "stopping" }, ct)
                .ConfigureAwait(false);
            _stopRequested?.Invoke();
            return;
        }
        if (request.Method == "GET" && path == "/servers/listings")
        {
            await WriteJsonAsync(stream, 200, Array.Empty<object>(), ct).ConfigureAwait(false);
            return;
        }
        if (request.Method == "POST"
            && (path is "/v1/sessions" or "/game-session" or "/game-session/new"))
        {
            await SessionAsync(stream, request, ct).ConfigureAwait(false);
            return;
        }
        if (request.Method == "POST"
            && (path is "/game-session/child" or "/game-session/refresh"))
        {
            await RefreshAsync(stream, request, ct).ConfigureAwait(false);
            return;
        }
        if (request.Method == "POST"
            && (path is "/game-session/authorize" or "/server-join/auth-grant"))
        {
            await GrantAsync(stream, request, ct).ConfigureAwait(false);
            return;
        }
        if (request.Method == "POST"
            && (path is "/server-join/auth-token" or "/game-session/exchange"))
        {
            await ExchangeAsync(stream, request, ct).ConfigureAwait(false);
            return;
        }
        if ((request.Method is "POST" or "GET")
            && (path is "/game-session/validate" or "/validate" or "/verify"))
        {
            await WriteJsonAsync(stream, 200, new { valid = true }, ct).ConfigureAwait(false);
            return;
        }
        if (request.Method == "POST" && path == "/server/auto-auth")
        {
            await WriteJsonAsync(stream, 200, new { }, ct).ConfigureAwait(false);
            return;
        }
        if (request.Method == "GET"
            && (path is "/server/game-profiles" or "/game-profiles"
                or "/my-account/get-profiles"))
        {
            await WriteJsonAsync(stream, 200, Array.Empty<object>(), ct).ConfigureAwait(false);
            return;
        }
        if (request.Method is "GET" or "POST" && path == "/my-account/game-profile")
        {
            await WriteJsonAsync(stream, 200, new { }, ct).ConfigureAwait(false);
            return;
        }
        if (request.Method == "GET"
            && (path == "/my-account/get-launcher-data"
                || path == "/api/check-identity"))
        {
            await WriteJsonAsync(stream, 200, new { }, ct).ConfigureAwait(false);
            return;
        }
        if (request.Method == "GET" && path == "/my-account/cosmetics")
        {
            await WriteJsonAsync(stream, 200, Array.Empty<object>(), ct).ConfigureAwait(false);
            return;
        }
        if (request.Method == "GET"
            && (path.StartsWith("/profile/uuid/", StringComparison.Ordinal)
                || path.StartsWith("/profile/username/", StringComparison.Ordinal)))
        {
            await WriteJsonAsync(stream, 200, new { }, ct).ConfigureAwait(false);
            return;
        }
        if (request.Method == "POST"
            && (path == "/my-account/skin"
                || path.StartsWith("/account-data/skin/", StringComparison.Ordinal)))
        {
            await WriteEmptyAsync(stream, 204, ct).ConfigureAwait(false);
            return;
        }
        if (request.Method == "GET" && path == "/configs")
        {
            await WriteJsonAsync(stream, 200, new { }, ct).ConfigureAwait(false);
            return;
        }
        if (request.Method == "GET"
            && (path.StartsWith("/configs/", StringComparison.Ordinal)
                || path.StartsWith("/v1/release/", StringComparison.Ordinal)
                || path == "/liveconfig/manifest.json"))
        {
            await WriteJsonAsync(stream, 200, new { }, ct).ConfigureAwait(false);
            return;
        }
        if (request.Method == "GET" && path == "/news-tiles")
        {
            await WriteJsonAsync(stream, 200, new { tiles = Array.Empty<object>() }, ct)
                .ConfigureAwait(false);
            return;
        }
        if (request.Method == "GET" && path is "/friends" or "/presence/friends")
        {
            await WriteJsonAsync(
                stream,
                200,
                new { friends = Array.Empty<object>(), truncated = false },
                ct).ConfigureAwait(false);
            return;
        }
        if (request.Method == "GET" && path == "/friends/favorites")
        {
            await WriteJsonAsync(stream, 200, new { favorites = Array.Empty<object>() }, ct)
                .ConfigureAwait(false);
            return;
        }
        if (request.Method == "GET"
            && path is "/friend-requests/outgoing" or "/friend-requests/incoming")
        {
            await WriteJsonAsync(
                stream,
                200,
                new { requests = Array.Empty<object>(), truncated = false },
                ct).ConfigureAwait(false);
            return;
        }
        if (request.Method == "GET"
            && path is "/party/invites" or "/party/invites/sent"
                or "/world-invites" or "/world-invites/sent")
        {
            await WriteJsonAsync(stream, 200, new { invites = Array.Empty<object>() }, ct)
                .ConfigureAwait(false);
            return;
        }
        if (request.Method == "GET" && path == "/blocks")
        {
            await WriteJsonAsync(
                stream,
                200,
                new { blocks = Array.Empty<object>(), truncated = false },
                ct).ConfigureAwait(false);
            return;
        }
        if (request.Method == "GET" && path == "/party")
        {
            await WriteJsonAsync(stream, 404, new { error = "not in a party" }, ct)
                .ConfigureAwait(false);
            return;
        }
        if (request.Method == "POST" && path == "/friend-requests/by-username")
        {
            await WriteJsonAsync(stream, 200, new { }, ct).ConfigureAwait(false);
            return;
        }
        if (request.Method is "GET" or "POST" or "PUT" or "DELETE"
            && path.StartsWith("/me/interactions/", StringComparison.Ordinal))
        {
            await WriteEmptyAsync(stream, 204, ct).ConfigureAwait(false);
            return;
        }
        if (request.Method == "DELETE" && path == "/game-session")
        {
            await WriteEmptyAsync(stream, 204, ct).ConfigureAwait(false);
            return;
        }
        if (request.Method == "POST"
            && (path.StartsWith("/telemetry", StringComparison.Ordinal)
                || path.StartsWith("/analytics", StringComparison.Ordinal)))
        {
            await WriteJsonAsync(
                stream,
                200,
                new { success = true, received = true },
                ct).ConfigureAwait(false);
            return;
        }
        if (request.Method == "POST"
            && (path is "/bugs/create" or "/feedback/create" or "/presence/heartbeat"))
        {
            await WriteEmptyAsync(stream, 204, ct).ConfigureAwait(false);
            return;
        }
        if (request.Method == "GET" && path == "/presence/settings")
        {
            await WriteJsonAsync(stream, 200, new { }, ct).ConfigureAwait(false);
            return;
        }
        if (request.Method == "PUT" && path == "/presence/settings")
        {
            await WriteEmptyAsync(stream, 204, ct).ConfigureAwait(false);
            return;
        }

        await WriteJsonAsync(stream, 404, new { error = "not found" }, ct)
            .ConfigureAwait(false);
    }

    private async Task SessionAsync(Stream stream, LocalRequest request, CancellationToken ct)
    {
        if (!Identity(request, out var uuid, out var name))
        {
            await WriteJsonAsync(
                stream,
                400,
                new { error = "uuid and username are required" },
                ct).ConfigureAwait(false);
            return;
        }

        await WriteSessionAsync(stream, _tokens.CreateSession(uuid, name), ct)
            .ConfigureAwait(false);
    }

    private async Task RefreshAsync(Stream stream, LocalRequest request, CancellationToken ct)
    {
        if (!Identity(request, out var uuid, out var name))
        {
            await WriteJsonAsync(stream, 401, new { error = "unauthorized" }, ct)
                .ConfigureAwait(false);
            return;
        }

        await WriteSessionAsync(stream, _tokens.CreateSession(uuid, name), ct)
            .ConfigureAwait(false);
    }

    private async Task GrantAsync(Stream stream, LocalRequest request, CancellationToken ct)
    {
        if (!Identity(request, out var uuid, out var name))
        {
            await WriteJsonAsync(stream, 401, new { error = "unauthorized" }, ct)
                .ConfigureAwait(false);
            return;
        }

        using var body = Body(request);
        var audience = GetString(body.RootElement, "aud", "audience", "serverAudience", "server_id");
        if (string.IsNullOrWhiteSpace(audience))
        {
            await WriteJsonAsync(stream, 400, new { error = "audience is required" }, ct)
                .ConfigureAwait(false);
            return;
        }

        var scope = GetString(body.RootElement, "scope");
        await WriteJsonAsync(
            stream,
            200,
            new
            {
                authorizationGrant = _tokens.CreateGrant(uuid, name, audience, scope),
                expiresAt = DateTimeOffset.UtcNow.AddHours(10),
            },
            ct).ConfigureAwait(false);
    }

    private async Task ExchangeAsync(Stream stream, LocalRequest request, CancellationToken ct)
    {
        using var body = Body(request);
        var grant = GetString(
            body.RootElement,
            "authorizationGrant",
            "authorization_grant",
            "grant");
        if (string.IsNullOrWhiteSpace(grant)
            || !_tokens.TryReadBearer(grant, out var uuid, out var name))
        {
            await WriteJsonAsync(stream, 401, new { error = "unauthorized" }, ct)
                .ConfigureAwait(false);
            return;
        }

        var fingerprint = GetString(
            body.RootElement,
            "x509Fingerprint",
            "certFingerprint",
            "fingerprint");
        var scope = GetString(body.RootElement, "scope");
        var audience = GetString(
            body.RootElement,
            "aud",
            "audience",
            "serverAudience",
            "server_id") ?? "hytale-server";
        await WriteJsonAsync(
            stream,
            200,
            new
            {
                accessToken = _tokens.CreateAccessToken(
                    uuid,
                    name,
                    audience,
                    scope,
                    fingerprint),
                tokenType = "Bearer",
                expiresIn = 36000,
                expiresAt = DateTimeOffset.UtcNow.AddHours(10),
                scope = string.IsNullOrWhiteSpace(scope) ? "hytale:server hytale:client" : scope,
                refreshToken = _tokens.CreateGrant(uuid, name, audience, scope),
            },
            ct).ConfigureAwait(false);
    }

    private Task WriteSessionAsync(
        Stream stream,
        LocalHytaleSession session,
        CancellationToken ct) =>
        WriteJsonAsync(
            stream,
            200,
            new
            {
                identityToken = session.IdentityToken,
                sessionToken = session.SessionToken,
                expiresIn = 36000,
                expiresAt = session.ExpiresAt,
                tokenType = "Bearer",
            },
            ct);

    private static bool Identity(LocalRequest request, out string uuid, out string name)
    {
        uuid = string.Empty;
        name = string.Empty;
        if (request.Bearer is { Length: > 0 } bearer
            && HytaleOfflineTokens.TryReadClaims(bearer, out uuid, out name))
        {
            return true;
        }

        using var body = Body(request);
        uuid = GetString(body.RootElement, "uuid", "playerUuid", "profileId") ?? string.Empty;
        name = GetString(body.RootElement, "username", "name", "playerName") ?? string.Empty;
        if (uuid.Length > 0 && name.Length > 0)
            return true;

        var proof = GetString(
            body.RootElement,
            "identityToken",
            "identity_token",
            "sessionToken",
            "session_token",
            "token");
        return proof is { Length: > 0 }
            && HytaleOfflineTokens.TryReadClaims(proof, out uuid, out name);
    }

    private static JsonDocument Body(LocalRequest request) =>
        request.Body.Length == 0
            ? JsonDocument.Parse("{}")
            : JsonDocument.Parse(request.Body);

    private static string? GetString(JsonElement element, params string[] names)
    {
        if (element.ValueKind != JsonValueKind.Object)
            return null;
        foreach (var name in names)
        {
            if (element.TryGetProperty(name, out var value)
                && value.ValueKind == JsonValueKind.String)
            {
                return value.GetString();
            }
        }
        return null;
    }

    private static async Task WriteJsonAsync(
        Stream stream,
        int status,
        object value,
        CancellationToken ct)
    {
        var body = JsonSerializer.SerializeToUtf8Bytes(value, Json);
        await WriteAsync(
            stream,
            status,
            "application/json; charset=utf-8",
            body,
            ct).ConfigureAwait(false);
    }

    private static Task WriteEmptyAsync(Stream stream, int status, CancellationToken ct) =>
        WriteAsync(stream, status, null, [], ct);

    private static async Task WriteAsync(
        Stream stream,
        int status,
        string? contentType,
        byte[] body,
        CancellationToken ct)
    {
        var reason = status switch
        {
            200 => "OK",
            204 => "No Content",
            400 => "Bad Request",
            401 => "Unauthorized",
            404 => "Not Found",
            _ => "Error",
        };
        var header = new StringBuilder()
            .Append("HTTP/1.1 ").Append(status.ToString(CultureInfo.InvariantCulture))
            .Append(' ').Append(reason).Append("\r\n")
            .Append("Connection: close\r\n")
            .Append("Content-Length: ").Append(body.Length.ToString(CultureInfo.InvariantCulture))
            .Append("\r\n");
        if (contentType is not null)
            header.Append("Content-Type: ").Append(contentType).Append("\r\n");
        header.Append("\r\n");

        var headerBytes = Encoding.ASCII.GetBytes(header.ToString());
        await stream.WriteAsync(headerBytes, ct).ConfigureAwait(false);
        if (body.Length > 0)
            await stream.WriteAsync(body, ct).ConfigureAwait(false);
        await stream.FlushAsync(ct).ConfigureAwait(false);
    }

    private static async Task<LocalRequest> ReadRequestAsync(Stream stream, CancellationToken ct)
    {
        var buffer = ArrayPool<byte>.Shared.Rent(8192);
        try
        {
            using var collected = new MemoryStream();
            var headerEnd = -1;
            while (headerEnd < 0)
            {
                var read = await stream.ReadAsync(buffer, ct).ConfigureAwait(false);
                if (read == 0)
                    throw new IOException("The client closed before sending a request.");
                collected.Write(buffer, 0, read);
                if (collected.Length > 128 * 1024)
                    throw new IOException("The local request headers are too large.");
                headerEnd = FindHeaderEnd(collected.GetBuffer(), checked((int)collected.Length));
            }

            var all = collected.ToArray();
            var headerText = Encoding.ASCII.GetString(all, 0, headerEnd);
            var lines = headerText.Split("\r\n", StringSplitOptions.None);
            var requestLine = lines[0].Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (requestLine.Length < 2)
                throw new IOException("The local request line is invalid.");

            var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            for (var index = 1; index < lines.Length; index++)
            {
                var separator = lines[index].IndexOf(':');
                if (separator <= 0)
                    continue;
                headers[lines[index][..separator].Trim()] = lines[index][(separator + 1)..].Trim();
            }

            if (headers.TryGetValue("Expect", out var expect)
                && expect.Contains("100-continue", StringComparison.OrdinalIgnoreCase))
            {
                await stream.WriteAsync(
                    Encoding.ASCII.GetBytes("HTTP/1.1 100 Continue\r\n\r\n"),
                    ct).ConfigureAwait(false);
            }

            var bodyStart = headerEnd + 4;
            var buffered = all.AsMemory(bodyStart);
            var chunked = headers.TryGetValue("Transfer-Encoding", out var transferEncoding)
                && transferEncoding.Contains("chunked", StringComparison.OrdinalIgnoreCase);
            byte[] body;
            if (chunked)
            {
                body = await ReadChunkedAsync(stream, buffered, ct).ConfigureAwait(false);
            }
            else
            {
                var contentLength = headers.TryGetValue("Content-Length", out var lengthText)
                    && int.TryParse(
                        lengthText,
                        NumberStyles.None,
                        CultureInfo.InvariantCulture,
                        out var parsed)
                        ? parsed
                        : 0;
                if (contentLength < 0 || contentLength > MaxBodyBytes)
                    throw new IOException("The local request body is too large.");

                body = new byte[contentLength];
                var available = Math.Min(contentLength, buffered.Length);
                if (available > 0)
                    buffered.Span[..available].CopyTo(body);
                var offset = available;
                while (offset < contentLength)
                {
                    var read = await stream.ReadAsync(
                        body.AsMemory(offset, contentLength - offset),
                        ct).ConfigureAwait(false);
                    if (read == 0)
                        throw new IOException("The client closed before sending the request body.");
                    offset += read;
                }
            }

            headers.TryGetValue("Authorization", out var authorization);
            var bearer = authorization is not null
                && authorization.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)
                    ? authorization["Bearer ".Length..].Trim()
                    : null;
            var path = requestLine[1];
            return new LocalRequest(requestLine[0], path, headers, body, bearer);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private static async Task<byte[]> ReadChunkedAsync(
        Stream stream,
        ReadOnlyMemory<byte> initial,
        CancellationToken ct)
    {
        var pending = new Queue<byte>(initial.ToArray());
        using var body = new MemoryStream();
        while (true)
        {
            var line = await ReadLineAsync(stream, pending, ct).ConfigureAwait(false);
            var sizeText = line.Split(';', 2)[0].Trim();
            if (!int.TryParse(sizeText, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var size)
                || size < 0)
            {
                throw new IOException("The local chunk size is invalid.");
            }
            if (size == 0)
            {
                _ = await ReadLineAsync(stream, pending, ct).ConfigureAwait(false);
                return body.ToArray();
            }
            if (body.Length + size > MaxBodyBytes)
                throw new IOException("The local request body is too large.");

            var chunk = new byte[size];
            for (var index = 0; index < size; index++)
                chunk[index] = await NextByteAsync(stream, pending, ct).ConfigureAwait(false);
            body.Write(chunk, 0, chunk.Length);
            _ = await ReadLineAsync(stream, pending, ct).ConfigureAwait(false);
        }
    }

    private static async Task<string> ReadLineAsync(
        Stream stream,
        Queue<byte> pending,
        CancellationToken ct)
    {
        var bytes = new List<byte>(32);
        while (true)
        {
            var value = await NextByteAsync(stream, pending, ct).ConfigureAwait(false);
            if (value == '\r')
            {
                var next = await NextByteAsync(stream, pending, ct).ConfigureAwait(false);
                if (next == '\n')
                    return Encoding.ASCII.GetString([.. bytes]);
                bytes.Add(value);
                bytes.Add(next);
                continue;
            }
            bytes.Add(value);
            if (bytes.Count > 8192)
                throw new IOException("The local chunk header is too large.");
        }
    }

    private static async Task<byte> NextByteAsync(
        Stream stream,
        Queue<byte> pending,
        CancellationToken ct)
    {
        if (pending.Count > 0)
            return pending.Dequeue();
        var one = new byte[1];
        var read = await stream.ReadAsync(one, ct).ConfigureAwait(false);
        if (read == 0)
            throw new IOException("The client closed before sending the request body.");
        return one[0];
    }

    private static int FindHeaderEnd(byte[] data, int length)
    {
        for (var index = 0; index <= length - 4; index++)
        {
            if (data[index] == '\r' && data[index + 1] == '\n'
                && data[index + 2] == '\r' && data[index + 3] == '\n')
            {
                return index;
            }
        }
        return -1;
    }

    private static byte[] Base64UrlDecode(string value)
    {
        var padded = value.Replace('-', '+').Replace('_', '/');
        padded = padded.PadRight(padded.Length + ((4 - padded.Length % 4) % 4), '=');
        return Convert.FromBase64String(padded);
    }

    private sealed record LocalRequest(
        string Method,
        string Path,
        IReadOnlyDictionary<string, string> Headers,
        byte[] Body,
        string? Bearer);
}
