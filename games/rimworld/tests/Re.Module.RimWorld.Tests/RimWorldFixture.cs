using Re.GameKit;
using Re.Kernel;
using Re.Module.Sdk;
using Re.Module.Testing;
using Re.Platform;
using Re.Platform.Local;
using Re.Product;

namespace Re.Module.RimWorld.Tests;

/// <summary>A temp game install, launcher paths and a non-existent Steam root so module tests are
/// deterministic and never read the machine's real game or Workshop content.</summary>
internal sealed class RimWorldFixture : IDisposable
{
    private static readonly string[] SettingNames =
        ["RL_RIMWORLD_DIR", "RL_RIMWORLD_CONFIG", "RELIB_STEAM_ROOT", "RL_STEAM_ROOT"];

    public RimWorldFixture(IGameLaunchGate? launchGate = null)
    {
        Root = Path.Combine(Path.GetTempPath(), "re-rimworld-module-tests", Guid.NewGuid().ToString("n"));
        Paths = new ProductPaths(
            Path.Combine(Root, "data"),
            Path.Combine(Root, "config"),
            Path.Combine(Root, "cache"));
        Game = Path.Combine(Root, "game");
        GameConfig = Path.Combine(Root, "game-config");
        NoSteam = Path.Combine(Root, "no-steam");
        Directory.CreateDirectory(Path.Combine(Game, "Data", "Core", "About"));
        File.WriteAllText(
            Path.Combine(Game, "Data", "Core", "About", "About.xml"),
            AboutXml("ludeon.rimworld", "Core"));
        File.WriteAllText(Path.Combine(Game, "Version.txt"), "1.6.4633 rev1270");
        File.WriteAllText(Path.Combine(Game, "RimWorldLinux"), string.Empty);
        WriteConfig([]);
        Configuration = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["RL_RIMWORLD_DIR"] = Game,
            ["RL_RIMWORLD_CONFIG"] = GameConfig,
            ["RELIB_STEAM_ROOT"] = NoSteam,
        };
        Services = new ModuleServices();
        Services.Provide(Paths);
        Services.Provide(new KernelWorkspace(Path.Combine(Root, "kernel")));
        Services.Provide<Re.Platform.IProcessQuery>(Processes);
        Services.Provide<IExternalHandoff>(Handoff);
        Services.Provide<ISelectedFileAccess>(SelectedFiles);
        Services.Provide<IImportStaging>(ImportStaging);
        if (launchGate is not null)
            Services.Provide<IGameLaunchGate>(launchGate);
        Services.Provide(new ModuleOptions(false, null, Configuration)
            .WithSettings(SettingNames));
    }

    public string Root { get; }

    public ProductPaths Paths { get; }

    public string Game { get; }

    public string GameConfig { get; }

    public string NoSteam { get; }

    public IReadOnlyDictionary<string, string> Configuration { get; }

    public ModuleServices Services { get; }

    /// <summary>The fake process table the workspace probes; mark RimWorld running with
    /// <c>Processes.Set("RimWorldLinux", 1)</c>.</summary>
    public TestProcessQuery Processes { get; } = new();

    /// <summary>Records external handoffs instead of starting Steam or a URI handler.</summary>
    public RecordingExternalHandoff Handoff { get; } = new();

    /// <summary>Copies selected files inside the temp tree and records each request.</summary>
    public TestSelectedFileAccess SelectedFiles { get; } = new();

    /// <summary>Stages selected mod directories inside the temp tree and records each request.</summary>
    public TestImportStaging ImportStaging { get; } = new();

    public RimWorldModule Module => new();

    public string ModsConfigPath => Path.Combine(GameConfig, "Config", "ModsConfig.xml");

    public string CreateMod(
        string directoryName,
        string packageId,
        string? name = null,
        IReadOnlyList<string>? dependencies = null,
        IReadOnlyList<string>? loadBefore = null,
        IReadOnlyList<string>? loadAfter = null,
        IReadOnlyList<string>? forceLoadAfter = null,
        IReadOnlyList<string>? forceLoadBefore = null,
        IReadOnlyList<string>? incompatible = null,
        string? modVersion = "1.0")
    {
        var root = Path.Combine(Game, "Mods", directoryName);
        Directory.CreateDirectory(Path.Combine(root, "About"));
        static string ListXml(string name, IReadOnlyList<string>? values) =>
            values is { Count: > 0 }
                ? $"  <{name}>" + string.Concat(values.Select(id => $"<li>{id}</li>"))
                    + $"</{name}>"
                : string.Empty;
        var dependencyXml = dependencies is { Count: > 0 }
            ? "  <modDependencies>"
                + string.Concat(dependencies.Select(id =>
                    $"<li><packageId>{id}</packageId><displayName>{id}</displayName></li>"))
                + "</modDependencies>"
            : string.Empty;
        File.WriteAllText(
            Path.Combine(root, "About", "About.xml"),
            "<ModMetaData>"
            + $"<name>{name ?? directoryName}</name>"
            + "<author>Test Author</author>"
            + $"<packageId>{packageId}</packageId>"
            + $"<modVersion>{modVersion}</modVersion>"
            + dependencyXml
            + ListXml("loadBefore", loadBefore)
            + ListXml("loadAfter", loadAfter)
            + ListXml("forceLoadAfter", forceLoadAfter)
            + ListXml("forceLoadBefore", forceLoadBefore)
            + ListXml("incompatibleWith", incompatible)
            + "</ModMetaData>");
        return root;
    }

    /// <summary>Creates a downloaded Steam Workshop mod under the fixture's isolated Steam root so
    /// the catalog records its PublishedFileId without touching a real Steam library.</summary>
    public string CreateWorkshopMod(
        ulong publishedFileId,
        string packageId,
        string? name = null,
        string? modVersion = "2.0")
    {
        var root = Path.Combine(
            NoSteam,
            "steamapps",
            "workshop",
            "content",
            "294100",
            publishedFileId.ToString(System.Globalization.CultureInfo.InvariantCulture));
        Directory.CreateDirectory(Path.Combine(root, "About"));
        File.WriteAllText(
            Path.Combine(root, "PublishedFileId.txt"),
            publishedFileId.ToString(System.Globalization.CultureInfo.InvariantCulture));
        File.WriteAllText(
            Path.Combine(root, "About", "About.xml"),
            "<ModMetaData>"
            + $"<name>{name ?? packageId}</name>"
            + "<author>Workshop Author</author>"
            + $"<packageId>{packageId}</packageId>"
            + $"<modVersion>{modVersion}</modVersion>"
            + "</ModMetaData>");
        return root;
    }

    public void WriteConfig(IReadOnlyList<string> active) =>
        WriteRawConfig(
            "<ModsConfigData>"
            + "<version>1.6.4633 rev1270</version>"
            + "<activeMods>"
            + string.Concat(active.Select(id => $"<li>{id}</li>"))
            + "</activeMods>"
            + "<knownExpansions />"
            + "</ModsConfigData>");

    /// <summary>Writes arbitrary text as ModsConfig.xml, including documents that cannot parse.</summary>
    public void WriteRawConfig(string xml)
    {
        var path = ModsConfigPath;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, xml);
    }

    /// <summary>Creates a mod directory with arbitrary About.xml content.</summary>
    public string CreateRawMod(string directoryName, string aboutXml)
    {
        var root = Path.Combine(Game, "Mods", directoryName);
        Directory.CreateDirectory(Path.Combine(root, "About"));
        File.WriteAllText(Path.Combine(root, "About", "About.xml"), aboutXml);
        return root;
    }

    /// <summary>Creates a mod outside the game's Mods folder, as an import source.</summary>
    public string CreateSourceMod(
        string directoryName,
        string packageId,
        string? name = null)
    {
        var root = Path.Combine(Root, "sources", directoryName);
        Directory.CreateDirectory(Path.Combine(root, "About"));
        File.WriteAllText(
            Path.Combine(root, "About", "About.xml"),
            "<ModMetaData>"
            + $"<name>{name ?? directoryName}</name><author>Test Author</author>"
            + $"<packageId>{packageId}</packageId><modVersion>1.0</modVersion>"
            + "</ModMetaData>");
        return root;
    }

    public Task<ModuleTestHost> StartAsync() =>
        ModuleTestHost.StartAsync(Module, new ModuleTestHostOptions
        {
            Services = Services,
            Configuration = Configuration,
            Settings = SettingNames,
        });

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

    private static string AboutXml(string packageId, string name) =>
        "<ModMetaData>"
        + $"<name>{name}</name><author>Ludeon Studios</author>"
        + $"<packageId>{packageId}</packageId><modVersion>1.6</modVersion>"
        + "<supportedVersions><li>1.6</li></supportedVersions>"
        + "</ModMetaData>";
}
