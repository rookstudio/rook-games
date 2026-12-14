using System.Globalization;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.RegularExpressions;
using Re.GameKit;

namespace Re.Eco.Hytale;

/// <summary>What one install request asks for. An archive skips the network entirely; otherwise the
/// official Hytale downloader protocol is used with a device-code sign-in.</summary>
public sealed record HytaleInstallRequest(
    string Patchline = "release",
    string? ArchivePath = null,
    bool Force = false);

/// <summary>The short-lived, non-secret part of a device-code sign-in a person needs to see. The
/// device code itself stays inside the installer and is never returned to a surface.</summary>
public sealed record HytaleSignIn(
    string VerificationUri,
    string VerificationUriComplete,
    string UserCode,
    int ExpiresInSeconds);

/// <summary>Coarse install progress; byte counters are zero while a stage has no byte meaning.</summary>
public sealed record HytaleInstallProgress(
    string Stage,
    long CompletedBytes = 0,
    long TotalBytes = 0);

/// <summary>What one completed install produced. The version is the manifest's display version;
/// the build is not invented when the official package does not expose one here.</summary>
public sealed record HytaleInstallResult(
    string Version,
    string Patchline,
    string ArchivePath,
    string GameDirectory,
    string ClientExecutable,
    bool HasAssets,
    long ArchiveBytes)
{
    /// <summary>The numeric official build id this package produced, when the source published
    /// one. A full build from a mirror or a numeric archive name also carries it.</summary>
    public int? Build { get; init; }
}

/// <summary>One mirror install plus the mirror that actually served the bytes. A fallback leaves
/// the ranked failures in order so a surface can explain which sources were skipped.</summary>
public sealed record HytaleMirrorInstall(
    HytaleMirror Mirror,
    HytaleInstallResult Result,
    IReadOnlyList<string> Skipped);

/// <summary>One mirror's probe outcome. A failed or disabled mirror is still returned so a list
/// can show why it was not selected.</summary>
public sealed record HytaleMirrorSpeed(
    HytaleMirror Mirror,
    ArtifactSpeedTestResult Result);

/// <summary>The client tree one applied patch left behind. The caller records the new build only
/// after this proof succeeds.</summary>
internal sealed record HytalePatchApplyResult(
    string Patchline,
    string GameDirectory,
    string ClientExecutable,
    bool HasAssets);

/// <summary>One installable client build resolved from its source, before any bytes move. The
/// official manifest or a mirror supplies the version, digest and download URI; an archive import
/// supplies the local path instead.</summary>
public sealed record HytaleClientRelease(
    string Version,
    string Patchline,
    Uri DownloadUri,
    string? Sha256,
    string Source)
{
    /// <summary>The numeric official build id the source published, when known.</summary>
    public int? Build { get; init; }

    /// <summary>Headers a user mirror requires on its build download; never logged.</summary>
    public IReadOnlyDictionary<string, string>? Headers { get; init; }
}

/// <summary>Installs the stock Hytale package into the official launcher layout without running the
/// launcher. It uses the same public downloader device-code flow and authenticated manifests as the
/// official downloader, verifies the package SHA-256, and extracts atomically under
/// <c>Hytale/install/&lt;patchline&gt;/package/game/latest</c>. A local archive can be imported
/// instead, which is the supported route for a mirror or an already-downloaded package.</summary>
public sealed class HytaleInstaller
{
    private const string DefaultOAuthBase = "https://oauth.accounts.hytale.com";
    private const string DefaultAssetBase = "https://account-data.hytale.com";
    private const string DeviceClientId = "hytale-downloader";
    private const string DeviceScope = "offline auth:downloader";
    private static readonly TimeSpan PollSlack = TimeSpan.FromSeconds(5);

    private readonly HttpClient _http;
    private readonly HttpClient _downloadHttp;
    private readonly HytaleMirrorResolver _mirrors;
    private readonly HytaleButler _butler;
    private readonly HytalePatches _patches;
    private readonly ContentFetcher _content;
    private readonly string _officialRoot;
    private readonly string _oauthBase;
    private readonly string _assetBase;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;
    private readonly ArtifactCache _artifactCache = new();
    private readonly ArtifactSpeedTester _speedTester;

    /// <summary>Creates an installer over the host's HTTP client and the standard Hytale data root.</summary>
    public HytaleInstaller(
        HttpClient httpClient,
        string? officialRoot = null,
        HttpClient? downloadHttpClient = null)
        : this(
            httpClient,
            officialRoot ?? HytaleLayout.OfficialRoot(),
            DefaultOAuthBase,
            DefaultAssetBase,
            static (delay, ct) => Task.Delay(delay, ct),
            downloadHttpClient)
    {
    }

    internal HytaleInstaller(
        HttpClient httpClient,
        string officialRoot,
        string oauthBase,
        string assetBase,
        Func<TimeSpan, CancellationToken, Task> delay,
        HttpClient? downloadHttpClient = null)
    {
        _http = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
        _downloadHttp = downloadHttpClient ?? new HttpClient(new HytaleDownloadRedirects(
            new SocketsHttpHandler
            {
                AllowAutoRedirect = false,
                ConnectTimeout = TimeSpan.FromSeconds(30),
            }))
        {
            Timeout = Timeout.InfiniteTimeSpan,
        };
        ArgumentException.ThrowIfNullOrWhiteSpace(officialRoot);
        _officialRoot = Path.GetFullPath(officialRoot);
        _mirrors = new HytaleMirrorResolver(_downloadHttp, _artifactCache);
        _speedTester = new ArtifactSpeedTester(_downloadHttp, _artifactCache);
        _butler = new HytaleButler(_downloadHttp, _officialRoot);
        _patches = new HytalePatches(
            _http,
            _downloadHttp,
            assetBase,
            Path.Combine(_officialRoot, "downloads", "patches"));
        _content = new ContentFetcher(_downloadHttp);
        _oauthBase = oauthBase.TrimEnd('/');
        _assetBase = assetBase.TrimEnd('/');
        _delay = delay ?? throw new ArgumentNullException(nameof(delay));
    }

