using System.Globalization;
using System.IO.Compression;
using System.Net.Http.Json;
using System.Runtime.InteropServices;
using System.Text.Json;
using Re.GameKit;

namespace Re.Eco.SS14;

/// <summary>Where the Robust build manifests and the local engine/module trees live.</summary>
public sealed record SS14EngineOptions
{
    /// <summary>The official build manifest URL.</summary>
    public const string OfficialManifestUrl =
        "https://robust-builds.cdn.spacestation14.com/manifest.json";
    /// <summary>The official build manifest fallback URL.</summary>
    public const string OfficialManifestFallbackUrl =
        "https://robust-builds.fallback.cdn.spacestation14.com/manifest.json";
    /// <summary>The official engine module manifest URL.</summary>
    public const string OfficialModulesUrl =
        "https://robust-builds.cdn.spacestation14.com/modules.json";
    /// <summary>The official engine module manifest fallback URL.</summary>
    public const string OfficialModulesFallbackUrl =
        "https://robust-builds.fallback.cdn.spacestation14.com/modules.json";

    /// <summary>The primary build manifest URL.</summary>
    public string ManifestUrl { get; init; } = OfficialManifestUrl;
    /// <summary>The fallback build manifest URL. A configured fork source sets this to null so an
    /// unreachable fork can never be served by the official CDN.</summary>
    public string? ManifestFallbackUrl { get; init; } = OfficialManifestFallbackUrl;
    /// <summary>The engine module manifest URL.</summary>
    public string ModulesUrl { get; init; } = OfficialModulesUrl;
    /// <summary>The engine module manifest fallback URL, subject to the same rule as the build
    /// manifest fallback.</summary>
    public string? ModulesFallbackUrl { get; init; } = OfficialModulesFallbackUrl;
    /// <summary>The module data root.</summary>
    public required string Root { get; init; }
    /// <summary>The build signature public key as PEM text or a file path.</summary>
    public string PublicKey { get; init; } = SS14Signatures.OfficialPublicKeyPem;
    /// <summary>A runtime identifier override, for testing or a non-standard host.</summary>
    public string? Rid { get; init; }
    /// <summary>How long a manifest stays fresh.</summary>
    public TimeSpan ManifestFreshFor { get; init; } = TimeSpan.FromMinutes(15);
}

