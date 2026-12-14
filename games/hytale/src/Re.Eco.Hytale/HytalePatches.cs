using System.Globalization;
using System.Net.Http.Headers;
using System.Text.Json;
using Re.GameKit;

namespace Re.Eco.Hytale;

/// <summary>One signed step of Hytale's official patch chain. <see cref="From"/> and
/// <see cref="To"/> are the numeric build ids the patch endpoint uses; <see cref="VersionName"/>
/// is the human-readable build label when the endpoint publishes one.</summary>
internal sealed record HytalePatchStep(
    int From,
    int To,
    Uri Pwr,
    Uri? PwrHead,
    Uri? Sig,
    string? VersionName,
    IReadOnlyDictionary<string, string>? Headers = null)
{
    /// <summary>The file name a cached patch uses; it never contains a URL or a token.</summary>
    internal string CacheName => $"{From}-to-{To}";
}

/// <summary>One resolvable patch route from an installed build to the newest published build.
/// Steps are ordered and each step starts where the previous one ended.</summary>
internal sealed record HytalePatchPlan(
    string Patchline,
    int FromBuild,
    IReadOnlyList<HytalePatchStep> Steps)
{
    /// <summary>The build the last step produces.</summary>
    internal int TargetBuild => Steps.Count == 0 ? FromBuild : Steps[^1].To;

    /// <summary>The display label of the target build, when the endpoint published one.</summary>
    internal string? TargetVersion => Steps.Count == 0 ? null : Steps[^1].VersionName;

    /// <summary>Stops the route before the first step that would pass the requested build.</summary>
    internal HytalePatchPlan? LimitToBuild(int? target)
    {
        if (target is null)
            return this;
        var steps = new List<HytalePatchStep>();
        foreach (var step in Steps)
        {
            if (step.To > target)
                break;
            steps.Add(step);
        }

        if (steps.Count == 0)
            return null;
        if (steps[^1].To != target)
            return null;
        return this with { Steps = steps };
    }

    /// <summary>Stops the route at the first step whose display label matches, or returns null when
    /// the requested label is not on this route.</summary>
    internal HytalePatchPlan? LimitToVersion(string? target)
    {
        if (string.IsNullOrWhiteSpace(target))
            return this;
        var steps = new List<HytalePatchStep>();
        foreach (var step in Steps)
        {
            steps.Add(step);
            if (string.Equals(step.VersionName, target.Trim(), StringComparison.OrdinalIgnoreCase))
                return this with { Steps = steps };
        }

        return null;
    }
}

/// <summary>What the official patch endpoint published for one build. A plan that starts at build
/// zero is a full build, not a differential route.</summary>
internal sealed record HytalePatchRelease(int Build, string? VersionName)
{
    /// <summary>The display label, falling back to the numeric build.</summary>
    internal string Label => VersionName ?? Build.ToString(CultureInfo.InvariantCulture);
}

/// <summary>Reads Hytale's official patch endpoint. The endpoint returns signed `.pwr` steps for
/// the current operating system, architecture and patchline. This client never invents a route:
/// it follows the `from`/`to` chain the server published and stops when the chain breaks.</summary>
internal sealed class HytalePatches
{
    /// <summary>The largest patch response this client accepts; the endpoint publishes a short
    /// JSON document, not a package.</summary>
    private const int MaxPlanBytes = 1024 * 1024;

    /// <summary>The largest one patch file accepted. A full build patch can exceed a gigabyte;
    /// differential steps are normally smaller.</summary>
    internal const long MaxPatchBytes = 8L * 1024 * 1024 * 1024;

    /// <summary>The largest wharf signature accepted. It contains block hashes, not file data.</summary>
    internal const long MaxSignatureBytes = 64L * 1024 * 1024;

    /// <summary>The largest total chain this launcher accepts before applying any step.</summary>
    internal const long MaxPatchChainBytes = 16L * 1024 * 1024 * 1024;

    private readonly HttpClient _http;
    private readonly string _assetBase;
    private readonly string _assetHost;
    private readonly HytaleLauncherHeaders _headers;
    private readonly ContentFetcher _content;

    public HytalePatches(
        HttpClient apiHttp,
        HttpClient downloadHttp,
        string assetBase,
        string cacheDirectory)
    {
        _http = apiHttp ?? throw new ArgumentNullException(nameof(apiHttp));
        ArgumentNullException.ThrowIfNull(downloadHttp);
        _assetBase = assetBase.TrimEnd('/');
        _assetHost = new Uri(_assetBase).Host;
        CacheDirectory = Path.GetFullPath(cacheDirectory);
        _headers = new HytaleLauncherHeaders(apiHttp);
        _content = new ContentFetcher(downloadHttp);
    }

