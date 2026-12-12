using System.Xml;
using System.Xml.Linq;

namespace Re.Eco.RimWorld;

/// <summary>Reads RimWorld's <c>About.xml</c> without requiring a particular namespace or schema
/// version. Unknown elements are ignored; a malformed file or an id without a namespace dot is
/// reported as a typed issue so one bad mod never hides the rest.
///
/// <para>RimWorld 1.6 added dependency alternatives, Workshop links and <c>*ByVersion</c> lists.
/// When a game version is supplied, the exact <c>v1.6</c> (or <c>v1.7</c>) entry overrides the base
/// list for that version, matching how the game reads those elements.</para></summary>
public static class RimWorldAboutReader
{
    /// <summary>The relative path inside a mod root.</summary>
    public static readonly string AboutRelativePath = Path.Combine("About", "About.xml");

    /// <summary>Loads and parses the About file at a mod root.</summary>
    public static RimWorldAboutParse Read(string modRoot, string? gameVersion = null)
    {
        var path = System.IO.Path.Combine(modRoot, AboutRelativePath);
        if (!File.Exists(path))
        {
            return new RimWorldAboutParse(
                null,
                RimWorldDiagnostic.Error(
                    RimWorldDiagnosticCodes.MissingAbout,
                    $"No About/About.xml exists in {modRoot}.",
                    paths: [modRoot]));
        }
        return ReadFile(path, gameVersion);
    }

    /// <summary>Parses one About file.</summary>
    public static RimWorldAboutParse ReadFile(string aboutPath, string? gameVersion = null)
    {
        XDocument document;
        try
        {
            document = XDocument.Load(aboutPath, LoadOptions.None);
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or XmlException)
        {
            return new RimWorldAboutParse(
                null,
                RimWorldDiagnostic.Error(
                    RimWorldDiagnosticCodes.UnreadableAbout,
                    $"Cannot read {aboutPath}: {exception.Message}",
                    paths: [aboutPath]));
        }

        var root = document.Root;
        if (root is null || root.Name.LocalName != "ModMetaData")
        {
            return new RimWorldAboutParse(
                null,
                RimWorldDiagnostic.Error(
                    RimWorldDiagnosticCodes.UnreadableAbout,
                    $"{aboutPath} is not a RimWorld ModMetaData file.",
                    paths: [aboutPath]));
        }

        var packageId = Value(root, "packageId");
        if (!RimWorldNames.IsValidPackageId(packageId))
        {
            return new RimWorldAboutParse(
                null,
                RimWorldDiagnostic.Error(
                    RimWorldDiagnosticCodes.InvalidPackageId,
                    $"{aboutPath} has package id '{packageId ?? "<empty>"}', which needs a namespace "
                    + "dot such as author.mod.",
                    packageId,
                    [aboutPath]));
        }

        var name = Value(root, "name") ?? packageId!;
        var author = Value(root, "author");
        // RimWorld 1.6 lets a mod declare authors as a list; older files use one comma text.
        var authors = List(root, "authors");
        if (authors.Count == 0 && !string.IsNullOrWhiteSpace(author))
        {
            authors = author
                .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        }

        var dependencies = ResolveDependencies(root, gameVersion);
        var about = new RimWorldAbout(
            name,
            author,
            packageId!,
            Value(root, "modVersion"),
            List(root, "supportedVersions"),
            dependencies.Select(dependency => dependency.PackageId).ToArray(),
            ListByVersion(root, "loadAfter", gameVersion),
            ListByVersion(root, "loadBefore", gameVersion),
            ListByVersion(root, "forceLoadAfter", gameVersion),
            ListByVersion(root, "forceLoadBefore", gameVersion),
            ListByVersion(root, "incompatibleWith", gameVersion))
        {
            DependencyDetails = dependencies,
            Authors = authors,
            Url = Value(root, "url"),
            Description = Value(root, "description"),
        };
        return new RimWorldAboutParse(about, null);
    }

    private static IReadOnlyList<RimWorldDependency> ResolveDependencies(
        XElement root,
        string? gameVersion)
    {
        var element = VersionedChild(root, "modDependenciesByVersion", gameVersion)
            ?? Child(root, "modDependencies");
        return DependencyList(element);
    }

    private static IReadOnlyList<string> ListByVersion(
        XElement root,
        string name,
        string? gameVersion)
    {
        var element = VersionedChild(root, name + "ByVersion", gameVersion) ?? Child(root, name);
        return List(element);
    }

    /// <summary>The <c>v{major.minor}</c> child of a <c>*ByVersion</c> element, or null when the
    /// file has no entry for the running version. An entry that exists but is empty overrides the
    /// base list, which is how RimWorld reads it.</summary>
    private static XElement? VersionedChild(XElement root, string container, string? gameVersion)
    {
        if (string.IsNullOrWhiteSpace(gameVersion))
            return null;
        var versions = Child(root, container);
        if (versions is null)
            return null;
        var key = "v" + gameVersion.Trim();
        return versions.Elements().FirstOrDefault(element =>
            string.Equals(element.Name.LocalName, key, StringComparison.OrdinalIgnoreCase));
    }

    private static string? Value(XElement root, string name) =>
        Child(root, name)?.Value.Trim() is { Length: > 0 } value ? value : null;

    private static XElement? Child(XElement root, string name) =>
        root.Elements().FirstOrDefault(element =>
            string.Equals(element.Name.LocalName, name, StringComparison.OrdinalIgnoreCase));

    private static IReadOnlyList<string> List(XElement root, string name) =>
        List(Child(root, name));

    private static IReadOnlyList<string> List(XElement? element)
    {
        if (element is null)
            return [];
        var items = element.Elements()
            .Where(child => string.Equals(
                child.Name.LocalName, "li", StringComparison.OrdinalIgnoreCase))
            .Select(child => child.Value.Trim())
            .Where(value => value.Length > 0)
            .ToArray();
        if (items.Length > 0)
            return items;
        var direct = element.Value.Trim();
        return direct.Length == 0 ? [] : [direct];
    }

    /// <summary>Parses one <c>modDependencies</c> list. A bare <c>&lt;li&gt;id&lt;/li&gt;</c> keeps
    /// working; a 1.6 record also reads the display name, Workshop link and alternatives.</summary>
    private static IReadOnlyList<RimWorldDependency> DependencyList(XElement? element)
    {
        if (element is null)
            return [];
        var items = new List<RimWorldDependency>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in element.Elements())
        {
            if (!string.Equals(item.Name.LocalName, "li", StringComparison.OrdinalIgnoreCase))
                continue;
            var packageId = Child(item, "packageId")?.Value.Trim();
            if (string.IsNullOrWhiteSpace(packageId))
                packageId = item.Value.Trim();
            if (string.IsNullOrWhiteSpace(packageId) || !seen.Add(packageId))
                continue;
            var url = Child(item, "steamWorkshopUrl")?.Value.Trim();
            ulong? workshopId = RimWorldWorkshopCatalog.TryParseId(url, out var parsed)
                ? parsed
                : null;
            items.Add(new RimWorldDependency(
                packageId,
                Value(item, "displayName"),
                workshopId,
                List(item, "alternativePackageIds")));
        }
        if (items.Count > 0)
            return items;
        var direct = element.Value.Trim();
        return direct.Length == 0 ? [] : [RimWorldDependency.FromPackageId(direct)];
    }
}

/// <summary>The outcome of reading one About file: either a parsed record or a typed issue.</summary>
public sealed record RimWorldAboutParse(RimWorldAbout? About, RimWorldDiagnostic? Issue);
