using System.Globalization;
using Re.GameKit;
using Re.Platform;

namespace Re.Eco.Hytale;

/// <summary>What one Java executable reports about itself.</summary>
public sealed record HytaleJavaInfo(
    string? Executable,
    bool Exists,
    int? Major,
    string? Detail)
{
    /// <summary>Whether this is the Java 25 runtime Hytale requires.</summary>
    public bool Compatible => Exists && Major >= HytaleJava.RequiredMajor;
}

/// <summary>Finds the Java runtime the Hytale client receives through <c>--java-exec</c> and
/// inspects it through the platform's runtime probe. The official launcher bundles Temurin 25; a
/// system Java 25 or newer works too.</summary>
public sealed class HytaleJava : IJavaRuntimeProbe
{
    /// <summary>The Java major Hytale's client requires.</summary>
    public const int RequiredMajor = 25;

    private readonly IJavaRuntimeProbe _probe;

    /// <summary>Creates the inspection over the platform's Java runtime probe.</summary>
    public HytaleJava(IJavaRuntimeProbe probe)
    {
        ArgumentNullException.ThrowIfNull(probe);
        _probe = probe;
    }

    /// <inheritdoc />
    Task<JavaRuntimeInfo> IJavaRuntimeProbe.InspectAsync(
        string executable,
        int minimumMajor,
        CancellationToken ct) => _probe.InspectAsync(executable, minimumMajor, ct);

    /// <summary>Finds a Java executable from <c>JAVA_HOME</c> or <c>PATH</c>, or null.</summary>
    public static string? FindOnPath() => JavaHomes.FindOnPath();

    /// <summary>Asks the injected probe about one executable. A missing or unusable runtime is
    /// reported, never thrown.</summary>
    public async Task<HytaleJavaInfo> InspectAsync(
        string? executable,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(executable))
            return new HytaleJavaInfo(null, false, null, "no Java executable is configured");
        var path = executable.Trim();
        var info = await _probe.InspectAsync(path, RequiredMajor, ct).ConfigureAwait(false);
        var detail = info.Major is { } major
            ? $"Java {major.ToString(CultureInfo.InvariantCulture)}"
            : info.Detail ?? "the Java version could not be read";
        return new HytaleJavaInfo(info.Executable, info.Exists, info.Major, detail);
    }
}
