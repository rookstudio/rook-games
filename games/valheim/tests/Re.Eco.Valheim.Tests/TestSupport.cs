using System.IO.Compression;
using System.Net;
using System.Text;
using Re.Kernel;
using Re.Module.Valheim;
using Re.Steam;

namespace Re.Eco.Valheim.Tests;

internal static class TestWrites
{
    /// <summary>The production kernel writer over a workspace beside the temporary launcher root.</summary>
    public static ValheimKernelProfileWriter Writer(ValheimLayout layout) =>
        new(layout, new KernelWorkspace(Path.Combine(layout.LauncherRoot, "kernel")));
}

internal sealed class TempTree : IDisposable
{
    public TempTree()
    {
        Root = Path.Combine(
            Path.GetTempPath(), "re-valheim-tests", Guid.NewGuid().ToString("n"));
        Directory.CreateDirectory(Root);
    }

    public string Root { get; }

    public string PathOf(params string[] parts) =>
        System.IO.Path.Combine([Root, .. parts]);

    public string Write(string relative, string content)
    {
        var path = System.IO.Path.Combine(Root, relative);
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
        return path;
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
    }
}

internal static class TestZips
{
    public static byte[] Create(params (string Path, string? Content)[] entries)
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

    public static byte[] CreateBytes(params (string Path, byte[] Content)[] entries)
    {
        using var stream = new MemoryStream();
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (path, content) in entries)
            {
                var entry = archive.CreateEntry(path);
                using var output = entry.Open();
                output.Write(content);
            }
        }
        return stream.ToArray();
    }

    public static byte[] Symlink(string path, string target)
    {
        using var stream = new MemoryStream();
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            var entry = archive.CreateEntry(path);
            entry.ExternalAttributes = (0xA1FF << 16);
            using var writer = new StreamWriter(entry.Open());
            writer.Write(target);
        }
        return stream.ToArray();
    }

    public static byte[] LoaderPack(string wrapper = "BepInExPack_Valheim")
    {
        return Create(
            ("README.md", "docs"),
            ("manifest.json", "{}"),
            ("icon.png", "png"),
            ($"{wrapper}/.doorstop_version", "4.4.0"),
            ($"{wrapper}/doorstop_config.ini", "[General]"),
            ($"{wrapper}/start_game_bepinex.sh", "#!/bin/sh\nexec \"$1/valheim.x86_64\""),
            ($"{wrapper}/start_server_bepinex.sh", "#!/bin/sh\nexit 0"),
            ($"{wrapper}/winhttp.dll", "proxy"),
            ($"{wrapper}/BepInEx/config/BepInEx.cfg", "[Logging]"),
            ($"{wrapper}/BepInEx/core/BepInEx.Preloader.dll", "preloader"),
            ($"{wrapper}/BepInEx/core/BepInEx.dll", "core"),
            ($"{wrapper}/doorstop_libs/libdoorstop_x64.so", "doorstop"));
    }
}

internal sealed class FakeSteam
{
    public static SteamEnvironment Create(
        string root,
        string installDirectory,
        string? executable = null,
        int stateFlags = 4)
    {
        var steamApps = Path.Combine(root, "steamapps");
        Directory.CreateDirectory(Path.Combine(steamApps, "common"));
        Directory.CreateDirectory(installDirectory);
        if (executable is not null)
            File.WriteAllText(Path.Combine(installDirectory, executable), "game");
        File.WriteAllText(
            Path.Combine(root, "steam.sh"),
            "#!/bin/sh\n");
        File.WriteAllText(
            Path.Combine(steamApps, "libraryfolders.vdf"),
            "\"libraryfolders\"\n{\n}\n");
        File.WriteAllText(
            Path.Combine(steamApps, "appmanifest_892970.acf"),
            "\"AppState\"\n{\n"
            + "\t\"appid\"\t\t\"892970\"\n"
            + "\t\"name\"\t\t\"Valheim\"\n"
            + "\t\"installdir\"\t\t\"" + Path.GetFileName(installDirectory) + "\"\n"
            + "\t\"StateFlags\"\t\t\"" + stateFlags + "\"\n"
            + "\t\"buildid\"\t\t\"12345\"\n"
            + "\t\"LastUpdated\"\t\t\"1700000000\"\n"
            + "}\n");
        return SteamEnvironment.Discover(
            [ValheimSteam.AppId],
            new SteamDiscoveryOptions(Root: root))!;
    }
}

internal sealed class FakeThunderstore : IThunderstoreClient
{
    private readonly Dictionary<string, ThunderstorePackageVersion> _versions =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, ThunderstorePackageVersion> _exact =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, byte[]> _downloads =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, IReadOnlyList<ThunderstorePackageSummary>> _searches =
        new(StringComparer.OrdinalIgnoreCase);

    public List<string> Downloads { get; } = [];

    public FakeThunderstore Add(
        string @namespace,
        string name,
        string version,
        byte[] zip,
        params string[] dependencies)
    {
        var download = $"https://cdn.test/{@namespace}/{name}/{version}.zip";
        var package = new ThunderstorePackageVersion(
            @namespace, name, version, $"{name} package", download, dependencies, null);
        _versions[ValheimSteam.Key(@namespace, name)] = package;
        _exact[$"{ValheimSteam.Key(@namespace, name)}@{version}"] = package;
        _downloads[download] = zip;
        return this;
    }

    public FakeThunderstore AddSearch(string query, params ThunderstorePackageSummary[] packages)
    {
        _searches[query] = packages;
        return this;
    }

    public Task<ThunderstoreSearchPage> SearchAsync(
        string query,
        int limit,
        CancellationToken ct)
    {
        var packages = _searches.TryGetValue(query, out var found) ? found : [];
        return Task.FromResult(new ThunderstoreSearchPage(packages.Take(limit).ToArray(), packages.Count));
    }

    public Task<ThunderstorePackageVersion> GetLatestAsync(
        string @namespace,
        string name,
        CancellationToken ct)
    {
        var key = ValheimSteam.Key(@namespace, name);
        return _versions.TryGetValue(key, out var version)
            ? Task.FromResult(version)
            : throw new ThunderstoreNotFoundException($"No {key}.");
    }

    public Task<ThunderstorePackageVersion> GetVersionAsync(
        string @namespace,
        string name,
        string version,
        CancellationToken ct)
    {
        var key = ValheimSteam.Key(@namespace, name);
        return _exact.TryGetValue($"{key}@{version}", out var found)
            ? Task.FromResult(found)
            : throw new ThunderstoreNotFoundException($"No {key}@{version}.");
    }

    public Task<byte[]> DownloadAsync(ThunderstorePackageVersion version, CancellationToken ct)
    {
        Downloads.Add(version.FullName);
        return _downloads.TryGetValue(version.DownloadUrl, out var bytes)
            ? Task.FromResult(bytes)
            : throw new ThunderstoreNotFoundException($"No bytes for {version.FullName}.");
    }
}

internal sealed class FakeHandler(
    Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
{
    public List<HttpRequestMessage> Requests { get; } = [];

    protected override Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        Requests.Add(request);
        return Task.FromResult(respond(request));
    }

    public static HttpResponseMessage Json(string json, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json"),
        };
}
