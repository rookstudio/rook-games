using System.Diagnostics;
using System.Runtime.InteropServices;
using FluentAssertions;

namespace Re.Eco.Sunrise.Tests;

public sealed class JavaDiscoveryTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(), $"re-sunrise-java-{Guid.NewGuid():n}");

    public JavaDiscoveryTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        if (Directory.Exists(_root))
            Directory.Delete(_root, recursive: true);
    }

    [Fact]
    public async Task PicksTheHighestMajorJdkUnderAnInstallRoot()
    {
        if (OperatingSystem.IsWindows())
            return; // Linux is the supported target; the fake JDKs are shell scripts.
        var root = InstallRoot("usr-lib-jvm");
        var older = FakeJdk(root, "java-17-openjdk", 17);
        var newer = FakeJdk(root, "java-25-openjdk", 25);
        var discovery = Discover(installRoots: [root]);

        var selection = await discovery.FindAsync(21, CancellationToken.None);

        selection.Should().Be(new JavaSelection(newer, 25));
        selection!.Home.Should().NotBe(older);
    }

    [Fact]
    public async Task SkipsAnOlderJdkAndAcceptsADistroMajorWithoutADownload()
    {
        if (OperatingSystem.IsWindows())
            return;
        var root = InstallRoot("usr-lib64-jvm");
        FakeJdk(root, "java-17-openjdk", 17);
        var newer = FakeJdk(root, "java-25-openjdk", 25);
        var discovery = Discover(installRoots: [root]);

        (await discovery.FindAsync(25, CancellationToken.None))!.Home.Should().Be(newer);
    }

    [Fact]
    public async Task JavaHomeAndInstallRootsCompeteByMajor()
    {
        if (OperatingSystem.IsWindows())
            return;
        var home = FakeJdk(Path.Combine(_root, "home"), "jdk", 17);
        var root = InstallRoot("usr-lib-jvm");
        var newer = FakeJdk(root, "java-25-openjdk", 25);
        var discovery = Discover(installRoots: [root], javaHome: home);

        (await discovery.FindAsync(21, CancellationToken.None))!.Home.Should().Be(newer);
    }

    [Fact]
    public async Task ReadsTheReleaseFileWithoutSpawningJava()
    {
        if (OperatingSystem.IsWindows())
            return;
        var root = InstallRoot("opt-jdk");
        var home = FakeJdk(root, "jdk-25", 25, release: "25.0.2");
        WriteScript(Path.Combine(home, "bin", "java"), "#!/bin/sh\nexec sleep 30\n");
        var discovery = Discover(installRoots: [root], timeout: TimeSpan.FromSeconds(10));

        var stopwatch = Stopwatch.StartNew();
        var probe = await discovery.ProbeAsync(home, CancellationToken.None);
        stopwatch.Stop();

        probe.Should().Be(new JavaProbe(25, JavaProbeFailure.None));
        stopwatch.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(2),
            "a release file answers without starting a process");
    }

    [Fact]
    public async Task HangingVersionProbeTimesOutAndFallbackJdkWins()
    {
        if (OperatingSystem.IsWindows())
            return;
        var root = InstallRoot("opt-jdk");
        var hanging = FakeJdk(root, "jdk-hangs", 0, hang: true);
        var usable = FakeJdk(root, "jdk-21", 21);
        var discovery = Discover(
            installRoots: [root], timeout: TimeSpan.FromMilliseconds(300));

        var stopwatch = Stopwatch.StartNew();
        var probe = await discovery.ProbeAsync(hanging, CancellationToken.None);
        stopwatch.Stop();

        probe.Major.Should().BeNull();
        probe.Failure.Should().Be(JavaProbeFailure.TimedOut);
        stopwatch.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(5),
            "the probe deadline, not the fake JVM, must end the wait");

        (await discovery.FindAsync(17, CancellationToken.None))!.Home.Should().Be(usable);
    }

    [Fact]
    public async Task IgnoresDirectoriesWithoutAJavaBinary()
    {
        if (OperatingSystem.IsWindows())
            return;
        var root = InstallRoot("usr-lib-jvm");
        Directory.CreateDirectory(Path.Combine(root, "not-a-jdk", "bin"));
        var usable = FakeJdk(root, "java-21", 21);
        var discovery = Discover(installRoots: [root]);

        (await discovery.FindAsync(17, CancellationToken.None))!.Home.Should().Be(usable);
    }

    [Fact]
    public async Task SkipsAHangingCandidateAndFindsNoneWithoutAQualifyingJdk()
    {
        if (OperatingSystem.IsWindows())
            return;
        var root = InstallRoot("opt-jdk");
        FakeJdk(root, "jdk-hangs", 0, hang: true);
        var discovery = Discover(
            installRoots: [root], timeout: TimeSpan.FromMilliseconds(300));

        var selection = await discovery.FindAsync(25, CancellationToken.None);

        selection.Should().BeNull("a timed-out probe is skipped, not an exception");
    }

    [Fact]
    public async Task LargeVersionOutputDrainsBothPipesWithoutDeadlock()
    {
        if (OperatingSystem.IsWindows())
            return;
        var home = FakeJdk(Path.Combine(_root, "chatter"), "jdk", 25);
        WriteScript(
            Path.Combine(home, "bin", "java"),
            "#!/bin/sh\n"
            + "i=0\n"
            + "while [ $i -lt 4096 ]; do echo 'noise-aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa'; i=$((i+1)); done\n"
            + "echo 'openjdk version \"25.0.1\" 2025-10-21' 1>&2\n");
        var discovery = Discover(timeout: TimeSpan.FromSeconds(10));

        var probe = await discovery.ProbeAsync(home, CancellationToken.None);

        probe.Should().Be(new JavaProbe(25, JavaProbeFailure.None));
    }

    [Fact]
    public void ParsesLegacyAndModernVersionTokens()
    {
        JavaRuntime.ParseMajor("25.0.1").Should().Be(25);
        JavaRuntime.ParseMajor("1.8.0_392").Should().Be(8);
        JavaRuntime.ParseMajor("21-ea").Should().Be(21);
        JavaRuntime.ParseMajor("not a version").Should().BeNull();
    }

    private string InstallRoot(string name) => Path.Combine(_root, name);

    private static JavaDiscovery Discover(
        IReadOnlyList<string>? installRoots = null,
        IReadOnlyList<string>? runtimeDirectories = null,
        string? javaHome = null,
        TimeSpan? timeout = null) => new(
            runtimeDirectories ?? [],
            javaHome,
            path: null,
            installRoots ?? [],
            timeout ?? TimeSpan.FromSeconds(5));

    private static string FakeJdk(
        string parent,
        string name,
        int major,
        string? release = null,
        bool hang = false)
    {
        var home = Path.Combine(parent, name);
        var bin = Path.Combine(home, "bin");
        Directory.CreateDirectory(bin);
        var java = Path.Combine(bin, "java");
        WriteScript(
            java,
            hang
                ? "#!/bin/sh\nexec sleep 30\n"
                : $"#!/bin/sh\necho 'openjdk version \"{major}.0.1\" 2025-10-21' 1>&2\n");
        if (release is not null)
            File.WriteAllText(Path.Combine(home, "release"), $"JAVA_VERSION=\"{release}\"\n");
        return home;
    }

    private static void WriteScript(string path, string content)
    {
        File.WriteAllText(path, content);
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(
                path,
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }
}

public sealed class AdoptiumPlatformTests
{
    [Theory]
    [InlineData("linux", Architecture.X64, "linux", "x64")]
    [InlineData("linux", Architecture.Arm64, "linux", "aarch64")]
    [InlineData("windows", Architecture.X64, "windows", "x64")]
    [InlineData("windows", Architecture.X86, "windows", "x86")]
    [InlineData("mac", Architecture.Arm64, "mac", "aarch64")]
    public void MapsTheProcessArchitectureToAdoptiumsArchiveName(
        string os,
        Architecture architecture,
        string archiveOs,
        string archiveArchitecture)
    {
        AdoptiumPlatform.Resolve(os, architecture)
            .Should().Be((archiveOs, archiveArchitecture));
    }

    [Fact]
    public void RejectsAnUnsupportedArchitectureByName()
    {
        var act = () => AdoptiumPlatform.Resolve("linux", Architecture.Arm);

        act.Should().Throw<SunriseGameException>().WithMessage("*Arm*");
    }

    [Fact]
    public void RejectsAnUnsupportedOperatingSystemByName()
    {
        var act = () => AdoptiumPlatform.Resolve("freebsd", Architecture.X64);

        act.Should().Throw<SunriseGameException>().WithMessage("*freebsd*");
    }
}
