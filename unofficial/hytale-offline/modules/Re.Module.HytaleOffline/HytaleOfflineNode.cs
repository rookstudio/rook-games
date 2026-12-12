using System.Security.Cryptography;
using System.Text.Json;

namespace Re.Module.HytaleOffline;

/// <summary>The durable view of one out-of-process local-test node. The control secret is kept in a
/// separate owner-only file and is never part of this document.</summary>
internal sealed record HytaleOfflineNodeState(
    int ProcessId,
    int Port,
    string Issuer,
    DateTimeOffset StartedAtUtc);

/// <summary>Owns the loopback identity-provider lifetime. A node can be started by the daemon and
/// outlive the CLI that asked for it; launches attach to that node instead of starting a second
/// listener. The control endpoint is authenticated with a per-run secret so another local process
/// cannot stop the node merely by reaching the port.</summary>
internal sealed class HytaleOfflineNode : IAsyncDisposable
{
    private const string StateName = "node.json";
    private const string SecretName = "node.secret";
    private const string LockName = "node.lock";
    private const string ControlHeader = "X-Rook-Control";
    private static readonly TimeSpan ProbeTimeout = TimeSpan.FromSeconds(2);

    private readonly HytaleOfflineTokens _tokens;
    private readonly HytaleOfflineCertificates _certificates;
    private readonly CancellationTokenSource _stop = new();
    private Task? _running;
    private bool _disposed;

    public HytaleOfflineNode(
        HytaleOfflineTokens tokens,
        HytaleOfflineCertificates certificates,
        string root)
    {
        _tokens = tokens ?? throw new ArgumentNullException(nameof(tokens));
        _certificates = certificates ?? throw new ArgumentNullException(nameof(certificates));
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        Root = Path.GetFullPath(root);
    }

    public string Root { get; }

    public string StatePath => Path.Combine(Root, StateName);

    public string SecretPath => Path.Combine(Root, SecretName);

