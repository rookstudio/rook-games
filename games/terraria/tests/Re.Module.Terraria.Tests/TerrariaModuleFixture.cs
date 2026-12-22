using System.Net;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using Re.Eco.Terraria;
using Re.GameKit;
using Re.Kernel;
using Re.Module.Sdk;
using Re.Module.Testing;
using Re.Platform;
using Re.Platform.Local;
using Re.Product;

namespace Re.Module.Terraria.Tests;

/// <summary>A real module host over a temp save root, a fake Steam client tree and a canned HTTP
/// transport. Every command runs through the shipping parser, dispatcher and product adapters;
/// only the external world (Steam, catalog HTTP, process table) is substituted.</summary>
internal sealed class TerrariaModuleFixture : IAsyncDisposable
{
    private static readonly string[] SettingNames =
        ["RELIB_STEAM_ROOT", "RL_STEAM_ROOT", "RL_TERRARIA_DATA"];

    private readonly string _root;

    private TerrariaModuleFixture(
        string root,
        ProductPaths paths,
        TerrariaLayout layout,
        string steamRoot,
        FakeTerrariaHttp http,
        FakeModuleExternalHandoff handoff,
        FakeModuleSelectedFileAccess selectedFiles)
    {
        _root = root;
        Paths = paths;
        Layout = layout;
        SteamRoot = steamRoot;
        Http = http;
        Handoff = handoff;
        SelectedFiles = selectedFiles;
    }

    public ModuleTestHost Host { get; private set; } = null!;

    public ProductPaths Paths { get; }

    public TerrariaLayout Layout { get; }

    public string SteamRoot { get; }

    public FakeTerrariaHttp Http { get; }

    public FakeModuleExternalHandoff Handoff { get; }

    public FakeModuleSelectedFileAccess SelectedFiles { get; }

    public TestProcessQuery Processes =>
        (TestProcessQuery)Host.Services.Find<IProcessQuery>()!;

    public FakeTerrariaExternalPlays Plays { get; private set; } = null!;

    /// <summary>The game contribution as the platform's content surface sees it.</summary>
    public IContentGame Content => (IContentGame)Host.Games.Single();

    /// <summary>The same contribution's consented apply capability.</summary>
    public IContentApply ContentApply => (IContentApply)Host.Games.Single();

    public string WorkshopContent =>
        Path.Combine(SteamRoot, "steamapps", "workshop", "content", "1281930");

