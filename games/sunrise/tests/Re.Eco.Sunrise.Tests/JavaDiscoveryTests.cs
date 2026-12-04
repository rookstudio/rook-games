using System.Diagnostics;
using System.Runtime.InteropServices;
using FluentAssertions;
using Re.Platform;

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
        var root = InstallRoot("usr-lib-jvm");
        var older = FakeJdk(root, "java-17-openjdk");
        var newer = FakeJdk(root, "java-25-openjdk");
        var probe = new FakeJavaProbe().Adds(older, 17).Adds(newer, 25);
        var discovery = Discover(probe, installRoots: [root]);

        var selection = await discovery.FindAsync(21, CancellationToken.None);

        selection.Should().Be(new JavaSelection(newer, 25));
        selection!.Home.Should().NotBe(older);
        probe.Calls.Should().Contain(JavaRuntime.Executable(older));
        probe.Calls.Should().Contain(JavaRuntime.Executable(newer));
    }

    [Fact]
    public async Task SkipsAnOlderJdkAndAcceptsADistroMajorWithoutADownload()
    {
        var root = InstallRoot("usr-lib64-jvm");
        var older = FakeJdk(root, "java-17-openjdk");
        var newer = FakeJdk(root, "java-25-openjdk");
        var probe = new FakeJavaProbe().Adds(older, 17).Adds(newer, 25);
        var discovery = Discover(probe, installRoots: [root]);

        (await discovery.FindAsync(25, CancellationToken.None))!.Home.Should().Be(newer);
    }

    [Fact]
    public async Task JavaHomeAndInstallRootsCompeteByMajor()
    {
        var home = FakeJdk(Path.Combine(_root, "home"), "jdk");
        var root = InstallRoot("usr-lib-jvm");
        var newer = FakeJdk(root, "java-25-openjdk");
        var probe = new FakeJavaProbe().Adds(home, 17).Adds(newer, 25);
        var discovery = Discover(probe, installRoots: [root], javaHome: home);

        (await discovery.FindAsync(21, CancellationToken.None))!.Home.Should().Be(newer);
    }

    [Fact]
    public async Task ReadsTheReleaseFileWithoutCallingTheProbe()
    {
        var root = InstallRoot("opt-jdk");
        var home = FakeJdk(root, "jdk-25", release: "25.0.2");
        var probe = new FakeJavaProbe { OnInspect = (_, _) => throw new InvalidOperationException(
            "a release file must answer without a process start") };
        var discovery = Discover(probe, installRoots: [root]);

        var stopwatch = Stopwatch.StartNew();
        var answer = await discovery.ProbeAsync(home, CancellationToken.None);
        stopwatch.Stop();

        answer.Should().Be(new JavaProbe(25, JavaProbeFailure.None));
        probe.Calls.Should().BeEmpty();
        stopwatch.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(2));
    }

    [Fact]
    public async Task AnUnreadableCandidateFallsBackToAQualifyingJdk()
    {
        var root = InstallRoot("opt-jdk");
        var unreadable = FakeJdk(root, "jdk-unknown");
        var usable = FakeJdk(root, "jdk-21");
        var probe = new FakeJavaProbe().Adds(usable, 21);
        var discovery = Discover(probe, installRoots: [root]);

        var answer = await discovery.ProbeAsync(unreadable, CancellationToken.None);

        answer.Should().Be(new JavaProbe(null, JavaProbeFailure.Unreadable));
        (await discovery.FindAsync(17, CancellationToken.None))!.Home.Should().Be(usable);
    }

    [Fact]
    public async Task SkipsAnUnreadableCandidateAndFindsNoneWithoutAQualifyingJdk()
    {
        var root = InstallRoot("opt-jdk");
        FakeJdk(root, "jdk-unknown");
        var discovery = Discover(new FakeJavaProbe(), installRoots: [root]);

        var selection = await discovery.FindAsync(25, CancellationToken.None);

        selection.Should().BeNull("an unreadable probe is skipped, not an exception");
    }

    [Fact]
    public async Task MissingCandidateIsReportedWithoutCallingTheProbe()
    {
        var home = Path.Combine(InstallRoot("opt-jdk"), "not-a-jdk");
        Directory.CreateDirectory(Path.Combine(home, "bin"));
        var probe = new FakeJavaProbe();
        var discovery = Discover(probe);

        var answer = await discovery.ProbeAsync(home, CancellationToken.None);

        answer.Should().Be(new JavaProbe(null, JavaProbeFailure.Missing));
        probe.Calls.Should().BeEmpty();
    }

    [Fact]
    public async Task IgnoresDirectoriesWithoutAJavaBinary()
    {
        var root = InstallRoot("usr-lib-jvm");
        Directory.CreateDirectory(Path.Combine(root, "not-a-jdk", "bin"));
        var usable = FakeJdk(root, "java-21");
        var probe = new FakeJavaProbe().Adds(usable, 21);
        var discovery = Discover(probe, installRoots: [root]);

        (await discovery.FindAsync(17, CancellationToken.None))!.Home.Should().Be(usable);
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
        FakeJavaProbe probe,
        IReadOnlyList<string>? installRoots = null,
        IReadOnlyList<string>? runtimeDirectories = null,
        string? javaHome = null) => new(
        probe,
        runtimeDirectories ?? [],
        javaHome,
        path: null,
        installRoots ?? []);

    private static string FakeJdk(string parent, string name, string? release = null)
    {
        var home = Path.Combine(parent, name);
        var bin = Path.Combine(home, "bin");
        Directory.CreateDirectory(bin);
        File.WriteAllText(Path.Combine(bin, "java"), string.Empty);
        if (release is not null)
            File.WriteAllText(Path.Combine(home, "release"), $"JAVA_VERSION=\"{release}\"\n");
        return home;
    }

    /// <summary>A probe that never starts a process: majors are declared per executable, and an
    /// undeclared executable answers as unreadable.</summary>
    private sealed class FakeJavaProbe : IJavaRuntimeProbe
    {
        private readonly Dictionary<string, int> _majors = new(StringComparer.Ordinal);

        public List<string> Calls { get; } = [];

        public Func<string, int, JavaRuntimeInfo>? OnInspect { get; init; }

        public FakeJavaProbe Adds(string home, int major)
        {
            _majors[JavaRuntime.Executable(Path.GetFullPath(home))] = major;
            return this;
        }

        public Task<JavaRuntimeInfo> InspectAsync(
            string executable,
            int minimumMajor,
            CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            Calls.Add(executable);
            if (OnInspect is { } inspect)
                return Task.FromResult(inspect(executable, minimumMajor));
            return Task.FromResult(_majors.TryGetValue(executable, out var major)
                ? new JavaRuntimeInfo(
                    executable,
                    true,
                    major >= minimumMajor,
                    major,
                    $"Java {major}")
                : new JavaRuntimeInfo(
                    executable,
                    File.Exists(executable),
                    false,
                    null,
                    "Java returned output this probe does not understand."));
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
