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

    public HytaleOfflineCertificates(string root)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        Root = Path.GetFullPath(root);
        Directory.CreateDirectory(Root);

        CaPemPath = Path.Combine(Root, "local-ca.pem");
        ServerPfxPath = Path.Combine(Root, "loopback-server.pfx");
        JavaTrustStorePath = Path.Combine(Root, "java-truststore.p12");

        if (!Valid())
            Generate();
        _server = X509CertificateLoader.LoadPkcs12FromFile(
            ServerPfxPath,
            Password,
            X509KeyStorageFlags.Exportable | X509KeyStorageFlags.EphemeralKeySet);
    }

    public string Root { get; }

    public string CaPemPath { get; }

    public string ServerPfxPath { get; }

    public string JavaTrustStorePath { get; }

    public X509Certificate2 ServerCertificate => _server;

    public string JavaTrustOptions =>
        $"-Djavax.net.ssl.trustStore=\"{JavaTrustStorePath}\" "
        + $"-Djavax.net.ssl.trustStorePassword={Password} "
        + "-Djavax.net.ssl.trustStoreType=PKCS12";

    public void Dispose() => _server.Dispose();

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
            using var certificate = X509CertificateLoader.LoadPkcs12FromFile(
                ServerPfxPath,
                Password,
                X509KeyStorageFlags.EphemeralKeySet);
            return certificate.HasPrivateKey
                && certificate.NotAfter > DateTimeOffset.UtcNow.AddDays(30);
        }
        catch (CryptographicException)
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
        var notAfter = DateTimeOffset.UtcNow.AddYears(5);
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
        using var issued = serverRequest.Create(ca, notBefore, notAfter, serial);
        using var withKey = issued.CopyWithPrivateKey(serverKey);

        File.WriteAllText(CaPemPath, ca.ExportCertificatePem());
        File.WriteAllBytes(
            ServerPfxPath,
            withKey.Export(X509ContentType.Pkcs12, Password));

        using var publicCa = X509CertificateLoader.LoadCertificate(
            ca.Export(X509ContentType.Cert));
        var trust = new X509Certificate2Collection { publicCa };
        File.WriteAllBytes(
            JavaTrustStorePath,
            trust.Export(X509ContentType.Pkcs12, Password)
                ?? throw new CryptographicException("The Java trust store could not be exported."));
    }
}
