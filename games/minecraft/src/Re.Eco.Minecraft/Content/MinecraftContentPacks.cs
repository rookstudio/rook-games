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
/// a plain confined file operation; enabling or reordering a resource pack edits the one
/// <c>options.txt</c> line Minecraft reads, and refuses to rewrite the file if that line is not a
/// JSON array it understands. Shader selection edits the options file of the shader mod that owns
/// it — Iris when <c>config/iris.properties</c> exists, otherwise OptiFine's
/// <c>optionsshaders.txt</c> — and refuses to guess a file that does not exist.</summary>
internal static class MinecraftContentPacks
{
    internal const string ShaderSelectionErrorCode = "minecraft.shader.selection";

    private const long MaxPackBytes = 2L * 1024 * 1024 * 1024;
    private const long MaxMetadataBytes = 64 * 1024;
    private const string ResourcePacksPrefix = "resourcePacks:";
    private static readonly byte[] Utf8Bom = [0xEF, 0xBB, 0xBF];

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
            : EnabledShaderPacks(instanceRoot);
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
        var document = LoadOptions(options);
        var line = document.IndexOfContent(ResourcePacksPrefix);
        var entries = line >= 0 ? ReadResourceEntries(document, line) : [];
        var currently = entries.Any(entry => IsPackEntry(entry, name));
        if (currently == enabled)
            return;
        entries.RemoveAll(entry => IsPackEntry(entry, name));
        if (enabled)
        {
            var marker = $"file/{name}";
            entries.Add(new PackEntry(JsonSerializer.Serialize(marker), marker));
        }

        var rendered = ResourcePacksPrefix + RenderResourceEntries(entries);
        if (line >= 0)
            document.Lines[line].Content = rendered;
        else
            document.Add(rendered);

