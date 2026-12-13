using System.Globalization;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using Re.Kernel.Contracts;
using Re.Vocab.Core;

namespace Re.Eco.RimWorld;

/// <summary>A parsed <c>ModsConfig.xml</c>: the live document (so unknown elements and attributes
/// survive a write) and the active package ids it names.</summary>
public sealed record RimWorldConfigSnapshot(
    XDocument Document,
    IReadOnlyList<string> ActiveMods);

/// <summary>The steps that bring <c>ModsConfig.xml</c> to one active list, and the file they end at.</summary>
/// <param name="Path">The absolute <c>ModsConfig.xml</c> path the write lands on.</param>
/// <param name="Steps">The backup and the final document, both relative to their declared roots.</param>
internal sealed record RimWorldConfigWrite(string Path, IReadOnlyList<PlannedStep> Steps);

/// <summary>Reads and rewrites only <c>activeMods</c> in RimWorld's <c>ModsConfig.xml</c>. Every
/// other element and attribute is preserved, the previous file is backed up, and every write is
/// planned as the exact bytes it will place and applied through the platform journal, so a refused
/// plan leaves the file untouched. Every write is refused while the game runs.</summary>
public sealed class RimWorldModsConfigFile(
    string path,
    string backupDirectory,
    Func<bool>? isGameRunning = null,
    IRimWorldJournal? journal = null)
{
    private readonly Func<bool> _isGameRunning = isGameRunning ?? RimWorldProcess.IsRunning;
    private readonly IRimWorldJournal? _journal = journal;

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

    /// <summary>Reads the file, or plans and applies one from the installed official packages when
    /// it is missing. Creation is refused while the game runs.</summary>
    public RimWorldConfigSnapshot EnsureExists(
        IReadOnlyList<RimWorldMod> officialMods,
        string? version)
    {
        ArgumentNullException.ThrowIfNull(officialMods);
        if (Exists)
            return Read();
        RefuseWhileRunning();
        var document = CreateDocument(officialMods, version);
        Journal.Apply(
            [RimWorldSteps.Write(ConfigRoot, FileName, Render(document))]);
        return new RimWorldConfigSnapshot(document, ActiveIds(document));
    }

    /// <summary>Plans the backup and the rewritten document for <paramref name="packageIds"/>,
    /// creating the document from installed official content when the file is missing. Nothing is
    /// written; the caller applies the steps so several commands can share one decision.</summary>
    internal RimWorldConfigWrite PlanActive(
        IReadOnlyList<string> packageIds,
        IReadOnlyList<RimWorldMod> officialMods,
        string? version)
    {
        ArgumentNullException.ThrowIfNull(packageIds);
        ArgumentNullException.ThrowIfNull(officialMods);
        RefuseWhileRunning();

        XDocument document;
        byte[] backupBytes;
        if (Exists)
        {
            document = Read().Document;
            backupBytes = File.ReadAllBytes(Path);
        }
        else
        {
            document = CreateDocument(officialMods, version);
            // Exactly what the old two-phase create-then-write left in the backup folder: the fresh
            // document with installed official content, captured before the requested order lands.
            backupBytes = Render(document);
        }

        ApplyActive(document, packageIds);
        return new RimWorldConfigWrite(Path, StepsFor(document, backupBytes));
    }

    /// <summary>Replaces only the active package list. The previous document is backed up first.</summary>
    public void WriteActive(IReadOnlyList<string> packageIds)
    {
        ArgumentNullException.ThrowIfNull(packageIds);
        RefuseWhileRunning();
        var snapshot = Read();
        var backupBytes = File.ReadAllBytes(Path);
        ApplyActive(snapshot.Document, packageIds);
        Journal.Apply(StepsFor(snapshot.Document, backupBytes));
    }

    /// <summary>Creates a timestamped copy of the current configuration in the launcher's data
    /// directory and returns its path, or null when there was no file to back up.</summary>
    public string? Backup()
    {
        if (!File.Exists(Path))
            return null;
        System.IO.Directory.CreateDirectory(BackupDirectory);
        var candidate = NextBackupPath();
        File.Copy(Path, candidate);
        return candidate;
    }

    /// <summary>The next free timestamped backup path. A plan needs the name before anything is
    /// written, so it probes for a collision instead of creating the directory.</summary>
    public string NextBackupPath()
    {
        var stamp = DateTimeOffset.UtcNow.ToString(
            "yyyyMMdd'T'HHmmssfff'Z'", CultureInfo.InvariantCulture);
        var candidate = System.IO.Path.Combine(BackupDirectory, $"ModsConfig-{stamp}.xml");
        var attempt = 0;
        while (File.Exists(candidate))
        {
            attempt++;
            candidate = System.IO.Path.Combine(
                BackupDirectory,
                $"ModsConfig-{stamp}-{attempt.ToString(CultureInfo.InvariantCulture)}.xml");
        }
        return candidate;
    }

    private string ConfigRoot =>
        System.IO.Path.GetDirectoryName(Path)
        ?? throw new InvalidOperationException($"'{Path}' has no configuration directory.");

    private string FileName => System.IO.Path.GetFileName(Path);

    private string BackupDirectory => System.IO.Path.GetFullPath(backupDirectory);

    private string BackupRoot =>
        System.IO.Path.GetDirectoryName(BackupDirectory)
        ?? throw new InvalidOperationException(
            $"'{BackupDirectory}' has no parent directory to plan backups under.");

    private string BackupRelative(string candidate) =>
        $"{System.IO.Path.GetFileName(BackupDirectory)}/{System.IO.Path.GetFileName(candidate)}";

    private IReadOnlyList<PlannedStep> StepsFor(XDocument document, byte[] backupBytes) =>
    [
        RimWorldSteps.Write(BackupRoot, BackupRelative(NextBackupPath()), backupBytes),
        RimWorldSteps.Write(ConfigRoot, FileName, Render(document)),
    ];

    private IRimWorldJournal Journal => _journal
        ?? throw new InvalidOperationException(
            $"{Path} is open for reading only; changing it needs the launcher's journal.");

    private static XDocument CreateDocument(
        IReadOnlyList<RimWorldMod> officialMods,
        string? version)
    {
        var official = officialMods
            .Where(mod => mod.Source == RimWorldModSource.Official)
            .OrderBy(mod => mod.PackageId, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var active = official.Select(mod => mod.PackageId).ToArray();
        return new XDocument(
            new XDeclaration("1.0", "utf-8", null),
            new XElement(
                "ModsConfigData",
                new XElement("version", version ?? "1.6.0"),
                new XElement(
                    "activeMods",
                    active.Select(id => new XElement("li", id))),
                new XElement(
                    "knownExpansions",
                    official.Select(mod => new XElement("li", mod.PackageId)))));
    }

    /// <summary>Replaces the <c>activeMods</c> list while keeping every other node, comment and
    /// attribute, and reproduces the list's own indentation.</summary>
    private static void ApplyActive(XDocument document, IReadOnlyList<string> packageIds)
    {
        var root = document.Root
            ?? throw new InvalidOperationException("The configuration document has no root element.");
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
    }

    /// <summary>The exact bytes the old atomic writer left on disk: a UTF-8 document without a BOM,
    /// no re-indentation, with the XML declaration.</summary>
    private static byte[] Render(XDocument document)
    {
        var settings = new XmlWriterSettings
        {
            Encoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
            Indent = false,
            OmitXmlDeclaration = false,
        };
        using var stream = new MemoryStream();
        using (var writer = XmlWriter.Create(stream, settings))
            document.Save(writer);
        return stream.ToArray();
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
