using System.Runtime.InteropServices;
using FluentAssertions;

namespace Re.Eco.Hytale.Tests;

public sealed class HytaleRuntimeProvisionerTests
{
    [Fact]
    public async Task InstallsAVerifiedAdoptiumRuntimeAndPersistsIt()
    {
        var root = TestTree.NewRoot();
        try
        {
            var (_, game, _) = RuntimeTestSupport.Game(root);
            var archive = RuntimeTestSupport.RuntimeArchive(root);
            var http = new MapHandler()
                .Add("https://api.adoptium.net/", RuntimeTestSupport.AdoptiumJson(archive))
                .Add(
                    "https://github.com/adoptium/temurin25-test.tar.gz",
                    archive);
            var runtimeRoot = Path.Combine(root, "runtime");
            var provisioner = new HytaleRuntimeProvisioner(
                game,
                new HttpClient(http),
                runtimeRoot);

            var result = await provisioner.InstallAsync("play", allowDownload: true);

            result.Installed.Should().BeTrue();
            result.Version.Should().Be(RuntimeTestSupport.RuntimeVersion);
            result.Os.Should().Be(
                OperatingSystem.IsWindows()
                    ? "windows"
                    : OperatingSystem.IsMacOS()
                        ? "macos"
                        : "linux");
            result.Arch.Should().Be(
                RuntimeInformation.ProcessArchitecture == Architecture.Arm64
                    ? "aarch64"
                    : "x64");
            result.JavaExecutable.Should().StartWith(runtimeRoot);
            File.Exists(result.JavaExecutable).Should().BeTrue();
            File.Exists(Path.Combine(runtimeRoot, "25.0.1-8", "release")).Should().BeTrue();
            File.Exists(Path.Combine(runtimeRoot, "downloads", "temurin25-test.tar.gz"))
                .Should().BeFalse("the verified archive is deleted after extraction");
            Directory
                .EnumerateDirectories(runtimeRoot, ".staging-*", SearchOption.TopDirectoryOnly)
                .Should()
                .BeEmpty();

            var instance = await game.State.ReadAsync();
            instance.Instances.Single().JavaExecutable.Should().Be(result.JavaExecutable);
            var found = await provisioner.FindAsync();
            found.Should().NotBeNull();
            found!.JavaExecutable.Should().Be(result.JavaExecutable);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task ReusesAnInstalledRuntimeWithoutNetwork()
    {
        var root = TestTree.NewRoot();
        try
        {
            var (_, game, _) = RuntimeTestSupport.Game(root);
            var runtimeRoot = Path.Combine(root, "runtime");
            var home = Path.Combine(runtimeRoot, "25.0.1-8");
            TestTree.JavaVersion(home, "25.0.1");
            File.WriteAllText(Path.Combine(home, "release"), "JAVA_VERSION=\"25.0.1\"\n");
            var handler = new UnexpectedHandler();
            var provisioner = new HytaleRuntimeProvisioner(
                game,
                new HttpClient(handler),
                runtimeRoot);

            var result = await provisioner.InstallAsync("play", allowDownload: true);

            handler.Calls.Should().Be(0);
            result.JavaExecutable.Should().Be(HytaleLayout.JavaIn(home));
            result.Version.Should().Be("25.0.1");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task RefusesAChecksumMismatchWithoutLeavingAHalfRuntime()
    {
        var root = TestTree.NewRoot();
        try
        {
            var (_, game, _) = RuntimeTestSupport.Game(root);
            var archive = RuntimeTestSupport.RuntimeArchive(root);
            var http = new MapHandler()
                .Add(
                    "https://api.adoptium.net/",
                    RuntimeTestSupport.AdoptiumJson(archive, new string('0', 64)))
                .Add(
                    "https://github.com/adoptium/temurin25-test.tar.gz",
                    archive);
            var runtimeRoot = Path.Combine(root, "runtime");
            var provisioner = new HytaleRuntimeProvisioner(
                game,
                new HttpClient(http),
                runtimeRoot);

            var install = async () => await provisioner.InstallAsync("play", allowDownload: true);

            await install.Should().ThrowAsync<HytaleException>()
                .WithMessage("*checksum*");
            var found = await provisioner.FindAsync();
            found.Should().BeNull();
            Directory
                .EnumerateFiles(runtimeRoot, "release", SearchOption.AllDirectories)
                .Should()
                .BeEmpty();
            (await game.State.ReadAsync()).Instances.Single().JavaExecutable.Should().BeNull();
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task NeedsConsentBeforeAnyRequest()
    {
        var root = TestTree.NewRoot();
        try
        {
            var (_, game, _) = RuntimeTestSupport.Game(root);
            var handler = new UnexpectedHandler();
            var provisioner = new HytaleRuntimeProvisioner(
                game,
                new HttpClient(handler),
                Path.Combine(root, "runtime"));

            var install = async () => await provisioner.InstallAsync(
                "play", allowDownload: false);

            await install.Should().ThrowAsync<HytaleException>()
                .WithMessage("*--allow-download*");
            handler.Calls.Should().Be(0);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