        Directory.CreateDirectory(instanceRoot);
        document.Save(options);
    }

    /// <summary>Moves an enabled resource pack to <paramref name="index"/> in the game's
    /// <c>resourcePacks</c> array, where 0 is the highest priority. Every other entry keeps its
    /// relative order — including entries the launcher does not own, such as <c>vanilla</c> or
    /// feature-flagged packs — and a line that is not a JSON array is refused rather than
    /// replaced.</summary>
    public static void SetResourceIndex(string instanceRoot, string name, int index)
    {
        var packPath = Resolve(DirectoryFor(instanceRoot, ContentPackKind.Resource), name);
        if (!File.Exists(packPath) && !Directory.Exists(packPath))
            throw new FileNotFoundException($"Resource pack '{name}' does not exist.", packPath);

        var options = Path.Combine(instanceRoot, "options.txt");
        var document = LoadOptions(options);
        var line = document.IndexOfContent(ResourcePacksPrefix);
        if (line < 0)
            throw new InvalidOperationException(
                $"Resource pack '{name}' is not in options.txt; enable it before ordering it.");
        var entries = ReadResourceEntries(document, line);
        var current = entries.FindIndex(entry => IsPackEntry(entry, name));
        if (current < 0)
            throw new InvalidOperationException(
                $"Resource pack '{name}' is not enabled; enable it before ordering it.");
        if (index < 0 || index >= entries.Count)
            throw new ArgumentOutOfRangeException(
                nameof(index), index, $"Index must be between 0 and {entries.Count - 1}.");

        var moved = entries[current];
        entries.RemoveAt(current);
        entries.Insert(index, moved);
        document.Lines[line].Content = ResourcePacksPrefix + RenderResourceEntries(entries);
        document.Save(options);
    }

    /// <summary>Selects a shader pack in the options file of the shader mod that owns one. Iris is
    /// preferred when both files exist because it is the newer owner; the other file is left
    /// untouched. With neither file the selection refuses instead of inventing one.</summary>
    public static void SelectShader(string instanceRoot, string name)
    {
        var packPath = Resolve(DirectoryFor(instanceRoot, ContentPackKind.Shader), name);
        if (!File.Exists(packPath) && !Directory.Exists(packPath))
            throw new FileNotFoundException($"Shader pack '{name}' does not exist.", packPath);

        var iris = IrisProperties(instanceRoot);
        if (File.Exists(iris))
        {
            UpdateOptions(iris, ("shaderPack", name), ("enableShaders", "true"));
            return;
        }

        var optifine = OptiFineShaders(instanceRoot);
        if (File.Exists(optifine))
        {
            UpdateOptions(optifine, ("shaderPack", name));
            return;
        }

        throw new MinecraftShaderSelectionException(
            ShaderSelectionErrorCode,
            "No Iris or OptiFine shader options file exists; launch the instance once with Iris or "
            + "OptiFine, then select a shader pack.");
    }

    /// <summary>Turns shaders off without forgetting the selected pack. Iris keeps its
    /// <c>shaderPack</c> key and only flips <c>enableShaders</c>; OptiFine has one key, so it is
    /// cleared. With neither options file the request refuses, as with selection.</summary>
    public static void DisableShader(string instanceRoot)
    {
        var iris = IrisProperties(instanceRoot);
        if (File.Exists(iris))
        {
            UpdateOptions(iris, ("enableShaders", "false"));
            return;
        }

        var optifine = OptiFineShaders(instanceRoot);
        if (File.Exists(optifine))
        {
            UpdateOptions(optifine, ("shaderPack", string.Empty));
            return;
        }

        throw new MinecraftShaderSelectionException(
            ShaderSelectionErrorCode,
            "No Iris or OptiFine shader options file exists; launch the instance once with Iris or "
            + "OptiFine, then disable shaders.");
    }

    private static string IrisProperties(string instanceRoot) =>
        Path.Combine(instanceRoot, "config", "iris.properties");

    private static string OptiFineShaders(string instanceRoot) =>
        Path.Combine(instanceRoot, "optionsshaders.txt");

    private static void UpdateOptions(
        string path,
        params (string Key, string Value)[] values)
    {
        var document = LoadOptions(path);
        foreach (var (key, value) in values)
        {
            var line = document.IndexOfKey(key);
            var rendered = key + "=" + value;
            if (line >= 0)
                document.Lines[line].Content = rendered;
            else
                document.Add(rendered);
        }
        document.Save(path);
    }

    private static HashSet<string> EnabledResourcePacks(string instanceRoot)
    {
        var options = Path.Combine(instanceRoot, "options.txt");
        if (!File.Exists(options))
            return new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var document = LoadOptions(options);
        var line = document.IndexOfContent(ResourcePacksPrefix);
        if (line < 0)
            return new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            return ReadResourceEntries(document, line)
                .Select(entry => entry.Value)
                .Where(value => value is not null
                    && value.StartsWith("file/", StringComparison.OrdinalIgnoreCase))
                .Select(value => value!["file/".Length..])
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
        }
        catch (InvalidDataException)
        {
            return new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        }
    }

    private static HashSet<string> EnabledShaderPacks(string instanceRoot)
    {
        var iris = IrisProperties(instanceRoot);
        if (File.Exists(iris))
        {
            var properties = ReadKeyValues(iris);
            var enabled = !properties.TryGetValue("enableShaders", out var flag)
                || !bool.TryParse(flag, out var parsed)
                || parsed;
            return enabled
                && properties.TryGetValue("shaderPack", out var pack)
                && !string.IsNullOrWhiteSpace(pack)
                    ? new HashSet<string>([pack.Trim()], StringComparer.OrdinalIgnoreCase)
                    : new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        }

        var optifine = OptiFineShaders(instanceRoot);
        if (!File.Exists(optifine))
            return new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var values = ReadKeyValues(optifine);
        return values.TryGetValue("shaderPack", out var optifinePack)
            && !string.IsNullOrWhiteSpace(optifinePack)
                ? new HashSet<string>([optifinePack.Trim()], StringComparer.OrdinalIgnoreCase)
                : new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    }

    private static Dictionary<string, string> ReadKeyValues(string path)
    {
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in File.ReadLines(path))
        {
            var separator = line.IndexOf('=');
            if (separator <= 0)
                continue;
            var key = line[..separator].Trim();
            if (key.Length > 0)
                values[key] = line[(separator + 1)..].Trim();
        }
        return values;
    }

    private sealed class OptionLine(string content, string ending)
    {
        public string Content { get; set; } = content;

        public string Ending { get; } = ending;
    }

    private sealed class OptionsDocument(
        List<OptionLine> lines,
        bool hasBom,
        string newLine)
    {
        public List<OptionLine> Lines { get; } = lines;

        public int IndexOfContent(string prefix) =>
            Lines.FindIndex(line => line.Content.StartsWith(prefix, StringComparison.Ordinal));

        public int IndexOfKey(string key) => Lines.FindIndex(line =>
        {
            var separator = line.Content.IndexOf('=');
            return separator > 0
                && string.Equals(
                    line.Content[..separator].Trim(), key, StringComparison.OrdinalIgnoreCase);
        });

        public void Add(string content)
        {
            if (Lines.Count > 0 && Lines[^1].Ending.Length == 0)
                Lines[^1] = new OptionLine(Lines[^1].Content, newLine);
            Lines.Add(new OptionLine(content, newLine));
        }

        public void Save(string path)
        {
            var body = Encoding.UTF8.GetBytes(
                string.Concat(Lines.Select(line => line.Content + line.Ending)));
            if (!hasBom)
            {
                AtomicFile.Write(path, body);
                return;
            }

            var bytes = new byte[Utf8Bom.Length + body.Length];
            Utf8Bom.CopyTo(bytes, 0);
            body.CopyTo(bytes, Utf8Bom.Length);
            AtomicFile.Write(path, bytes);
        }
    }

    private sealed record PackEntry(string Raw, string? Value);

    private static List<PackEntry> ReadResourceEntries(OptionsDocument document, int line)
    {
        var value = document.Lines[line].Content[ResourcePacksPrefix.Length..];
        if (value.Trim().Length == 0)
            return [];
        try
        {
            using var json = JsonDocument.Parse(value);
            if (json.RootElement.ValueKind != JsonValueKind.Array)
                throw new InvalidDataException(
                    "options.txt resourcePacks is not a JSON array; refusing to rewrite it.");
            var entries = new List<PackEntry>();
            foreach (var item in json.RootElement.EnumerateArray())
                entries.Add(new PackEntry(
                    item.GetRawText(),
                    item.ValueKind == JsonValueKind.String ? item.GetString() : null));
            return entries;
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException(
                "options.txt resourcePacks is not valid JSON; refusing to rewrite it.",
                exception);
        }
    }

    private static string RenderResourceEntries(IReadOnlyList<PackEntry> entries) =>
        "[" + string.Join(",", entries.Select(entry => entry.Raw)) + "]";

    private static bool IsPackEntry(PackEntry entry, string name) =>
        entry.Value is { } value
        && (string.Equals(value, "file/" + name, StringComparison.OrdinalIgnoreCase)
            || string.Equals(value, name, StringComparison.OrdinalIgnoreCase));

    private static OptionsDocument LoadOptions(string path)
    {
        if (!File.Exists(path))
            return new OptionsDocument([], hasBom: false, newLine: "\n");
        var bytes = File.ReadAllBytes(path);
        var hasBom = bytes.Length >= 3
            && bytes[0] == Utf8Bom[0]
            && bytes[1] == Utf8Bom[1]
            && bytes[2] == Utf8Bom[2];
        var text = hasBom
            ? Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3)
            : Encoding.UTF8.GetString(bytes);
        var newLine = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        return new OptionsDocument(SplitOptions(text), hasBom, newLine);
    }

    private static List<OptionLine> SplitOptions(string text)
    {
        var lines = new List<OptionLine>();
        var start = 0;
        for (var index = 0; index < text.Length; index++)
        {
            if (text[index] != '\n')
                continue;
            var end = index > start && text[index - 1] == '\r' ? index - 1 : index;
            lines.Add(new OptionLine(text[start..end], text[end..(index + 1)]));
            start = index + 1;
        }
        if (start < text.Length)
            lines.Add(new OptionLine(text[start..], string.Empty));
        return lines;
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

/// <summary>A shader-selection refusal with a stable code a command surface can branch on.</summary>
internal sealed class MinecraftShaderSelectionException(
    string code, string message, Exception? inner = null) : InvalidOperationException(message, inner)
{
    public string Code { get; } = code;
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
