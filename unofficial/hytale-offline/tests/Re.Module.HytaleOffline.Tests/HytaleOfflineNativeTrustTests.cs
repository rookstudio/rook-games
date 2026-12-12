using FluentAssertions;
using Re.Eco.Hytale;

namespace Re.Module.HytaleOffline.Tests;

public sealed class HytaleOfflineNativeTrustTests
{
    [Fact]
    public async Task WindowsInstallsTheDerCaIntoTheUserRootStore()
    {
        var root = TestTree.Root();
        try
        {
            using var certificates = new HytaleOfflineCertificates(root);
            var calls = new List<Call>();
            var trust = new HytaleOfflineNativeTrust(
                certificates,
                HytaleOfflineTrustHost.Windows,
                (file, arguments, _) =>
                {
                    calls.Add(new Call(file, arguments.ToArray()));
                    return Task.FromResult(new HytaleOfflineProcessResult(
                        0,
                        certificates.CaThumbprint));
                });

            var state = await trust.InstallAsync();

            state.Installed.Should().BeTrue();
            File.Exists(certificates.CaDerPath).Should().BeTrue();
            var call = calls.Should().ContainSingle().Subject;
            call.File.Should().Be("certutil");
            call.Arguments.Should().ContainInOrder(
                "-user", "-addstore", "Root", certificates.CaDerPath);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task MacOsUsesTheLoginKeychainAndRemovesBySha1()
    {
        var root = TestTree.Root();
        try
        {
            using var certificates = new HytaleOfflineCertificates(root);
            var calls = new List<Call>();
            var trust = new HytaleOfflineNativeTrust(
                certificates,
                HytaleOfflineTrustHost.MacOs,
                (file, arguments, _) =>
                {
                    calls.Add(new Call(file, arguments.ToArray()));
                    return Task.FromResult(new HytaleOfflineProcessResult(
                        0,
                        certificates.CaThumbprint));
                },
                home: root);

            await trust.InstallAsync();
            await trust.RemoveAsync();

            calls.Should().HaveCount(2);
            calls[0].File.Should().Be("security");
            calls[0].Arguments.Should().ContainInOrder(
                "add-trusted-cert",
                "-r",
                "trustRoot",
                "-k",
                Path.Combine(root, "Library", "Keychains", "login.keychain-db"),
                certificates.CaPemPath);
            calls[1].Arguments.Should().ContainInOrder(
                "delete-certificate", "-Z", certificates.CaThumbprint);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task LinuxUsesTheLaunchEnvironmentAndNeverMutatesTheStore()
    {
        var root = TestTree.Root();
        try
        {
            using var certificates = new HytaleOfflineCertificates(root);
            var trust = new HytaleOfflineNativeTrust(
                certificates,
                HytaleOfflineTrustHost.Linux,
                (_, _, _) => throw new InvalidOperationException("must not run a command"));

            var state = await trust.StatusAsync();

            state.Supported.Should().BeFalse();
            state.Installed.Should().BeFalse();
            state.Detail.Should().Contain("SSL_CERT_FILE");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task ARejectedTrustCommandReportsItsOutput()
    {
        var root = TestTree.Root();
        try
        {
            using var certificates = new HytaleOfflineCertificates(root);
            var trust = new HytaleOfflineNativeTrust(
                certificates,
                HytaleOfflineTrustHost.Windows,
                (_, _, _) => Task.FromResult(
                    new HytaleOfflineProcessResult(1, "access denied")));

            var act = () => trust.InstallAsync();

            await act.Should().ThrowAsync<HytaleException>()
                .WithMessage("*access denied*");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private sealed record Call(string File, IReadOnlyList<string> Arguments);
}