    /// <summary>Where observed patch files are cached. The file owner remains the platform content
    /// fetcher; this path is a cache, never an ownership record.</summary>
    public string CacheDirectory { get; }

    /// <summary>The official operating-system segment, or null when this host has no published
    /// Hytale build family.</summary>
    internal static string? PlatformOs(out string arch)
    {
        arch = System.Runtime.InteropServices.RuntimeInformation.OSArchitecture switch
        {
            System.Runtime.InteropServices.Architecture.X64 => "amd64",
            System.Runtime.InteropServices.Architecture.Arm64 => "arm64",
            _ => string.Empty,
        };
        if (arch.Length == 0)
            return null;
        if (OperatingSystem.IsWindows())
            return "windows";
        if (OperatingSystem.IsLinux())
            return "linux";
        if (OperatingSystem.IsMacOS())
            return "darwin";
        return null;
    }

    /// <summary>Whether this host can consume the official patch endpoint.</summary>
    internal static bool SupportsPlatform => PlatformOs(out _) is not null;

    /// <summary>Fetches the newest published build with a downloader access token.</summary>
    public async Task<HytalePatchRelease?> ResolveLatestAsync(
        string patchline,
        string token,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(token);
        var plan = await FetchRawAsync(patchline, 0, token, ct).ConfigureAwait(false);
        if (plan.Steps.Count > 0)
        {
            var last = plan.Steps
                .Where(step => step.To > 0)
                .OrderByDescending(step => step.To)
                .FirstOrDefault();
            if (last is not null)
                return new HytalePatchRelease(last.To, last.VersionName ?? plan.ResponseVersion);
        }

        return plan.ResponseBuild is { } build && build > 0
            ? new HytalePatchRelease(build, plan.ResponseVersion)
            : null;
    }

    /// <summary>Fetches the route the endpoint publishes from one installed build. A response that
    /// starts at a different build is not followed: the caller falls back instead of guessing.</summary>
    public async Task<HytalePatchPlan?> ResolvePlanAsync(
        string patchline,
        int fromBuild,
        string token,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(token);
        if (fromBuild <= 0)
            return null;
        var raw = await FetchRawAsync(patchline, fromBuild, token, ct).ConfigureAwait(false);
        return Chain(raw, fromBuild);
    }

    /// <summary>Fetches the published patch history from build one. It is used only to recover the
    /// numeric build of an install whose marker predates the build field; it never moves files.</summary>
    public async Task<IReadOnlyList<HytalePatchStep>> ResolveHistoryAsync(
        string patchline,
        string token,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(token);
        var raw = await FetchRawAsync(patchline, 1, token, ct).ConfigureAwait(false);
        return [.. raw.Steps.OrderBy(step => step.To)];
    }

    /// <summary>Downloads one patch into the observed-integrity cache. The endpoint publishes no
    /// provider digest, so the host records what it received and re-verifies that sidecar on reuse;
    /// this is corruption evidence, not a signature check.</summary>
    public async Task<VerifiedContent> DownloadAsync(
        HytalePatchStep step,
        IProgress<HytaleInstallProgress>? progress,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(step);
        var result = await _content.FetchObservedAsync(
            new ObservedContentRequest(
                step.Pwr,
                CacheDirectory,
                MaxPatchBytes,
                CacheExtension: ".pwr",
                AllowFileUri: false)
            {
                Options = new ContentFetchOptions { Headers = step.Headers },
            },
            progress is null ? null : new Progress(progress),
            ct).ConfigureAwait(false);
        return result;
    }

    /// <summary>Downloads the optional wharf signature that belongs to one patch step. The
    /// signature is an observed cache entry like the patch; its own block hashes are checked
    /// against the patched tree by <see cref="HytalePatchSignature"/>.</summary>
    public async Task<string?> DownloadSignatureAsync(
        HytalePatchStep step,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(step);
        if (step.Sig is null)
            return null;
        var result = await _content.FetchObservedAsync(
            new ObservedContentRequest(
                step.Sig,
                CacheDirectory,
                MaxSignatureBytes,
                CacheExtension: ".sig",
                AllowFileUri: false)
            {
                Options = new ContentFetchOptions { Headers = step.Headers },
            },
            ct: ct).ConfigureAwait(false);
        return result.Path;
    }

