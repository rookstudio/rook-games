using System.Text;

namespace Re.Eco.RimWorld.Tests;

/// <summary>A disposable temp tree plus the small files a RimWorld install, mod and configuration
/// are made of. Every path is under the system temp directory, never the user's game directory.</summary>
internal sealed class TestTree : IDisposable
{
    public string Root { get; } =
        Path.Combine(Path.GetTempPath(), "re-rimworld-tests", Guid.NewGuid().ToString("n"));

    public string Combine(params string[] parts) =>
        parts.Aggregate(Root, (current, part) => Path.Combine(current, part));

    public string Write(string relative, string content)
    {
        var path = Path.Combine(Root, relative.Replace('/', Path.DirectorySeparatorChar));
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrWhiteSpace(directory))
            Directory.CreateDirectory(directory);
        File.WriteAllText(path, content);
        return path;
    }

    public string CreateGame(string relative = "RimWorld")
    {
        var game = Path.Combine(Root, relative.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.Combine(game, "Data", "Core", "About"));
        File.WriteAllText(
            Path.Combine(game, "Data", "Core", "About", "About.xml"),
            AboutXml("ludeon.rimworld", "Core"));
        File.WriteAllText(Path.Combine(game, "Version.txt"), "1.6.4633 rev1270");
        File.WriteAllText(Path.Combine(game, "RimWorldLinux"), string.Empty);
        return game;
    }

    public string CreateOfficial(string game, string directoryName, string packageId)
    {
        var root = Path.Combine(game, "Data", directoryName);
        Directory.CreateDirectory(Path.Combine(root, "About"));
        File.WriteAllText(Path.Combine(root, "About", "About.xml"), AboutXml(packageId, directoryName));
        return root;
    }

    public string CreateRawMod(string directoryName, string aboutXml)
    {
        var root = Path.Combine(Root, "RimWorld", "Mods", directoryName);
        Directory.CreateDirectory(Path.Combine(root, "About"));
        File.WriteAllText(Path.Combine(root, "About", "About.xml"), aboutXml);
        return root;
    }

    public string CreateMod(
        string game,
        string directoryName,
        string packageId,
        string? name = null,
        IReadOnlyList<string>? supported = null,
        IReadOnlyList<string>? dependencies = null,
        IReadOnlyList<string>? loadAfter = null,
        IReadOnlyList<string>? loadBefore = null,
        IReadOnlyList<string>? forceLoadAfter = null,
        IReadOnlyList<string>? forceLoadBefore = null,
        IReadOnlyList<string>? incompatible = null,
        string relative = "Mods")
    {
        var root = Path.Combine(game, relative, directoryName);
        Directory.CreateDirectory(Path.Combine(root, "About"));
        File.WriteAllText(
            Path.Combine(root, "About", "About.xml"),
            AboutXml(
                packageId,
                name ?? directoryName,
                supported: supported,
                dependencies: dependencies,
                loadAfter: loadAfter,
                loadBefore: loadBefore,
                forceLoadAfter: forceLoadAfter,
                forceLoadBefore: forceLoadBefore,
                incompatible: incompatible));
        return root;
    }

    public string WriteModsConfig(
        string configDirectory,
        IReadOnlyList<string> active,
        string? extra = null)
    {
        var builder = new StringBuilder();
        builder.AppendLine("<ModsConfigData>");
        builder.AppendLine("  <version>1.6.4633 rev1270</version>");
        builder.AppendLine("  <activeMods>");
        foreach (var id in active)
            builder.AppendLine($"    <li>{id}</li>");
        builder.AppendLine("  </activeMods>");
        builder.AppendLine("  <knownExpansions><li>Royalty</li></knownExpansions>");
        if (extra is not null)
            builder.AppendLine(extra);
        builder.AppendLine("</ModsConfigData>");
        return Write(
            Path.Combine(configDirectory, "Config", "ModsConfig.xml").Replace(Root + Path.DirectorySeparatorChar, string.Empty),
            builder.ToString());
    }

    public static string AboutXml(
        string packageId,
        string name,
        string? author = "Test Author",
        string? modVersion = "1.0",
        IReadOnlyList<string>? supported = null,
        IReadOnlyList<string>? dependencies = null,
        IReadOnlyList<string>? loadAfter = null,
        IReadOnlyList<string>? loadBefore = null,
        IReadOnlyList<string>? forceLoadAfter = null,
        IReadOnlyList<string>? forceLoadBefore = null,
        IReadOnlyList<string>? incompatible = null)
    {
        var builder = new StringBuilder();
        builder.AppendLine("<ModMetaData>");
        builder.AppendLine($"  <name>{name}</name>");
        if (author is not null)
            builder.AppendLine($"  <author>{author}</author>");
        builder.AppendLine($"  <packageId>{packageId}</packageId>");
        if (modVersion is not null)
            builder.AppendLine($"  <modVersion>{modVersion}</modVersion>");
        AppendList(builder, "supportedVersions", supported);
        if (dependencies is { Count: > 0 })
        {
            builder.AppendLine("  <modDependencies>");
            foreach (var dependency in dependencies)
            {
                builder.AppendLine(
                    $"    <li><packageId>{dependency}</packageId><displayName>{dependency}</displayName></li>");
            }
            builder.AppendLine("  </modDependencies>");
        }
        AppendList(builder, "loadAfter", loadAfter);
        AppendList(builder, "loadBefore", loadBefore);
        AppendList(builder, "forceLoadAfter", forceLoadAfter);
        AppendList(builder, "forceLoadBefore", forceLoadBefore);
        AppendList(builder, "incompatibleWith", incompatible);
        builder.AppendLine("</ModMetaData>");
        return builder.ToString();
    }

    public static RimWorldMod Mod(
        string packageId,
        RimWorldModSource source = RimWorldModSource.Local,
        IReadOnlyList<string>? dependencies = null,
        IReadOnlyList<string>? loadAfter = null,
        IReadOnlyList<string>? loadBefore = null,
        IReadOnlyList<string>? forceLoadAfter = null,
        IReadOnlyList<string>? forceLoadBefore = null,
        IReadOnlyList<string>? incompatible = null,
        IReadOnlyList<string>? supported = null) =>
        new(
            packageId,
            "Author",
            packageId,
            "1.0",
            supported ?? [],
            dependencies ?? [],
            loadAfter ?? [],
            loadBefore ?? [],
            forceLoadAfter ?? [],
            forceLoadBefore ?? [],
            incompatible ?? [],
            source,
            Path.Combine(Path.GetTempPath(), "re-rimworld-tests", packageId));

    public static void CreateZip(
        string path,
        IEnumerable<(string Name, string Content)> entries)
    {
        using var archive = System.IO.Compression.ZipFile.Open(
            path, System.IO.Compression.ZipArchiveMode.Create);
        foreach (var (name, content) in entries)
        {
            var entry = archive.CreateEntry(name);
            using var stream = entry.Open();
            using var writer = new StreamWriter(stream);
            writer.Write(content);
        }
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(Root))
                Directory.Delete(Root, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private static void AppendList(
        StringBuilder builder,
        string name,
        IReadOnlyList<string>? values)
    {
        if (values is not { Count: > 0 })
            return;
        builder.AppendLine($"  <{name}>");
        foreach (var value in values)
            builder.AppendLine($"    <li>{value}</li>");
        builder.AppendLine($"  </{name}>");
    }
}
