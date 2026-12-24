using System.Text.RegularExpressions;
using ReLib.Meta.Abstractions;

namespace Re.Eco.Minecraft.Instances;

internal static partial class MinecraftInstanceRules
{
    private const int MaxIdentifierLength = 128;

    /// <summary>The loader component uids this launcher installs and launches. Each maps to a ReLib
    /// launch tier the engine already assembles: the knot loaders through the Vanilla tier, Forge
    /// and NeoForge through the ModLauncher tier.</summary>
    private static readonly HashSet<string> SupportedLoaderUids = new(StringComparer.Ordinal)
    {
        WellKnownUids.Fabric,
        WellKnownUids.Quilt,
        WellKnownUids.Forge,
        WellKnownUids.NeoForge,
        WellKnownUids.LiteLoader,
    };

    /// <summary>The supported loaders in human-readable form, for the refusal message. Kept beside
    /// <see cref="SupportedLoaderUids"/> so the two move together.</summary>
    private const string SupportedLoaderNames = "Fabric, Quilt, Forge, NeoForge and LiteLoader";

    [GeneratedRegex("^[a-z0-9](?:[a-z0-9._-]{0,62}[a-z0-9])?$", RegexOptions.CultureInvariant)]
    private static partial Regex SlugPattern();

    [GeneratedRegex("^[A-Za-z0-9][A-Za-z0-9._+~-]{0,127}$", RegexOptions.CultureInvariant)]
    private static partial Regex MetadataIdPattern();