    private static HytalePatchPlan? Chain(HytalePatchResponse raw, int fromBuild)
    {
        var outgoing = new Dictionary<int, HytalePatchStep>();
        foreach (var step in raw.Steps.Where(step => step.From > 0 && step.To > step.From))
        {
            if (outgoing.TryGetValue(step.From, out var existing)
                && existing.To != step.To)
            {
                throw new HytalePatchException(
                    $"The Hytale patch endpoint published two different routes from build "
                    + $"{step.From} ({existing.To} and {step.To}); refusing to choose one.");
            }

            outgoing[step.From] = step;
        }
        var chain = new List<HytalePatchStep>();
        var current = fromBuild;
        var visited = new HashSet<int> { current };
        while (outgoing.TryGetValue(current, out var next))
        {
            chain.Add(next);
            current = next.To;
            if (!visited.Add(current) || chain.Count > 4096)
            {
                throw new HytalePatchException(
                    "The Hytale patch endpoint returned a patch chain with a cycle; refusing to "
                    + "apply it.");
            }
        }

        return chain.Count == 0
            ? null
            : new HytalePatchPlan(raw.Patchline, fromBuild, chain);
    }

    private async Task<HytalePatchResponse> FetchRawAsync(
        string patchline,
        int fromBuild,
        string token,
        CancellationToken ct)
    {
        var os = PlatformOs(out var arch)
            ?? throw new HytalePatchException(
                "Hytale publishes no patch build for this operating system. The full archive "
                + "update path still works.");
        var uri = new Uri(
            $"{_assetBase}/patches/{Uri.EscapeDataString(os)}/{Uri.EscapeDataString(arch)}/"
            + $"{Uri.EscapeDataString(patchline)}/{fromBuild.ToString(CultureInfo.InvariantCulture)}");
        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        await ApplyHeadersAsync(request, ct).ConfigureAwait(false);
        using var response = await _http.SendAsync(
            request,
            HttpCompletionOption.ResponseHeadersRead,
            ct).ConfigureAwait(false);
        if (response.StatusCode is System.Net.HttpStatusCode.Unauthorized
            or System.Net.HttpStatusCode.Forbidden)
        {
            throw new HytalePatchException(
                "The official Hytale patch source rejected the downloader session. Sign in "
                + "again: rl account login hytale");
        }

        if (!response.IsSuccessStatusCode)
        {
            throw new HytalePatchException(
                $"The official Hytale patch source answered HTTP {(int)response.StatusCode} "
                + $"{response.ReasonPhrase} for build {fromBuild}.");
        }

        EnsureOfficialFinal(response);
        using var document = await ReadBoundedJsonAsync(response, ct).ConfigureAwait(false);
        return Parse(document.RootElement, patchline);
    }

    private void EnsureOfficialFinal(HttpResponseMessage response)
    {
        var final = response.RequestMessage?.RequestUri;
        if (final is null)
            return;
        if (!string.Equals(final.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)
            || !string.IsNullOrEmpty(final.UserInfo)
            || !final.IsDefaultPort
            || !IsOfficialHost(final.Host))
        {
            throw new HytalePatchException(
                $"The official Hytale patch request was redirected to '{final.Host}', which is "
                + "not the official patch host; refusing to read it.");
        }
    }

