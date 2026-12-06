using System.IO.Compression;
using System.Net;
using System.Text;
using Re.Eco.Valheim;
using Re.Module.Testing;
using Re.Module.Sdk;
using Re.Platform;
using Re.Platform.Local;
using Re.Steam;

namespace Re.Module.Valheim.Tests;

internal sealed class ModuleFixture : IAsyncDisposable
{
    private readonly string _root;

    private ModuleFixture(
        string root,
        ModuleTestHost host,
        string gameDirectory,
        FakeHttpHandler handler)
    {
        _root = root;
        Host = host;
        GameDirectory = gameDirectory;
        Handler = handler;
    }

    public ModuleTestHost Host { get; }

    public FakeHttpHandler Handler { get; }

    public string GameDirectory { get; }

    public string Data => Path.Combine(_root, "data", "rook");

    public static async Task<ModuleFixture> StartAsync(
        bool withSteam = true,
        bool allowNetwork = true,
        bool withRunningGame = false)
    {
        var root = Path.Combine(
            Path.GetTempPath(), "re-valheim-module-tests", Guid.NewGuid().ToString("n"));
        var data = Path.Combine(root, "data");
        var config = Path.Combine(root, "config");
        var cache = Path.Combine(root, "cache");
        Directory.CreateDirectory(data);
        Directory.CreateDirectory(config);
        Directory.CreateDirectory(cache);
        var game = Path.Combine(root, "steam", "steamapps", "common", "Valheim");
        var steamRoot = Path.Combine(root, "steam");
        string? rootSetting = null;
        if (withSteam)
        {
            Directory.CreateDirectory(game);
            File.WriteAllText(Path.Combine(game, ValheimSteam.LinuxExecutable), "game");
            FakeSteamRoot(steamRoot, game);
            rootSetting = steamRoot;
        }
        var services = new ModuleServices();
        services.Provide(new ProductPaths(data, config, cache));
        var handler = new FakeHttpHandler(allowNetwork);
        services.Provide(new HttpClient(handler));
        if (withRunningGame)
        {
            services.Provide<IProcessQuery>(
                new TestProcessQuery().Set("valheim", 4321).Set("Valheim", 4321));
        }
        else
        {
            services.Provide<IProcessQuery>(new TestProcessQuery());
        }
        var configuration = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["RL_STEAM_ROOT"] = rootSetting ?? Path.Combine(root, "absent-steam-root"),
        };
        var host = await ModuleTestHost.StartAsync(
            new ValheimModule(),
            new ModuleTestHostOptions
            {
                Services = services,
                Configuration = configuration,
                Settings = ["RL_STEAM_ROOT", "RELIB_STEAM_ROOT"],
            });
        return new ModuleFixture(root, host, game, handler);
    }

    public string ProfilePath(string name = ValheimProfileNames.DefaultName) =>
        Path.Combine(Data, "valheim", "profiles", name);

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
    }

    private static void FakeSteamRoot(string root, string game)
    {
        var steamApps = Path.Combine(root, "steamapps");
        Directory.CreateDirectory(steamApps);
        File.WriteAllText(Path.Combine(root, "steam.sh"), "#!/bin/sh\n");
        File.WriteAllText(
            Path.Combine(steamApps, "appmanifest_892970.acf"),
            "\"AppState\"\n{\n"
            + "\t\"appid\"\t\t\"892970\"\n"
            + "\t\"name\"\t\t\"Valheim\"\n"
            + "\t\"installdir\"\t\t\"" + Path.GetFileName(game) + "\"\n"
            + "\t\"StateFlags\"\t\t\"4\"\n"
            + "\t\"buildid\"\t\t\"999\"\n"
            + "}\n");
    }
}

internal sealed class FakeHttpHandler(bool allowNetwork) : HttpMessageHandler
{
    public int Requests { get; private set; }

    /// <summary>Package bytes served under one CDN path; a test can replace a pack.</summary>
    public IDictionary<string, byte[]> Cdn { get; } = new Dictionary<string, byte[]>(
        StringComparer.Ordinal)
    {
        ["/loader.zip"] = TestZips.LoaderPack(),
        ["/jotunn.zip"] = TestZips.Mod(("plugins/Jotunn.dll", "jotunn")),
        ["/configmanager.zip"] = TestZips.Mod(
            ("BepInEx_ConfigurationManager.dll", "config manager")),
    };

