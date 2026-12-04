using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Re.Eco.Hytale;

/// <summary>Where the Hytale client keeps its files inside one game tree. The official launcher,
/// HyPrism and hrs-launcher all share the same `Client/HytaleClient` shape, so one locator covers
/// them; the launcher data root differs and stays outside this type.</summary>
public static class HytaleLayout
{
    /// <summary>The official Hytale data root for this platform, before the launcher's own
    /// <c>install</c> and <c>UserData</c> children. It follows the same XDG/APPDATA rules as
    /// discovery so a package installed here is found without an override.</summary>
    public static string OfficialRoot()
    {
        if (OperatingSystem.IsWindows())
        {
            var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            return Path.Combine(appData, "Hytale");
        }

        var home = Environment.GetEnvironmentVariable("HOME");
        if (string.IsNullOrWhiteSpace(home))
            home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (OperatingSystem.IsMacOS())
            return Path.Combine(home, "Library", "Application Support", "Hytale");

        var xdg = Environment.GetEnvironmentVariable("XDG_DATA_HOME");
        var data = !string.IsNullOrWhiteSpace(xdg) && Path.IsPathFullyQualified(xdg)
            ? xdg
            : Path.Combine(home, ".local", "share");
        return Path.Combine(data, "Hytale");
    }

    /// <summary>The client executable for the current platform.</summary>
    public static string ClientExecutable(string gameDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(gameDirectory);
        var root = Path.GetFullPath(gameDirectory);
        if (OperatingSystem.IsMacOS())
            return Path.Combine(root, "Client", "Hytale.app", "Contents", "MacOS", "HytaleClient");
        return OperatingSystem.IsWindows()
            ? Path.Combine(root, "Client", "HytaleClient.exe")
            : Path.Combine(root, "Client", "HytaleClient");
    }

    /// <summary>The extracted client assets folder for the current platform.</summary>
    public static string AssetsDirectory(string gameDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(gameDirectory);
        var root = Path.GetFullPath(gameDirectory);
        return OperatingSystem.IsMacOS()
            ? Path.Combine(root, "Client", "Hytale.app", "Contents", "Assets")
            : Path.Combine(root, "Client", "Assets");
    }

    /// <summary>The packed asset archive the official launcher places at the game root.</summary>
    public static string AssetsArchive(string gameDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(gameDirectory);
        return Path.Combine(Path.GetFullPath(gameDirectory), "Assets.zip");
    }

    /// <summary>The mods folder the client reads for local worlds.</summary>
    public static string Mods(string userDataDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userDataDirectory);
        return Path.Combine(Path.GetFullPath(userDataDirectory), "Mods");
    }

    /// <summary>The local worlds folder the client owns.</summary>
    public static string Saves(string userDataDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userDataDirectory);
        return Path.Combine(Path.GetFullPath(userDataDirectory), "Saves");
    }

    /// <summary>The `bin/java` executable inside a JRE home for the current platform.</summary>
    public static string JavaIn(string javaHome)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(javaHome);
        return Path.Combine(
            Path.GetFullPath(javaHome),
            "bin",
            OperatingSystem.IsWindows() ? "java.exe" : "java");
    }
}

/// <summary>Small, stable id rules shared by instances and profiles. Ids are path-free and safe
/// to print in a command; a display name may contain characters an id cannot.</summary>
public static class HytaleIds
{
    /// <summary>Turns a display name into a lower-case slug suitable for a durable id.</summary>
    public static string Slug(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        var builder = new StringBuilder(value.Length);
        var previousDash = false;
        foreach (var character in value.Trim())
        {
            if (char.IsAsciiLetterOrDigit(character))
            {
                builder.Append(char.ToLowerInvariant(character));
                previousDash = false;
            }
            else if (!previousDash && builder.Length > 0)
            {
                builder.Append('-');
                previousDash = true;
            }
        }

        var slug = builder.ToString().Trim('-');
        return slug.Length == 0 ? "hytale" : slug[..Math.Min(slug.Length, 48)];
    }

    /// <summary>Returns a slug that no existing id uses, appending `-2`, `-3` and so on.</summary>
    public static string Unique(string slug, Func<string, bool> exists)
    {
        ArgumentNullException.ThrowIfNull(exists);
        if (!exists(slug))
            return slug;
        for (var suffix = 2; ; suffix++)
        {
            var candidate = $"{slug}-{suffix.ToString(CultureInfo.InvariantCulture)}";
            if (!exists(candidate))
                return candidate;
        }
    }

    /// <summary>A new RFC 4122 version 4 UUID in the canonical lower-case form.</summary>
    public static string NewUuid() => Guid.NewGuid().ToString("d");
}

/// <summary>The profile-name rules Hytale's offline mode accepts: 3-16 ASCII letters, digits,
/// underscores or hyphens. The same rule HyPrism applies to an offline profile.</summary>
public static class HytaleNames
{
    private static readonly Regex Pattern = new(
        "^[A-Za-z0-9_-]{3,16}$",
        RegexOptions.CultureInvariant);

    /// <summary>Validates a profile name and returns it trimmed.</summary>
    public static string Profile(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
            throw new HytaleException(
                "A Hytale offline profile needs a name of 3-16 letters, digits, '_' or '-'.");
        var trimmed = name.Trim();
        return Pattern.IsMatch(trimmed)
            ? trimmed
            : throw new HytaleException(
                $"Hytale offline profile name '{trimmed}' is invalid; use 3-16 letters, digits, "
                + "'_' or '-'.");
    }

    /// <summary>Validates a UUID and returns its canonical lower-case form.</summary>
    public static string Uuid(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || !Guid.TryParse(value.Trim(), out var parsed))
            throw new HytaleException($"'{value}' is not a UUID.");
        return parsed.ToString("d");
    }
}
