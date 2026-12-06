using System.Diagnostics;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using Re.GameKit;
using Re.Platform;

namespace Re.Eco.Sunrise;

/// <summary>Progress of the public-file preparation pipeline.</summary>
public sealed record SunrisePrepareProgress(string Message, double Fraction);

/// <summary>Prepared resources for one installed build.</summary>
public sealed record SunrisePrepareResult(
    string Version,
    string Minecraft,
    string ResourcesDirectory);

/// <summary>Builds Sunrise's resources from Mojang's public version JSON, jars, libraries and asset
/// objects, then runs the `sunrise-prepare` tool shipped in the game archive. Sunrise's launcher is
/// not involved.</summary>
public sealed class SunrisePreparation
{
    private const string Piston = "https://piston-meta.mojang.com";
    private const string Objects = "https://piston-data.mojang.com/v1/objects";
    private const string Resources = "https://resources.download.minecraft.net";

    private readonly SunriseLayout _layout;
    private readonly HttpClient _http;
    private readonly ContentFetcher _content;
    private readonly JavaDiscovery _java;

    /// <summary>Creates preparation over the launcher's Sunrise layout, HTTP client, host
    /// environment and Java runtime probe.</summary>
    public SunrisePreparation(
        SunriseLayout layout,
        HttpClient http,
        IPlatformEnvironment environment,
        IJavaRuntimeProbe probe)
        : this(layout, http, JavaDiscovery.ForLayout(layout, environment, probe))
    {
    }

    /// <summary>Creates preparation over explicit Java sources; tests pass fake install roots.</summary>
    internal SunrisePreparation(SunriseLayout layout, HttpClient http, JavaDiscovery java)
    {
        _layout = layout;
        _http = http;
        _content = new ContentFetcher(http);
        _java = java;
    }

    /// <summary>Installs the pinned Java, downloads the pinned public Minecraft files and prepares
    /// the build's resources with the archive's own prepare tool.</summary>
    public async Task<SunrisePrepareResult> PrepareAsync(
        string tag,
        string? javaHome,
        IProgress<SunrisePrepareProgress>? progress,
        CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tag);
        var versionDir = Path.Combine(_layout.Versions, tag);
        if (!File.Exists(Path.Combine(versionDir, ".installed")))
            throw new SunriseGameException(
                $"Sunrise {tag} is not installed. Run: rl sunrise install "
                + "--allow-network --allow-write");

        var (minecraft, javaMajor) = SunriseInstaller.ReadLock(versionDir);
        var cache = Path.Combine(_layout.Cache, "minecraft", minecraft);
        Directory.CreateDirectory(cache);
        var versionJsonPath = Path.Combine(cache, $"version-{minecraft}.json");
        var versionJson = await DownloadVersionJsonAsync(
            versionDir, minecraft, versionJsonPath, progress, ct).ConfigureAwait(false);

        var client = Path.Combine(cache, "client.jar");
        var server = Path.Combine(cache, "server.jar");
        await DownloadAsync(
            versionJson.GetProperty("downloads").GetProperty("client").GetProperty("url").GetString()!,
            client,
            versionJson.GetProperty("downloads").GetProperty("client").GetProperty("sha1").GetString()!,
            progress, "client jar", 0.04, 0.12, ct).ConfigureAwait(false);
        await DownloadAsync(
            versionJson.GetProperty("downloads").GetProperty("server").GetProperty("url").GetString()!,
            server,
            versionJson.GetProperty("downloads").GetProperty("server").GetProperty("sha1").GetString()!,
            progress, "server jar", 0.12, 0.20, ct).ConfigureAwait(false);

        var libraries = Path.Combine(cache, "libraries");
        await DownloadLibrariesAsync(versionJson, libraries, progress, ct).ConfigureAwait(false);
        var assets = Path.Combine(cache, "assets");
        await DownloadAssetsAsync(versionJson, assets, progress, ct).ConfigureAwait(false);

