using Re.GameKit;
using System.Text.Json;

namespace Re.Eco.Terraria;

/// <summary>A world or player file found under the tModLoader save root. The launcher lists local
/// files and never parses or rewrites Terraria's binary formats.</summary>
public sealed record TerrariaLocalFile(
    string Name,
    string Path,
    long Bytes,
    DateTimeOffset ModifiedUtc);

/// <summary>The typed payload for world/player listings.</summary>
public sealed record TerrariaLocalListView(
    string Kind,
    IReadOnlyList<TerrariaLocalFile> Files);

/// <summary>The typed outcome of deleting one local world or player file.</summary>
public sealed record TerrariaLocalDeleteView(string Kind, string Name, bool Deleted);

/// <summary>The resolved tModLoader server command without starting it.</summary>
public sealed record TerrariaServerCommandView(string Command, string WorkingDirectory);

/// <summary>The tail of the newest tModLoader log.</summary>
public sealed record TerrariaLogsView(IReadOnlyList<string> Lines);

/// <summary>One mod pinned in an exported tModLoader modpack.</summary>
public sealed record TerrariaModpackEntry(
    string Name,
    ulong? WorkshopId,
    string Version);

/// <summary>A small, human-readable modpack interchange shape. It is not tModLoader's own binary
/// format; it records exactly what the launcher can re-enable locally.</summary>
public sealed record TerrariaModpack(
    string Format,
    DateTimeOffset CreatedUtc,
    IReadOnlyList<TerrariaModpackEntry> Mods)
{
    /// <summary>The stable format marker a reader must accept.</summary>
    public const string CurrentFormat = "rook.tmodpack/1";
}

/// <summary>Result of importing a modpack: what was enabled and what was missing locally.</summary>
public sealed record TerrariaModpackImport(
    IReadOnlyList<string> Enabled,
    IReadOnlyList<string> Missing);

/// <summary>Reads worlds, players and logs, and exports/imports the launcher's modpack shape.</summary>
public static class TerrariaLocalData
{
    /// <summary>Lists <c>.wld</c> worlds, newest first. A missing directory is an empty listing.</summary>
    public static IReadOnlyList<TerrariaLocalFile> Worlds(TerrariaLayout layout) =>
        Files(layout.Worlds, "*.wld");

    /// <summary>Lists <c>.plr</c> players, newest first.</summary>
    public static IReadOnlyList<TerrariaLocalFile> Players(TerrariaLayout layout) =>
        Files(layout.Players, "*.plr");

    /// <summary>Reads the tail of the most recent tModLoader log. Bounded so a huge log cannot
    /// flood the terminal or a payload.</summary>
    public static async Task<IReadOnlyList<string>> LogTailAsync(
        TerrariaLayout layout,
        string? installDirectory,
        int lines,
        CancellationToken ct)
    {
        var candidates = new[]
        {
            installDirectory is null ? null : Path.Combine(installDirectory, "tModLoader-Logs"),
            Path.Combine(layout.DataRoot, "tModLoader-Logs"),
            Path.Combine(layout.TModLoaderRoot, "..", "tModLoader-Logs"),
        };
        var logRoot = candidates
            .Where(path => path is not null && Directory.Exists(path))
            .Select(path => path!)
            .FirstOrDefault();
        if (logRoot is null)
            return [];

        var file = new DirectoryInfo(logRoot)
            .EnumerateFiles("*.log", SearchOption.TopDirectoryOnly)
            .OrderByDescending(item => item.LastWriteTimeUtc)
            .FirstOrDefault();
        if (file is null)
            return [];

        var maximum = Math.Clamp(lines, 1, 500);
        var result = new Queue<string>(maximum);
        await using var stream = new FileStream(
            file.FullName,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite);
        using var reader = new StreamReader(stream);
        while (await reader.ReadLineAsync(ct).ConfigureAwait(false) is { } line)
        {
            if (result.Count == maximum)
                result.Dequeue();
            result.Enqueue(line);
        }

        return result.ToArray();
    }

    /// <summary>Writes the launcher's modpack JSON atomically. The target must be an existing
    /// directory; the caller supplies the explicit file name.</summary>
    public static async Task<TerrariaModpack> ExportAsync(
        TerrariaLayout layout,
        IReadOnlyList<TerrariaMod> installedMods,
        string destination,
        CancellationToken ct)
    {
        var path = Path.GetFullPath(destination);
        var directory = Path.GetDirectoryName(path)!;
        if (!Directory.Exists(directory))
            throw new InvalidOperationException($"Modpack directory '{directory}' does not exist.");
        if (!string.Equals(
                Path.GetExtension(path),
                ".tmodpack",
                StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                "A modpack export must use the .tmodpack extension.");
        }

        var installed = installedMods
            .Where(mod => mod.Enabled)
            .Select(mod => new TerrariaModpackEntry(
                mod.Name,
                mod.WorkshopId,
                mod.Version))
            .ToArray();
        var pack = new TerrariaModpack(
            TerrariaModpack.CurrentFormat,
            DateTimeOffset.UtcNow,
            installed);
        await AtomicFile.WriteAsync(
            path,
            JsonSerializer.SerializeToUtf8Bytes(
                pack, new JsonSerializerOptions { WriteIndented = true }),
            ct: ct).ConfigureAwait(false);
        return pack;
    }

