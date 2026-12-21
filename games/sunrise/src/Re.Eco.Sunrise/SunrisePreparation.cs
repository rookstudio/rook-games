using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using Re.GameKit;
using Re.Platform;
using Re.Vocab.Core;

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
    private const int MaxPrepareOutputChars = 64 * 1024;

    private readonly SunriseLayout _layout;
    private readonly HttpClient _http;
    private readonly ContentFetcher _content;
    private readonly IJavaRuntimeProbe _probe;
    private readonly JavaRuntimeProvisioner _java;
    private readonly IProcessSessions? _processes;

    /// <summary>Network prefixes a host declaration must allow for managed Java.</summary>
    public static IReadOnlyList<SourceDeclaration> Sources { get; } =
    [
        new(
            "net",
            JavaRuntimeProvisioner.AdoptiumApiPrefix,
            "Adoptium's catalog of Eclipse Temurin JDKs, when Sunrise preparation installs a "
            + "managed runtime"),
        new(
            "net",
            JavaRuntimeProvisioner.AdoptiumBinariesPrefix,
            "the Temurin JDK archive Adoptium publishes for the managed preparation runtime"),
    ];

    /// <summary>Creates preparation over the launcher's Sunrise layout, HTTP client, host
    /// environment and Java runtime probe. When <paramref name="processes"/> is supplied, the
    /// archive's prepare tool runs through the host-owned process-session seam instead of a
    /// direct <see cref="Process"/> start.</summary>
    public SunrisePreparation(
        SunriseLayout layout,
        HttpClient http,
        IPlatformEnvironment environment,
        IJavaRuntimeProbe probe,
        IProcessSessions? processes = null)
    {
        ArgumentNullException.ThrowIfNull(layout);
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(environment);
        ArgumentNullException.ThrowIfNull(probe);
        _layout = layout;
        _http = http;
        _content = new ContentFetcher(http);
        _probe = probe;
        _java = new JavaRuntimeProvisioner(http, probe, environment);
        _processes = processes;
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

    internal async Task<string> EnsureJavaAsync(
        int required,
        string? requested,
        IProgress<SunrisePrepareProgress>? progress,
        CancellationToken ct)
    {
        if (!string.IsNullOrWhiteSpace(requested))
            return await ValidateRequestedJavaAsync(requested, required, ct).ConfigureAwait(false);

        var request = JavaRequest(required);
        try
        {
            if (await _java.FindAsync(request, ct).ConfigureAwait(false) is { } found)
                return JavaHomes.Home(found.JavaExecutable);

            progress?.Report(new($"Downloading Java {required}", 0.85));
            var installed = await _java.InstallAsync(
                request,
                progress is null ? null : new JavaProgress(progress, required),
                ct).ConfigureAwait(false);
            return JavaHomes.Home(installed.JavaExecutable);
        }
        catch (JavaRuntimeException exception)
        {
            throw new SunriseGameException(exception.Message);
        }
    }

    private JavaRuntimeRequest JavaRequest(int required) => new(
        required,
        Vendor: "eclipse",
        ImageType: "jdk",
        Root: _layout.Runtime,
        AllowDownload: true,
        Sources);

    private async Task<string> ValidateRequestedJavaAsync(
        string requested,
        int required,
        CancellationToken ct)
    {
        if (_probe is IJavaHomeProbe hostHome)
        {
            var info = await hostHome.InspectHomeAsync(requested, required, ct).ConfigureAwait(false);
            if (info is { Exists: true, Compatible: true, Major: { } major }
                && major >= required
                && !string.IsNullOrWhiteSpace(info.Executable))
            {
                var bin = Path.GetDirectoryName(Path.GetFullPath(info.Executable));
                return Path.GetDirectoryName(bin) ?? Path.GetFullPath(requested);
            }
            if (info is not { Exists: true })
            {
                throw new SunriseGameException(
                    $"Java at '{requested}' has no bin/java. Pass --java-home to a JDK {required} "
                    + "or newer.");
            }
            throw new SunriseGameException(
                $"Java at '{requested}' is not version {required} or newer. Pass --java-home to a "
                + "JDK that Sunrise's research-lock names.");
        }

        var home = JavaHomes.Home(requested);
        if (!File.Exists(JavaHomes.Executable(home)))
        {
            throw new SunriseGameException(
                $"Java at '{requested}' has no bin/java. Pass --java-home to a JDK {required} "
                + "or newer.");
        }
        var found = await JavaHomes.InspectAsync(home, _probe, ct).ConfigureAwait(false);
        if (found is { } inspected && inspected.Major >= required)
            return inspected.Home;
        throw new SunriseGameException(
            $"Java at '{requested}' is not version {required} or newer. Pass --java-home to a "
            + "JDK that Sunrise's research-lock names.");
    }

    private sealed class JavaProgress(
        IProgress<SunrisePrepareProgress> progress,
        int required) : IProgress<JavaRuntimeProgress>
    {
        public void Report(JavaRuntimeProgress value)
        {
            switch (value.Stage)
            {
                case "query":
                    progress.Report(new("Downloading Java runtime", 0.85));
                    break;
                case "download":
                    progress.Report(new(
                        "Downloading Java runtime",
                        0.85 + (0.09 * Math.Clamp(value.Fraction ?? 0, 0, 1))));
                    break;
                case "extract":
                    progress.Report(new("Extracting Java runtime", 0.94));
                    break;
                case "verify":
                case "done":
                case "cached":
                    progress.Report(new($"Java {required} ready", 0.95));
                    break;
            }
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
        var arguments = new[]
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
        };
        if (_processes is { } processes)
        {
            await RunPrepareInSessionAsync(
                processes, prepare, arguments, versionDir, progress, ct).ConfigureAwait(false);
        }
        else
        {
            await RunPrepareDirectAsync(
                prepare, arguments, versionDir, progress, ct).ConfigureAwait(false);
        }
        return Path.Combine(versionDir, ".local", "sunrise-client",
            SunriseInstaller.ReadLock(versionDir).Minecraft);
    }

    private static async Task RunPrepareDirectAsync(
        string prepare,
        IReadOnlyList<string> arguments,
        string versionDir,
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
        foreach (var argument in arguments)
            info.ArgumentList.Add(argument);

        using var process = Process.Start(info)
            ?? throw new SunriseGameException("sunrise-prepare could not be started.");
        var errors = new System.Text.StringBuilder();
        var stderr = Task.Run(async () =>
        {
            while (await process.StandardError.ReadLineAsync(ct).ConfigureAwait(false) is { } line)
                AppendDetail(errors, line);
        }, ct);
        try
        {
            while (await process.StandardOutput.ReadLineAsync(ct).ConfigureAwait(false) is { } line)
                ReportPrepareLine(line, errors, plain: null, progress);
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
            throw PrepareFailure(process.ExitCode, errors, plain: null, sessionError: null);
    }

    private static async Task RunPrepareInSessionAsync(
        IProcessSessions processes,
        string prepare,
        IReadOnlyList<string> arguments,
        string versionDir,
        IProgress<SunrisePrepareProgress>? progress,
        CancellationToken ct)
    {
        var spec = new ProcessSessionSpec(
            prepare,
            arguments,
            versionDir,
            new Dictionary<string, string>(StringComparer.Ordinal));
        IProcessSession session;
        try
        {
            session = await processes.StartAsync(spec, ct).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException
            and not OutOfMemoryException)
        {
            throw new SunriseGameException(
                $"sunrise-prepare could not be started: {exception.Message}");
        }

        await using (session)
        {
            ProcessSessionResult result;
            try
            {
                result = await session.WaitAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                await StopSessionAsync(session).ConfigureAwait(false);
                throw;
            }

            if (!result.Started)
            {
                throw new SunriseGameException(
                    "sunrise-prepare could not be started."
                    + (string.IsNullOrWhiteSpace(result.Error)
                        ? string.Empty
                        : $" {result.Error}"));
            }

            var errors = new System.Text.StringBuilder();
            var plain = new System.Text.StringBuilder();
            var output = await session
                .ReadOutputAsync(MaxPrepareOutputChars, CancellationToken.None)
                .ConfigureAwait(false);
            foreach (var rawLine in output.Split('\n'))
                ReportPrepareLine(rawLine.TrimEnd('\r'), errors, plain, progress);

            if (!result.Successful || result.ExitCode is not 0)
                throw PrepareFailure(result.ExitCode, errors, plain, result.Error);
        }
    }

    private static void ReportPrepareLine(
        string line,
        System.Text.StringBuilder errors,
        System.Text.StringBuilder? plain,
        IProgress<SunrisePrepareProgress>? progress)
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
                AppendDetail(errors, error.GetString());
            }
        }
        catch (JsonException)
        {
            // A tool that writes a plain line still says something useful to a human.
            if (line.Length > 0)
            {
                progress?.Report(new(line, 0.86));
                AppendDetail(plain, line);
            }
        }
    }

    private static void AppendDetail(System.Text.StringBuilder? detail, string? line)
    {
        if (detail is null || string.IsNullOrEmpty(line) || detail.Length >= 8000)
            return;
        detail.AppendLine(line);
    }

    private static SunriseGameException PrepareFailure(
        int? exitCode,
        System.Text.StringBuilder errors,
        System.Text.StringBuilder? plain,
        string? sessionError)
    {
        var detail = errors.ToString().Trim();
        if (detail.Length == 0 && plain is not null)
            detail = plain.ToString().Trim();
        if (detail.Length == 0 && !string.IsNullOrWhiteSpace(sessionError))
            detail = sessionError.Trim();
        return new SunriseGameException(
            $"sunrise-prepare failed with exit {exitCode?.ToString() ?? "unknown"}"
            + (detail.Length == 0 ? "." : $":\n{detail}"));
    }

    private static async Task StopSessionAsync(IProcessSession session)
    {
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            await session.StopAsync(timeout.Token).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            // The original cancellation is the caller's result; disposal still attempts cleanup.
        }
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
        CancellationToken ct)
    {
        await _content.DownloadToAsync(
            new ContentRequest(
                new Uri(url),
                Path.GetDirectoryName(Path.GetFullPath(path))!,
                expectedHash,
                "sha1"),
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

    private static string Sha1Text(string text)
    {
        var bytes = System.Text.Encoding.UTF8.GetBytes(text);
        return Convert.ToHexStringLower(SHA1.HashData(bytes));
    }
}
