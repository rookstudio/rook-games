using System.Runtime.InteropServices;
using Re.GameKit;
using Re.Platform;

namespace Re.Eco.Sunrise;

/// <summary>Why a Java candidate could not be identified.</summary>
internal enum JavaProbeFailure
{
    /// <summary>The probe identified a Java major.</summary>
    None,
    /// <summary>The candidate home has no <c>bin/java</c>.</summary>
    Missing,
    /// <summary>The probe ran, but neither the release file nor its answer named a version.</summary>
    Unreadable,
}

/// <summary>The outcome of identifying one Java home. An unusable probe is a value, never a hang.</summary>
internal readonly record struct JavaProbe(int? Major, JavaProbeFailure Failure)
{
    /// <summary>Whether the probe identified a Java major.</summary>
    internal bool Succeeded => Major is not null;
}

/// <summary>A Java home whose major satisfies a requirement.</summary>
internal sealed record JavaSelection(string Home, int Major);

/// <summary>Reads a Java home's version from its <c>release</c> file or the platform's
/// <see cref="IJavaRuntimeProbe"/>.</summary>
internal static class JavaRuntime
{
    /// <summary>The platform's launcher executable name.</summary>
    internal static string ExecutableName => JavaHomes.ExecutableName;

    /// <summary>The launcher inside a Java home.</summary>
    internal static string Executable(string home) => JavaHomes.Executable(home);

    /// <summary>Normalizes a directory or a launcher path to its home.</summary>
    internal static string Home(string path) => JavaHomes.Home(path);

    /// <summary>Parses a Java version token into its feature major; legacy <c>1.8</c> reads as 8.</summary>
    internal static int? ParseMajor(string version) => JavaHomes.ParseMajor(version);

    /// <summary>Reads <c>JAVA_VERSION</c> from the candidate home's <c>release</c> file.</summary>
    internal static int? ReadRelease(string home) => JavaHomes.ReadRelease(home);

    /// <summary>Identifies a Java home, delegating the process start and timeout to the injected
    /// probe. A candidate with a readable <c>release</c> file never starts a process.</summary>
    internal static async Task<JavaProbe> ProbeAsync(
        IJavaRuntimeProbe probe,
        string home,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(probe);
        var executable = Executable(home);
        if (!File.Exists(executable))
            return new JavaProbe(null, JavaProbeFailure.Missing);
        if (ReadRelease(home) is { } declared)
            return new JavaProbe(declared, JavaProbeFailure.None);

        var info = await probe.InspectAsync(executable, minimumMajor: 1, ct).ConfigureAwait(false);
        if (!info.Exists)
            return new JavaProbe(null, JavaProbeFailure.Missing);
        return info.Major is { } major
            ? new JavaProbe(major, JavaProbeFailure.None)
            : new JavaProbe(null, JavaProbeFailure.Unreadable);
    }

}

/// <summary>Finds a system Java runtime in priority order through the platform runtime probe.</summary>
internal sealed class JavaDiscovery
{
    private readonly IJavaRuntimeProbe _probe;
    private readonly IReadOnlyList<string> _runtimeDirectories;
    private readonly string? _javaHome;
    private readonly string? _path;
    private readonly IReadOnlyList<string> _installRoots;

    /// <summary>Creates a discovery over explicit sources; tests pass a fake install root here.</summary>
    internal JavaDiscovery(
        IJavaRuntimeProbe probe,
        IReadOnlyList<string> runtimeDirectories,
        string? javaHome,
        string? path,
        IReadOnlyList<string> installRoots)
    {
        ArgumentNullException.ThrowIfNull(probe);
        ArgumentNullException.ThrowIfNull(runtimeDirectories);
        ArgumentNullException.ThrowIfNull(installRoots);
        _probe = probe;
        _runtimeDirectories = runtimeDirectories;
        _javaHome = javaHome;
        _path = path;
        _installRoots = installRoots;
    }

    /// <summary>Discovery for a launcher layout: managed runtime, JAVA_HOME, PATH, distro roots.
    /// The host environment is the seam a game reads, so tests and alternate platforms never have
    /// to mutate the process environment.</summary>
    internal static JavaDiscovery ForLayout(
        SunriseLayout layout,
        IPlatformEnvironment environment,
        IJavaRuntimeProbe probe) => new(
        probe,
        [layout.Runtime],
        environment.GetEnvironmentVariable("JAVA_HOME"),
        environment.GetEnvironmentVariable("PATH"),
        InstallRoots(environment));

    /// <summary>Identifies one home through the injected probe.</summary>
    internal Task<JavaProbe> ProbeAsync(string home, CancellationToken ct) =>
        JavaRuntime.ProbeAsync(_probe, home, ct);