/// <summary>The installed engines and engine modules, resolved and downloaded from the upstream
/// Robust build service. Every archive is checked against the published SHA-256 and Ed25519
/// signature before it is installed.</summary>
public sealed class SS14EngineCatalog
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = false,
    };

    private readonly HttpClient _http;
    private readonly SS14EngineOptions _options;
    private readonly TimeProvider _time;
    private readonly string _cache;
    private readonly string _engines;
    private readonly string _modules;

    /// <summary>Creates the catalog over the shared HTTP client and the module data root.</summary>
    public SS14EngineCatalog(HttpClient http, SS14EngineOptions options, TimeProvider? time = null)
    {
        _http = http ?? throw new ArgumentNullException(nameof(http));
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _time = time ?? TimeProvider.System;
        _cache = Path.Combine(options.Root, "cache");
        _engines = Path.Combine(options.Root, "engines");
        _modules = Path.Combine(options.Root, "modules");
        Directory.CreateDirectory(_cache);
        Directory.CreateDirectory(_engines);
        Directory.CreateDirectory(_modules);
    }

    /// <summary>The root engine/module tree.</summary>
    public string Root => _options.Root;
    /// <summary>The installed engine archive root.</summary>
    public string EnginesRoot => _engines;
    /// <summary>The installed engine module root.</summary>
    public string ModulesRoot => _modules;
    /// <summary>The engine archive path for one version.</summary>
    public string EngineArchive(string version) => Path.Combine(_engines, Safe(version) + ".zip");
    /// <summary>The engine sidecar path for one version.</summary>
    public string EngineRecord(string version) => Path.Combine(_engines, Safe(version) + ".json");
    /// <summary>The extracted module directory.</summary>
    public string ModuleDirectory(string name, string version) =>
        Path.Combine(_modules, Safe(name), Safe(version));

    /// <summary>Reads the build manifest, from cache when fresh or when the network fails.</summary>
    public async Task<IReadOnlyDictionary<string, SS14EngineVersion>> BuildsAsync(
        bool refresh = false, CancellationToken ct = default)
    {
        var document = await ReadCachedAsync<Dictionary<string, SS14EngineVersion>>(
            "manifest.json",
            _options.ManifestUrl,
            _options.ManifestFallbackUrl,
            "Robust build",
            refresh,
            ct).ConfigureAwait(false);
        return document;
    }

    /// <summary>Reads the module manifest, from cache when fresh or when the network fails.</summary>
    public async Task<SS14ModulesManifest> ModulesAsync(
        bool refresh = false, CancellationToken ct = default)
    {
        return await ReadCachedAsync<SS14ModulesManifest>(
            "modules.json",
            _options.ModulesUrl,
            _options.ModulesFallbackUrl,
            "engine module",
            refresh,
            ct).ConfigureAwait(false);
    }

    /// <summary>Resolves one requested engine version to its canonical version and platform
    /// archive. Redirects are followed; an insecure version is refused.</summary>
    public async Task<SS14ResolvedEngine> ResolveAsync(
        string version,
        bool refresh = false,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(version);
        var builds = await BuildsAsync(refresh, ct).ConfigureAwait(false);
        var requested = version.Trim();
        var current = requested;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        while (true)
        {
            if (!seen.Add(current))
                throw new SS14Exception(
                    "ss14.engine-redirect-loop",
                    $"The Robust manifest redirects engine {version} in a loop.");
            if (!builds.TryGetValue(current, out var info))
            {
                throw new SS14Exception(
                    "ss14.engine-unknown",
                    $"Robust engine version '{version}' is not published by the build service.");
            }
            if (info.Insecure)
            {
                throw new SS14Exception(
                    "ss14.engine-insecure",
                    $"Robust engine version '{current}' is marked insecure upstream and will not "
                    + "be run.");
            }
            if (!string.IsNullOrWhiteSpace(info.Redirect))
            {
                current = info.Redirect!;
                continue;
            }
            var rid = SelectRid(info.Platforms.Keys);
            if (rid is null || !info.Platforms.TryGetValue(rid, out var platform))
            {
                throw new SS14Exception(
                    "ss14.engine-platform",
                    $"Robust engine version '{current}' has no build for this platform "
                    + $"({RuntimeInformation.RuntimeIdentifier}).");
            }
            return new SS14ResolvedEngine(requested, current, platform, rid);
        }
    }

    /// <summary>Resolves one engine module for an engine version. Module versions are minimum
    /// engine versions; the highest satisfying release wins, then redirects are followed.</summary>
    public async Task<SS14ResolvedModule> ResolveModuleAsync(
        string name,
        string engineVersion,
        bool refresh = false,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        var manifest = await ModulesAsync(refresh, ct).ConfigureAwait(false);
        if (!manifest.Modules.TryGetValue(name, out var module))
        {
            throw new SS14Exception(
                "ss14.module-unknown",
                $"Engine module '{name}' is not published by the build service.");
        }
        if (!Version.TryParse(engineVersion, out var engine))
        {
            throw new SS14Exception(
                "ss14.engine-version-invalid",
                $"Engine version '{engineVersion}' is not a numeric version.");
        }
        var selected = module.Versions
            .Select(pair => (pair.Key, pair.Value, Parsed: ParseVersion(pair.Key)))
            .Where(candidate => candidate.Parsed is not null && engine >= candidate.Parsed)
            .OrderByDescending(candidate => candidate.Parsed)
            .FirstOrDefault();
        if (selected.Value is null)
        {
            throw new SS14Exception(
                "ss14.module-version",
                $"Engine module '{name}' has no version for engine {engineVersion}.");
        }
        var current = selected.Key;
        var value = selected.Value;
        var seen = new HashSet<string>(StringComparer.Ordinal) { current };
        while (!string.IsNullOrWhiteSpace(value.Redirect))
        {
            var next = value.Redirect!;
            if (!seen.Add(next))
            {
                throw new SS14Exception(
                    "ss14.module-redirect-loop",
                    $"The Robust module manifest redirects '{name}' in a loop.");
            }
            if (!module.Versions.TryGetValue(next, out var redirected))
            {
                throw new SS14Exception(
                    "ss14.module-redirect-missing",
                    $"Engine module '{name}' redirects to missing version '{next}'.");
            }
            current = next;
            value = redirected;
        }
        if (value.Insecure)
        {
            throw new SS14Exception(
                "ss14.module-insecure",
                $"Engine module '{name}' {current} is marked insecure upstream.");
        }
        var rid = SelectRid(value.Platforms.Keys);
        if (rid is null || !value.Platforms.TryGetValue(rid, out var platform))
        {
            throw new SS14Exception(
                "ss14.module-platform",
                $"Engine module '{name}' {current} has no build for this platform ({rid ?? "unknown"}).");
        }
        return new SS14ResolvedModule(name, selected.Key, current, platform);
    }

    /// <summary>Ensures one engine version exists locally, downloading it when allowed.</summary>
    public async Task<SS14EngineInstall> EnsureEngineAsync(
        string version,
        bool allowDownload,
        IProgress<SS14Progress>? progress = null,
        bool refresh = false,
        CancellationToken ct = default)
    {
        var cached = await ReadInstallAsync(version, ct).ConfigureAwait(false);
        if (cached is { Present: true })
            return cached;

        // Resolving a version reads the upstream manifest. A run without download consent must
        // refuse before that request, not report an unreachable manifest because it skipped the
        // person's gate.
        if (!allowDownload)
        {
            throw new SS14Exception(
                "ss14.engine-download-consent",
                $"Robust engine {version} is not installed. Re-run with "
                + "--allow-download, or run 'rl ss14 engine install " + version
                + " --allow-download'.")
            {
                Next = $"rl ss14 engine install {version} --allow-download",
            };
        }

        var resolved = await ResolveAsync(version, refresh, ct).ConfigureAwait(false);
        var installed = await ReadInstallAsync(resolved.Version, ct).ConfigureAwait(false);
        if (installed is { Present: true })
            return installed;

        var archive = EngineArchive(resolved.Version);
        var temporary = archive + ".part-" + Guid.NewGuid().ToString("n");
        try
        {
            var hash = await DownloadAsync(
                resolved.Platform.Url,
                temporary,
                resolved.Platform.Sha256,
                resolved.Platform.Signature,
                $"engine {resolved.Version}",
                progress,
                ct).ConfigureAwait(false);
            File.Move(temporary, archive, overwrite: true);
            var install = new SS14EngineInstall(
                resolved.Version,
                archive,
                hash,
                resolved.Platform.Signature ?? string.Empty,
                _time.GetUtcNow())
            {
                Present = true,
                Bytes = new FileInfo(archive).Length,
            };
            await AtomicFile.WriteJsonAsync(
                EngineRecord(resolved.Version), install, Json, ct: ct).ConfigureAwait(false);
            return install;
        }
        catch
        {
            TryDelete(temporary);
            throw;
        }
    }

    /// <summary>Ensures every named engine module exists at the version appropriate for the
    /// engine. Modules are extracted into versioned directories so two versions can coexist. A run
    /// without download consent uses an already-installed module and refuses before reading the
    /// module manifest when none is present.</summary>
    public async Task<IReadOnlyList<(string Name, string Version)>> EnsureModulesAsync(
        string engineVersion,
        IEnumerable<string> names,
        bool allowDownload,
        IProgress<SS14Progress>? progress = null,
        bool refresh = false,
        CancellationToken ct = default)
    {
        var resolved = new List<(string Name, string Version)>();
        foreach (var name in names.Distinct(StringComparer.Ordinal))
        {
            if (!allowDownload)
            {
                if (FindInstalledModule(name, engineVersion) is { } installed)
                {
                    resolved.Add((name, installed));
                    continue;
                }
                throw new SS14Exception(
                    "ss14.module-download-consent",
                    $"Engine module {name} is not installed for engine {engineVersion}. Re-run "
                    + "with --allow-download.")
                {
                    Next = "rl ss14 engine install --module " + name + " --allow-download",
                };
            }

            // With consent, the manifest decides the module version. An older installed module is
            // not a substitute: the engine may require the exact version it publishes.
            var module = await ResolveModuleAsync(name, engineVersion, refresh, ct)
                .ConfigureAwait(false);
            var directory = ModuleDirectory(module.Name, module.Version);
            var marker = Path.Combine(directory, ".installed.json");
            if (File.Exists(marker))
            {
                resolved.Add((module.Name, module.Version));
                continue;
            }

            var archive = Path.Combine(_cache, $"module-{Safe(module.Name)}-{Safe(module.Version)}.zip");
            await DownloadAsync(
                module.Platform.Url,
                archive,
                module.Platform.Sha256,
                module.Platform.Signature,
                $"module {module.Name} {module.Version}",
                progress,
                ct).ConfigureAwait(false);
            var staging = directory + ".staging-" + Guid.NewGuid().ToString("n");
            try
            {
                Directory.CreateDirectory(staging);
                ExtractZipSafely(archive, staging);
                if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
                {
                    foreach (var executable in Directory.EnumerateFiles(staging)
                        .Where(path => !Path.HasExtension(path)))
                    {
                        var mode = File.GetUnixFileMode(executable);
                        File.SetUnixFileMode(
                            executable,
                            mode | UnixFileMode.UserExecute | UnixFileMode.GroupExecute
                                | UnixFileMode.OtherExecute);
                    }
                }
                if (Directory.Exists(directory))
                    Directory.Delete(directory, recursive: true);
                Directory.CreateDirectory(Path.GetDirectoryName(directory)!);
                Directory.Move(staging, directory);
                await AtomicFile.WriteJsonAsync(
                    marker,
                    new SS14InstalledModuleMarker(
                        module.Name,
                        module.Version,
                        module.Platform.Sha256,
                        _time.GetUtcNow()),
                    Json,
                    ct: ct).ConfigureAwait(false);
            }
            catch
            {
                TryDeleteDirectory(staging);
                throw;
            }
            resolved.Add((module.Name, module.Version));
        }
        return resolved;
    }

    /// <summary>Lists installed engines, newest first.</summary>
    public IReadOnlyList<SS14EngineInstall> ListInstalled()
    {
        if (!Directory.Exists(_engines))
            return [];
        var installs = new List<SS14EngineInstall>();
        foreach (var record in Directory.EnumerateFiles(_engines, "*.json"))
        {
            try
            {
                var install = AtomicFile.ReadJson<SS14EngineInstall>(record, Json);
                if (install is null)
                    continue;
                var archive = EngineArchive(install.Version);
                var present = File.Exists(archive);
                installs.Add(install with
                {
                    Path = archive,
                    Present = present,
                    Bytes = present ? new FileInfo(archive).Length : 0,
                });
            }
            catch (Exception exception) when (exception is IOException or JsonException)
            {
                // A corrupt sidecar is reported by doctor/verify, not hidden behind a crash.
            }
        }
        return [.. installs.OrderByDescending(install => ParseVersion(install.Version))];
    }

    /// <summary>Verifies one installed engine archive against its sidecar hash and the configured
    /// public key.</summary>
    public async Task<bool> VerifyEngineAsync(
        SS14EngineInstall install,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(install);
        if (!File.Exists(install.Path))
            return false;
        if (!await SS14Signatures.Sha256MatchesAsync(install.Path, install.Sha256, ct)
            .ConfigureAwait(false))
        {
            return false;
        }
        return string.IsNullOrWhiteSpace(install.Signature)
            || await SS14Signatures.VerifyFileAsync(
                install.Path,
                install.Signature,
                SS14Signatures.ReadPublicKey(_options.PublicKey),
                ct).ConfigureAwait(false);
    }

    /// <summary>Removes engine archives that are missing or no longer verify, so the next play
    /// downloads a good copy. Returns how many were removed.</summary>
    public async Task<int> RepairAsync(bool deep = true, CancellationToken ct = default)
    {
        var removed = 0;
        foreach (var install in ListInstalled())
        {
            var valid = install.Present
                && (!deep || await VerifyEngineAsync(install, ct).ConfigureAwait(false));
            if (valid)
                continue;
            if (File.Exists(install.Path))
                File.Delete(install.Path);
            if (File.Exists(EngineRecord(install.Version)))
                File.Delete(EngineRecord(install.Version));
            removed++;
        }
        return removed;
    }

    /// <summary>Removes one engine archive and sidecar. Refuses when a content version references
    /// the engine, unless <paramref name="force"/> is set.</summary>
    public async Task<bool> RemoveEngineAsync(
        string version,
        Func<string, Task<bool>>? referenced,
        bool force,
        CancellationToken ct = default)
    {
        var install = ListInstalled().FirstOrDefault(item => string.Equals(
            item.Version, version, StringComparison.OrdinalIgnoreCase));
        if (install is null)
            return false;
        if (!force && referenced is not null
            && await referenced(install.Version).ConfigureAwait(false))
        {
            throw new SS14Exception(
                "ss14.engine-in-use",
                $"Robust engine {install.Version} is still referenced by cached content. "
                + "Remove that content first or pass --force.");
        }
        if (File.Exists(install.Path))
            File.Delete(install.Path);
        if (File.Exists(EngineRecord(install.Version)))
            File.Delete(EngineRecord(install.Version));
        return true;
    }

    private async Task<SS14EngineInstall?> ReadInstallAsync(
        string version, CancellationToken ct)
    {
        var record = EngineRecord(version);
        try
        {
            var install = await AtomicFile.ReadJsonAsync<SS14EngineInstall>(record, Json, ct)
                .ConfigureAwait(false);
            if (install is null)
                return null;
            return install with { Present = File.Exists(install.Path) };
        }
        catch (Exception exception) when (exception is IOException or JsonException)
        {
            return null;
        }
    }

    private async Task<string> DownloadAsync(
        string url,
        string destination,
        string? expectedSha256,
        string? signature,
        string label,
        IProgress<SS14Progress>? progress,
        CancellationToken ct)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp))
        {
            throw new SS14Exception("ss14.download-url", $"The {label} URL is invalid.");
        }
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        using var response = await _http.GetAsync(
            uri, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            throw new SS14Exception(
                "ss14.download-failed",
                $"Downloading {label} returned HTTP {(int)response.StatusCode}.");
        }
        var total = response.Content.Headers.ContentLength;
        progress?.Report(new SS14Progress("download", label, 0, total));
        await using (var input = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false))
        await using (var output = new FileStream(
            destination, FileMode.Create, FileAccess.Write, FileShare.None, 64 * 1024,
            FileOptions.Asynchronous | FileOptions.SequentialScan))
        {
            var buffer = new byte[96 * 1024];
            long completed = 0;
            long lastReport = 0;
            while (true)
            {
                var read = await input.ReadAsync(buffer, ct).ConfigureAwait(false);
                if (read == 0)
                    break;
                await output.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                completed += read;
                if (completed - lastReport >= 512 * 1024 || (total is { } t && completed == t))
                {
                    progress?.Report(new SS14Progress("download", label, completed, total));
                    lastReport = completed;
                }
            }
        }
        if (!await SS14Signatures.Sha256MatchesAsync(destination, expectedSha256, ct)
            .ConfigureAwait(false))
        {
            throw new SS14Exception(
                "ss14.download-hash",
                $"The {label} archive does not match its published SHA-256.");
        }
        var key = SS14Signatures.ReadPublicKey(_options.PublicKey);
        if (!string.IsNullOrWhiteSpace(signature)
            && !await SS14Signatures.VerifyFileAsync(destination, signature, key, ct)
                .ConfigureAwait(false))
        {
            throw new SS14Exception(
                "ss14.download-signature",
                $"The {label} archive does not match its published Ed25519 signature.");
        }
        if (expectedSha256 is null)
        {
            // No digest means no trust anchor; refuse unless the signature covered the bytes.
            if (string.IsNullOrWhiteSpace(signature))
            {
                throw new SS14Exception(
                    "ss14.download-unverified",
                    $"The {label} archive has neither a SHA-256 nor a signature.");
            }
        }
        return (await ContentHashes.ComputeAsync(
            destination, ContentHashAlgorithms.Sha256, ct).ConfigureAwait(false))
            .ToUpperInvariant();
    }

    private async Task<T> ReadCachedAsync<T>(
        string cacheName,
        string url,
        string? fallbackUrl,
        string label,
        bool refresh,
        CancellationToken ct)
    {
        var cachePath = Path.Combine(_cache, cacheName);
        var cached = await ReadCachedDocumentAsync<T>(cachePath, ct).ConfigureAwait(false);
        // A cache written from another source is not this source's data: a fork configured through
        // its own URL must never silently read the official CDN's cached manifest.
        var cacheMatchesSource = cached is not null
            && SourceMatches(cached.Source, cacheName, url);
        if (!refresh && cacheMatchesSource
            && _time.GetUtcNow() - cached!.FetchedAt < _options.ManifestFreshFor)
        {
            return cached!.Value;
        }
        foreach (var candidate in new[] { url, fallbackUrl })
        {
            if (string.IsNullOrWhiteSpace(candidate))
                continue;
            try
            {
                using var response = await _http.GetAsync(candidate, ct).ConfigureAwait(false);
                if (!response.IsSuccessStatusCode)
                    continue;
                var value = await response.Content.ReadFromJsonAsync<T>(SS14Json.Options, ct)
                    .ConfigureAwait(false);
                if (value is null)
                    continue;
                await AtomicFile.WriteJsonAsync(
                    cachePath,
                    new SS14CachedDocument<T>(value, _time.GetUtcNow(), url),
                    Json,
                    ct: ct).ConfigureAwait(false);
                return value;
            }
            catch (Exception exception) when (exception is HttpRequestException or JsonException
                or TaskCanceledException && !ct.IsCancellationRequested)
            {
                // Try the configured mirror, then a stale cache from the same source.
            }
        }
        if (cacheMatchesSource)
            return cached!.Value;
        throw new SS14Exception(
            "ss14.manifest-unreachable",
            $"The {label} manifest at '{url}' could not be reached and no cached copy from that "
            + "source exists.");
    }

    /// <summary>Whether a cache entry was written from the configured URL. A legacy entry without
    /// a source belongs to the official URL for its cache name, never to a configured fork.</summary>
    private static bool SourceMatches(string? source, string cacheName, string url)
    {
        var expected = source
            ?? (string.Equals(cacheName, "modules.json", StringComparison.Ordinal)
                ? SS14EngineOptions.OfficialModulesUrl
                : SS14EngineOptions.OfficialManifestUrl);
        return string.Equals(expected, url, StringComparison.Ordinal);
    }

    private static async Task<SS14CachedDocument<T>?> ReadCachedDocumentAsync<T>(
        string path, CancellationToken ct)
    {
        try
        {
            return await AtomicFile.ReadJsonAsync<SS14CachedDocument<T>>(path, Json, ct)
                .ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is IOException or JsonException)
        {
            return null;
        }
    }

    private string? SelectRid(IEnumerable<string> available)
    {
        var keys = available.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var requested = string.IsNullOrWhiteSpace(_options.Rid)
            ? RuntimeInformation.RuntimeIdentifier
            : _options.Rid!;
        if (keys.Contains(requested))
            return keys.First(key => string.Equals(key, requested, StringComparison.OrdinalIgnoreCase));
        var guessed = GuessRid();
        if (keys.Contains(guessed))
            return keys.First(key => string.Equals(key, guessed, StringComparison.OrdinalIgnoreCase));
        // A portable .NET RID may be a superset; accept the architecture family when the exact
        // build is absent.
        var family = guessed.Split('-')[0];
        return keys.FirstOrDefault(key => key.StartsWith(family + "-", StringComparison.OrdinalIgnoreCase));
    }

    private static string GuessRid()
    {
        var os = OperatingSystem.IsLinux() ? "linux"
            : OperatingSystem.IsWindows() ? "win"
            : OperatingSystem.IsMacOS() ? "osx"
            : OperatingSystem.IsFreeBSD() ? "freebsd"
            : "unknown";
        var architecture = RuntimeInformation.ProcessArchitecture switch
        {
            Architecture.X64 => "x64",
            Architecture.Arm64 => "arm64",
            Architecture.X86 => "x86",
            Architecture.Arm => "arm",
            _ => "unknown",
        };
        return os + "-" + architecture;
    }

    private static Version? ParseVersion(string value)
    {
        if (!Version.TryParse(value, out var parsed))
            return null;
        return new Version(
            parsed.Major,
            parsed.Minor,
            Math.Max(parsed.Build, 0),
            Math.Max(parsed.Revision, 0));
    }

    private static void ExtractZipSafely(string archive, string destination)
    {
        var root = Path.GetFullPath(destination);
        using var zip = ZipFile.OpenRead(archive);
        foreach (var entry in zip.Entries)
        {
            var target = Path.GetFullPath(Path.Combine(root, entry.FullName));
            if (!target.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.Ordinal)
                && !string.Equals(target, root, StringComparison.Ordinal))
            {
                throw new SS14Exception(
                    "ss14.archive-escape",
                    $"Archive entry '{entry.FullName}' escapes the module directory.");
            }
            if (entry.Name.Length == 0)
            {
                Directory.CreateDirectory(target);
                continue;
            }
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            entry.ExtractToFile(target, overwrite: true);
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
                Directory.Delete(path, recursive: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }
    }

    private string? FindInstalledModule(string name, string engineVersion)
    {
        if (!Version.TryParse(engineVersion, out var engine))
            return null;
        var directory = Path.Combine(_modules, Safe(name));
        if (!Directory.Exists(directory))
            return null;
        return Directory.EnumerateDirectories(directory)
            .Select(path => (Path: path, Version: ParseVersion(Path.GetFileName(path))))
            .Where(candidate => candidate.Version is not null && engine >= candidate.Version)
            .Where(candidate => File.Exists(Path.Combine(candidate.Path, ".installed.json")))
            .OrderByDescending(candidate => candidate.Version)
            .Select(candidate => Path.GetFileName(candidate.Path))
            .FirstOrDefault();
    }

    private static string Safe(string value)
    {
        var safe = new string(
            value.Select(character =>
                    char.IsAsciiLetterOrDigit(character) || character is '-' or '_' or '.'
                        ? character
                        : '-')
                .ToArray());
        // A name that reduces to a traversal segment must never reach Path.Combine; a module
        // directory is concatenated, so ".." would escape the module root entirely.
        if (safe.Length == 0 || safe is "." or "..")
        {
            throw new SS14Exception(
                "ss14.path-invalid",
                $"'{value}' cannot name an engine or module path.");
        }
        return safe;
    }
}

/// <summary>One cached manifest with the time it was fetched.</summary>
internal sealed record SS14CachedDocument<T>(
    T Value,
    DateTimeOffset FetchedAt,
    string? Source = null);

/// <summary>The marker written into an installed engine module directory.</summary>
internal sealed record SS14InstalledModuleMarker(
    string Name,
    string Version,
    string? Sha256,
    DateTimeOffset InstalledAt);
