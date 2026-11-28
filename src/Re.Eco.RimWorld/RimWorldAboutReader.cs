using System.Xml;
using System.Xml.Linq;

namespace Re.Eco.RimWorld;

/// <summary>Reads RimWorld's <c>About.xml</c> without requiring a particular namespace or schema
/// version. Unknown elements are ignored; a malformed file or an id without a namespace dot is
/// reported as a typed issue so one bad mod never hides the rest.</summary>
public static class RimWorldAboutReader
{
    /// <summary>The relative path inside a mod root.</summary>
    public static readonly string AboutRelativePath = Path.Combine("About", "About.xml");

    /// <summary>Loads and parses the About file at a mod root.</summary>
    public static RimWorldAboutParse Read(string modRoot)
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
        return ReadFile(path);
    }

    /// <summary>Parses one About file.</summary>
    public static RimWorldAboutParse ReadFile(string aboutPath)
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
        var about = new RimWorldAbout(
            name,
            Value(root, "author"),
            packageId!,
            Value(root, "modVersion"),
            List(root, "supportedVersions"),
            DependencyList(root, "modDependencies"),
            List(root, "loadAfter"),
            List(root, "loadBefore"),
            List(root, "forceLoadAfter"),
            List(root, "forceLoadBefore"),
            List(root, "incompatibleWith"));
        return new RimWorldAboutParse(about, null);
    }

    private static string? Value(XElement root, string name) =>
        Child(root, name)?.Value.Trim() is { Length: > 0 } value ? value : null;

    private static XElement? Child(XElement root, string name) =>
        root.Elements().FirstOrDefault(element =>
            string.Equals(element.Name.LocalName, name, StringComparison.OrdinalIgnoreCase));

    private static IReadOnlyList<string> List(XElement root, string name)
    {
        var element = Child(root, name);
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

    private static IReadOnlyList<string> DependencyList(XElement root, string name)
    {
        var element = Child(root, name);
        if (element is null)
            return [];
        var items = new List<string>();
        foreach (var item in element.Elements())
        {
            if (!string.Equals(item.Name.LocalName, "li", StringComparison.OrdinalIgnoreCase))
                continue;
            var packageId = Child(item, "packageId")?.Value.Trim();
            if (string.IsNullOrWhiteSpace(packageId))
                packageId = item.Value.Trim();
            if (!string.IsNullOrWhiteSpace(packageId))
                items.Add(packageId);
        }
        if (items.Count > 0)
            return items;
        var direct = element.Value.Trim();
        return direct.Length == 0 ? [] : [direct];
    }
}

/// <summary>The outcome of reading one About file: either a parsed record or a typed issue.</summary>
public sealed record RimWorldAboutParse(RimWorldAbout? About, RimWorldDiagnostic? Issue);