    /// <summary>Starts the node and waits until its lifetime token trips. A second node for the
    /// same data root is refused before it can bind a second listener.</summary>
    public Task RunAsync(CancellationToken ct)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        lock (this)
        {
            if (_running is not null)
                throw new HytaleOfflineException("The local Hytale node is already running.");
            _running = RunCoreAsync(ct);
            return _running;
        }
    }

    /// <summary>Asks a running node to stop. The response is written before the server closes its
    /// listener, so the caller can distinguish a refused control request from a dropped one.</summary>
    public void RequestStop() => _stop.Cancel();

    /// <summary>Reads the durable node record without contacting the server.</summary>
    public HytaleOfflineNodeState? ReadState()
    {
        if (!File.Exists(StatePath))
            return null;
        try
        {
            return JsonSerializer.Deserialize<HytaleOfflineNodeState>(
                File.ReadAllText(StatePath),
                JsonOptions);
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    /// <summary>Whether a node answers on the recorded loopback endpoint with the certificate this
    /// data root owns. A stale pid or a foreign listener is not a node.</summary>
    public async Task<bool> IsRunningAsync(CancellationToken ct = default)
    {
        var state = ReadState();
        if (state is null)
            return false;
        if (state.Port != _tokens.Port)
            return false;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(ProbeTimeout);
        try
        {
            using var client = CreateClient(state.Port);
            using var response = await client.GetAsync("health", timeout.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
                return false;
            using var body = JsonDocument.Parse(
                await response.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false));
            return body.RootElement.TryGetProperty("status", out var status)
                && string.Equals(status.GetString(), "ready", StringComparison.Ordinal)
                && body.RootElement.TryGetProperty("port", out var port)
                && port.TryGetInt32(out var actualPort)
                && actualPort == state.Port;
        }
        catch (Exception exception) when (
            exception is HttpRequestException or IOException or JsonException
                or OperationCanceledException)
        {
            return false;
        }
    }

    /// <summary>Stops a running node with its control secret, then waits until the listener is
    /// gone. A wrong secret is surfaced; it never falls back to killing a pid.</summary>
    public async Task<(bool Ok, string Detail)> StopAsync(CancellationToken ct = default)
    {
        var state = ReadState();
        if (state is null)
            return (false, "The local Hytale node is not running.");
        if (!await IsRunningAsync(ct).ConfigureAwait(false))
            return (false, "The local Hytale node is not answering; nothing was stopped.");
        var secret = ReadSecret();
        if (secret is null)
            return (false, $"The node control secret '{SecretPath}' is missing or unreadable.");

        using var client = CreateClient(state.Port);
        using var request = new HttpRequestMessage(HttpMethod.Post, "control/stop");
        request.Headers.TryAddWithoutValidation(ControlHeader, secret);
        try
        {
            using var response = await client.SendAsync(request, ct).ConfigureAwait(false);
            if (response.StatusCode is System.Net.HttpStatusCode.Unauthorized
                or System.Net.HttpStatusCode.Forbidden)
            {
                return (false, "The node rejected the control secret; it was not stopped.");
            }
            if (!response.IsSuccessStatusCode)
            {
                return (false,
                    $"The node refused to stop (HTTP {(int)response.StatusCode}).");
            }
        }
        catch (Exception exception) when (
            exception is HttpRequestException or IOException or OperationCanceledException)
        {
            return (false, $"The node could not be asked to stop: {exception.Message}");
        }

        for (var attempt = 0; attempt < 40; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            if (!await IsRunningAsync(ct).ConfigureAwait(false))
                return (true, "The local Hytale node stopped.");
            await Task.Delay(TimeSpan.FromMilliseconds(100), ct).ConfigureAwait(false);
        }
        return (false, "The node accepted the stop request but is still listening.");
    }

    private async Task RunCoreAsync(CancellationToken ct)
    {
        Directory.CreateDirectory(Root);
        RestrictDirectory();
        await using var lease = AcquireLease();
        var secret = CreateSecret();
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, _stop.Token);
        await using var server = new HytaleOfflineAuthServer(
            _tokens,
            _certificates,
            secret,
            RequestStop);
        try
        {
            await server.StartAsync(linked.Token).ConfigureAwait(false);
            WriteState(new HytaleOfflineNodeState(
                Environment.ProcessId,
                _tokens.Port,
                _tokens.Issuer,
                DateTimeOffset.UtcNow));
            try
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, linked.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (linked.IsCancellationRequested)
            {
            }
        }
        finally
        {
            DeleteStateIfOwned();
            TryDelete(SecretPath);
        }
    }

    private NodeLease AcquireLease()
    {
        var path = Path.Combine(Root, LockName);
        try
        {
            var stream = new FileStream(
                path,
                FileMode.OpenOrCreate,
                FileAccess.ReadWrite,
                FileShare.None);
            RestrictFile(path);
            return new NodeLease(stream);
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException)
        {
            throw new HytaleOfflineException(
                "Another local Hytale node already owns this data root.", exception);
        }
    }

    private string CreateSecret()
    {
        var bytes = RandomNumberGenerator.GetBytes(32);
        var secret = Convert.ToBase64String(bytes)
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');
        WriteSecret(SecretPath, secret);
        return secret;
    }

    private string? ReadSecret()
    {
        try
        {
            return File.Exists(SecretPath)
                ? File.ReadAllText(SecretPath).Trim()
                : null;
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private void WriteState(HytaleOfflineNodeState state)
    {
        var temporary = StatePath + ".tmp-" + Guid.NewGuid().ToString("N");
        try
        {
            File.WriteAllText(temporary, JsonSerializer.Serialize(state, JsonOptions));
            RestrictFile(temporary);
            File.Move(temporary, StatePath, overwrite: true);
        }
        finally
        {
            TryDelete(temporary);
        }
    }

    private static void WriteSecret(string path, string secret)
    {
        var temporary = path + ".tmp-" + Guid.NewGuid().ToString("N");
        try
        {
            File.WriteAllText(temporary, secret);
            RestrictFile(temporary);
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            TryDelete(temporary);
        }
    }

    private void DeleteStateIfOwned()
    {
        var state = ReadState();
        if (state is not null && state.ProcessId == Environment.ProcessId)
            TryDelete(StatePath);
    }

    private HttpClient CreateClient(int port)
    {
        var handler = new HttpClientHandler
        {
            ServerCertificateCustomValidationCallback = (_, certificate, _, _) =>
                certificate is not null
                && string.Equals(
                    certificate.Thumbprint,
                    _certificates.ServerThumbprint,
                    StringComparison.OrdinalIgnoreCase),
        };
        return new HttpClient(handler)
        {
            BaseAddress = new Uri($"https://127.0.0.1:{port}/"),
            Timeout = Timeout.InfiniteTimeSpan,
        };
    }

    private void RestrictDirectory()
    {
        if (OperatingSystem.IsWindows())
            return;
        File.SetUnixFileMode(
            Root,
            UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    private static void RestrictFile(string path)
    {
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException)
        {
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
            return;
        _disposed = true;
        _stop.Cancel();
        if (_running is not null)
        {
            try
            {
                await _running.ConfigureAwait(false);
            }
            catch (Exception exception) when (
                exception is OperationCanceledException or IOException
                    or HytaleOfflineException)
            {
            }
        }
        _stop.Dispose();
    }

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private sealed class NodeLease(FileStream stream) : IAsyncDisposable
    {
        public ValueTask DisposeAsync() => stream.DisposeAsync();
    }
}
