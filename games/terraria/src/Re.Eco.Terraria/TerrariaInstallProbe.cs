using System.Diagnostics;

namespace Re.Eco.Terraria;

/// <summary>Reads the installed tModLoader build from the assembly's informational version. The
/// vanilla assembly version is Terraria's (<c>1.4.4.9</c>); tModLoader appends its own build after
/// a <c>+</c> (<c>1.4.4.9+2026.1.3.3|1.4.4.9|stable|Stable|...</c>). Only that build is comparable
/// with catalog versions and <c>.tmod</c> metadata.</summary>
public static class TerrariaInstallProbe
{
    /// <summary>The tModLoader build for an install directory, or null when the assembly is absent
    /// or carries no tModLoader build identifier.</summary>
    public static string? InstalledBuild(string? installDirectory)
    {
        if (string.IsNullOrWhiteSpace(installDirectory))
            return null;
        var assembly = Path.Combine(installDirectory, "tModLoader.dll");
        return File.Exists(assembly) ? ReadBuildVersion(assembly) : null;
    }

    /// <summary>Reads the build identifier from one assembly without loading it. A build appended
    /// by the tModLoader SDK is a <see cref="Version"/>; an arbitrary source-revision id is not,
    /// and is reported as unknown instead of being mistaken for a loader version.</summary>
    public static string? ReadBuildVersion(string assemblyPath)
    {
        string? productVersion;
        try
        {
            productVersion = FileVersionInfo.GetVersionInfo(assemblyPath).ProductVersion;
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or ArgumentException)
        {
            return null;
        }

        return ExtractBuildVersion(productVersion);
    }

    /// <summary>Extracts the tModLoader build from an informational version. The SDK writes
    /// <c>{AssemblyVersion}+{SourceRevisionId}</c>, and tModLoader's own
    /// <c>BuildInfo</c> splits the revision id on <c>|</c>; the first segment is the loader build.</summary>
    internal static string? ExtractBuildVersion(string? productVersion)
    {
        if (string.IsNullOrWhiteSpace(productVersion))
            return null;
        var plus = productVersion.IndexOf('+');
        if (plus < 0 || plus == productVersion.Length - 1)
            return null;
        var revision = productVersion[(plus + 1)..];
        var separator = revision.IndexOf('|');
        var build = (separator >= 0 ? revision[..separator] : revision).Trim();
        return Version.TryParse(build, out _) ? build : null;
    }
}
