using System.Globalization;
using System.Text.Json;

namespace Re.Eco.Hytale;

/// <summary>The short-lived, non-secret part of a device-code sign-in a person needs to see. The
/// device code itself stays inside the auth implementation and is never returned to a surface.</summary>
public sealed record HytaleSignIn(
    string VerificationUri,
    string VerificationUriComplete,
    string UserCode,
    int ExpiresInSeconds);

/// <summary>The installer-facing sign-in port for the official Hytale downloader protocol. The
/// Hytale account layer owns the device-code endpoints and polling; installers only present the
/// user code and receive the resulting downloader access token.</summary>
public interface IHytaleInstallerAuth
{
    /// <summary>Runs one device-code sign-in, presenting the user code through
    /// <paramref name="presentSignIn"/>, and returns the downloader access token.</summary>
    Task<string> SignInAsync(
        Func<HytaleSignIn, Task> presentSignIn,
        CancellationToken ct = default);
}

/// <summary>The official Hytale downloader device-code sign-in. It owns the OAuth endpoints,
/// client identity, polling cadence and error mapping so a generic installer never carries auth
/// protocol details.</summary>
public sealed class HytaleDownloaderAuth : IHytaleInstallerAuth
{
    /// <summary>The official OAuth base URL for the downloader device flow.</summary>
    public const string DefaultOAuthBase = "https://oauth.accounts.hytale.com";

    private const string DeviceClientId = "hytale-downloader";
    private const string DeviceScope = "offline auth:downloader";
    private static readonly TimeSpan PollSlack = TimeSpan.FromSeconds(5);

    private readonly HttpClient _http;
    private readonly string _oauthBase;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;

    /// <summary>Creates the downloader authenticator over the host's HTTP client.</summary>
    public HytaleDownloaderAuth(
        HttpClient http,
        string? oauthBase = null,
        Func<TimeSpan, CancellationToken, Task>? delay = null)
    {
        _http = http ?? throw new ArgumentNullException(nameof(http));
        var oauth = string.IsNullOrWhiteSpace(oauthBase) ? DefaultOAuthBase : oauthBase.Trim();
        _oauthBase = oauth.TrimEnd('/');
        _delay = delay ?? (static (duration, ct) => Task.Delay(duration, ct));
    }

    /// <inheritdoc />
    public async Task<string> SignInAsync(
        Func<HytaleSignIn, Task> presentSignIn,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(presentSignIn);
        var authorization = await BeginDeviceAuthorizationAsync(ct).ConfigureAwait(false);
        await presentSignIn(new HytaleSignIn(
            authorization.VerificationUri,
            authorization.VerificationUriComplete,
            authorization.UserCode,
            authorization.ExpiresInSeconds)).ConfigureAwait(false);
        return await WaitForTokenAsync(authorization, ct).ConfigureAwait(false);
    }