    /// <summary>Request-path fragments that answer 404, so a test can script a download failure.</summary>
    public ISet<string> Failures { get; } = new HashSet<string>(StringComparer.Ordinal);

    protected override Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        Requests++;
        if (!allowNetwork)
            throw new InvalidOperationException("The test must not use the network.");
        var uri = request.RequestUri!;
        if (Failures.Any(fragment => uri.AbsolutePath.Contains(
                fragment, StringComparison.Ordinal)))
        {
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        }
        if (uri.Host == "cdn.test")
        {
            var bytes = Cdn.TryGetValue(uri.AbsolutePath, out var served) ? served : [];
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(bytes),
            });
        }
        var path = uri.AbsolutePath;
        if (path.EndsWith("/api/cyberstorm/listing/valheim/", StringComparison.Ordinal))
        {
            var results = uri.Query.Contains("Jotunn", StringComparison.OrdinalIgnoreCase)
                ? """
                  [{"namespace":"Jotunn","name":"Jotunn","description":"Jotunn library",
                    "download_count":10,"last_updated":"2026-01-01T00:00:00Z",
                    "is_deprecated":false,"icon_url":null}]
                  """
                : "[]";
            return Task.FromResult(FakeHttpHandler.Json(
                $$"""{"count":1,"results":{{results}}}"""));
        }
        if (path.Contains("/api/experimental/package/denikson/BepInExPack_Valheim/",
                StringComparison.Ordinal))
        {
            return Task.FromResult(FakeHttpHandler.Json(
                """
                {"latest":{"namespace":"denikson","name":"BepInExPack_Valheim",
                 "version_number":"5.4.2360","description":"pack",
                 "download_url":"https://cdn.test/loader.zip","dependencies":[]}}
                """));
        }
        if (path.Contains("/api/experimental/package/Jotunn/Jotunn/", StringComparison.Ordinal))
        {
            return Task.FromResult(FakeHttpHandler.Json(
                """
                {"latest":{"namespace":"Jotunn","name":"Jotunn",
                 "version_number":"2.30.3","description":"library",
                 "download_url":"https://cdn.test/jotunn.zip",
                 "dependencies":["denikson-BepInExPack_Valheim-5.4.2333"]}}
                """));
        }
        if (path.Contains("/api/experimental/package/BepInEx_ConfigurationManager/",
                StringComparison.Ordinal))
        {
            return Task.FromResult(FakeHttpHandler.Json(
                """
                {"latest":{"namespace":"BepInEx","name":"BepInEx_ConfigurationManager",
                 "version_number":"1.0.0","description":"config manager",
                 "download_url":"https://cdn.test/configmanager.zip","dependencies":[]}}
                """));
        }
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
    }

    public static HttpResponseMessage Json(string json) =>
        new(HttpStatusCode.OK)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json"),
        };
}

internal static class TestZips
{
    public static byte[] LoaderPack() =>
        Mod(
            ("BepInExPack_Valheim/doorstop_config.ini", "[General]"),
            ("BepInExPack_Valheim/start_game_bepinex.sh", "#!/bin/sh\nexit 0"),
            ("BepInExPack_Valheim/start_server_bepinex.sh", "#!/bin/sh\nexit 0"),
            ("BepInExPack_Valheim/winhttp.dll", "proxy"),
            ("BepInExPack_Valheim/BepInEx/config/BepInEx.cfg", "[Logging]"),
            ("BepInExPack_Valheim/BepInEx/core/BepInEx.Preloader.dll", "preloader"),
            ("BepInExPack_Valheim/BepInEx/core/BepInEx.dll", "core"),
            ("BepInExPack_Valheim/doorstop_libs/libdoorstop_x64.so", "doorstop"),
            ("README.md", "docs"));

    public static byte[] Mod(params (string Path, string? Content)[] entries)
    {
        using var stream = new MemoryStream();
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (path, content) in entries)
            {
                var entry = archive.CreateEntry(path);
                if (content is null)
                    continue;
                using var writer = new StreamWriter(entry.Open(), Encoding.UTF8);
                writer.Write(content);
            }
        }
        return stream.ToArray();
    }
}