    private async Task ApplyHeadersAsync(HttpRequestMessage request, CancellationToken ct)
    {
        try
        {
            await _headers.ApplyAsync(request, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            // The launcher version endpoint is an enhancement. A failed lookup must not block a
            // signed-in patch call; the endpoint sees the conservative "unknown" identity.
            HytaleLauncherHeaders.Apply(request, HytaleLauncherHeaders.UnknownVersion);
        }
    }

    private static async Task<JsonDocument> ReadBoundedJsonAsync(
        HttpResponseMessage response,
        CancellationToken ct)
    {
        if (response.Content.Headers.ContentLength is > MaxPlanBytes)
        {
            throw new HytalePatchException(
                "The official Hytale patch source returned an oversized plan; refusing to read it.");
        }

        await using var source = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var buffer = new MemoryStream();
        var chunk = new byte[16 * 1024];
        var total = 0;
        while (true)
        {
            var read = await source.ReadAsync(chunk, ct).ConfigureAwait(false);
            if (read == 0)
                break;
            total += read;
            if (total > MaxPlanBytes)
            {
                throw new HytalePatchException(
                    "The official Hytale patch source returned an oversized plan; refusing to "
                    + "read it.");
            }

            await buffer.WriteAsync(chunk.AsMemory(0, read), ct).ConfigureAwait(false);
        }

        buffer.Position = 0;
        try
        {
            return await JsonDocument.ParseAsync(buffer, cancellationToken: ct)
                .ConfigureAwait(false);
        }
        catch (JsonException)
        {
            throw new HytalePatchException(
                "The official Hytale patch source returned an unreadable plan.");
        }
    }

    private HytalePatchResponse Parse(JsonElement root, string patchline)
    {
        if (root.ValueKind != JsonValueKind.Object)
        {
            throw new HytalePatchException(
                "The official Hytale patch source returned a non-object plan.");
        }

        var steps = new List<HytalePatchStep>();
        if (root.TryGetProperty("steps", out var values)
            && values.ValueKind == JsonValueKind.Array)
        {
            foreach (var value in values.EnumerateArray())
            {
                if (value.ValueKind != JsonValueKind.Object)
                {
                    throw new HytalePatchException(
                        "The official Hytale patch source returned a malformed step.");
                }

                var from = Int(value, "from")
                    ?? throw new HytalePatchException(
                        "A Hytale patch step did not publish its starting build.");
                var to = Int(value, "to")
                    ?? throw new HytalePatchException(
                        "A Hytale patch step did not publish its target build.");
                if (from < 0 || to <= from)
                {
                    throw new HytalePatchException(
                        $"A Hytale patch step published the invalid range {from}->{to}.");
                }

                var pwr = Text(value, "pwr")
                    ?? throw new HytalePatchException(
                        $"The Hytale patch step {from}->{to} did not publish a patch URL.");
                steps.Add(new HytalePatchStep(
                    from,
                    to,
                    Https(pwr, "patch"),
                    OptionalHttps(Text(value, "pwrHead"), "patch head"),
                    OptionalHttps(Text(value, "sig"), "patch signature"),
                    Text(value, "versionName")
                        ?? Text(value, "version")
                        ?? NestedText(value, "meta", "versionName", "version", "name")
                        ?? NestedText(value, "metadata", "versionName", "version", "name")));
            }
        }

        return new HytalePatchResponse(
            patchline,
            steps,
            Int(root, "build") ?? Int(root, "to"),
            Text(root, "versionName")
                ?? Text(root, "version")
                ?? NestedText(root, "meta", "versionName", "version", "name")
                ?? NestedText(root, "metadata", "versionName", "version", "name"));
    }

    private static int? Int(JsonElement element, string name)
    {
        foreach (var property in element.EnumerateObject())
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

    private static string? Text(JsonElement element, string name)
    {
        foreach (var property in element.EnumerateObject())
        {
            if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase)
                && property.Value.ValueKind == JsonValueKind.String)
            {
                var value = property.Value.GetString()?.Trim();
                return string.IsNullOrEmpty(value) ? null : value;
            }
        }

        return null;
    }

    private static string? NestedText(JsonElement element, string container, params string[] names)
    {
        foreach (var property in element.EnumerateObject())
        {
            if (!string.Equals(property.Name, container, StringComparison.OrdinalIgnoreCase)
                || property.Value.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            foreach (var name in names)
            {
                var value = Text(property.Value, name);
                if (value is not null)
                    return value;
            }
        }

        return null;
    }

    private Uri Https(string value, string context)
    {
        if (!Uri.TryCreate(value.Trim(), UriKind.Absolute, out var uri)
            || !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)
            || !string.IsNullOrEmpty(uri.UserInfo)
            || !uri.IsDefaultPort)
        {
            throw new HytalePatchException(
                $"The official Hytale patch source published a {context} URL that is not HTTPS; "
                + "refusing to download it.");
        }

        if (!IsOfficialHost(uri.Host))
        {
            throw new HytalePatchException(
                $"The official Hytale patch source published a {context} URL on '{uri.Host}', "
                + "which is not the official patch host; refusing to download it.");
        }

        return uri;
    }

    private bool IsOfficialHost(string host) =>
        string.Equals(host, _assetHost, StringComparison.OrdinalIgnoreCase)
        || string.Equals(host, "hytale.com", StringComparison.OrdinalIgnoreCase)
        || host.EndsWith(".hytale.com", StringComparison.OrdinalIgnoreCase);

    private Uri? OptionalHttps(string? value, string context) =>
        string.IsNullOrWhiteSpace(value) ? null : Https(value, context);

    private sealed record HytalePatchResponse(
        string Patchline,
        IReadOnlyList<HytalePatchStep> Steps,
        int? ResponseBuild,
        string? ResponseVersion);

    private sealed class Progress(IProgress<HytaleInstallProgress> progress)
        : IProgress<ContentProgress>
    {
        public void Report(ContentProgress value) =>
            progress.Report(new HytaleInstallProgress("patch", value.Bytes, value.Total ?? 0));
    }
}

/// <summary>An actionable failure from the official patch endpoint. It never carries the access
/// token or a signed URL.</summary>
public sealed class HytalePatchException : HytaleException
{
    public HytalePatchException(string message) : base(message)
    {
    }

    public HytalePatchException(string message, Exception inner) : base(message, inner)
    {
    }
}
