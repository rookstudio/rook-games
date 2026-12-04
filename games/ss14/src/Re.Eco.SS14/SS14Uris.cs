using System.Diagnostics.CodeAnalysis;

namespace Re.Eco.SS14;

/// <summary>One parsed <c>ss14://</c> or <c>ss14s://</c> server address. The address is the
/// canonical form the launcher displays and stores; the game itself receives the URI the server's
/// info names or, absent that, this address with the UDP scheme.</summary>
public readonly record struct SS14Address
{
    /// <summary>The default game port for an insecure <c>ss14://</c> address.</summary>
    public const int DefaultPort = 1212;

    private SS14Address(Uri uri, string value)
    {
        Uri = uri;
        Value = value;
    }

    /// <summary>The parsed URI.</summary>
    public Uri Uri { get; }

    /// <summary>The canonical text form.</summary>
    public string Value { get; }

    /// <summary>Whether the address uses the <c>ss14s://</c> TLS scheme.</summary>
    public bool Secure => string.Equals(Uri.Scheme, SS14Uris.SecureScheme, StringComparison.Ordinal);

    /// <summary>The host name or literal address.</summary>
    public string Host => Uri.Host;

    /// <summary>The explicit or scheme-default port.</summary>
    public int Port => Uri.IsDefaultPort ? (Secure ? 443 : DefaultPort) : Uri.Port;

    /// <inheritdoc />
    public override string ToString() => Value;

    internal static SS14Address Create(Uri uri) => new(uri, SS14Uris.Format(uri));
}

/// <summary>Parsing and API addressing for <c>ss14://</c>/<c>ss14s://</c> links. This mirrors the
/// upstream launcher rules: no scheme means <c>ss14://</c>, the insecure default port is 1212,
/// and the HTTP API lives on the same host with the scheme mapped to http/https.</summary>
public static class SS14Uris
{
    /// <summary>The plaintext game scheme.</summary>
    public const string Scheme = "ss14";

    /// <summary>The TLS game scheme.</summary>
    public const string SecureScheme = "ss14s";

    /// <summary>Parses a link or bare host, defaulting to <c>ss14://</c> when no scheme is given.</summary>
    public static bool TryParse(string? text, out SS14Address address)
    {
        address = default;
        if (string.IsNullOrWhiteSpace(text))
            return false;

        var value = text.Trim();
        if (!value.Contains("://", StringComparison.Ordinal))
            value = Scheme + "://" + value;
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri))
            return false;
        if (!string.Equals(uri.Scheme, Scheme, StringComparison.Ordinal)
            && !string.Equals(uri.Scheme, SecureScheme, StringComparison.Ordinal))
        {
            return false;
        }
        if (string.IsNullOrWhiteSpace(uri.Host))
            return false;
        // A URI with user info would smuggle credentials into a server address; SS14 has no such
        // form, so refuse it instead of storing something the game cannot use.
        if (!string.IsNullOrEmpty(uri.UserInfo))
            return false;

        address = SS14Address.Create(uri);
        return true;
    }

    /// <summary>Parses a link and throws a typed refusal for anything else.</summary>
    public static SS14Address Parse(string text) =>
        TryParse(text, out var address)
            ? address
            : throw new SS14Exception(
                "ss14.invalid-address",
                $"'{text}' is not an ss14:// or ss14s:// server address.");

    /// <summary>True when the two addresses name the same endpoint after canonicalization.</summary>
    public static bool Same(SS14Address left, SS14Address right) => string.Equals(
        NormalizeHost(left), NormalizeHost(right), StringComparison.OrdinalIgnoreCase);

    private static string NormalizeHost(SS14Address address) =>
        $"{address.Uri.Scheme.ToLowerInvariant()}://{address.Uri.Host.ToLowerInvariant()}:{address.Port}"
        + address.Uri.AbsolutePath.TrimEnd('/');

    /// <summary>The HTTP(S) base under which the server exposes its API.</summary>
    public static Uri ApiBase(SS14Address address)
    {
        var builder = new UriBuilder(address.Uri)
        {
            Scheme = address.Secure ? Uri.UriSchemeHttps : Uri.UriSchemeHttp,
        };
        if (!address.Secure && address.Uri.IsDefaultPort)
            builder.Port = SS14Address.DefaultPort;
        if (!builder.Path.EndsWith('/'))
            builder.Path += "/";
        return builder.Uri;
    }

    /// <summary>The address of the server's <c>/info</c> document.</summary>
    public static Uri InfoAddress(SS14Address address) => new(ApiBase(address), "info");

    /// <summary>The address of the server's <c>/status</c> document.</summary>
    public static Uri StatusAddress(SS14Address address) => new(ApiBase(address), "status");

    /// <summary>The conventional self-hosted client archive address.</summary>
    public static Uri ClientZipAddress(SS14Address address) => new(ApiBase(address), "client.zip");

    /// <summary>The conventional self-hosted manifest address.</summary>
    public static Uri ClientManifestAddress(SS14Address address) => new(ApiBase(address), "manifest.txt");

    /// <summary>The conventional self-hosted manifest download endpoint.</summary>
    public static Uri ClientManifestDownloadAddress(SS14Address address) =>
        new(ApiBase(address), "download");

    /// <summary>The UDP connect URI the game uses when the server does not publish a different one.</summary>
    public static Uri ConnectUri(SS14Address address)
    {
        var builder = new UriBuilder(address.Uri)
        {
            Scheme = "udp",
            Port = address.Port,
        };
        return builder.Uri;
    }

    internal static string Format(Uri uri)
    {
        var builder = new UriBuilder(uri);
        // Canonical text omits a default port, because two links that differ only by "default port
        // explicitly written" must resolve to one favorite/history entry.
        if (builder.Port == (builder.Scheme == SecureScheme ? 443 : SS14Address.DefaultPort))
            builder.Port = -1;
        var text = builder.Uri.GetComponents(
            UriComponents.Scheme | UriComponents.Host | UriComponents.Port | UriComponents.Path,
            UriFormat.UriEscaped);
        return text.TrimEnd('/');
    }
}