    public static async Task<TerrariaModuleFixture> StartAsync(
        bool withSteam = true,
        bool appsInstalled = true,
        bool bootstrapReady = false,
        bool catalogAvailable = true,
        string? tmodLoaderBetaKey = null,
        IGameLaunchGate? launchGate = null)
    {
        var root = Path.Combine(
            Path.GetTempPath(), "re-terraria-module-tests", Guid.NewGuid().ToString("n"));
        var paths = new ProductPaths(
            Path.Combine(root, "data"),
            Path.Combine(root, "config"),
            Path.Combine(root, "cache"),
            Path.Combine(root, "run"));
        // The module accepts a host-provided layout, so no test reads or writes the real user's
        // ~/.local/share/Terraria directory.
        var layout = TerrariaLayout.FromDataRoot(Path.Combine(root, "save"));
        var services = new ModuleServices();
        services.Provide(paths);
        services.Provide(layout);
        services.Provide(new KernelWorkspace(Path.Combine(root, "kernel")));

        var http = new FakeTerrariaHttp(catalogAvailable);
        services.Provide(http.CreateClient());
        var handoff = new FakeModuleExternalHandoff();
        services.Provide<IExternalHandoff>(handoff);
        var selectedFiles = new FakeModuleSelectedFileAccess();
        services.Provide<ISelectedFileAccess>(selectedFiles);
        var plays = new FakeTerrariaExternalPlays();
        services.Provide<IExternalPlaySessions>(plays);
        if (launchGate is not null)
            services.Provide<IGameLaunchGate>(launchGate);

        var steamRoot = Path.Combine(root, "steam");
        if (withSteam)
            WriteSteamClient(steamRoot, appsInstalled, bootstrapReady, tmodLoaderBetaKey);

        var configuration = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["RL_STEAM_ROOT"] = withSteam
                ? steamRoot
                : Path.Combine(root, "absent-steam"),
            ["RL_TERRARIA_DATA"] = layout.DataRoot,
        };
        var fixture = new TerrariaModuleFixture(
            root, paths, layout, steamRoot, http, handoff, selectedFiles)
        {
            Plays = plays,
        };
        fixture.Host = await ModuleTestHost.StartAsync(
            new TerrariaModule(),
            new ModuleTestHostOptions
            {
                Services = services,
                Configuration = configuration,
                Settings = SettingNames,
                // The machine surface keeps the run headless and turns prompt availability into an
                // explicit fact instead of a terminal dependency.
                MachineReadable = true,
            });
        return fixture;
    }

    /// <summary>Runs one command line and requires it to succeed.</summary>
    public async Task<ModuleRun> Ok(params string[] args)
    {
        var run = await Host.RunAsync(args);
        run.Succeeded.Should().BeTrue(
            $"command '{string.Join(' ', args)}' failed: {run.StandardOutput}{run.StandardError}");
        return run;
    }

    /// <summary>Runs one command line and requires it to fail.</summary>
    public async Task<ModuleRun> Fails(params string[] args)
    {
        var run = await Host.RunAsync(args);
        run.Succeeded.Should().BeFalse(
            $"command '{string.Join(' ', args)}' unexpectedly succeeded: {run.StandardOutput}");
        return run;
    }

    /// <summary>Creates a minimal Well-formed Workshop item under the fake library.</summary>
    public string WriteWorkshopMod(
        ulong id,
        string name,
        string version = "1.0.0",
        string tModLoaderVersion = "2026.6.3.4")
    {
        var directory = Path.Combine(WorkshopContent, id.ToString(), version);
        Directory.CreateDirectory(directory);
        var file = Path.Combine(directory, name + ".tmod");
        File.WriteAllBytes(file, TmodBytes(name, version, tModLoaderVersion));
        return file;
    }

    /// <summary>Creates a local (non-Workshop) mod under the tModLoader save root.</summary>
    public string WriteLocalMod(
        string name,
        string version = "1.0.0",
        string tModLoaderVersion = "2026.6.3.4")
    {
        Directory.CreateDirectory(Layout.Mods);
        var file = Path.Combine(Layout.Mods, name + ".tmod");
        File.WriteAllBytes(file, TmodBytes(name, version, tModLoaderVersion));
        return file;
    }

    /// <summary>Writes one of the four logs tModLoader keeps under the install directory.</summary>
    public string WriteLog(string fileName, string text)
    {
        var install = Path.Combine(SteamRoot, "steamapps", "common", "tModLoader");
        var logs = Directory.CreateDirectory(Path.Combine(install, "tModLoader-Logs"));
        var path = Path.Combine(logs.FullName, fileName);
        File.WriteAllText(path, text);
        return path;
    }

    /// <summary>Writes the exact enabled.json bytes tModLoader reads.</summary>
    public void WriteEnabled(params string[] names)
    {
        Directory.CreateDirectory(Layout.Mods);
        File.WriteAllBytes(Layout.EnabledFile, TerrariaEnabledFile.Render(names));
    }

    public static System.Text.Json.JsonElement Payload(string output)
    {
        using var document = System.Text.Json.JsonDocument.Parse(output.Trim());
        return document.RootElement.GetProperty("data").Clone();
    }

    public static System.Text.Json.JsonElement Error(string output)
    {
        using var document = System.Text.Json.JsonDocument.Parse(output.Trim());
        return document.RootElement.GetProperty("diagnostics").EnumerateArray()
            .FirstOrDefault(diagnostic =>
                diagnostic.TryGetProperty("severity", out var severity)
                && string.Equals(severity.GetString(), "Error", StringComparison.Ordinal))
            .Clone();
    }

    public async ValueTask DisposeAsync()
    {
        await Host.DisposeAsync();
        try
        {
            if (Directory.Exists(_root))
                Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private static byte[] TmodBytes(string name, string version, string tModLoaderVersion)
    {
        using var stream = new MemoryStream();
        using (var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true))
        {
            // The real layout: magic, 7-bit length-prefixed build version, hash/signature/length,
            // then the 7-bit length-prefixed internal name and mod version.
            writer.Write("TMOD"u8);
            writer.Write(tModLoaderVersion);
            writer.Write(new byte[20 + 256 + 4]);
            writer.Write(name);
            writer.Write(version);
        }
        return stream.ToArray();
    }

    private static void WriteSteamClient(
        string root,
        bool appsInstalled,
        bool bootstrapReady,
        string? tmodLoaderBetaKey)
    {
        var steamApps = Directory.CreateDirectory(Path.Combine(root, "steamapps")).FullName;
        var wrapper = Path.Combine(root, OperatingSystem.IsWindows() ? "steam.exe" : "steam.sh");
        File.WriteAllText(wrapper, OperatingSystem.IsWindows() ? string.Empty : "#!/bin/sh\nexit 0\n");
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(
                wrapper,
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
                | UnixFileMode.GroupRead | UnixFileMode.GroupExecute
                | UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
        }

        // A second library proves discovery reports every root, not just the primary one.
        var extra = Path.Combine(root, "extra-library");
        Directory.CreateDirectory(Path.Combine(extra, "steamapps"));
        File.WriteAllText(
            Path.Combine(steamApps, "libraryfolders.vdf"),
            "\"libraryfolders\"\n{\n"
            + "\t\"1\"\n\t{\n"
            + "\t\t\"path\"\t\t\"" + extra.Replace("\\", "\\\\", StringComparison.Ordinal) + "\"\n"
            + "\t}\n}\n");

        if (!appsInstalled)
            return;

        WriteManifest(steamApps, 105600, "Terraria", "Terraria");
        var tmodLoader = WriteManifest(
            steamApps, 1281930, "tModLoader", "tModLoader", tmodLoaderBetaKey);
        if (!bootstrapReady)
            return;

        Directory.CreateDirectory(Path.Combine(tmodLoader, "dotnet"));
        var logs = Directory.CreateDirectory(Path.Combine(tmodLoader, "tModLoader-Logs"));
        File.WriteAllText(Path.Combine(logs.FullName, "client.log"), "started");
    }

    private static string WriteManifest(
        string steamApps,
        uint appId,
        string name,
        string installDir,
        string? betaKey = null)
    {
        var install = Directory.CreateDirectory(
            Path.Combine(steamApps, "common", installDir)).FullName;
        var userConfig = betaKey is null
            ? string.Empty
            : "\t\"UserConfig\"\n\t{\n"
                + "\t\t\"BetaKey\"\t\t\"" + betaKey + "\"\n"
                + "\t}\n";
        File.WriteAllText(
            Path.Combine(steamApps, $"appmanifest_{appId}.acf"),
            "\"AppState\"\n{\n"
            + "\t\"appid\"\t\t\"" + appId + "\"\n"
            + "\t\"name\"\t\t\"" + name + "\"\n"
            + "\t\"installdir\"\t\t\"" + installDir + "\"\n"
            + "\t\"StateFlags\"\t\t\"4\"\n"
            + "\t\"buildid\"\t\t\"999\"\n"
            + "\t\"LastUpdated\"\t\t\"1700000000\"\n"
            + userConfig
            + "}\n");
        return install;
    }
}

