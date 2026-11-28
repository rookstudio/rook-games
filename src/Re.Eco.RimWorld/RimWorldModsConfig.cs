using System.Globalization;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace Re.Eco.RimWorld;

/// <summary>A parsed <c>ModsConfig.xml</c>: the live document (so unknown elements and attributes
/// survive a write) and the active package ids it names.</summary>
public sealed record RimWorldConfigSnapshot(
    XDocument Document,
    IReadOnlyList<string> ActiveMods);

/// <summary>Reads and rewrites only <c>activeMods</c> in RimWorld's <c>ModsConfig.xml</c>. Every
/// other element and attribute is preserved, writes are atomic, the previous file is backed up,
/// and every write is refused while the game is running.</summary>
public sealed class RimWorldModsConfigFile(
    string path,
    string backupDirectory,
    Func<bool>? isGameRunning = null)
{
    private readonly Func<bool> _isGameRunning = isGameRunning ?? RimWorldProcess.IsRunning;

    /// <summary>The absolute <c>ModsConfig.xml</c> path.</summary>
    public string Path { get; } = System.IO.Path.GetFullPath(path);

    /// <summary>Whether the configuration file already exists.</summary>
    public bool Exists => File.Exists(Path);

    /// <summary>Reads the document, preserving whitespace and unknown content.</summary>
    public RimWorldConfigSnapshot Read()
    {
        try
        {
            var document = XDocument.Load(Path, LoadOptions.PreserveWhitespace);
            return new RimWorldConfigSnapshot(document, ActiveIds(document));
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or XmlException)
        {
            throw new InvalidOperationException(
                $"Cannot read {Path}: {exception.Message}. Fix the file or remove it so the "
                + "launcher can create a fresh one.", exception);
        }
    }

    /// <summary>Reads the file, or creates one from the installed official packages when it is
    /// missing. Creation is refused while the game runs.</summary>
    public RimWorldConfigSnapshot EnsureExists(
        IReadOnlyList<RimWorldMod> officialMods,
        string? version)
    {
        ArgumentNullException.ThrowIfNull(officialMods);
        if (Exists)
            return Read();
        RefuseWhileRunning();
        var active = officialMods
            .Where(mod => mod.Source == RimWorldModSource.Official)
            .Select(mod => mod.PackageId)
            .ToArray();
        var document = new XDocument(
            new XDeclaration("1.0", "utf-8", null),
            new XElement(
                "ModsConfigData",
                new XElement("version", version ?? "1.6.0"),
                new XElement(
                    "activeMods",
                    active.Select(id => new XElement("li", id))),
                new XElement("knownExpansions")));
        WriteDocument(document, backup: false);
        return new RimWorldConfigSnapshot(document, active);
    }

    /// <summary>Replaces only the active package list. The previous document is backed up first.</summary>
    public void WriteActive(IReadOnlyList<string> packageIds)
    {
        ArgumentNullException.ThrowIfNull(packageIds);
        RefuseWhileRunning();
        var snapshot = Read();
        var document = snapshot.Document;
        var root = document.Root
            ?? throw new InvalidOperationException($"{Path} has no root element.");
        var active = root.Elements().FirstOrDefault(element =>
            string.Equals(element.Name.LocalName, "activeMods", StringComparison.OrdinalIgnoreCase));
        if (active is null)
        {
            active = new XElement("activeMods");
            root.Add(active);
        }
        var previousText = active.PreviousNode as XText;
        var lineStart = previousText?.Value.LastIndexOf('\n') ?? -1;
        var parentIndent = lineStart >= 0 ? previousText!.Value[(lineStart + 1)..] : string.Empty;
        var childIndent = FindChildIndent(active) ?? parentIndent + "  ";
        foreach (var child in active.Elements().ToArray())
        {
            if (string.Equals(child.Name.LocalName, "li", StringComparison.OrdinalIgnoreCase))
                child.Remove();
        }
        // Whitespace left behind by the removed <li> nodes would otherwise accumulate as blank
        // lines; keep comments and unknown children, rewrite only the list's own formatting.
        foreach (var node in active.Nodes().OfType<XText>().ToArray())
        {
            if (string.IsNullOrWhiteSpace(node.Value))
                node.Remove();
        }
        var ids = packageIds
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .Select(id => id.Trim())
            .ToArray();
        active.Add(new XText("\n" + childIndent));
        for (var index = 0; index < ids.Length; index++)
        {
            active.Add(new XElement("li", ids[index]));
            if (index < ids.Length - 1)
                active.Add(new XText("\n" + childIndent));
        }
        if (ids.Length > 0)
            active.Add(new XText("\n" + parentIndent));
        WriteDocument(document, backup: true);
    }

    /// <summary>Creates a timestamped copy of the current configuration in the launcher's data
    /// directory and returns its path, or null when there was no file to back up.</summary>
    public string? Backup()
    {
        if (!File.Exists(Path))
            return null;
        Directory.CreateDirectory(backupDirectory);
        var stamp = DateTimeOffset.UtcNow.ToString("yyyyMMdd'T'HHmmssfff'Z'", CultureInfo.InvariantCulture);
        var candidate = System.IO.Path.Combine(backupDirectory, $"ModsConfig-{stamp}.xml");
        var attempt = 0;
        while (File.Exists(candidate))
        {
            attempt++;
            candidate = System.IO.Path.Combine(
                backupDirectory, $"ModsConfig-{stamp}-{attempt.ToString(CultureInfo.InvariantCulture)}.xml");
        }
        File.Copy(Path, candidate);
        return candidate;
    }

    private static string? FindChildIndent(XElement active)
    {
        foreach (var child in active.Elements())
        {
            if (child.PreviousNode is XText text)
            {
                var lineStart = text.Value.LastIndexOf('\n');
                if (lineStart >= 0)
                    return text.Value[(lineStart + 1)..];
            }
        }
        return null;
    }

    private void WriteDocument(XDocument document, bool backup)
    {
        if (backup)
            Backup();
        var directory = System.IO.Path.GetDirectoryName(Path);
        if (!string.IsNullOrWhiteSpace(directory))
            Directory.CreateDirectory(directory);
        var temp = Path + ".tmp-" + Guid.NewGuid().ToString("n");
        try
        {
            var settings = new XmlWriterSettings
            {
                Encoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
                Indent = false,
                OmitXmlDeclaration = false,
            };
            using (var writer = XmlWriter.Create(temp, settings))
                document.Save(writer);
            File.Move(temp, Path, overwrite: true);
        }
        finally
        {
            try
            {
                if (File.Exists(temp))
                    File.Delete(temp);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // A stale temporary file is harmless.
            }
        }
    }

    private void RefuseWhileRunning()
    {
        if (_isGameRunning())
        {
            throw new InvalidOperationException(
                "RimWorld is running. Close the game before changing ModsConfig.xml; RimWorld "
                + "rewrites the file on exit and an edit made now can be lost.");
        }
    }

    private static IReadOnlyList<string> ActiveIds(XDocument document)
    {
        var root = document.Root;
        if (root is null)
            return [];
        var active = root.Elements().FirstOrDefault(element =>
            string.Equals(element.Name.LocalName, "activeMods", StringComparison.OrdinalIgnoreCase));
        if (active is null)
            return [];
        return active.Elements()
            .Where(child => string.Equals(
                child.Name.LocalName, "li", StringComparison.OrdinalIgnoreCase))
            .Select(child => child.Value.Trim())
            .Where(value => value.Length > 0)
            .ToArray();
    }
}
