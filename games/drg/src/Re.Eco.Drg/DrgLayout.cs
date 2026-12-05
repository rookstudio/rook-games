using Re.GameKit;

namespace Re.Eco.Drg;

/// <summary>Launcher-owned DRG state plus the Steam install. Launcher state holds profiles, the
/// content-addressed mod library, downloads and build output; the game directory holds the pak the
/// game mounts. Nothing in the game's <c>FSD/Saved</c> tree is rewritten.</summary>
public sealed record DrgLayout(string LauncherRoot, string? GameDirectory)
{
    /// <summary>The launcher data root for DRG.</summary>
    public string LauncherRoot { get; } = Path.GetFullPath(LauncherRoot);

    /// <summary>The Steam install directory, or null when the app is absent.</summary>
    public string? GameDirectory { get; } = string.IsNullOrWhiteSpace(GameDirectory)
        ? null
        : Path.GetFullPath(GameDirectory);

    /// <summary>The UE4 project directory inside the install (<c>.../FSD</c>).</summary>
    public string? GameRoot => GameDirectory is null ? null : Path.Combine(GameDirectory, "FSD");

    /// <summary>The main game pak, or null when the game is absent.</summary>
    public string? MainPak => GameDirectory is null
        ? null
        : Path.Combine(GameDirectory, DrgSteam.MainPak);

    /// <summary>The patch pak the integrator owns.</summary>
    public string? ModsPak => GameDirectory is null
        ? null
        : Path.Combine(GameDirectory, DrgSteam.ModsPak);

    /// <summary>The game executable, or null when the install is absent.</summary>
    public string? Executable => GameDirectory is null
        ? null
        : Path.Combine(GameDirectory, DrgSteam.Executable);

    /// <summary>Mint's proxy DLL, normally Rook's bundled hook, or a foreign copy.</summary>
    public string? MintHook => GameDirectory is null
        ? null
        : Path.Combine(GameDirectory, DrgSteam.MintHookDll);

    /// <summary>The Mint hook log next to the proxy DLL, or null when the game is absent.</summary>
    public string? MintHookLog => GameDirectory is null
        ? null
        : Path.Combine(GameDirectory, DrgSteam.MintHookLog);

    /// <summary>The game's development local-mod folder.</summary>
    public string? LocalModsDirectory => GameDirectory is null
        ? null
        : Path.Combine(GameDirectory, DrgSteam.LocalMods);

    /// <summary>The game's user settings, saves and logs.</summary>
    public string? SavedDirectory => GameRoot is null
        ? null
        : Path.Combine(GameRoot, "Saved");

    /// <summary>Every named profile.</summary>
    public string ProfilesRoot => Path.Combine(LauncherRoot, "profiles");

    /// <summary>Content-addressed mod pak files keyed by SHA-256.</summary>
    public string LibraryRoot => Path.Combine(LauncherRoot, "library");

    /// <summary>Downloads and extraction scratch space.</summary>
    public string CacheRoot => Path.Combine(LauncherRoot, "cache");

    /// <summary>Generated integration paks before they are copied into the game.</summary>
    public string BuildRoot => Path.Combine(LauncherRoot, "build");

    /// <summary>The file naming the active profile.</summary>
    public string ActiveProfileFile => Path.Combine(LauncherRoot, "active-profile");

    /// <summary>The integration marker stored inside a Rook-built <c>mods_P.pak</c>.</summary>
    public const string MarkerPath = "Rook/integration.json";

    /// <summary>The Mint-compatible metadata blob, present for a leftover Mint hook.</summary>
    public const string MetaPath = "meta";

    /// <summary>The directory one profile owns.</summary>
    public string ProfileRoot(string name) => Path.Combine(ProfilesRoot, name);

    /// <summary>The profile document for one validated name.</summary>
    public string ProfileFile(string name) =>
        Path.Combine(ProfileRoot(name), "profile.json");

    /// <summary>The library path for a content hash. A hand-edited profile cannot point outside
    /// the content-addressed library.</summary>
    public string LibraryFile(string sha256)
    {
        if (sha256 is null || sha256.Length != 64
            || !sha256.All(character => char.IsAsciiHexDigit(character)))
            throw new InvalidDataException("A mod content hash must be 64 hexadecimal characters.");
        var path = Path.Combine(LibraryRoot, sha256.ToLowerInvariant() + ".pak");
        if (!PathSafety.IsWithin(LibraryRoot, path))
            throw new InvalidDataException("The mod content hash escapes the library root.");
        return path;
    }

    /// <summary>The build output path for one profile and integration digest.</summary>
    public string BuildFile(string profile, string digest) =>
        Path.Combine(BuildRoot, profile + "-" + digest[..Math.Min(16, digest.Length)] + ".pak");

    /// <summary>Builds a layout from a launcher data root and an optional Steam install.</summary>
    public static DrgLayout Create(string launcherRoot, string? gameDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(launcherRoot);
        return new DrgLayout(launcherRoot, gameDirectory);
    }

    /// <summary>Validates a profile name with the kit's single-file-name grammar.</summary>
    public static void ValidateProfileName(string name)
    {
        if (!PathSafety.TryFileStem(name, 64, out var reason))
            throw new ArgumentException($"Invalid DRG profile name: {reason}", nameof(name));
    }

    /// <summary>True when the main pak exists and is readable.</summary>
    public bool HasMainPak => MainPak is { } pak && File.Exists(pak);

    /// <summary>True when the game executable exists.</summary>
    public bool HasExecutable => Executable is { } executable && File.Exists(executable);
}