    public static string Slug(string value, string parameter)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value, parameter);
        if (!SlugPattern().IsMatch(value) || value is "." or "..")
            throw new ArgumentException(
                "Instance ids must be lower-case ASCII slugs without path segments.", parameter);
        return value;
    }

    /// <summary>Whether <paramref name="value"/> is already a well-formed instance id, without
    /// throwing — used to prefer an exact stored id over a re-derived one when resolving a
    /// user-supplied name-or-id.</summary>
    public static bool IsSlug(string value) =>
        !string.IsNullOrWhiteSpace(value) && SlugPattern().IsMatch(value) && value is not ("." or "..");

    /// <summary>Derives an instance id from a free-form name the way instance creation does: lower
    /// case, every non-alphanumeric run folded to a single dash, trimmed and bounded to 64 chars. The
    /// single canonicalization both the create path and every by-name lookup share, so
    /// <c>show MyPack</c> resolves the instance <c>create MyPack</c> made.</summary>
    public static string Canonicalize(string value, string parameter)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value, parameter);
        var chars = value.Trim().ToLowerInvariant()
            .Select(character => character is >= 'a' and <= 'z' or >= '0' and <= '9'
                ? character
                : '-')
            .ToArray();
        var slug = string.Join('-', new string(chars)
            .Split('-', StringSplitOptions.RemoveEmptyEntries));
        if (slug.Length > 64)
            slug = slug[..64].TrimEnd('-');
        return string.IsNullOrEmpty(slug)
            ? throw new ArgumentException(
                "Instance name must contain at least one ASCII letter or digit.", parameter)
            : slug;
    }

    /// <summary>Derives the durable id a free-form display name creates: an existing slug is kept,
    /// a name with ASCII letters or digits is canonicalized, and an entirely non-ASCII name gets a
    /// stable hashed id so it still names a confined storage root without changing existing ids.</summary>
    public static string CreateId(string value, string parameter)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value, parameter);
        var trimmed = value.Trim();
        if (IsSlug(trimmed))
            return trimmed;
        if (trimmed.Any(char.IsAsciiLetterOrDigit))
            return Canonicalize(trimmed, parameter);
        return "instance-" + Convert.ToHexStringLower(
            System.Security.Cryptography.SHA256.HashData(
                System.Text.Encoding.UTF8.GetBytes(trimmed)))[..24];
    }

    /// <summary>A group label is trimmed and bounded, and a blank value means "ungrouped". It is
    /// deliberately not a path or an id: the label is display metadata that never names storage.</summary>
    public static string? Group(string? value, string parameter)
    {
        if (value is null)
            return null;
        var trimmed = value.Trim();
        if (trimmed.Length == 0)
            return null;
        if (trimmed.Length > 64)
            throw new ArgumentException("Group names must be at most 64 characters.", parameter);
        if (trimmed.Any(character => char.IsControl(character) && character != '\t'))
            throw new ArgumentException("Group names must not contain control characters.", parameter);
        return trimmed;
    }

    /// <summary>Notes are local free-form text: bounded and NUL-free, with newlines preserved so a
    /// multi-line note reads as written. A blank note clears the field.</summary>
    public static string? Notes(string? value, string parameter)
    {
        if (value is null)
            return null;
        var trimmed = value.Trim();
        if (trimmed.Length == 0)
            return null;
        if (trimmed.Length > 4096)
            throw new ArgumentException("Instance notes must be at most 4096 characters.", parameter);
        if (trimmed.Contains('\0'))
            throw new ArgumentException("Instance notes must not contain NUL.", parameter);
        return trimmed;
    }

    public static string DisplayName(string value, string parameter)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value, parameter);
        if (value.Length > MaxIdentifierLength || value.Any(char.IsControl))
            throw new ArgumentException("Display names must be at most 128 printable characters.", parameter);
        return value;
    }

    public static string MetadataId(string value, string parameter)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value, parameter);
        if (!MetadataIdPattern().IsMatch(value) || value is "." or "..")
            throw new ArgumentException(
                "Version ids must be bounded ASCII identifiers without path segments.", parameter);
        return value;
    }

    public static MinecraftLoader? Loader(MinecraftLoader? loader, string parameter)
    {
        if (loader is null)
            return null;
        // Every loader ReLib maps to a launch tier the engine already assembles: the knot loaders
        // (Fabric, Quilt) through the Vanilla tier, LiteLoader through the LaunchWrapper tier, Forge
        // and NeoForge through the ModLauncher tier driven by ForgeWrapper. An unknown uid is refused
        // so a typo — or a loader whose metadata this launcher's source cannot serve (e.g. Rift) —
        // never reaches a resolution that cannot satisfy it.
        if (!SupportedLoaderUids.Contains(loader.Uid))
            throw new ArgumentException(
                $"Loader '{loader.Uid}' is unsupported; only {SupportedLoaderNames} may be pinned.",
                parameter);
        MetadataId(loader.Version, parameter);
        return loader;
    }

    public static void Java(MinecraftJavaPolicy policy, string parameter)
    {
        ArgumentNullException.ThrowIfNull(policy, parameter);
        if (policy.RequiredMajor is <= 0)
            throw new ArgumentException("A required Java major must be positive.", parameter);
        if (policy.Mode == MinecraftJavaMode.Explicit
            != !string.IsNullOrWhiteSpace(policy.Target))
            throw new ArgumentException(
                "Only an explicit Java policy may carry a non-empty target.", parameter);
    }

    public static void Launch(MinecraftLaunchSettings settings, string parameter)
    {
        ArgumentNullException.ThrowIfNull(settings, parameter);
        if (settings.MinimumMemoryMiB <= 0
            || settings.MaximumMemoryMiB < settings.MinimumMemoryMiB
            || settings.Width <= 0
            || settings.Height <= 0)
            throw new ArgumentException("Launch memory and dimensions must be positive and ordered.", parameter);

        foreach (var argument in settings.ExtraJvmArguments)
            if (string.IsNullOrWhiteSpace(argument))
                throw new ArgumentException("JVM arguments must be non-empty tokens.", parameter);

        if (settings.QuickPlayWorld is { } world)
        {
            if (string.IsNullOrWhiteSpace(world)
                || world is "." or ".."
                || world.IndexOfAny(['/', '\\', '\0']) >= 0)
                throw new ArgumentException(
                    "A Quick Play world must be a world folder name without a path.", parameter);
            if (settings.ServerAddress is not null)
                throw new ArgumentException(
                    "A Quick Play world and an auto-join server are mutually exclusive.", parameter);
        }

        foreach (var (name, value) in settings.EnvironmentVariables)
        {
            if (string.IsNullOrEmpty(name)
                || name.IndexOfAny(EnvNameForbidden) >= 0
                || name.Any(char.IsWhiteSpace))
                throw new ArgumentException(
                    "Environment variable names must be non-empty and free of '=', NUL and whitespace.", parameter);
            if (value.Contains('\0'))
                throw new ArgumentException("Environment variable values must not contain NUL.", parameter);
        }

        // A stored hook is either absent (null) or a real command. Whitespace-only is neither: the
        // CLI maps an empty flag to "clear" (null), so a blank string reaching here is a mistake.
        if (settings.PreLaunchCommand is { } pre && string.IsNullOrWhiteSpace(pre))
            throw new ArgumentException("A pre-launch hook must be a non-empty command or unset.", parameter);
        if (settings.PostExitCommand is { } post && string.IsNullOrWhiteSpace(post))
            throw new ArgumentException("A post-exit hook must be a non-empty command or unset.", parameter);
    }

    private static readonly char[] EnvNameForbidden = ['=', '\0'];
}