/// <summary>The public tModLoader catalog's HTTP surface, canned. A test that asserts consent
/// refuses before a request reads <see cref="Requests"/>.</summary>
internal sealed class FakeTerrariaHttp(bool allowNetwork) : HttpMessageHandler
{
    private int _requests;

    public bool AllowNetwork { get; set; } = allowNetwork;

    public int Requests => _requests;

    public IReadOnlyList<string> Paths { get; private set; } = [];

    public HttpStatusCode ListStatus { get; set; } = HttpStatusCode.OK;

    public string ListJson { get; set; } =
        """
        [
          {
            "mod_id": 2562953970,
            "internal_name": "CalamityMod",
            "display_name": "Calamity Mod",
            "mod_references": "CalamityModMusic",
            "versions": [
              { "mod_version": "2026.6.3.4", "tmodloader_version": "2.0.3" }
            ]
          },
          {
            "mod_id": 2562953971,
            "internal_name": "CalamityModMusic",
            "display_name": "Calamity Mod Music",
            "mod_references": "",
            "versions": [
              { "mod_version": "2026.6.3.4", "tmodloader_version": "2.0.3" }
            ]
          }
        ]
        """;

    public HttpClient CreateClient() => new(this);

    protected override Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        _requests++;
        var paths = Paths.ToList();
        paths.Add(request.RequestUri!.AbsoluteUri);
        Paths = paths;
        if (!AllowNetwork)
            throw new HttpRequestException("The test forbids network access.");
        var path = request.RequestUri!.AbsolutePath;
        if (path.EndsWith("/list", StringComparison.Ordinal))
        {
            return Task.FromResult(new HttpResponseMessage(ListStatus)
            {
                Content = new StringContent(ListJson, Encoding.UTF8, "application/json"),
            });
        }
        if (path.Contains("/mod/", StringComparison.Ordinal))
        {
            return Task.FromResult(ModResponse(path[(path.LastIndexOf("/mod/", StringComparison.Ordinal) + 5)..]));
        }
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
    }

    private HttpResponseMessage ModResponse(string key)
    {
        using var document = JsonDocument.Parse(ListJson);
        foreach (var item in document.RootElement.EnumerateArray())
        {
            if (string.Equals(
                    item.GetProperty("mod_id").ToString(),
                    key,
                    StringComparison.Ordinal)
                || string.Equals(
                    item.GetProperty("internal_name").GetString(),
                    key,
                    StringComparison.Ordinal))
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(
                        item.GetRawText(), Encoding.UTF8, "application/json"),
                };
            }
        }

        return new HttpResponseMessage(HttpStatusCode.NotFound);
    }
}