        var java = await EnsureJavaAsync(javaMajor, javaHome, progress, ct).ConfigureAwait(false);
        var prepare = Path.Combine(
            versionDir,
            OperatingSystem.IsWindows() ? "sunrise-prepare.exe" : "sunrise-prepare");
        if (!File.Exists(prepare))
            throw new SunriseGameException(
                $"Sunrise {tag} has no sunrise-prepare tool. Reinstall it: rl sunrise install "
                + "--allow-network --allow-write");
        progress?.Report(new("Preparing Sunrise resources", 0.86));
        var output = await RunPrepareAsync(
            prepare, versionDir, versionJsonPath, client, server, libraries, assets, java,
            progress, ct).ConfigureAwait(false);
        var manifest = Path.Combine(versionDir, ".local", "sunrise-client", minecraft,
            "sunrise-resources.json");
        if (!File.Exists(manifest))
        {
            throw new SunriseGameException(
                "sunrise-prepare completed but wrote no resource manifest; nothing is playable. "
                + "See its output above for the missing Minecraft file.");
        }
        progress?.Report(new("Resources ready", 1.0));
        return new SunrisePrepareResult(tag, minecraft, output);
    }

    private async Task<JsonElement> DownloadVersionJsonAsync(
        string versionDir,
        string minecraft,
        string path,
        IProgress<SunrisePrepareProgress>? progress,
        CancellationToken ct)
    {
        var lockPath = Path.Combine(versionDir, "research-lock.json");
        using var lockDocument = JsonDocument.Parse(File.ReadAllText(lockPath));
        var accepted = lockDocument.RootElement.GetProperty("minecraft")
            .GetProperty("accepted_manifest_sha1")
            .EnumerateArray()
            .Select(item => item.GetString())
            .Where(item => !string.IsNullOrWhiteSpace(item))
            .Select(item => item!)
            .ToArray();

        if (File.Exists(path))
        {
            try
            {
                var text = await File.ReadAllTextAsync(path, ct).ConfigureAwait(false);
                var cachedHash = Sha1Text(text);
                if (accepted.Contains(cachedHash, StringComparer.OrdinalIgnoreCase))
                {
                    using var cached = JsonDocument.Parse(text);
                    return cached.RootElement.Clone();
                }
                File.Delete(path);
            }
            catch (JsonException)
            {
                File.Delete(path);
            }
        }

        foreach (var sha1 in accepted)
        {
            var url = $"{Piston}/v1/packages/{sha1}/{minecraft}.json";
            string text;
            try
            {
                text = await _http.GetStringAsync(url, ct).ConfigureAwait(false);
            }
            catch (HttpRequestException)
            {
                // A pinned manifest Mojang no longer serves is skipped in favour of another
                // accepted hash; the final error below explains the whole set.
                continue;
            }
            if (string.Equals(Sha1Text(text), sha1, StringComparison.OrdinalIgnoreCase))
            {
                await File.WriteAllTextAsync(path, text, ct).ConfigureAwait(false);
                progress?.Report(new($"Minecraft {minecraft} metadata ready", 0.03));
                using var document = JsonDocument.Parse(text);
                return document.RootElement.Clone();
            }
        }

        throw new SunriseGameException(
            $"Sunrise {minecraft} pins no version JSON Mojang still serves under an accepted "
            + "manifest hash. Reinstall Sunrise so its research-lock matches a public version.");
    }

    private async Task DownloadLibrariesAsync(
        JsonElement versionJson,
        string libraries,
        IProgress<SunrisePrepareProgress>? progress,
        CancellationToken ct)
    {
        var artifacts = versionJson.GetProperty("libraries")
            .EnumerateArray()
            .Select(item => item.TryGetProperty("downloads", out var downloads)
                && downloads.TryGetProperty("artifact", out var artifact)
                && artifact.TryGetProperty("url", out var url)
                && url.GetString() is { Length: > 0 } address
                    ? (Path: artifact.GetProperty("path").GetString()!,
                        Url: address,
                        Sha1: artifact.GetProperty("sha1").GetString()!)
                    : default)
            .Where(item => item.Path is not null)
            .ToArray();
        // Remote version-JSON input may not name a file outside the cache's libraries folder;
        // check every path before any parallel request starts.
        var paths = artifacts
            .Select(artifact => Within(libraries, artifact.Path, "Minecraft library path"))
            .ToArray();
        var done = 0;
        await Parallel.ForEachAsync(
            Enumerable.Range(0, artifacts.Length),
            new ParallelOptions { MaxDegreeOfParallelism = 8, CancellationToken = ct },
            async (index, token) =>
            {
                var artifact = artifacts[index];
                await DownloadAsync(
                    artifact.Url, paths[index], artifact.Sha1, null, "library",
                    0.20, 0.28, token).ConfigureAwait(false);
                var current = Interlocked.Increment(ref done);
                progress?.Report(new(
                    $"Libraries {current}/{artifacts.Length}",
                    0.20 + (0.08 * current / Math.Max(1, artifacts.Length))));
            }).ConfigureAwait(false);
    }

    private async Task DownloadAssetsAsync(
        JsonElement versionJson,
        string assets,
        IProgress<SunrisePrepareProgress>? progress,
        CancellationToken ct)
    {
        var index = versionJson.GetProperty("assetIndex");
        var id = index.GetProperty("id").GetString()!;
        var indexPath = Path.Combine(assets, "indexes", $"{id}.json");
        await DownloadAsync(
            index.GetProperty("url").GetString()!, indexPath,
            index.GetProperty("sha1").GetString()!, progress, "asset index", 0.28, 0.30, ct)
            .ConfigureAwait(false);

        using var document = JsonDocument.Parse(await File.ReadAllTextAsync(indexPath, ct)
            .ConfigureAwait(false));
        var objects = document.RootElement.GetProperty("objects")
            .EnumerateObject()
            .Select(item => (
                Hash: item.Value.GetProperty("hash").GetString()!,
                Size: item.Value.TryGetProperty("size", out var size) ? size.GetInt64() : 0))
            .GroupBy(item => item.Hash, StringComparer.Ordinal)
            .Select(group => group.First())
            .ToArray();
        // The object hash is remote input and becomes two path segments; keep every file below
        // the assets folder before any parallel request starts.
        var paths = objects
            .Select(item => Within(
                assets, $"objects/{item.Hash[..2]}/{item.Hash}", "Minecraft asset path"))
            .ToArray();
        var done = 0;
        await Parallel.ForEachAsync(
            Enumerable.Range(0, objects.Length),
            new ParallelOptions { MaxDegreeOfParallelism = 16, CancellationToken = ct },
            async (index, token) =>
            {
                var item = objects[index];
                var prefix = item.Hash[..2];
                await DownloadAsync(
                    $"{Resources}/{prefix}/{item.Hash}", paths[index], item.Hash, null, "asset",
                    0.30, 0.84, token).ConfigureAwait(false);
                var current = Interlocked.Increment(ref done);
                if (current % 64 == 0 || current == objects.Length)
                {
                    progress?.Report(new(
                        $"Assets {current}/{objects.Length}",
                        0.30 + (0.54 * current / Math.Max(1, objects.Length))));
                }
            }).ConfigureAwait(false);
    }

    private static string Within(string root, string relative, string subject)
    {
        try
        {
            return PathSafety.CombineWithin(root, relative);
        }
        catch (PathSafetyException exception)
        {
            throw new SunriseGameException(
                $"{subject} '{relative}' is not safe: {exception.Message}");
        }
    }

    private async Task<string> EnsureJavaAsync(
        int required,
        string? requested,
        IProgress<SunrisePrepareProgress>? progress,
        CancellationToken ct)
    {
        if (!string.IsNullOrWhiteSpace(requested))
        {
            var home = JavaRuntime.Home(requested);
            var probe = await _java.ProbeAsync(home, ct).ConfigureAwait(false);
            if (probe.Major is { } major && major >= required)
                return home;
            throw new SunriseGameException(DescribeJavaFailure(
                $"Java at '{requested}'", probe, required));
        }

        if (await _java.FindAsync(required, ct).ConfigureAwait(false) is { } found)
            return found.Home;

        progress?.Report(new($"Downloading Java {required}", 0.85));
        return await DownloadJavaAsync(required, progress, ct).ConfigureAwait(false);
    }

    private static string DescribeJavaFailure(string subject, JavaProbe probe, int required) =>
        probe.Failure switch
        {
            JavaProbeFailure.Missing =>
                $"{subject} has no bin/java. Pass --java-home to a JDK {required} or newer.",
            _ => $"{subject} is not version {required} or newer. Pass --java-home to a "
                + "JDK that Sunrise's research-lock names.",
        };

    internal async Task<string> DownloadJavaAsync(
        int required,
        IProgress<SunrisePrepareProgress>? progress,
        CancellationToken ct)
    {
        var (os, architecture) = AdoptiumPlatform.Current();
        var api = $"https://api.adoptium.net/v3/assets/latest/{required}/hotspot"
            + $"?architecture={architecture}&image_type=jdk&os={os}&vendor=eclipse";
        using var document = await _http.GetFromJsonAsync<JsonDocument>(api, ct).ConfigureAwait(false)
            ?? throw new SunriseGameException("Adoptium returned no Java asset.");
        if (document.RootElement.ValueKind != JsonValueKind.Array)
            throw new SunriseGameException("Adoptium's Java listing is not an array.");
        var first = document.RootElement.EnumerateArray().FirstOrDefault();
        if (first.ValueKind != JsonValueKind.Object)
            throw new SunriseGameException("Adoptium has no Java build for this platform.");
        var package = first.GetProperty("binary").GetProperty("package");
        var url = package.GetProperty("link").GetString()!;
        var checksum = package.GetProperty("checksum").GetString()!;
        var extension = url.EndsWith(".zip", StringComparison.Ordinal) ? ".zip" : ".tar.gz";
        var archive = Path.Combine(_layout.Runtime, $".java-{Guid.NewGuid():n}{extension}");
        Directory.CreateDirectory(_layout.Runtime);
        var target = Path.Combine(_layout.Runtime, $"java-{required}");
        var temporary = Path.Combine(_layout.Runtime, $".java-{Guid.NewGuid():n}");
        try
        {
            // Adoptium's package checksum is SHA-256, unlike Mojang's SHA-1 artifact currency.
            await DownloadAsync(
                url, archive, checksum, progress, "Java runtime", 0.85, 0.94, ct, "sha256")
                .ConfigureAwait(false);
            Directory.CreateDirectory(temporary);
            Archives.Extract(archive, temporary);
            if (Directory.Exists(target))
                Directory.Delete(target, recursive: true);
            var top = Directory.EnumerateFileSystemEntries(temporary).ToArray();
            if (top.Length == 1 && Directory.Exists(top[0]))
                Directory.Move(top[0], target);
            else
                Directory.Move(temporary, target);
            progress?.Report(new($"Java {required} ready", 0.95));
            return JavaRuntime.Home(Path.Combine(target, "bin", JavaRuntime.ExecutableName));
        }
        finally
        {
            File.Delete(archive);
            if (Directory.Exists(temporary))
                Directory.Delete(temporary, recursive: true);
        }
    }

    private async Task<string> RunPrepareAsync(
        string prepare,
        string versionDir,
        string versionJson,
        string client,
        string server,
        string libraries,
        string assets,
        string java,
        IProgress<SunrisePrepareProgress>? progress,
        CancellationToken ct)
    {
        var info = new ProcessStartInfo(prepare)
        {
            WorkingDirectory = versionDir,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        foreach (var argument in new[]
        {
            "--prepare",
            "--server-jar", server,
            "--version-json", versionJson,
            "--client-jar", client,
            "--libraries-dir", libraries,
            "--assets-dir", assets,
            "--java-home", java,
            "--root", versionDir,
            "--complete",
            "--progress", "json",
        })
        {
            info.ArgumentList.Add(argument);
        }

        using var process = Process.Start(info)
            ?? throw new SunriseGameException("sunrise-prepare could not be started.");
        var errors = new System.Text.StringBuilder();
        var stderr = Task.Run(async () =>
        {
            while (await process.StandardError.ReadLineAsync(ct).ConfigureAwait(false) is { } line)
            {
                if (errors.Length < 8000)
                    errors.AppendLine(line);
            }
        }, ct);
        try
        {
            while (await process.StandardOutput.ReadLineAsync(ct).ConfigureAwait(false) is { } line)
            {
                try
                {
                    using var progressLine = JsonDocument.Parse(line);
                    var root = progressLine.RootElement;
                    if (root.TryGetProperty("message", out var message)
                        && message.GetString() is { Length: > 0 } said)
                    {
                        progress?.Report(new(said, 0.86));
                    }
                    else if (root.TryGetProperty("fraction", out var fraction))
                    {
                        progress?.Report(new(
                            "Preparing Sunrise resources",
                            0.86 + (0.14 * fraction.GetDouble())));
                    }
                    else if (root.TryGetProperty("error", out var error))
                    {
                        errors.AppendLine(error.GetString());
                    }
                }
                catch (JsonException)
                {
                    // A tool that writes a plain line still says something useful to a human.
                    if (line.Length > 0)
                        progress?.Report(new(line, 0.86));
                }
            }
            await process.WaitForExitAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // A cancelled preparation must not leave sunrise-prepare (or its Java child) running.
            TryKill(process);
            try
            {
                await stderr.ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is OperationCanceledException
                or IOException or ObjectDisposedException)
            {
            }
            throw;
        }
        await stderr.ConfigureAwait(false);
        if (process.ExitCode != 0)
        {
            var detail = errors.ToString().Trim();
            throw new SunriseGameException(
                $"sunrise-prepare failed with exit {process.ExitCode}"
                + (detail.Length == 0 ? "." : $":\n{detail}"));
        }
        return Path.Combine(versionDir, ".local", "sunrise-client",
            SunriseInstaller.ReadLock(versionDir).Minecraft);
    }

    private static void TryKill(Process process)
    {
        try
        {
            if (!process.HasExited)
                process.Kill(entireProcessTree: true);
        }
        catch (Exception exception) when (exception is InvalidOperationException
            or NotSupportedException or System.ComponentModel.Win32Exception or IOException)
        {
            // The process already exited or the platform refused the kill; the original
            // cancellation is still the result the caller must see.
        }
    }

    private async Task DownloadAsync(
        string url,
        string path,
        string expectedHash,
        IProgress<SunrisePrepareProgress>? progress,
        string label,
        double start,
        double end,
        CancellationToken ct,
        string algorithm = "sha1")
    {
        await _content.DownloadToAsync(
            new ContentRequest(
                new Uri(url),
                Path.GetDirectoryName(Path.GetFullPath(path))!,
                expectedHash,
                algorithm),
            path,
            new ProgressSink(progress, label, start, end),
            ct).ConfigureAwait(false);
        progress?.Report(new($"{label} ready", Math.Min(end, start + 0.01)));
    }

    private sealed class ProgressSink(
        IProgress<SunrisePrepareProgress>? progress,
        string label,
        double start,
        double end) : IProgress<ContentProgress>
    {
        public void Report(ContentProgress value)
        {
            if (value.Total is not > 0)
                return;
            var fraction = start + ((end - start) * value.Bytes / value.Total.Value);
            progress?.Report(new($"Downloading {label}", Math.Min(end, fraction)));
        }
    }

    private static string Label(string algorithm) => algorithm switch
    {
        "sha1" => "SHA-1",
        "sha256" => "SHA-256",
        _ => algorithm.ToUpperInvariant(),
    };

    private static string Sha1Text(string text)
    {
        var bytes = System.Text.Encoding.UTF8.GetBytes(text);
        return Convert.ToHexStringLower(SHA1.HashData(bytes));
    }
}