    /// <summary>The highest qualifying Java home, or null when none is installed. Earlier sources win
    /// a tie in major, so a managed runtime is preferred over a system JDK of the same version.</summary>
    internal async Task<JavaSelection?> FindAsync(int required, CancellationToken ct)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(required);
        JavaSelection? best = null;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var candidate in Candidates())
        {
            ct.ThrowIfCancellationRequested();
            var home = Path.GetFullPath(candidate);
            if (!seen.Add(home))
                continue;
            var probe = await ProbeAsync(home, ct).ConfigureAwait(false);
            if (probe.Major is not { } major || major < required)
                continue;
            if (best is null || major > best.Major)
                best = new JavaSelection(home, major);
        }
        return best;
    }

    private IEnumerable<string> Candidates()
    {
        foreach (var directory in _runtimeDirectories)
        {
            foreach (var home in HomesIn(directory))
                yield return home;
        }
        if (!string.IsNullOrWhiteSpace(_javaHome))
            yield return JavaRuntime.Home(_javaHome);
        foreach (var directory in (_path ?? string.Empty).Split(
            Path.PathSeparator,
            StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var java = Path.Combine(directory, JavaRuntime.ExecutableName);
            if (File.Exists(java))
                yield return JavaRuntime.Home(java);
        }
        foreach (var root in _installRoots)
        {
            foreach (var home in HomesIn(root))
                yield return home;
        }
    }

    private static IEnumerable<string> HomesIn(string directory)
    {
        if (!Directory.Exists(directory))
            yield break;
        if (File.Exists(JavaRuntime.Executable(JavaRuntime.Home(directory))))
            yield return JavaRuntime.Home(directory);
        foreach (var child in Directory.EnumerateDirectories(directory)
            .Order(StringComparer.Ordinal))
        {
            yield return JavaRuntime.Home(child);
        }
    }

    /// <summary>The conventional install roots of ordinary Linux distributions, sdkman, asdf, mise
    /// and Nix profiles. Nonexistent roots cost one stat each.</summary>
    private static IReadOnlyList<string> InstallRoots(IPlatformEnvironment environment)
    {
        var roots = new List<string>
        {
            "/usr/lib/jvm",
            "/usr/lib64/jvm",
            "/usr/local/lib/jvm",
            "/opt/java",
            "/opt/jdk",
            "/opt/jdks",
            "/nix/var/nix/profiles/default",
            "/run/current-system/sw",
        };
        if (environment.UserName is { Length: > 0 } user)
            roots.Add(Path.Combine("/etc/profiles/per-user", user));
        var profile = environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (profile.Length > 0)
        {
            roots.Add(Path.Combine(profile, ".sdkman", "candidates", "java"));
            roots.Add(Path.Combine(profile, ".asdf", "installs", "java"));
            roots.Add(Path.Combine(profile, ".local", "share", "mise", "installs", "java"));
            roots.Add(Path.Combine(profile, ".nix-profile"));
        }
        return roots;
    }
}

/// <summary>Maps this process to the operating system and architecture names Adoptium's API takes.
/// Unsupported platforms fail by name before any archive is downloaded.</summary>
internal static class AdoptiumPlatform
{
    /// <summary>The current process's Adoptium API names.</summary>
    internal static (string Os, string Architecture) Current() =>
        Resolve(CurrentOs(), RuntimeInformation.ProcessArchitecture);

    /// <summary>Maps an OS family and process architecture, or throws naming the unsupported one.</summary>
    internal static (string Os, string Architecture) Resolve(string os, Architecture architecture)
    {
        var archiveOs = os switch
        {
            "windows" => "windows",
            "mac" => "mac",
            "linux" => "linux",
            _ => throw new SunriseGameException(
                $"Adoptium publishes no Java build for operating system '{os}'. "
                + "Install a JDK and pass --java-home."),
        };
        var archiveArchitecture = architecture switch
        {
            Architecture.X64 => "x64",
            Architecture.X86 => "x86",
            Architecture.Arm64 => "aarch64",
            _ => throw new SunriseGameException(
                $"Adoptium publishes no Java build for process architecture '{architecture}'. "
                + "Install a JDK and pass --java-home."),
        };
        return (archiveOs, archiveArchitecture);
    }

    private static string CurrentOs()
    {
        if (OperatingSystem.IsWindows())
            return "windows";
        if (OperatingSystem.IsMacOS())
            return "mac";
        if (OperatingSystem.IsLinux())
            return "linux";
        throw new SunriseGameException(
            $"Adoptium publishes no Java build for this operating system "
            + $"('{RuntimeInformation.OSDescription}'). Install a JDK and pass --java-home.");
    }
}
