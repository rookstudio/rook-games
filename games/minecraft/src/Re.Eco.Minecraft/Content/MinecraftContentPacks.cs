using System.IO.Compression;
using System.Text;
using System.Text.Json;
using Re.GameKit;

namespace Re.Eco.Minecraft.Content;

internal enum ContentPackKind
{
    Resource,
    Shader,
}

/// <summary>One file under an instance's resourcepacks or shaderpacks directory, with the metadata
/// a picker shows and whether the game's options currently select it.</summary>
internal sealed record MinecraftContentPack(
    string Name,
    ContentPackKind Kind,
    string Path,
    long SizeBytes,
    int? PackFormat,
    string? Description,
    bool Enabled,
    string? Error);

/// <summary>Reads and edits the pack files Minecraft itself consumes. Adding or removing a pack is
/// a plain confined file operation; enabling a resource pack edits the one <c>options.txt</c> line
/// Minecraft reads, and refuses to rewrite the file if that line is not a JSON array it understands.
/// Shader packs are listed, added and removed but not selected: the shader options file is owned by
/// the shader mod and differs between Iris and OptiFine, so guessing it would corrupt a working
/// selection.</summary>
internal static class MinecraftContentPacks
{
    private const long MaxPackBytes = 2L * 1024 * 1024 * 1024;
    private const long MaxMetadataBytes = 64 * 1024;

    public static string DirectoryFor(string instanceRoot, ContentPackKind kind) =>
        Path.Combine(instanceRoot, kind == ContentPackKind.Resource ? "resourcepacks" : "shaderpacks");