/// <summary>Records external play watches a Terra handoff starts without touching real sessions.</summary>
internal sealed class FakeTerrariaExternalPlays : IExternalPlaySessions
{
    public List<ExternalPlayWatch> Started { get; } = [];

    public Task<PlaySession> BeginAsync(
        ExternalPlayWatch watch,
        CancellationToken ct = default)
    {
        Started.Add(watch);
        var start = watch.Start;
        return Task.FromResult(new PlaySession(
            start.SessionId ?? Guid.NewGuid().ToString("n"),
            start.GameId,
            start.GameName,
            start.InstanceId,
            start.InstanceName,
            start.AccountId,
            start.Version,
            start.Loader,
            start.Source,
            start.Tracking,
            PlaySessionStates.Running,
            start.StartedAt ?? DateTimeOffset.UtcNow,
            null,
            0,
            start.ProcessId,
            start.ProcessStartedAt,
            null,
            null,
            null));
    }

    public Task<bool> StopAsync(string sessionId, CancellationToken ct = default) =>
        Task.FromResult(false);
}


/// <summary>Captures external handoff requests made through the real module host without
/// starting Steam or opening a URI.</summary>
internal sealed class FakeModuleExternalHandoff : IExternalHandoff
{
    public List<ExternalHandoffRequest> Requests { get; } = [];

    public bool Accept { get; set; } = true;

    public Task<ExternalHandoffResult> HandoffAsync(
        ExternalHandoffRequest request,
        CancellationToken ct = default)
    {
        Requests.Add(request);
        return Task.FromResult(Accept
            ? new ExternalHandoffResult(true, ProcessId: 1234)
            : new ExternalHandoffResult(false, "external.start-failed", "Steam did not start."));
    }
}

/// <summary>In-process selected-file staging over a test machine. Mirrors the host contract:
/// the source is copied into a private staged file under the requested writable root, and the
/// exported file is published at the selected destination.</summary>
internal sealed class FakeModuleSelectedFileAccess : ISelectedFileAccess
{
    public List<SelectedFileStageRequest> Stages { get; } = [];

    public List<SelectedFileExportRequest> Exports { get; } = [];

    public Task<StagedSelectedFile> StageInputAsync(
        SelectedFileStageRequest request,
        CancellationToken ct = default)
    {
        Stages.Add(request);
        Directory.CreateDirectory(request.DestinationRoot);
        var source = Path.GetFullPath(request.SourcePath);
        var destinationRoot = Path.GetFullPath(request.DestinationRoot);
        var staged = Path.Combine(
            destinationRoot,
            ".selected-file-stage-" + Guid.NewGuid().ToString("N"));
        var bytes = File.ReadAllBytes(source);
        File.WriteAllBytes(staged, bytes);
        return Task.FromResult(new StagedSelectedFile(
            staged,
            bytes.Length,
            Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(bytes))));
    }

    public Task<ExportedSelectedFile> ExportOutputAsync(
        SelectedFileExportRequest request,
        CancellationToken ct = default)
    {
        Exports.Add(request);
        var source = Path.GetFullPath(request.SourcePath);
        var destination = Path.GetFullPath(request.DestinationPath);
        if (!request.Replace && File.Exists(destination))
            throw new InvalidOperationException("The export destination already exists.");
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        var bytes = File.ReadAllBytes(source);
        File.WriteAllBytes(destination, bytes);
        return Task.FromResult(new ExportedSelectedFile(destination, bytes.Length));
    }
}