    /// <summary>Installs from a local ZIP or downloads through the official device-code flow.</summary>
    public async Task<HytaleInstallResult> InstallAsync(
        HytaleInstallRequest request,
        Func<HytaleSignIn, Task>? presentSignIn = null,
        IProgress<HytaleInstallProgress>? progress = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        using var operationLock = AcquireOperationLock();
        var patchline = Patchline(request.Patchline);
        var target = Target(patchline);
        if (Directory.Exists(target) && !request.Force)
        {
            throw new HytaleInstallException(
                $"Hytale is already installed at '{target}'. Pass --force to replace it.");
        }

        string archive;
        string version;
        string source;
        string? sha256 = null;
        int? build = null;
        if (!string.IsNullOrWhiteSpace(request.ArchivePath))
        {
            archive = Path.GetFullPath(request.ArchivePath.Trim());
            if (!File.Exists(archive))
                throw new HytaleInstallException($"Hytale archive '{archive}' does not exist.");
            version = Path.GetFileNameWithoutExtension(archive);
            source = "archive";
            EnsureFullPwr(archive);
            build = NumericBuild(version);
            sha256 = await TryHashAsync(archive, ct).ConfigureAwait(false);
            progress?.Report(new HytaleInstallProgress("archive", 0, 0));
        }
        else
        {
            HytaleClientRelease? release = await TrySignedInReleaseAsync(patchline, ct)
                .ConfigureAwait(false);
            if (release is not null)
            {
                progress?.Report(new HytaleInstallProgress("signed-in", 0, 0));
            }
            else
            {
                if (presentSignIn is null)
                {
                    throw new HytaleInstallException(
                        "The official Hytale downloader needs a signed-in account or an "
                        + "interactive device-code sign-in.");
                }

                progress?.Report(new HytaleInstallProgress("sign-in", 0, 0));
                var authorization = await BeginDeviceAuthorizationAsync(ct).ConfigureAwait(false);
                await presentSignIn(new HytaleSignIn(
                    authorization.VerificationUri,
                    authorization.VerificationUriComplete,
                    authorization.UserCode,
                    authorization.ExpiresInSeconds)).ConfigureAwait(false);
                var token = await WaitForTokenAsync(authorization, ct).ConfigureAwait(false);
                release = await ResolveLatestAsync(patchline, token, ct).ConfigureAwait(false);
            }

            version = release.Version;
            source = release.Source;
            sha256 = release.Sha256;
            build = release.Build;
            archive = await DownloadArchiveAsync(
                patchline,
                release,
                progress,
                ct).ConfigureAwait(false);
        }

        var (gameDirectory, client, hasAssets) = LooksLikeZip(archive)
            ? Extract(
                archive,
                patchline,
                request.Force,
                progress,
                ct)
            : await ApplyPwrAsync(
                archive,
                patchline,
                request.Force,
                progress,
                ct).ConfigureAwait(false);
        var result = new HytaleInstallResult(
            version,
            patchline,
            archive,
            gameDirectory,
            client,
            hasAssets,
            new FileInfo(archive).Length)
        {
            Build = build,
        };
        await RecordAsync(result, source, sha256, ct).ConfigureAwait(false);
        return result;
    }

    /// <summary>The official data root this installer writes under.</summary>
    public string OfficialRoot => _officialRoot;

    /// <summary>The descriptor resolver shared by install, update and patch planning.</summary>
    internal HytaleMirrorResolver MirrorResolver => _mirrors;

    /// <summary>A source for one stored mirror and patchline, with the same headers and transport
    /// policy every artifact read uses.</summary>
    internal HytaleMirrorSource MirrorSource(HytaleMirror mirror, string patchline)
    {
        ArgumentNullException.ThrowIfNull(mirror);
        return new HytaleMirrorSource(
            _mirrors, mirror.Id, mirror.DescriptorJson, Patchline(patchline));
    }

    /// <summary>A token source for read-only official resolution; a null provider or a null token
    /// is reported as "not signed in" rather than answered with a guess.</summary>
    public Func<CancellationToken, Task<string?>>? AccessToken { get; set; }

    /// <summary>The official `latest` client directory for one patchline.</summary>
    public string GameDirectory(string patchline) => Path.Combine(
        _officialRoot,
        "install",
        Patchline(patchline),
        "package",
        "game",
        "latest");

    /// <summary>The launcher marker for one patchline, beside the client tree.</summary>
    public string MarkerPath(string patchline) => Path.Combine(
        _officialRoot,
        "install",
        Patchline(patchline),
        "package",
        "game",
        HytaleClientMarker.FileName);

    /// <summary>Where a downloaded full build for one exact version is cached, if it exists. The
    /// official downloader names a cache file by patchline and version; the mirror path names it by
    /// its SHA-256, so both names are checked.</summary>
    public string? FindCachedArchive(string patchline, string version, string? sha256 = null)
    {
        var cache = Path.Combine(_officialRoot, "downloads");
        var safe = SafeName(version);
        var names = new List<string>();
        if (!string.IsNullOrWhiteSpace(sha256) && sha256.Length == 64
            && sha256.All(char.IsAsciiHexDigit))
        {
            names.Add("sha256-" + sha256.ToLowerInvariant());
        }

        names.Add($"{Patchline(patchline)}-{safe}");
        foreach (var name in names)
        {
            foreach (var extension in new[] { ".zip", ".pwr" })
            {
                var candidate = Path.Combine(cache, name + extension);
                if (File.Exists(candidate))
                    return candidate;
            }
        }

        return null;
    }

    /// <summary>Resolves the official latest build without downloading it. A device-signed
    /// downloader session is required; without one this fails with the next command.</summary>
    public async Task<HytaleClientRelease> ResolveLatestAsync(
        string patchline,
        CancellationToken ct = default)
    {
        var token = AccessToken is null
            ? null
            : await AccessToken(ct).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(token))
        {
            throw new HytaleInstallException(
                "The official Hytale update source needs a signed-in downloader session. Run: "
                + "rl hytale install --allow-download to sign in, or add a mirror with "
                + "rl hytale mirror add and retry.");
        }

