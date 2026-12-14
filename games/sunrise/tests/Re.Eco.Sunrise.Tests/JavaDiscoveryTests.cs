using System.Diagnostics;
using FluentAssertions;

namespace Re.Eco.Sunrise.Tests;

/// <summary>Sunrise preparation uses the shared GameKit Java provisioner for managed runtimes and
/// system discovery, while its explicit <c>--java-home</c> override keeps Sunrise's own error
/// guidance and never downloads anything.</summary>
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
    public async Task ExplicitJavaHomeAcceptsAQualifyingReleaseFileWithoutStartingJava()
    {
        var home = FakeJdk(Path.Combine(_root, "home"), "jdk-25", release: "25.0.2");
        var probe = new TestJavaProbe
        {
            OnInspect = (_, _) => throw new InvalidOperationException(
                "a release file must answer without a process start"),
        };
        using var http = new HttpClient();
        var preparation = new SunrisePreparation(
            new SunriseLayout(_root), http, new TestPlatformEnvironment(isLinux: false), probe);

        var stopwatch = Stopwatch.StartNew();
        var selected = await preparation.EnsureJavaAsync(
            25, home, null, CancellationToken.None);
        stopwatch.Stop();

        selected.Should().Be(Path.GetFullPath(home));
        stopwatch.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(2));
    }

    [Fact]
    public async Task ExplicitJavaHomeWithNoBinaryNamesTheMissingLauncher()
    {
        var home = Path.Combine(_root, "not-a-jdk");
        Directory.CreateDirectory(Path.Combine(home, "bin"));
        using var http = new HttpClient();
        var preparation = new SunrisePreparation(
            new SunriseLayout(_root), http, new TestPlatformEnvironment(isLinux: false),
            new TestJavaProbe());

        var resolve = () => preparation.EnsureJavaAsync(25, home, null, CancellationToken.None);

        await resolve.Should().ThrowAsync<SunriseGameException>()
            .WithMessage($"Java at '{home}' has no bin/java*JDK 25 or newer*");
    }

    [Fact]
    public async Task ExplicitJavaHomeOlderThanTheResearchLockIsRefused()
    {
        var home = FakeJdk(Path.Combine(_root, "home"), "jdk-17", release: "17.0.9");
        using var http = new HttpClient();
        var preparation = new SunrisePreparation(
            new SunriseLayout(_root), http, new TestPlatformEnvironment(isLinux: false),
            new TestJavaProbe());

        var resolve = () => preparation.EnsureJavaAsync(25, home, null, CancellationToken.None);

        await resolve.Should().ThrowAsync<SunriseGameException>()
            .WithMessage($"Java at '{home}' is not version 25 or newer*research-lock*");
    }

    [Fact]
    public async Task ReusesTheHighestManagedOrSystemJdkUnderTheEnvironment()
    {
        var layout = new SunriseLayout(_root);
        var older = FakeJdk(Path.Combine(_root, "jdk"), "java-17", release: "17.0.9");
        var newer = FakeJdk(layout.Runtime, "25.0.2", release: "25.0.2");
        var environment = new TestPlatformEnvironment(isLinux: false)
            .SetVariable("JAVA_HOME", older);
        var probe = new TestJavaProbe();
        using var http = new HttpClient();
        var preparation = new SunrisePreparation(layout, http, environment, probe);

        var selected = await preparation.EnsureJavaAsync(
            21, null, null, CancellationToken.None);

        selected.Should().Be(Path.GetFullPath(newer));
        probe.Calls.Should().BeEmpty("release files answer without running Java");
    }

    [Fact]
    public void ParsesLegacyAndModernVersionTokens()
    {
        Re.GameKit.JavaHomes.ParseMajor("25.0.1").Should().Be(25);
        Re.GameKit.JavaHomes.ParseMajor("1.8.0_392").Should().Be(8);
        Re.GameKit.JavaHomes.ParseMajor("21-ea").Should().Be(21);
        Re.GameKit.JavaHomes.ParseMajor("not a version").Should().BeNull();
    }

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
}
