using Re.Product;

namespace Re.Eco.Hytale;

/// <summary>One installed client tree an update or verify operation targets. <see cref="Owned"/>
/// says the tree is exactly the launcher-managed official layout for its patchline; only such a
/// tree is replaced by an update.</summary>
internal sealed record HytaleClientInstall(
    string Patchline,
    string GameDirectory,
    bool Owned,
    HytaleInstance? Instance);

/// <summary>Resolves the local client tree a game-update or verify request names. It reads the
/// durable instance document and discovery only; it never mutates or fetches.</summary>
internal static class HytaleClientLocation
{
    public const string GameId = "eco:hytale";

    /// <summary>The exact next command for an install that a repair may not move across versions.</summary>
    public const string UpdateCommand =
        "rl game update apply --game eco:hytale --yes --allow-download";

    public static async Task<HytaleClientInstall?> FindAsync(
        HytaleGame game,
        HytaleInstaller installer,
        string? instanceId,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(game);
        ArgumentNullException.ThrowIfNull(installer);
        var document = await game.State.ReadAsync(ct).ConfigureAwait(false);
        HytaleInstance? instance;
        if (!string.IsNullOrWhiteSpace(instanceId))
        {
            try
            {
                instance = HytaleState.ResolveInstance(document, instanceId);
            }
            catch (HytaleInstanceNotFoundException)
            {
                throw new GameUpdateException(
                    GameUpdateErrorCodes.NoInstance,
                    $"Hytale instance '{instanceId}' does not exist. Run: rl hytale instance list");
            }
            catch (HytaleInstanceAmbiguousException)
            {
                throw new GameUpdateException(
                    GameUpdateErrorCodes.NoInstance,
                    $"Hytale instance name '{instanceId}' is ambiguous; pass its id instead.");
            }
        }
        else
        {
            instance = document.Instances.FirstOrDefault(candidate => string.Equals(
                    candidate.Id, document.SelectedInstanceId, StringComparison.Ordinal))
                ?? (document.Instances.Count == 1 ? document.Instances[0] : null);
        }

        if (instance is not null)
            return For(installer, instance);

        var candidate = game.Discovery.Discover().Preferred;
        if (candidate is null)
            return null;
        var patchline = Normalize(candidate.Branch);
        return new HytaleClientInstall(
            patchline,
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(candidate.GameDirectory)),
            Owned(installer, patchline, candidate.GameDirectory),
            null);
    }

    /// <summary>The recorded version when a marker for this patchline exists, then a build label,
    /// and otherwise null. The label is never invented from an unrelated directory name.</summary>
    public static string? InstalledVersion(HytaleClientInstall install)
    {
        ArgumentNullException.ThrowIfNull(install);
        var marker = Marker(install);
        if (marker is not null)
            return marker.Version;
        if (install.Instance?.VersionName is { Length: > 0 } versionName)
            return versionName;
        if (install.Instance?.Build is { Length: > 0 } build
            && !string.Equals(build, "latest", StringComparison.OrdinalIgnoreCase))
        {
            return build;
        }

        return BuildLabel(install.GameDirectory);
    }

    /// <summary>The numeric build the launcher marker proves this tree holds. It is the only
    /// value a differential patch may start from; an instance label is not proof.</summary>
    public static int? InstalledBuild(HytaleClientInstall install)
    {
        ArgumentNullException.ThrowIfNull(install);
        return Marker(install)?.Build is > 0 and var build ? build : null;
    }

    /// <summary>The numeric build a surface may display: the marker first, then a numeric instance
    /// label from another launcher. It is not patch authority.</summary>
    public static int? DisplayBuild(HytaleClientInstall install)
    {
        ArgumentNullException.ThrowIfNull(install);
        return InstalledBuild(install)
            ?? HytaleInstaller.NumericBuild(install.Instance?.Build);
    }

    /// <summary>The build an interrupted update was moving to, if any.</summary>
    public static int? PendingBuild(HytaleClientInstall install) =>
        Marker(install)?.PendingBuild is > 0 and var build ? build : null;

    /// <summary>The marker beside this tree when it names the same patchline.</summary>
    public static HytaleClientMarker? Marker(HytaleClientInstall install)
    {
        ArgumentNullException.ThrowIfNull(install);
        var marker = HytaleClientMarker.TryReadFor(install.GameDirectory);
        return marker is not null
            && string.Equals(marker.Patchline, install.Patchline, StringComparison.OrdinalIgnoreCase)
            ? marker
            : null;
    }

    /// <summary>A `latest` link target or a version directory name, never a layout token.</summary>
    public static string? BuildLabel(string gameDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(gameDirectory);
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(gameDirectory));
        var name = Path.GetFileName(full);
        if (string.Equals(name, "latest", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                var target = Directory.ResolveLinkTarget(full, returnFinalTarget: true);
                name = target is null
                    ? string.Empty
                    : Path.GetFileName(Path.TrimEndingDirectorySeparator(target.FullName));
            }
            catch (Exception exception) when (
                exception is IOException or UnauthorizedAccessException)
            {
                name = string.Empty;
            }
        }

        return IsVersionLabel(name) ? name : null;
    }

    /// <summary>True when the string can stand in for a build version; a layout token cannot.</summary>
    public static bool IsVersionLabel(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return false;
        var trimmed = value.Trim();
        if (trimmed is "latest" or "game" or "Client" or "Hytale" or "package")
            return false;
        if (trimmed.Length > 64)
            return false;
        return trimmed.All(character =>
            char.IsAsciiLetterOrDigit(character) || character is '.' or '-' or '_' or '+');
    }

    /// <summary>Whether the installed and available labels use the same shape; a mismatch means
    /// the strings cannot be ordered as builds.</summary>
    public static bool SameShape(string installed, string available) =>
        Shape(installed) == Shape(available);

    private static string Shape(string value)
    {
        if (value.All(char.IsAsciiDigit))
            return "numeric";
        if (value.Count(character => character == '.') >= 2)
            return "release";
        return "text";
    }

    private static HytaleClientInstall For(
        HytaleInstaller installer,
        HytaleInstance instance)
    {
        var patchline = Normalize(instance.Branch);
        return new HytaleClientInstall(
            patchline,
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(instance.GameDirectory)),
            Owned(installer, patchline, instance.GameDirectory),
            instance);
    }

    private static bool Owned(
        HytaleInstaller installer,
        string patchline,
        string gameDirectory) =>
        string.Equals(
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(gameDirectory)),
            Path.TrimEndingDirectorySeparator(installer.GameDirectory(patchline)),
            OperatingSystem.IsWindows()
                ? StringComparison.OrdinalIgnoreCase
                : StringComparison.Ordinal);

    private static string Normalize(string? branch)
    {
        var value = string.IsNullOrWhiteSpace(branch) ? "release" : branch.Trim();
        if (value.Length > 32
            || !value.All(character =>
                char.IsAsciiLetterOrDigit(character) || character is '-' or '_'))
        {
            return "release";
        }

        return value;
    }
}