    private async Task<DeviceAuthorization> BeginDeviceAuthorizationAsync(CancellationToken ct)
    {
        using var response = await _http.PostAsync(
            new Uri($"{_oauthBase}/oauth2/device/auth"),
            new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["client_id"] = DeviceClientId,
                ["scope"] = DeviceScope,
            }),
            ct).ConfigureAwait(false);
        using var document = await ReadJsonAsync(response, "start Hytale sign-in", ct)
            .ConfigureAwait(false);
        var root = document.RootElement;
        var deviceCode = RequiredString(root, "device_code", "Hytale sign-in");
        var userCode = RequiredString(root, "user_code", "Hytale sign-in");
        var verification = RequiredString(root, "verification_uri", "Hytale sign-in");
        var complete = OptionalString(root, "verification_uri_complete") ?? verification;
        var expires = OptionalInt(root, "expires_in") ?? 600;
        var interval = OptionalInt(root, "interval") ?? 5;
        return new DeviceAuthorization(
            deviceCode,
            verification,
            complete,
            userCode,
            Math.Max(1, expires),
            Math.Max(1, interval));
    }

    private async Task<string> WaitForTokenAsync(
        DeviceAuthorization authorization,
        CancellationToken ct)
    {
        var deadline = DateTimeOffset.UtcNow.AddSeconds(authorization.ExpiresInSeconds);
        var interval = TimeSpan.FromSeconds(authorization.IntervalSeconds);
        string? lastError = null;
        while (DateTimeOffset.UtcNow < deadline)
        {
            ct.ThrowIfCancellationRequested();
            await _delay(interval, ct).ConfigureAwait(false);

            using var response = await _http.PostAsync(
                new Uri($"{_oauthBase}/oauth2/token"),
                new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    ["client_id"] = DeviceClientId,
                    ["grant_type"] = "urn:ietf:params:oauth:grant-type:device_code",
                    ["device_code"] = authorization.DeviceCode,
                }),
                ct).ConfigureAwait(false);
            using var document = await ReadJsonAsync(
                response,
                "complete Hytale sign-in",
                ct,
                allowError: true).ConfigureAwait(false);
            var root = document.RootElement;
            if (response.IsSuccessStatusCode)
            {
                return RequiredString(root, "access_token", "Hytale sign-in");
            }

            var error = OptionalString(root, "error") ?? "authorization_failed";
            lastError = OptionalString(root, "error_description");
            if (string.Equals(error, "authorization_pending", StringComparison.Ordinal))
                continue;
            if (string.Equals(error, "slow_down", StringComparison.Ordinal))
            {
                interval += PollSlack;
                continue;
            }
            if (string.Equals(error, "access_denied", StringComparison.Ordinal))
            {
                throw new HytaleInstallException(
                    "Hytale sign-in was denied; run the command again and approve the device.");
            }
            if (string.Equals(error, "expired_token", StringComparison.Ordinal))
                break;

            throw new HytaleInstallException(
                "Hytale sign-in failed"
                + (string.IsNullOrWhiteSpace(lastError) ? "." : $": {lastError}"));
        }

        throw new HytaleInstallException(
            "Hytale sign-in expired before it was approved; run the command again.");
    }

    private static async Task<JsonDocument> ReadJsonAsync(
        HttpResponseMessage response,
        string action,
        CancellationToken ct,
        bool allowError = false)
    {
        if (!allowError && !response.IsSuccessStatusCode)
        {
            throw new HytaleInstallException(
                $"Could not {action}: HTTP {(int)response.StatusCode} {response.ReasonPhrase}.");
        }
        try
        {
            return await JsonDocument.ParseAsync(
                await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false),
                cancellationToken: ct).ConfigureAwait(false);
        }
        catch (JsonException)
        {
            throw new HytaleInstallException(
                $"Could not {action}: the server returned an unreadable JSON response.");
        }
    }

    private static string RequiredString(JsonElement root, string name, string context) =>
        OptionalString(root, name)
        ?? throw new HytaleInstallException($"The {context} did not contain '{name}'.");

    private static string? OptionalString(JsonElement root, string name)
    {
        if (root.ValueKind != JsonValueKind.Object)
            return null;
        foreach (var property in root.EnumerateObject())
        {
            if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase)
                && property.Value.ValueKind == JsonValueKind.String)
            {
                var value = property.Value.GetString();
                return string.IsNullOrWhiteSpace(value) ? null : value;
            }
        }

        return null;
    }

    private static int? OptionalInt(JsonElement root, string name)
    {
        if (root.ValueKind != JsonValueKind.Object)
            return null;
        foreach (var property in root.EnumerateObject())
        {
            if (!string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
                continue;
            if (property.Value.ValueKind == JsonValueKind.Number
                && property.Value.TryGetInt32(out var value))
            {
                return value;
            }

            if (property.Value.ValueKind == JsonValueKind.String
                && int.TryParse(
                    property.Value.GetString(),
                    NumberStyles.Integer,
                    CultureInfo.InvariantCulture,
                    out value))
            {
                return value;
            }
        }

        return null;
    }

    private sealed record DeviceAuthorization(
        string DeviceCode,
        string VerificationUri,
        string VerificationUriComplete,
        string UserCode,
        int ExpiresInSeconds,
        int IntervalSeconds);
}