    /// <summary>Reads a modpack and enables only names already installed locally. Missing entries
    /// are returned rather than downloaded silently. When the caller supplies its mods instance, the
    /// write goes through the same (kernel-journalled) apply that enabling a mod uses; otherwise the
    /// file is written directly for the ecosystem's own tests.</summary>
    public static async Task<TerrariaModpackImport> ImportAsync(
        TerrariaLayout layout,
        string source,
        CancellationToken ct,
        TerrariaMods? mods = null)
    {
        var path = Path.GetFullPath(source);
        var pack = JsonSerializer.Deserialize<TerrariaModpack>(
            await File.ReadAllTextAsync(path, ct).ConfigureAwait(false));
        if (pack is null
            || !string.Equals(pack.Format, TerrariaModpack.CurrentFormat, StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                $"'{path}' is not a {TerrariaModpack.CurrentFormat} modpack.");
        }

        var installed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in Files(layout.Mods, "*.tmod"))
        {
            if (TerrariaTmodFile.TryRead(file.Path, out var metadata) && metadata is not null)
                installed.Add(metadata.Name);
        }
        var enabled = new List<string>();
        var missing = new List<string>();
        foreach (var entry in pack.Mods)
        {
            if (TerrariaModName.Validate(entry.Name) is not null)
                continue;
            if (installed.Contains(entry.Name))
                enabled.Add(entry.Name);
            else
                missing.Add(entry.Name);
        }

        var writer = mods ?? new TerrariaMods(layout, null, null, null);
        var current = await writer.ReadEnabledAsync(ct).ConfigureAwait(false);
        current.UnionWith(enabled);
        await writer.WriteEnabledAsync(current, ct).ConfigureAwait(false);
        return new TerrariaModpackImport(enabled, missing);
    }

    /// <summary>Renames one world/player file without leaving its save directory. The new name is
    /// a stem, never a path; an existing target is never overwritten. tModLoader keeps its modded
    /// half in a sibling <c>.twld</c>/<c>.tplr</c> file, so that file moves with the save or the
    /// world loses its modded entities.</summary>
    public static TerrariaLocalFile Rename(
        TerrariaLayout layout,
        string kind,
        string name,
        string newName)
    {
        var source = Existing(layout, kind, name);
        var stem = ValidateStem(newName);
        var target = Path.Combine(
            Path.GetDirectoryName(source.Path)!,
            stem + Path.GetExtension(source.Path));
        var companion = Companion(source.Path, kind);
        var companionTarget = Companion(target, kind);
        if (File.Exists(target))
            throw new InvalidOperationException($"'{Path.GetFileName(target)}' already exists.");
        if (File.Exists(companion) && File.Exists(companionTarget))
            throw new InvalidOperationException($"'{Path.GetFileName(companionTarget)}' already exists.");
        File.Move(source.Path, target);
        if (File.Exists(companion))
            File.Move(companion, companionTarget);
        var info = new FileInfo(target);
        return new TerrariaLocalFile(
            Path.GetFileNameWithoutExtension(target),
            target,
            info.Length,
            info.LastWriteTimeUtc);
    }

    /// <summary>Deletes one world/player file after the caller has obtained explicit consent. Its
    /// modded sibling is deleted with it.</summary>
    public static void Delete(TerrariaLayout layout, string kind, string name)
    {
        var source = Existing(layout, kind, name);
        var companion = Companion(source.Path, kind);
        RefuseReparsePoint(source.Path);
        if (File.Exists(companion))
            RefuseReparsePoint(companion);
        File.Delete(source.Path);
        if (File.Exists(companion))
            File.Delete(companion);
    }

    private static void RefuseReparsePoint(string path)
    {
        var attributes = File.GetAttributes(path);
        if ((attributes & FileAttributes.ReparsePoint) != 0)
            throw new InvalidOperationException("Refusing to delete a symbolic link or junction.");
    }

    private static string Companion(string path, string kind) => Path.ChangeExtension(
        path,
        kind switch
        {
            "world" => ".twld",
            "player" => ".tplr",
            _ => throw new ArgumentException($"Unknown local kind '{kind}'.", nameof(kind)),
        });

    private static TerrariaLocalFile Existing(TerrariaLayout layout, string kind, string name)
    {
        var extension = kind switch
        {
            "world" => ".wld",
            "player" => ".plr",
            _ => throw new ArgumentException($"Unknown local kind '{kind}'.", nameof(kind)),
        };
        var stem = ValidateStem(name);
        var directory = kind == "world" ? layout.Worlds : layout.Players;
        var path = Path.Combine(directory, stem + extension);
        if (!File.Exists(path))
            throw new InvalidOperationException($"No {kind} named '{stem}' exists.");
        return new TerrariaLocalFile(stem, path, new FileInfo(path).Length,
            File.GetLastWriteTimeUtc(path));
    }

    private static string ValidateStem(string name)
    {
        var stem = name.Trim();
        if (stem.Length == 0 || stem.Length > 128
            || stem is "." or ".."
            || stem.Any(character => character is '/' or '\\' or '\0'
                || char.IsControl(character)))
        {
            throw new InvalidOperationException($"'{name}' is not a safe file name.");
        }
        return stem;
    }

    private static IReadOnlyList<TerrariaLocalFile> Files(string directory, string pattern)
    {
        if (!Directory.Exists(directory))
            return [];
        try
        {
            return new DirectoryInfo(directory)
                .EnumerateFiles(pattern, SearchOption.TopDirectoryOnly)
                .OrderByDescending(file => file.LastWriteTimeUtc)
                .Select(file => new TerrariaLocalFile(
                    Path.GetFileNameWithoutExtension(file.Name),
                    file.FullName,
                    file.Length,
                    file.LastWriteTimeUtc))
                .ToArray();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }
}
