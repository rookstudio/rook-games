using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace Re.Module.HytaleOffline;

/// <summary>Owns the local CA and the loopback server certificate used by the test auth server.
/// The CA is written as PEM for OpenSSL clients and as PKCS#12 for a JVM trust store.</summary>
internal sealed class HytaleOfflineCertificates : IDisposable
{
    public const string Password = "hytale-offline";

    private readonly X509Certificate2 _server;
    private readonly X509Certificate2 _ca;

    public HytaleOfflineCertificates(string root)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        Root = Path.GetFullPath(root);
        Directory.CreateDirectory(Root);
        RestrictRoot();

        CaPemPath = Path.Combine(Root, "local-ca.pem");
        CaDerPath = Path.Combine(Root, "local-ca.cer");
        ServerPfxPath = Path.Combine(Root, "loopback-server.pfx");
        JavaTrustStorePath = Path.Combine(Root, "java-truststore.p12");

        if (!Valid())
            Generate();
        _server = X509CertificateLoader.LoadPkcs12FromFile(
            ServerPfxPath,
            Password,
            X509KeyStorageFlags.Exportable | X509KeyStorageFlags.EphemeralKeySet);
        _ca = X509CertificateLoader.LoadCertificateFromFile(CaPemPath);
        Write(CaDerPath, _ca.Export(X509ContentType.Cert));
    }

    public string Root { get; }

    public string CaPemPath { get; }

    /// <summary>The CA as DER, the form Windows `certutil` imports.</summary>
    public string CaDerPath { get; }

    public string ServerPfxPath { get; }

    public string JavaTrustStorePath { get; }

    public X509Certificate2 ServerCertificate => _server;

    /// <summary>The local CA's SHA-1 thumbprint, the identifier `certutil` and `security` use.</summary>
    public string CaThumbprint => _ca.Thumbprint;

    /// <summary>The server certificate's SHA-256 thumbprint for status and trust diagnostics.</summary>
    public string ServerThumbprint => _server.Thumbprint;

    /// <summary>The server certificate's expiry; a short window is rotation evidence.</summary>
    public DateTimeOffset ServerNotAfter => new(_server.NotAfter.ToUniversalTime());

    public string JavaTrustOptions =>
        $"-Djavax.net.ssl.trustStore=\"{JavaTrustStorePath}\" "
        + $"-Djavax.net.ssl.trustStorePassword={Password} "
        + "-Djavax.net.ssl.trustStoreType=PKCS12";

    public void Dispose()
    {
        _server.Dispose();
        _ca.Dispose();
    }

    private bool Valid()
    {
        if (!File.Exists(CaPemPath)
            || !File.Exists(ServerPfxPath)
            || !File.Exists(JavaTrustStorePath))
        {
            return false;
        }
        try
        {
            using var ca = X509CertificateLoader.LoadCertificateFromFile(CaPemPath);
            using var server = X509CertificateLoader.LoadPkcs12FromFile(
                ServerPfxPath,
                Password,
                X509KeyStorageFlags.EphemeralKeySet);
            using var trust = X509CertificateLoader.LoadPkcs12FromFile(
                JavaTrustStorePath,
                Password,
                X509KeyStorageFlags.EphemeralKeySet);
            var now = DateTimeOffset.UtcNow;
            var san = server.Extensions
                .OfType<X509SubjectAlternativeNameExtension>()
                .FirstOrDefault();
            return server.HasPrivateKey
                && server.NotAfter > now.AddDays(7)
                && ca.NotAfter > now.AddDays(7)
                && string.Equals(server.Issuer, ca.Subject, StringComparison.Ordinal)
                && san is not null
                && san.EnumerateIPAddresses().Contains(IPAddress.Loopback)
                && string.Equals(trust.Thumbprint, ca.Thumbprint, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception exception) when (
            exception is CryptographicException or IOException or UnauthorizedAccessException
                or FormatException)
        {
            return false;
        }
    }

    private void Generate()
    {
        using var caKey = RSA.Create(2048);
        var caRequest = new CertificateRequest(
            "CN=Hytale Offline Local CA",
            caKey,
            HashAlgorithmName.SHA256,
            RSASignaturePadding.Pkcs1);
        caRequest.CertificateExtensions.Add(
            new X509BasicConstraintsExtension(true, false, 0, true));
        caRequest.CertificateExtensions.Add(
            new X509KeyUsageExtension(
                X509KeyUsageFlags.KeyCertSign
                | X509KeyUsageFlags.CrlSign
                | X509KeyUsageFlags.DigitalSignature,
                true));
        caRequest.CertificateExtensions.Add(
            new X509SubjectKeyIdentifierExtension(caRequest.PublicKey, false));

        var notBefore = DateTimeOffset.UtcNow.AddDays(-1);
        var notAfter = DateTimeOffset.UtcNow.AddYears(10);
        var serverNotAfter = DateTimeOffset.UtcNow.AddYears(1);
        using var ca = caRequest.CreateSelfSigned(notBefore, notAfter);

        using var serverKey = RSA.Create(2048);
        var serverRequest = new CertificateRequest(
            "CN=127.0.0.1",
            serverKey,
            HashAlgorithmName.SHA256,
            RSASignaturePadding.Pkcs1);
        serverRequest.CertificateExtensions.Add(
            new X509BasicConstraintsExtension(false, false, 0, true));
        serverRequest.CertificateExtensions.Add(
            new X509KeyUsageExtension(
                X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment,
                true));
        serverRequest.CertificateExtensions.Add(
            new X509EnhancedKeyUsageExtension(
                new OidCollection { new("1.3.6.1.5.5.7.3.1") },
                false));
        var names = new SubjectAlternativeNameBuilder();
        names.AddIpAddress(IPAddress.Loopback);
        names.AddDnsName("localhost");
        serverRequest.CertificateExtensions.Add(names.Build());

        var serial = RandomNumberGenerator.GetBytes(16);
        using var issued = serverRequest.Create(ca, notBefore, serverNotAfter, serial);
        using var withKey = issued.CopyWithPrivateKey(serverKey);

        Write(CaPemPath, System.Text.Encoding.UTF8.GetBytes(ca.ExportCertificatePem()));
        Write(ServerPfxPath, withKey.Export(X509ContentType.Pkcs12, Password));

        using var publicCa = X509CertificateLoader.LoadCertificate(
            ca.Export(X509ContentType.Cert));
        var trust = new X509Certificate2Collection { publicCa };
        Write(
            JavaTrustStorePath,
            trust.Export(X509ContentType.Pkcs12, Password)
                ?? throw new CryptographicException("The Java trust store could not be exported."));
    }

    private void RestrictRoot()
    {
        if (OperatingSystem.IsWindows())
            return;
        try
        {
            File.SetUnixFileMode(
                Root,
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException)
        {
            // A directory owned by the current user may already be private; file modes below are
            // the stronger guarantee.
        }
    }

    private static void Write(string path, byte[] bytes)
    {
        var temporary = path + ".tmp-" + Guid.NewGuid().ToString("N");
        try
        {
            File.WriteAllBytes(temporary, bytes);
            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(
                    temporary,
                    UnixFileMode.UserRead | UnixFileMode.UserWrite);
            }
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporary))
                File.Delete(temporary);
        }
    }
}