        return await ResolveLatestAsync(patchline, token, ct).ConfigureAwait(false);
    }

    /// <summary>Resolves the official latest build with an already acquired downloader token.</summary>
    public async Task<HytaleClientRelease> ResolveLatestAsync(
        string patchline,
        string token,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(token);
        var branch = Patchline(patchline);
        return await ResolvePackageAsync(branch, token, ct).ConfigureAwait(false);
    }

    /// <summary>Resolves the newest full build a stored mirror advertises, without downloading it.</summary>
    public async Task<HytaleClientRelease> ResolveLatestAsync(
        HytaleMirror mirror,
        string patchline,
        string? version = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(mirror);
        var branch = Patchline(patchline);
        var source = new HytaleMirrorSource(_mirrors, mirror.Id, mirror.DescriptorJson, branch);
        ArtifactBuild build;
        try
        {
            build = await new ArtifactSourceResolver([source])
                .ResolveAsync(version, ct)
                .ConfigureAwait(false);
        }
        catch (ArtifactSourceException exception)
        {
            throw new HytaleInstallException(exception.Message, exception);
        }

        if (build.Download is null)
        {
            throw new HytaleInstallException(
                $"The Hytale mirror '{mirror.Id}' did not resolve a download address.");
        }

        return new HytaleClientRelease(
            build.Version,
            branch,
            build.Download,
            build.ProviderDigest,
            "mirror")
        {
            Build = build.Build,
            Headers = build.Headers,
        };
    }

    /// <summary>Pings every enabled mirror through the shared artifact speed tester. A sample
    /// download is taken from the resolved build when one is available; resolution and index
    /// responses use the same per-process TTL cache. <paramref name="refresh"/> bypasses cached
    /// measurements, not the descriptor itself.</summary>
    public async Task<IReadOnlyList<HytaleMirrorSpeed>> SpeedTestMirrorsAsync(
        IReadOnlyList<HytaleMirror> mirrors,
        string patchline,
        bool refresh = false,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(mirrors);
        var branch = Patchline(patchline);
        var results = new List<HytaleMirrorSpeed>(mirrors.Count);
        foreach (var mirror in mirrors)
        {
            HytaleMirrorPolicy policy;
            try
            {
                policy = HytaleMirrorResolver.ReadPolicy(mirror.DescriptorJson);
            }
            catch (Exception exception) when (exception is HytaleInstallException
                or JsonException)
            {
                results.Add(new HytaleMirrorSpeed(
                    mirror,
                    new ArtifactSpeedTestResult(
                        mirror.Id,
                        false,
                        0,
                        null,
                        DateTimeOffset.UtcNow,
                        exception.Message)));
                continue;
            }

            if (!policy.Enabled)
            {
                results.Add(new HytaleMirrorSpeed(
                    mirror,
                    new ArtifactSpeedTestResult(
                        mirror.Id,
                        false,
                        0,
                        null,
                        DateTimeOffset.UtcNow,
                        "The mirror is disabled.")));
                continue;
            }

            var source = new HytaleMirrorSource(
                _mirrors, mirror.Id, mirror.DescriptorJson, branch);
            var probes = await new ArtifactSourceResolver([source])
                .SpeedTestAsync(_speedTester, refresh, ct)
                .ConfigureAwait(false);
            if (probes.Count == 0)
            {
                results.Add(new HytaleMirrorSpeed(
                    mirror,
                    new ArtifactSpeedTestResult(
                        mirror.Id,
                        false,
                        0,
                        null,
                        DateTimeOffset.UtcNow,
                        "The descriptor has no speed-test endpoint.")));
                continue;
            }
            results.Add(new HytaleMirrorSpeed(mirror, probes[0]));
        }
        return results;
    }

    /// <summary>Lists the full-build versions one stored mirror advertises for a patchline.</summary>
    public Task<IReadOnlyList<string>> ListMirrorVersionsAsync(
        HytaleMirror mirror,
        string patchline,
        CancellationToken ct = default) =>
        _mirrors.ListVersionsAsync(mirror.DescriptorJson, Patchline(patchline), ct);

    /// <summary>Reads the newest official numeric build with the stored downloader session. It
    /// throws when no session exists or the endpoint cannot answer; a caller that only wants an
    /// optional row catches it.</summary>
    internal async Task<HytalePatchRelease?> ResolveLatestBuildAsync(
        string patchline,
        CancellationToken ct = default)
    {
        var token = await AccessTokenAsync(ct).ConfigureAwait(false);
        return await _patches.ResolveLatestAsync(Patchline(patchline), token, ct)
            .ConfigureAwait(false);
    }

    /// <summary>Reads the official patch route from one installed numeric build.</summary>
    internal async Task<HytalePatchPlan?> ResolvePatchPlanAsync(
        string patchline,
        int fromBuild,
        CancellationToken ct = default)
    {
        var token = await AccessTokenAsync(ct).ConfigureAwait(false);
        return await _patches.ResolvePlanAsync(Patchline(patchline), fromBuild, token, ct)
            .ConfigureAwait(false);
    }

    /// <summary>Reads the official patch history so an install without a recorded build can be
    /// matched by its display version. It never moves files.</summary>
    internal async Task<IReadOnlyList<HytalePatchStep>> ResolvePatchHistoryAsync(
        string patchline,
        CancellationToken ct = default)
    {
        var token = await AccessTokenAsync(ct).ConfigureAwait(false);
        return await _patches.ResolveHistoryAsync(Patchline(patchline), token, ct)
            .ConfigureAwait(false);
    }

    /// <summary>Downloads one official patch step into the observed-integrity cache.</summary>
    internal Task<VerifiedContent> DownloadPatchAsync(
        HytalePatchStep step,
        IProgress<HytaleInstallProgress>? progress = null,
        CancellationToken ct = default) =>
        _patches.DownloadAsync(step, progress, ct);

    /// <summary>Downloads the optional wharf signature for one patch step.</summary>
    internal Task<string?> DownloadPatchSignatureAsync(
        HytalePatchStep step,
        CancellationToken ct = default) =>
        _patches.DownloadSignatureAsync(step, ct);

    /// <summary>Applies one downloaded patch over the official `latest` tree and proves the client
    /// and assets still exist. When the endpoint published a signature, the resulting container is
    /// verified before the update service records the build. It writes no marker itself.</summary>
    internal async Task<HytalePatchApplyResult> ApplyPatchAsync(
        string patchPath,
        string? signaturePath,
        string patchline,
        HytalePatchStep step,
        IProgress<HytaleInstallProgress>? progress = null,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(patchPath);
        ArgumentNullException.ThrowIfNull(step);
        var branch = Patchline(patchline);
        var target = GameDirectory(branch);
        if (!Directory.Exists(target))
        {
            throw new HytaleInstallException(
                $"The Hytale {branch} client is not installed at '{target}', so patch "
                + $"{step.From}->{step.To} cannot be applied.");
        }

        progress?.Report(new HytaleInstallProgress(
            $"patch {step.From}->{step.To}", 0, 0));
        await _butler.ApplyAsync(patchPath, target, ct).ConfigureAwait(false);
        if (!string.IsNullOrWhiteSpace(signaturePath))
        {
            var signature = HytalePatchSignature.Parse(signaturePath);
            await signature.VerifyAsync(target, ct).ConfigureAwait(false);
        }
        var client = HytaleLayout.ClientExecutable(target);
        if (!File.Exists(client))
        {
            throw new HytaleInstallException(
                $"Patch {step.From}->{step.To} left no Client/HytaleClient at '{target}'.");
        }

        EnsureExecutable(client);
        var assets = Directory.Exists(HytaleLayout.AssetsDirectory(target))
            || File.Exists(HytaleLayout.AssetsArchive(target));
        if (!assets)
        {
            throw new HytaleInstallException(
                $"Patch {step.From}->{step.To} left no Assets.zip or Client/Assets at '{target}'.");
        }

        progress?.Report(new HytaleInstallProgress(
            $"patch {step.From}->{step.To} applied", 0, 0));
        return new HytalePatchApplyResult(branch, target, client, assets);
    }

    private async Task<string> AccessTokenAsync(CancellationToken ct)
    {
        var token = AccessToken is null
            ? null
            : await AccessToken(ct).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(token))
        {
            throw new HytaleInstallException(
                "The official Hytale source needs a signed-in account with game access. Run: "
                + "rl account login hytale, or install from a mirror with "
                + "rl hytale mirror add.");
        }

        return token;
    }

    /// <summary>Downloads one resolved release into the cache and verifies its provider digest,
    /// reusing a matching cached archive and resuming an interrupted <c>.part</c>. The version is
    /// not installed; a caller that must keep a recorded build uses this and then installs the
    /// returned archive.</summary>
    public async Task<string> DownloadReleaseAsync(
        HytaleClientRelease release,
        IProgress<HytaleInstallProgress>? progress = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(release);
        if (string.IsNullOrWhiteSpace(release.Sha256))
        {
            throw new HytaleInstallException(
                $"The {release.Source} source published no SHA-256 for Hytale {release.Version}; "
                + "refusing to download unverified bytes.");
        }

        return await DownloadArchiveAsync(
            Patchline(release.Patchline),
            release,
            progress,
            ct).ConfigureAwait(false);
    }

    /// <summary>Loads a descriptor for the mirror-add flow, with the same validation install uses.</summary>
    public Task<string> LoadMirrorDescriptorAsync(
        string source,
        bool allowNetwork,
        CancellationToken ct = default) =>
        _mirrors.LoadDescriptorAsync(source, allowNetwork, ct);

    /// <summary>Resolves and installs one full build from a stored user mirror. A PWR package is
    /// applied by Butler into a staging tree; a ZIP package uses the same extraction path as the
    /// official archive.</summary>
    public async Task<HytaleInstallResult> InstallFromMirrorAsync(
        HytaleMirror mirror,
        string patchline,
        string? version,
        bool force,
        IProgress<HytaleInstallProgress>? progress,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(mirror);
        using var operationLock = AcquireOperationLock();
        var branch = Patchline(patchline);
        EnsureInstallTarget(branch, force);
        var choice = await InstallMirrorAttemptAsync(
            mirror, branch, version, force, progress, ct).ConfigureAwait(false);
        return choice.Result;
    }

    /// <summary>Resolves and installs one full build from the ranked enabled mirrors, falling back
    /// when a source cannot resolve or download its build. The first mirror that serves a verified
    /// archive wins; extraction begins only after that choice, so a failed download never leaves a
    /// half-promoted client tree.</summary>
    public async Task<HytaleMirrorInstall> InstallFromMirrorsAsync(
        IReadOnlyList<HytaleMirror> mirrors,
        string patchline,
        string? version,
        bool force,
        IProgress<HytaleInstallProgress>? progress,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(mirrors);
        using var operationLock = AcquireOperationLock();
        var branch = Patchline(patchline);
        EnsureInstallTarget(branch, force);
        var skipped = new List<string>();
        var ranked = RankMirrors(mirrors, skipped);
        if (ranked.Count == 0)
        {
            throw new HytaleInstallException(
                skipped.Count == 0
                    ? "No enabled Hytale mirror is configured. Run: rl hytale mirror add"
                    : "No enabled Hytale mirror is usable: " + string.Join("; ", skipped));
        }

        foreach (var mirror in ranked)
        {
            HytaleClientRelease release;
            string archive;
            try
            {
                release = await ResolveMirrorReleaseAsync(mirror, branch, version, ct)
                    .ConfigureAwait(false);
                archive = await DownloadMirrorArchiveAsync(release, progress, ct)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception)
            {
                skipped.Add($"{mirror.Name} ({mirror.Id}): {exception.Message}");
                continue;
            }

            var result = await InstallArchiveAsync(
                release, archive, force, progress, ct).ConfigureAwait(false);
            return new HytaleMirrorInstall(mirror, result, skipped);
        }

        throw new HytaleInstallException(
            "No Hytale mirror produced a verified build: " + string.Join("; ", skipped));
    }

    private async Task<HytaleMirrorInstall> InstallMirrorAttemptAsync(
        HytaleMirror mirror,
        string branch,
        string? version,
        bool force,
        IProgress<HytaleInstallProgress>? progress,
        CancellationToken ct)
    {
        var release = await ResolveMirrorReleaseAsync(mirror, branch, version, ct)
            .ConfigureAwait(false);
        var archive = await DownloadMirrorArchiveAsync(release, progress, ct)
            .ConfigureAwait(false);
        var result = await InstallArchiveAsync(release, archive, force, progress, ct)
            .ConfigureAwait(false);
        return new HytaleMirrorInstall(mirror, result, []);
    }

    private async Task<HytaleClientRelease> ResolveMirrorReleaseAsync(
        HytaleMirror mirror,
        string branch,
        string? version,
        CancellationToken ct)
    {
        var release = await ResolveLatestAsync(mirror, branch, version, ct)
            .ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(release.Sha256))
        {
            throw new HytaleInstallException(
                "The mirror descriptor must declare Pattern.Sha256 or JsonIndex.Sha256 for the "
                + "resolved build; refusing to install unverified mirror bytes.");
        }

        return release;
    }

    private async Task<HytaleInstallResult> InstallArchiveAsync(
        HytaleClientRelease release,
        string archive,
        bool force,
        IProgress<HytaleInstallProgress>? progress,
        CancellationToken ct)
    {
        HytaleInstallResult result;
        if (LooksLikeZip(archive))
        {
            var (gameDirectory, client, hasAssets) = Extract(
                archive,
                release.Patchline,
                force,
                progress,
                ct);
            result = new HytaleInstallResult(
                release.Version,
                release.Patchline,
                archive,
                gameDirectory,
                client,
                hasAssets,
                new FileInfo(archive).Length)
            {
                Build = release.Build,
            };
        }
        else
        {
            var (pwrGame, pwrClient, pwrAssets) = await ApplyPwrAsync(
                archive,
                release.Patchline,
                force,
                progress,
                ct).ConfigureAwait(false);
            result = new HytaleInstallResult(
                release.Version,
                release.Patchline,
                archive,
                pwrGame,
                pwrClient,
                pwrAssets,
                new FileInfo(archive).Length)
            {
                Build = release.Build,
            };
        }

        await RecordAsync(result, release.Source, release.Sha256, ct).ConfigureAwait(false);
        return result;
    }

    private void EnsureInstallTarget(string patchline, bool force)
    {
        var target = Target(patchline);
        if (Directory.Exists(target) && !force)
        {
            throw new HytaleInstallException(
                $"Hytale is already installed at '{target}'. Pass --force to replace it.");
        }
    }

    private static List<HytaleMirror> RankMirrors(
        IReadOnlyList<HytaleMirror> mirrors,
        List<string> skipped)
    {
        var ranked = new List<(HytaleMirror Mirror, int Priority)>();
        foreach (var mirror in mirrors
            .Where(mirror => mirror is not null)
            .GroupBy(mirror => mirror.Id, StringComparer.Ordinal)
            .Select(group => group.First()))
        {
            HytaleMirrorPolicy policy;
            try
            {
                policy = HytaleMirrorResolver.ReadPolicy(mirror.DescriptorJson);
            }
            catch (Exception exception) when (exception is HytaleInstallException
                or System.Text.Json.JsonException)
            {
                skipped.Add($"{mirror.Name} ({mirror.Id}): {exception.Message}");
                continue;
            }

            if (!policy.Enabled)
                continue;
            ranked.Add((mirror, policy.Priority));
        }

        return ranked
            .OrderByDescending(item => item.Priority)
            .ThenBy(item => item.Mirror.Id, StringComparer.Ordinal)
            .Select(item => item.Mirror)
            .ToList();
    }

    private async Task<string> DownloadMirrorArchiveAsync(
        HytaleClientRelease release,
        IProgress<HytaleInstallProgress>? progress,
        CancellationToken ct)
    {
        var cache = Path.Combine(_officialRoot, "downloads");
        var extension = release.DownloadUri.AbsolutePath.EndsWith(
            ".zip", StringComparison.OrdinalIgnoreCase) ? ".zip" : ".pwr";
        var request = new ContentRequest(
            release.DownloadUri,
            cache,
            release.Sha256!,
            "sha256",
            CacheExtension: extension);
        if (release.Headers is { Count: > 0 } headers)
            request = request with { Options = new ContentFetchOptions { Headers = headers } };
        return (await _content.FetchAsync(
            request,
            new Progress(progress),
            ct).ConfigureAwait(false)).Path;
    }

    private sealed class Progress(IProgress<HytaleInstallProgress>? progress)
        : IProgress<ContentProgress>
    {
        public void Report(ContentProgress value) =>
            progress?.Report(new HytaleInstallProgress("download", value.Bytes, value.Total ?? 0));
    }

    private async Task<(string GameDirectory, string Client, bool HasAssets)> ApplyPwrAsync(
        string pwr,
        string patchline,
        bool force,
        IProgress<HytaleInstallProgress>? progress,
        CancellationToken ct)
    {
        var gameRoot = Path.Combine(
            _officialRoot,
            "install",
            patchline,
            "package",
            "game");
        Directory.CreateDirectory(gameRoot);
        var staging = Path.Combine(gameRoot, ".pwr-" + Guid.NewGuid().ToString("n"));
        Directory.CreateDirectory(staging);
        try
        {
            progress?.Report(new HytaleInstallProgress("extract", 0, 0));
            await _butler.ApplyAsync(pwr, staging, ct).ConfigureAwait(false);
            var root = FindGameRoot(staging)
                ?? throw new HytaleInstallException(
                    "The Hytale PWR package did not contain Client/HytaleClient.");
            var client = HytaleLayout.ClientExecutable(root);
            EnsureExecutable(client);
            var assets = Directory.Exists(HytaleLayout.AssetsDirectory(root))
                || File.Exists(HytaleLayout.AssetsArchive(root));
            if (!assets)
            {
                throw new HytaleInstallException(
                    "The Hytale PWR package contained a client but no Assets.zip or Client/Assets.");
            }
            Promote(root, Path.Combine(gameRoot, "latest"), force);
            progress?.Report(new HytaleInstallProgress("done", 0, 0));
            return (
                Path.Combine(gameRoot, "latest"),
                HytaleLayout.ClientExecutable(Path.Combine(gameRoot, "latest")),
                assets);
        }
        finally
        {
            TryDeleteDirectory(staging);
        }
    }

    private static void Promote(string root, string target, bool force)
    {
        var gameRoot = Path.GetDirectoryName(target)
            ?? throw new HytaleInstallException($"'{target}' has no parent directory.");
        RecoverInterruptedTree(gameRoot, target);
        string? backup = null;
        if (Directory.Exists(target))
        {
            if (!force)
                throw new HytaleInstallException(
                    $"Hytale is already installed at '{target}'. Pass --force to replace it.");
            backup = target + ".old-" + Guid.NewGuid().ToString("n");
            Directory.Move(target, backup);
        }
        try
        {
            Directory.Move(root, target);
        }
        catch
        {
            if (backup is not null && !Directory.Exists(target))
                Directory.Move(backup, target);
            throw;
        }

        // Keep the backup until the marker is durable. CleanupAfterRecord removes it only after
        // the new tree has a recorded version and baseline.
    }

    /// <summary>Restores the newest interrupted promotion when `latest` is missing. It never
    /// overwrites a tree that exists.</summary>
    internal static bool RecoverInterruptedTree(string gameRoot, string target)
    {
        if (Directory.Exists(target))
            return false;
        string[] backups;
        try
        {
            backups = Directory.GetDirectories(
                gameRoot,
                Path.GetFileName(target) + ".old-*");
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return false;
        }

        if (backups.Length == 0)
            return false;
        var newest = backups
            .OrderByDescending(Directory.GetLastWriteTimeUtc)
            .First();
        try
        {
            Directory.Move(newest, target);
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>Removes promotion backups and extraction staging only after a marker write
    /// succeeded. A failure before that point keeps the rollback copy.</summary>
    private static void CleanupAfterRecord(string gameDirectory)
    {
        var gameRoot = Path.GetDirectoryName(
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(gameDirectory)));
        if (gameRoot is null)
            return;
        foreach (var directory in SafeDirectories(gameRoot))
        {
            var name = Path.GetFileName(directory);
            if (name.StartsWith("latest.old-", StringComparison.Ordinal)
                || name.StartsWith(".staging-", StringComparison.Ordinal)
                || name.StartsWith(".pwr-", StringComparison.Ordinal))
            {
                TryDeleteDirectory(directory);
            }
        }
    }

    private static string[] SafeDirectories(string root)
    {
        try
        {
            return Directory.GetDirectories(root);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    private static bool LooksLikeZip(string archive)
    {
        using var stream = File.OpenRead(archive);
        var first = stream.ReadByte();
        var second = stream.ReadByte();
        return first == 'P' && second == 'K';
    }

    private static string Patchline(string? value)
    {
        var patchline = string.IsNullOrWhiteSpace(value) ? "release" : value.Trim();
        if (patchline.Length > 32
            || !patchline.All(character =>
                char.IsAsciiLetterOrDigit(character) || character is '-' or '_'))
        {
            throw new HytaleInstallException(
                $"Hytale patchline '{patchline}' is invalid; use letters, digits, '-' or '_'.");
        }

        return patchline;
    }

    private string Target(string patchline) => GameDirectory(patchline);

    private async Task<DeviceAuthorization> BeginDeviceAuthorizationAsync(CancellationToken ct)
    {
        using var response = await _http.PostAsync(
            new Uri($"{_oauthBase}/oauth2/device/auth"),
            new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["client_id"] = DeviceClientId,
                ["scope"] = DeviceScope,
            }),
            ct).ConfigureAwait(false);
        using var document = await ReadJsonAsync(response, "start Hytale sign-in", ct)
            .ConfigureAwait(false);
        var root = document.RootElement;
        var deviceCode = RequiredString(root, "device_code", "Hytale sign-in");
        var userCode = RequiredString(root, "user_code", "Hytale sign-in");
        var verification = RequiredString(root, "verification_uri", "Hytale sign-in");
        var complete = OptionalString(root, "verification_uri_complete") ?? verification;
        var expires = OptionalInt(root, "expires_in") ?? 600;
        var interval = OptionalInt(root, "interval") ?? 5;
        return new DeviceAuthorization(
            deviceCode,
            verification,
            complete,
            userCode,
            Math.Max(1, expires),
            Math.Max(1, interval));
    }

    private async Task<string> WaitForTokenAsync(
        DeviceAuthorization authorization,
        CancellationToken ct)
    {
        var deadline = DateTimeOffset.UtcNow.AddSeconds(authorization.ExpiresInSeconds);
        var interval = TimeSpan.FromSeconds(authorization.IntervalSeconds);
        string? lastError = null;
        while (DateTimeOffset.UtcNow < deadline)
        {
            ct.ThrowIfCancellationRequested();
            await _delay(interval, ct).ConfigureAwait(false);

            using var response = await _http.PostAsync(
                new Uri($"{_oauthBase}/oauth2/token"),
                new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    ["client_id"] = DeviceClientId,
                    ["grant_type"] = "urn:ietf:params:oauth:grant-type:device_code",
                    ["device_code"] = authorization.DeviceCode,
                }),
                ct).ConfigureAwait(false);
            using var document = await ReadJsonAsync(
                response,
                "complete Hytale sign-in",
                ct,
                allowError: true).ConfigureAwait(false);
            var root = document.RootElement;
            if (response.IsSuccessStatusCode)
            {
                return RequiredString(root, "access_token", "Hytale sign-in");
            }

            var error = OptionalString(root, "error") ?? "authorization_failed";
            lastError = OptionalString(root, "error_description");
            if (string.Equals(error, "authorization_pending", StringComparison.Ordinal))
                continue;
            if (string.Equals(error, "slow_down", StringComparison.Ordinal))
            {
                interval += PollSlack;
                continue;
            }
            if (string.Equals(error, "access_denied", StringComparison.Ordinal))
            {
                throw new HytaleInstallException(
                    "Hytale sign-in was denied; run the command again and approve the device.");
            }
            if (string.Equals(error, "expired_token", StringComparison.Ordinal))
                break;

            throw new HytaleInstallException(
                "Hytale sign-in failed"
                + (string.IsNullOrWhiteSpace(lastError) ? "." : $": {lastError}"));
        }

        throw new HytaleInstallException(
            "Hytale sign-in expired before it was approved; run the command again.");
    }

    private async Task<HytaleClientRelease> ResolvePackageAsync(
        string patchline,
        string token,
        CancellationToken ct)
    {
        var versionUri = new Uri(
            $"{_assetBase}/game-assets/version/{Uri.EscapeDataString(patchline)}.json");
        using var versionDocument = await GetJsonWithBearerAsync(versionUri, token, ct)
            .ConfigureAwait(false);
        var manifestUri = Absolute(
            versionUri,
            RequiredString(versionDocument.RootElement, "url", "Hytale version manifest"));
        using var manifestDocument = await GetJsonAsync(manifestUri, ct).ConfigureAwait(false);
        var manifest = manifestDocument.RootElement;
        var version = OptionalString(manifest, "version") ?? "unknown";
        var downloadPath = RequiredString(manifest, "download_url", "Hytale package manifest");
        var sha256 = RequiredString(manifest, "sha256", "Hytale package manifest");

        var assetUri = downloadPath.StartsWith("http", StringComparison.OrdinalIgnoreCase)
            ? new Uri(downloadPath, UriKind.Absolute)
            : new Uri($"{_assetBase}/game-assets/{downloadPath.TrimStart('/')}");
        using var downloadDocument = await GetJsonWithBearerAsync(assetUri, token, ct)
            .ConfigureAwait(false);
        var packageUri = Absolute(
            assetUri,
            RequiredString(downloadDocument.RootElement, "url", "Hytale download response"));

        // The manifest publishes the display version, not the numeric build id the patch endpoint
        // requires. Read the official patch plan once; attach its build only when it names the same
        // display version, so a stale endpoint cannot label a different tree.
        int? build = null;
        try
        {
            var latest = await _patches.ResolveLatestAsync(patchline, token, ct)
                .ConfigureAwait(false);
            if (latest is not null
                && (string.IsNullOrWhiteSpace(latest.VersionName)
                    || SameVersion(latest.VersionName, version)))
            {
                build = latest.Build;
                if (string.Equals(version, "unknown", StringComparison.Ordinal)
                    && !string.IsNullOrWhiteSpace(latest.VersionName))
                {
                    version = latest.VersionName;
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            // A source timeout is optional evidence, not an install failure.
        }
        catch (Exception exception) when (
            exception is HytalePatchException or HttpRequestException or IOException)
        {
            // The install can proceed without a numeric build; a later patch check resolves it
            // from the display version instead of inventing one.
        }

        return new HytaleClientRelease(version, patchline, packageUri, sha256, "official")
        {
            Build = build,
        };
    }

    private static bool SameVersion(string left, string right) =>
        string.Equals(left.Trim(), right.Trim(), StringComparison.OrdinalIgnoreCase);

    private async Task<string> DownloadArchiveAsync(
        string patchline,
        HytaleClientRelease release,
        IProgress<HytaleInstallProgress>? progress,
        CancellationToken ct)
    {
        var cache = Path.Combine(_officialRoot, "downloads");
        Directory.CreateDirectory(cache);
        if (FindCachedArchive(patchline, release.Version, release.Sha256) is { } cached
            && await MatchesAsync(cached, release.Sha256, ct).ConfigureAwait(false))
        {
            progress?.Report(new HytaleInstallProgress("cached", 0, 0));
            return cached;
        }

        var extension = release.DownloadUri.AbsolutePath.EndsWith(
            ".zip", StringComparison.OrdinalIgnoreCase) ? ".zip" : ".pwr";
        // The fetcher re-hashes a cache entry before reuse and continues an interrupted transfer
        // from the bytes already on disk; it never installs bytes that did not match the digest.
        return (await _content.FetchAsync(
            new ContentRequest(
                release.DownloadUri,
                cache,
                release.Sha256!,
                "sha256",
                CacheExtension: extension),
            new Progress(progress),
            ct).ConfigureAwait(false)).Path;
    }

    private static async Task<bool> MatchesAsync(string path, string? sha256, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(sha256))
            return false;
        try
        {
            return string.Equals(
                await AtomicFile.Sha256Async(path, ct).ConfigureAwait(false),
                sha256,
                StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private (string GameDirectory, string Client, bool HasAssets) Extract(
        string archive,
        string patchline,
        bool force,
        IProgress<HytaleInstallProgress>? progress,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var gameRoot = Path.Combine(
            _officialRoot,
            "install",
            patchline,
            "package",
            "game");
        Directory.CreateDirectory(gameRoot);
        var target = Path.Combine(gameRoot, "latest");
        var staging = Path.Combine(gameRoot, ".staging-" + Guid.NewGuid().ToString("n"));
        Directory.CreateDirectory(staging);
        try
        {
            progress?.Report(new HytaleInstallProgress("extract", 0, 0));
            ExtractArchive(archive, staging, ct);
            var root = FindGameRoot(staging)
                ?? throw new HytaleInstallException(
                    "The Hytale archive did not contain Client/HytaleClient.");
            var client = HytaleLayout.ClientExecutable(root);
            EnsureExecutable(client);
            var assets = Directory.Exists(HytaleLayout.AssetsDirectory(root))
                || File.Exists(HytaleLayout.AssetsArchive(root));
            if (!assets)
            {
                throw new HytaleInstallException(
                    "The Hytale archive contained a client but no Assets.zip or Client/Assets.");
            }

            Promote(root, target, force);
            progress?.Report(new HytaleInstallProgress("done", 0, 0));
            return (target, HytaleLayout.ClientExecutable(target), assets);
        }
        finally
        {
            TryDeleteDirectory(staging);
        }
    }

    private static void ExtractArchive(string archive, string destination, CancellationToken ct)
    {
        try
        {
            Archives.Extract(
                archive,
                destination,
                new ArchiveLimits
                {
                    MaxEntries = 100_000,
                    MaxEntryBytes = 2L * 1024 * 1024 * 1024,
                    MaxTotalBytes = 8L * 1024 * 1024 * 1024,
                },
                ct: ct);
        }
        catch (Exception exception) when (exception is PathSafetyException
            or ArchiveLimitException)
        {
            throw new HytaleInstallException(
                $"The Hytale archive contains an unsafe path or invalid entry: {exception.Message}",
                exception);
        }
    }

    private static string? FindGameRoot(string staging)
    {
        var probe = InstallProbe.Find(
            staging,
            new InstallProbeLayout(HytaleLayout.ClientExecutableRelative()));
        return probe.Usable ? probe.Root : null;
    }

    private static void EnsureExecutable(string path)
    {
        if (OperatingSystem.IsWindows())
            return;
        var mode = File.GetUnixFileMode(path);
        File.SetUnixFileMode(
            path,
            mode | UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute);
    }

    private async Task<JsonDocument> GetJsonWithBearerAsync(
        Uri uri,
        string token,
        CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var response = await _http.SendAsync(
            request,
            HttpCompletionOption.ResponseHeadersRead,
            ct).ConfigureAwait(false);
        return await ReadJsonAsync(response, "read the Hytale manifest", ct).ConfigureAwait(false);
    }

    private async Task<JsonDocument> GetJsonAsync(Uri uri, CancellationToken ct)
    {
        using var response = await _http.GetAsync(
            uri,
            HttpCompletionOption.ResponseHeadersRead,
            ct).ConfigureAwait(false);
        return await ReadJsonAsync(response, "read the Hytale manifest", ct).ConfigureAwait(false);
    }

    private static async Task<JsonDocument> ReadJsonAsync(
        HttpResponseMessage response,
        string action,
        CancellationToken ct,
        bool allowError = false)
    {
        if (!allowError)
            EnsureSuccess(response, action);
        try
        {
            return await JsonDocument.ParseAsync(
                await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false),
                cancellationToken: ct).ConfigureAwait(false);
        }
        catch (JsonException)
        {
            throw new HytaleInstallException(
                $"Could not {action}: the server returned an unreadable JSON response.");
        }
    }

    private static void EnsureSuccess(HttpResponseMessage response, string action)
    {
        if (response.IsSuccessStatusCode)
            return;
        throw new HytaleInstallException(
            $"Could not {action}: HTTP {(int)response.StatusCode} {response.ReasonPhrase}.");
    }

    private static Uri Absolute(Uri baseUri, string value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var absolute)
            ? absolute
            : new Uri(baseUri, value);

    private static string RequiredString(JsonElement root, string name, string context) =>
        OptionalString(root, name)
        ?? throw new HytaleInstallException($"The {context} did not contain '{name}'.");

    private static string? OptionalString(JsonElement root, string name)
    {
        if (root.ValueKind != JsonValueKind.Object)
            return null;
        foreach (var property in root.EnumerateObject())
        {
            if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase)
                && property.Value.ValueKind == JsonValueKind.String)
            {
                var value = property.Value.GetString();
                return string.IsNullOrWhiteSpace(value) ? null : value;
            }
        }

        return null;
    }

    private static int? OptionalInt(JsonElement root, string name)
    {
        if (root.ValueKind != JsonValueKind.Object)
            return null;
        foreach (var property in root.EnumerateObject())
        {
            if (!string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
                continue;
            if (property.Value.ValueKind == JsonValueKind.Number
                && property.Value.TryGetInt32(out var value))
            {
                return value;
            }

            if (property.Value.ValueKind == JsonValueKind.String
                && int.TryParse(
                    property.Value.GetString(),
                    NumberStyles.Integer,
                    CultureInfo.InvariantCulture,
                    out value))
            {
                return value;
            }
        }

        return null;
    }

    /// <summary>One exclusive operation per official root, shared by install, mirror install and
    /// update so two writers cannot move the same client tree.</summary>
    internal FileStream AcquireOperationLock()
    {
        Directory.CreateDirectory(_officialRoot);
        var path = Path.Combine(_officialRoot, ".install.lock");
        try
        {
            return new FileStream(
                path,
                FileMode.OpenOrCreate,
                FileAccess.ReadWrite,
                FileShare.None);
        }
        catch (IOException exception)
        {
            throw new HytaleInstallException(
                "Another Hytale install or update is already running for this launcher root; "
                + "wait for it to finish before starting another.",
                exception);
        }
    }

    private static void EnsureFullPwr(string archive)
    {
        if (!Path.GetExtension(archive).Equals(".pwr", StringComparison.OrdinalIgnoreCase))
            return;
        var name = Path.GetFileName(archive);
        var transition = Regex.Match(
            name,
            @"^(?<from>\d+)_to_(?<to>\d+)\.pwr$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
            TimeSpan.FromSeconds(1));
        if (transition.Success
            && int.TryParse(transition.Groups["from"].Value, NumberStyles.Integer,
                CultureInfo.InvariantCulture, out var from)
            && from != 0)
        {
            throw new HytaleInstallException(
                $"'{name}' is a differential patch, not a full build; apply it to an installed "
                + "tree instead of importing it into an empty one.");
        }
        if (name.Contains('~', StringComparison.Ordinal))
        {
            throw new HytaleInstallException(
                $"'{name}' looks like a differential patch, not a full build; apply it to an "
                + "installed tree instead of importing it into an empty one.");
        }
    }

    /// <summary>A numeric version label is the build id; a display label is not invented into
    /// one.</summary>
    internal static int? NumericBuild(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;
        if (int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var plain)
            && plain > 0)
        {
            return plain;
        }
        int build;
        foreach (var pattern in new[]
        {
            @"[_-]to[_-](?<build>\d+)",
            @"^v(?<build>\d+)",
            @"^(?<build>\d+)$",
        })
        {
            var match = Regex.Match(
                value,
                pattern,
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
                TimeSpan.FromSeconds(1));
            if (match.Success
                && int.TryParse(match.Groups["build"].Value, NumberStyles.Integer,
                    CultureInfo.InvariantCulture, out build)
                && build > 0)
            {
                return build;
            }
        }
        return null;
    }

    private async Task<HytaleClientRelease?> TrySignedInReleaseAsync(
        string patchline,
        CancellationToken ct)
    {
        if (AccessToken is null)
            return null;
        string? token;
        try
        {
            token = await AccessToken(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            return null;
        }

        if (string.IsNullOrWhiteSpace(token))
            return null;
        try
        {
            return await ResolveLatestAsync(patchline, token, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (
            exception is HytaleException or HttpRequestException or IOException)
        {
            // The account may lack game access while the device-code downloader still admits
            // this machine. The device flow is the documented fallback; its error is the one the
            // person sees if both fail.
            return null;
        }
    }

    private static string SafeName(string value)
    {
        var safe = new string(value
            .Select(character =>
                char.IsAsciiLetterOrDigit(character) || character is '.' or '-' or '_'
                    ? character
                    : '_')
            .ToArray()).Trim('_');
        return safe.Length == 0 ? "package" : safe[..Math.Min(safe.Length, 80)];
    }

    private async Task RecordAsync(
        HytaleInstallResult result,
        string source,
        string? sha256,
        CancellationToken ct)
    {
        var marker = await HytaleClientMarker.CreateAsync(
            result.GameDirectory,
            result.Version,
            result.Patchline,
            sha256,
            source,
            result.Build,
            ct).ConfigureAwait(false);
        await HytaleClientMarker.WriteAsync(
            MarkerPath(result.Patchline),
            marker,
            ct).ConfigureAwait(false);
        CleanupAfterRecord(result.GameDirectory);
    }

    private static async Task<string?> TryHashAsync(string path, CancellationToken ct)
    {
        try
        {
            return await AtomicFile.Sha256Async(path, ct).ConfigureAwait(false);
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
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
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private sealed record DeviceAuthorization(
        string DeviceCode,
        string VerificationUri,
        string VerificationUriComplete,
        string UserCode,
        int ExpiresInSeconds,
        int IntervalSeconds);
}

/// <summary>One actionable install failure, never containing an access token or device code.</summary>
public sealed class HytaleInstallException : HytaleException
{
    /// <summary>Creates one install failure.</summary>
    public HytaleInstallException(string message) : base(message)
    {
    }

    /// <summary>Creates one install failure with its cause.</summary>
    public HytaleInstallException(string message, Exception inner) : base(message, inner)
    {
    }
}