    public static IReadOnlyList<MinecraftContentPack> List(
        string instanceRoot,
        ContentPackKind kind)
    {
        var directory = DirectoryFor(instanceRoot, kind);
        if (!Directory.Exists(directory))
            return [];
        var enabled = kind == ContentPackKind.Resource
            ? EnabledResourcePacks(instanceRoot)
            : EnabledShaderPack(instanceRoot);
        var packs = new List<MinecraftContentPack>();
        foreach (var entry in Directory.EnumerateFileSystemEntries(directory))
        {
            var name = Path.GetFileName(entry);
            if (name.StartsWith(".", StringComparison.Ordinal))
                continue;
            var isDirectory = Directory.Exists(entry);
            if (!isDirectory && !name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                continue;
            var (format, description, error) = kind == ContentPackKind.Resource
                ? ReadMetadata(entry, isDirectory)
                : (null, null, null);
            packs.Add(new MinecraftContentPack(
                name,
                kind,
                entry,
                Size(entry, isDirectory),
                format,
                description,
                enabled.Contains(name),
                error));
        }
        return packs.OrderBy(pack => pack.Name, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    /// <summary>Copies a pack zip into the instance, refusing an existing name unless
    /// <paramref name="replace"/> is set. The copy is staged under a temporary sibling and renamed
    /// only after every byte was written.</summary>
    public static async Task<MinecraftContentPack> AddAsync(
        string instanceRoot,
        ContentPackKind kind,
        string source,
        string? name = null,
        bool replace = false,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(source);
        var sourcePath = Path.GetFullPath(source);
        if (!File.Exists(sourcePath))
            throw new FileNotFoundException("The pack file does not exist.", sourcePath);
        var info = new FileInfo(sourcePath);
        if (info.Length <= 0 || info.Length > MaxPackBytes)
            throw new InvalidDataException(
                $"The pack file has {info.Length} bytes, outside the accepted range.");
        var directory = DirectoryFor(instanceRoot, kind);
        Directory.CreateDirectory(directory);
        var fileName = EnsureZipName(name ?? Path.GetFileName(sourcePath));
        var target = PathSafety.CombineWithin(directory, fileName);
        if ((File.Exists(target) || Directory.Exists(target)) && !replace)
            throw new IOException($"Pack '{fileName}' already exists; pass --replace to overwrite it.");

        var temp = target + ".part-" + Guid.NewGuid().ToString("N");
        try
        {
            await using (var input = new FileStream(
                sourcePath, FileMode.Open, FileAccess.Read, FileShare.Read))
            await using (var output = new FileStream(
                temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                await input.CopyToAsync(output, ct).ConfigureAwait(false);
            if (replace && Directory.Exists(target))
                MinecraftContentPackDelete.DeleteTree(target);
            File.Move(temp, target, overwrite: replace);
        }
        catch
        {
            try
            {
                File.Delete(temp);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
            }
            throw;
        }

        var (format, description, error) = kind == ContentPackKind.Resource
            ? ReadMetadata(target, isDirectory: false)
            : (null, null, null);
        return new MinecraftContentPack(
            fileName, kind, target, info.Length, format, description, Enabled: false, error);
    }

    /// <summary>Deletes one pack file. The name is confined to the pack directory and a missing
    /// pack is a refusal rather than a silent success.</summary>
    public static void Remove(string instanceRoot, ContentPackKind kind, string name)
    {
        var directory = DirectoryFor(instanceRoot, kind);
        var path = Resolve(directory, name);
        if (!File.Exists(path) && !Directory.Exists(path))
            throw new FileNotFoundException($"Pack '{name}' does not exist.", path);
        // Unselect before deleting: the options rewrite proves the pack exists, and a failure there
        // must leave the pack in place rather than leave options.txt pointing at a vanished file.
        if (kind == ContentPackKind.Resource && EnabledResourcePacks(instanceRoot).Contains(name))
            SetResourceEnabled(instanceRoot, name, enabled: false);
        if (Directory.Exists(path))
            MinecraftContentPackDelete.DeleteTree(path);
        else
            File.Delete(path);
    }

    /// <summary>Adds or removes the <c>file/NAME</c> entry from the game's <c>resourcePacks</c>
    /// option. The existing JSON array is preserved; a line that is not a JSON string array is
    /// refused instead of being replaced, because the rest of options.txt belongs to the user.</summary>
    public static void SetResourceEnabled(string instanceRoot, string name, bool enabled)
    {
        var packPath = Resolve(DirectoryFor(instanceRoot, ContentPackKind.Resource), name);
        if (!File.Exists(packPath) && !Directory.Exists(packPath))
            throw new FileNotFoundException($"Resource pack '{name}' does not exist.", packPath);

        var options = Path.Combine(instanceRoot, "options.txt");
        var lines = File.Exists(options)
            ? File.ReadAllText(options).Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n').ToList()
            : [];
        var index = lines.FindIndex(line =>
            line.StartsWith("resourcePacks:", StringComparison.Ordinal));
        var entries = new List<string>();
        if (index >= 0 && lines[index].Length > "resourcePacks:".Length)
        {
            var value = lines[index]["resourcePacks:".Length..];
            try
            {
                using var document = JsonDocument.Parse(value);
                if (document.RootElement.ValueKind != JsonValueKind.Array)
                    throw new InvalidDataException(
                        "options.txt resourcePacks is not a JSON array; refusing to rewrite it.");
                foreach (var item in document.RootElement.EnumerateArray())
                    if (item.ValueKind == JsonValueKind.String && item.GetString() is { } entry)
                        entries.Add(entry);
            }
            catch (JsonException exception)
            {
                throw new InvalidDataException(
                    "options.txt resourcePacks is not valid JSON; refusing to rewrite it.",
                    exception);
            }
        }

        var marker = $"file/{name}";
        var currently = entries.Any(entry =>
            string.Equals(entry, marker, StringComparison.OrdinalIgnoreCase)
            || string.Equals(entry, name, StringComparison.OrdinalIgnoreCase));
        if (currently == enabled)
            return;
        entries.RemoveAll(entry => string.Equals(entry, marker, StringComparison.OrdinalIgnoreCase)
            || string.Equals(entry, name, StringComparison.OrdinalIgnoreCase));
        if (enabled)
            entries.Add(marker);
        var rendered = "resourcePacks:" + JsonSerializer.Serialize(entries);
        if (index >= 0)
            lines[index] = rendered;
        else
            lines.Add(rendered);

        Directory.CreateDirectory(instanceRoot);
        AtomicFile.Write(options, Encoding.UTF8.GetBytes(string.Join('\n', lines)));
    }

    private static HashSet<string> EnabledResourcePacks(string instanceRoot)
    {
        var options = Path.Combine(instanceRoot, "options.txt");
        if (!File.Exists(options))
            return new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var line = File.ReadLines(options).FirstOrDefault(line =>
            line.StartsWith("resourcePacks:", StringComparison.Ordinal));
        if (line is null)
            return new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var document = JsonDocument.Parse(line["resourcePacks:".Length..]);
            if (document.RootElement.ValueKind != JsonValueKind.Array)
                return new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            return document.RootElement.EnumerateArray()
                .Where(item => item.ValueKind == JsonValueKind.String)
                .Select(item => item.GetString() ?? string.Empty)
                .Where(value => value.StartsWith("file/", StringComparison.OrdinalIgnoreCase))
                .Select(value => value["file/".Length..])
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
        }
        catch (JsonException)
        {
            return new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        }
    }

    private static HashSet<string> EnabledShaderPack(string instanceRoot)
    {
        var options = Path.Combine(instanceRoot, "optionsshaders.txt");
        if (!File.Exists(options))
            return new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var line = File.ReadLines(options).FirstOrDefault(line =>
            line.StartsWith("shaderPack=", StringComparison.OrdinalIgnoreCase)
            || line.StartsWith("shaderpack=", StringComparison.OrdinalIgnoreCase));
        if (line is null)
            return new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var value = line[(line.IndexOf('=') + 1)..].Trim();
        return value.Length == 0
            ? new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            : new HashSet<string>([value], StringComparer.OrdinalIgnoreCase);
    }

    private static (int? Format, string? Description, string? Error) ReadMetadata(
        string path,
        bool isDirectory)
    {
        try
        {
            string? json;
            if (isDirectory)
            {
                var metadata = Path.Combine(path, "pack.mcmeta");
                json = File.Exists(metadata)
                    ? File.ReadAllText(metadata)
                    : throw new FileNotFoundException("pack.mcmeta is missing.", metadata);
            }
            else
            {
                using var archive = ZipFile.OpenRead(path);
                var entry = archive.GetEntry("pack.mcmeta")
                    ?? throw new InvalidDataException("pack.mcmeta is missing from the pack zip.");
                if (entry.Length > MaxMetadataBytes)
                    throw new InvalidDataException("pack.mcmeta exceeds its size limit.");
                using var reader = new StreamReader(entry.Open(), Encoding.UTF8);
                json = reader.ReadToEnd();
            }

            using var document = JsonDocument.Parse(json);
            if (!document.RootElement.TryGetProperty("pack", out var pack))
                throw new InvalidDataException("pack.mcmeta has no pack object.");
            var format = pack.TryGetProperty("pack_format", out var formatElement)
                && formatElement.TryGetInt32(out var parsed)
                ? parsed
                : (int?)null;
            var description = pack.TryGetProperty("description", out var descriptionElement)
                ? descriptionElement.ValueKind == JsonValueKind.String
                    ? descriptionElement.GetString()
                    : descriptionElement.GetRawText()
                : null;
            return (format, description, null);
        }
        catch (Exception exception) when (exception is IOException
            or InvalidDataException
            or JsonException
            or UnauthorizedAccessException)
        {
            return (null, null, exception.Message);
        }
    }

    private static string Resolve(string directory, string name)
    {
        PathSafety.FileStem(name, 255);
        return PathSafety.CombineWithin(directory, name);
    }

    private static string EnsureZipName(string name)
    {
        var fileName = name.Trim();
        if (!fileName.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            fileName += ".zip";
        PathSafety.FileStem(fileName, 255);
        return fileName;
    }

    private static long Size(string path, bool isDirectory)
    {
        if (!isDirectory)
            return new FileInfo(path).Length;
        long size = 0;
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.ReparsePoint,
            ReturnSpecialDirectories = false,
        };
        foreach (var file in Directory.EnumerateFiles(path, "*", options))
        {
            try
            {
                size += new FileInfo(file).Length;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
            }
        }
        return size;
    }
}

/// <summary>Deletion shared with the content-pack path, kept separate so removing a resource pack
/// cannot reach beyond the pack directory even when the entry is a directory.</summary>
internal static class MinecraftContentPackDelete
{
    public static void DeleteTree(string path)
    {
        foreach (var entry in Directory.EnumerateFileSystemEntries(path))
        {
            if ((File.GetAttributes(entry) & FileAttributes.ReparsePoint) != 0)
            {
                try
                {
                    File.Delete(entry);
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                }
            }
            else if (Directory.Exists(entry))
            {
                DeleteTree(entry);
            }
            else
            {
                File.Delete(entry);
            }
        }
        Directory.Delete(path);
    }
}
