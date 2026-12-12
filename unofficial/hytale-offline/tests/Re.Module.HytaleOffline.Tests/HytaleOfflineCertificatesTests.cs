using FluentAssertions;

namespace Re.Module.HytaleOffline.Tests;

public sealed class HytaleOfflineCertificatesTests
{
    [Fact]
    public void GeneratesAValidLoopbackServerAndRestrictsPrivateFiles()
    {
        var root = TestTree.Root();
        try
        {
            using var certificates = new HytaleOfflineCertificates(root);

            certificates.ServerThumbprint.Should().NotBeNullOrWhiteSpace();
            certificates.ServerNotAfter.Should().BeAfter(DateTimeOffset.UtcNow.AddDays(30));
            File.Exists(certificates.CaPemPath).Should().BeTrue();
            File.Exists(certificates.CaDerPath).Should().BeTrue();
            File.Exists(certificates.ServerPfxPath).Should().BeTrue();
            File.Exists(certificates.JavaTrustStorePath).Should().BeTrue();
            if (!OperatingSystem.IsWindows())
            {
                foreach (var path in new[]
                {
                    certificates.CaPemPath,
                    certificates.CaDerPath,
                    certificates.ServerPfxPath,
                    certificates.JavaTrustStorePath,
                })
                {
                    var mode = File.GetUnixFileMode(path);
                    mode.Should().Be(
                        UnixFileMode.UserRead | UnixFileMode.UserWrite,
                        $"{path} contains private key or trust material");
                }
            }
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }


    [Fact]
    public void ReusesMatchingCertificateMaterialAcrossProcessLifetimes()
    {
        var root = TestTree.Root();
        try
        {
            string first;
            using (var initial = new HytaleOfflineCertificates(root))
                first = initial.ServerThumbprint;

            using var second = new HytaleOfflineCertificates(root);

            second.ServerThumbprint.Should().Be(first);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void RegeneratesWhenTheJavaTrustStoreNoLongerMatches()
    {
        var root = TestTree.Root();
        try
        {
            string first;
            using (var initial = new HytaleOfflineCertificates(root))
                first = initial.ServerThumbprint;
            File.WriteAllBytes(
                Path.Combine(root, "java-truststore.p12"),
                [1, 2, 3, 4]);

            using var repaired = new HytaleOfflineCertificates(root);

            repaired.ServerThumbprint.Should().NotBe(first);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
