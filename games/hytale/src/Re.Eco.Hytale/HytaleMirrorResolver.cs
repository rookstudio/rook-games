using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Re.GameKit;

namespace Re.Eco.Hytale;

/// <summary>One full build a user mirror advertises for this machine.</summary>
public sealed record HytaleMirrorBuild(
    string Version,
    string Branch,
    Uri DownloadUri,
    string? Sha256,
    IReadOnlyDictionary<string, string>? Headers = null);

/// <summary>Source policy carried by a mirror descriptor. Priority is a ranking hint; Enabled
/// lets an operator keep a descriptor without offering it to automatic source selection.</summary>
public sealed record HytaleMirrorSpeedTest(
    Uri? PingUri,
    TimeSpan Timeout,
    long SampleBytes);

public sealed record HytaleMirrorCache(
    TimeSpan IndexTtl,
    TimeSpan SpeedTestTtl);

public sealed record HytaleMirrorPolicy(
    int Priority,
    bool Enabled,
    IReadOnlyDictionary<string, string>? Headers,
    HytaleMirrorSpeedTest? SpeedTest = null,
    HytaleMirrorCache? Cache = null);

/// <summary>Reads HyPrism-compatible <c>.mirror.json</c> descriptors and resolves one full build or
/// one differential patch plan. A patch route is only followed when the descriptor publishes it
/// (Pattern.DiffPatchUrl or a grouped json-index patch group); the resolver never invents steps.
/// A PWR file is still applied by Butler and verified by the host before any client is recorded.</summary>
public sealed partial class HytaleMirrorResolver
{
    private readonly HttpClient _http;
    private readonly string _os;
    private readonly string _arch;
    private readonly ArtifactCache _cache;

    /// <summary>Creates a resolver for the current platform.</summary>
    public HytaleMirrorResolver(HttpClient http, ArtifactCache? cache = null)
        : this(
            http,
            OperatingSystem.IsWindows() ? "windows" : OperatingSystem.IsMacOS() ? "darwin" : "linux",
            System.Runtime.InteropServices.RuntimeInformation.OSArchitecture
                == System.Runtime.InteropServices.Architecture.Arm64
                ? "arm64"
                : "amd64",
            cache)
    {
    }

    internal HytaleMirrorResolver(
        HttpClient http,
        string os,
        string arch,
        ArtifactCache? cache = null)
    {
        _http = http ?? throw new ArgumentNullException(nameof(http));
        _os = os;
        _arch = arch;
        _cache = cache ?? new ArtifactCache();
    }

    /// <summary>Loads a descriptor from a local file, an HTTPS URL, or inline JSON. URL loading
    /// requires an explicit network grant.</summary>
    public async Task<string> LoadDescriptorAsync(
        string source,
        bool allowNetwork,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(source);
        var value = source.Trim();
        if (File.Exists(value))
        {
            var loaded = await File.ReadAllTextAsync(Path.GetFullPath(value), ct)
                .ConfigureAwait(false);
            Validate(loaded);
            return loaded;
        }
        if (value.StartsWith('{'))
        {
            Validate(value);
            return value;
        }

        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp))
        {
            throw new HytaleInstallException(
                $"Mirror source '{value}' is not a file, an HTTPS URL or inline JSON.");
        }
        if (uri.Scheme == Uri.UriSchemeHttp && !uri.IsLoopback)
        {
            throw new HytaleInstallException(
                "A remote Hytale mirror descriptor must use HTTPS.");
        }
        if (!allowNetwork)
        {
            throw new HytaleInstallException(
                "Loading a remote mirror descriptor needs --allow-download.");
        }

        using var response = await _http.GetAsync(uri, ct).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            throw new HytaleInstallException(
                $"Could not load the Hytale mirror descriptor: HTTP "
                + $"{(int)response.StatusCode} {response.ReasonPhrase}.");
        }
        var text = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        Validate(text);
        return text;
    }

    /// <summary>Reads a descriptor's source policy without resolving a build. Both Hytale
    /// descriptor forms use the same priority, enablement and header contract.</summary>
    public static HytaleMirrorPolicy ReadPolicy(string descriptorJson)
    {
        using var document = Parse(descriptorJson);
        return ReadPolicy(document.RootElement);
    }

    /// <summary>Validates a supported pattern or json-index descriptor. A descriptor without a
    /// checksum is still invalid for installation; resolution reports that separately so the
    /// listing surface can explain it.</summary>
    public static void Validate(string descriptorJson)
    {
        using var document = Parse(descriptorJson);
        var root = document.RootElement;
        if (TryProperty(root, "SchemaVersion", out var schema)
            && (schema.ValueKind != JsonValueKind.Number || !schema.TryGetInt32(out var version)
                || version != 1))
        {
            throw new HytaleInstallException("A Hytale mirror descriptor must use SchemaVersion 1.");
        }

        ReadPolicy(root);
        var sourceType = Text(root, "SourceType") ?? "pattern";
        if (string.Equals(sourceType, "json-index", StringComparison.OrdinalIgnoreCase))
        {
            if (!TryObject(root, "JsonIndex", out var index)
                || string.IsNullOrWhiteSpace(Text(index, "ApiUrl")))
            {
                throw new HytaleInstallException(
                    "A json-index mirror descriptor needs JsonIndex.ApiUrl.");
            }
            if (!string.Equals(Text(index, "Structure") ?? "flat", "flat",
                    StringComparison.OrdinalIgnoreCase)
                && !string.Equals(Text(index, "Structure"), "grouped",
                    StringComparison.OrdinalIgnoreCase))
            {
                throw new HytaleInstallException(
                    "JsonIndex.Structure must be 'flat' or 'grouped'.");
            }
            ReadDiffBasedBranches(index);
            return;
        }

        if (!string.Equals(sourceType, "pattern", StringComparison.OrdinalIgnoreCase))
        {
            throw new HytaleInstallException(
                $"Mirror source type '{sourceType}' is not supported; use pattern or json-index.");
        }

        if (!TryObject(root, "Pattern", out var pattern))
            throw new HytaleInstallException("The mirror descriptor has no Pattern section.");
        if (TryProperty(pattern, "DiffPatchUrl", out var diffValue)
            && diffValue.ValueKind != JsonValueKind.String)
        {
            throw new HytaleInstallException("Pattern.DiffPatchUrl must be a string template.");
        }

        var fullBuildUrl = Text(pattern, "FullBuildUrl");
        var diffPatchUrl = Text(pattern, "DiffPatchUrl");
        if (string.IsNullOrWhiteSpace(fullBuildUrl) && string.IsNullOrWhiteSpace(diffPatchUrl))
        {
            throw new HytaleInstallException(
                "The mirror descriptor has no Pattern.FullBuildUrl or Pattern.DiffPatchUrl.");
        }

        ReadDiffBasedBranches(pattern);
        var baseUrl = Text(pattern, "BaseUrl");
        var fullAbsolute = fullBuildUrl is not null
            && Uri.TryCreate(fullBuildUrl, UriKind.Absolute, out _);
        var diffAbsolute = diffPatchUrl is not null
            && Uri.TryCreate(diffPatchUrl, UriKind.Absolute, out _);
        if (string.IsNullOrWhiteSpace(baseUrl)
            && !fullAbsolute
            && !diffAbsolute)
        {
            throw new HytaleInstallException(
                "The mirror descriptor has no Pattern.BaseUrl and neither build template is absolute.");
        }

        if (!string.IsNullOrWhiteSpace(diffPatchUrl)
            && !diffAbsolute
            && string.IsNullOrWhiteSpace(baseUrl))
        {
            throw new HytaleInstallException(
                "Pattern.DiffPatchUrl is relative but the descriptor has no Pattern.BaseUrl.");
        }
    }

    /// <summary>Resolves an ordered differential patch plan from one installed baseline through the
    /// mirror's published patch route. The chain starts at <paramref name="baselineVersion"/> (never
    /// a fabricated build zero) and ends at <paramref name="targetVersion"/> or the newest reachable
    /// target. A descriptor without a patch route is refused instead of being guessed.</summary>
    /// <exception cref="HytaleInstallException">The descriptor has no usable patch route.</exception>
    public async Task<ArtifactPatchPlan> ResolvePatchPlanAsync(
        string descriptorJson,
        string branch,
        string baselineVersion,
        string? targetVersion = null,
        CancellationToken ct = default)
    {
        Validate(descriptorJson);
        using var document = Parse(descriptorJson);
        var root = document.RootElement;
        var headers = ReadHeaders(root);
        var target = string.IsNullOrWhiteSpace(targetVersion) ? null : targetVersion.Trim();
        if (string.Equals(Text(root, "SourceType"), "json-index",
                StringComparison.OrdinalIgnoreCase))
        {
            return await ResolveJsonIndexPatchPlanAsync(
                root, branch, baselineVersion, target, headers, ct).ConfigureAwait(false);
        }

        return await ResolvePatternPatchPlanAsync(
            root, branch, baselineVersion, target, headers, ct).ConfigureAwait(false);
    }

    private async Task<ArtifactPatchPlan> ResolvePatternPatchPlanAsync(
        JsonElement root,
        string branch,
        string baselineVersion,
        string? targetVersion,
        IReadOnlyDictionary<string, string>? headers,
        CancellationToken ct)
    {
        var pattern = Object(root, "Pattern")
            ?? throw new HytaleInstallException("The mirror descriptor has no Pattern section.");
        var diffTemplate = Text(pattern, "DiffPatchUrl");
        if (string.IsNullOrWhiteSpace(diffTemplate))
        {
            throw new HytaleInstallException(
                "The mirror descriptor has no Pattern.DiffPatchUrl patch route.");
        }

        var baseline = ParsePatchBuild(baselineVersion, "baseline");
        var target = ParseOptionalPatchBuild(targetVersion, "target");
        var baseUrl = Text(pattern, "BaseUrl") ?? string.Empty;
        var mappedOs = Map(pattern, "OsMapping", _os);
        var mappedArch = Map(pattern, "ArchMapping", _arch);
        var mappedBranch = Map(pattern, "BranchMapping", branch);
        var versions = await DiscoverVersionsAsync(
            pattern,
            baseUrl,
            mappedOs,
            mappedArch,
            mappedBranch,
            branch,
            headers,
            ReadCache(root).IndexTtl,
            ct).ConfigureAwait(false);
        var published = versions
            .Select(value => ParseOptionalPatchBuild(value, "mirror version"))
            .Where(value => value is not null)
            .Select(value => value!.Value)
            .Where(value => value > baseline)
            .Distinct()
            .Order()
            .ToArray();
        if (target is null)
        {
            target = published.LastOrDefault();
            if (target is null || target <= baseline)
            {
                throw new HytaleInstallException(
                    $"The Hytale mirror publishes no differential patch after build {baseline} "
                    + $"for {branch}.");
            }
        }

        var targetBuild = target.GetValueOrDefault();
        var chain = published.Where(value => value <= targetBuild).ToArray();
        if (chain.Length == 0 || chain[^1] != targetBuild)
        {
            throw new HytaleInstallException(
                $"The Hytale mirror publishes no differential route from build {baseline} to "
                + $"build {targetBuild} for {branch}.");
        }

        var signatureTemplate = Text(pattern, "SignatureUrl");
        var steps = new List<ArtifactPatchStep>(chain.Length);
        var previous = baseline;
        foreach (var version in chain)
        {
            ct.ThrowIfCancellationRequested();
            var number = version.ToString(CultureInfo.InvariantCulture);
            var previousNumber = previous.ToString(CultureInfo.InvariantCulture);
            var expanded = Expand(
                diffTemplate,
                baseUrl,
                mappedOs,
                mappedArch,
                mappedBranch,
                number,
                previousNumber,
                number);
            var url = Absolute(baseUrl, expanded)
                ?? throw new HytaleInstallException(
                    $"The mirror produced an invalid differential patch URL '{expanded}'.");
            RequireHttps(url, "differential patch");
            Uri? signature = null;
            if (!string.IsNullOrWhiteSpace(signatureTemplate))
            {
                var signatureText = Expand(
                    signatureTemplate,
                    baseUrl,
                    mappedOs,
                    mappedArch,
                    mappedBranch,
                    number,
                    previousNumber,
                    number);
                signature = Absolute(baseUrl, signatureText)
                    ?? throw new HytaleInstallException(
                        $"The mirror produced an invalid patch signature URL '{signatureText}'.");
                RequireHttps(signature, "patch signature");
            }

            steps.Add(new ArtifactPatchStep(
                previousNumber,
                number,
                url,
                Headers: null,
                SignatureUrl: signature));
            previous = version;
        }

        var plan = new ArtifactPatchPlan(
            baseline.ToString(CultureInfo.InvariantCulture),
            steps,
            targetBuild.ToString(CultureInfo.InvariantCulture),
            Headers: headers);
        ArtifactPolicy.ValidatePatchPlan(plan);
        return plan;
    }

    private async Task<ArtifactPatchPlan> ResolveJsonIndexPatchPlanAsync(
        JsonElement root,
        string branch,
        string baselineVersion,
        string? targetVersion,
        IReadOnlyDictionary<string, string>? headers,
        CancellationToken ct)
    {
        var baseline = ParsePatchBuild(baselineVersion, "baseline");
        var target = ParseOptionalPatchBuild(targetVersion, "target");
        using var index = await LoadJsonIndexAsync(root, headers, ct).ConfigureAwait(false);
        var config = Object(root, "JsonIndex")
            ?? throw new HytaleInstallException("The mirror descriptor has no JsonIndex section.");
        var apiUrl = Absolute(string.Empty, Text(config, "ApiUrl") ?? string.Empty)
            ?? throw new HytaleInstallException("JsonIndex.ApiUrl is not an absolute URL.");
        RequireHttps(apiUrl, "json index");
        var structure = Text(config, "Structure") ?? "flat";
        if (JsonIndexPatchNode(
                index.RootElement, config, branch, structure) is not { } patchNode)
        {
            throw new HytaleInstallException(
                $"The json-index mirror publishes no patch entries for {branch}.");
        }

        var regex = DiffNameRegex(config, branch);
        var edges = new Dictionary<int, List<IndexPatchEdge>>();
        foreach (var property in patchNode.EnumerateObject())
        {
            var match = regex.Match(property.Name);
            if (!match.Success
                || !int.TryParse(match.Groups["from"].Value, NumberStyles.Integer,
                    CultureInfo.InvariantCulture, out var from)
                || !int.TryParse(match.Groups["to"].Value, NumberStyles.Integer,
                    CultureInfo.InvariantCulture, out var to)
                || from < 0
                || to <= from)
            {
                continue;
            }

            var urlText = IndexEntryValue(property.Value);
            if (string.IsNullOrWhiteSpace(urlText))
                continue;
            var url = Absolute(apiUrl.ToString(), urlText)
                ?? throw new HytaleInstallException(
                    $"The json-index mirror produced an invalid patch URL '{urlText}'.");
            RequireHttps(url, "json-index patch");
            Uri? signature = null;
            var signatureText = IndexEntryProperty(property.Value, "sig", "signature", "signatureUrl");
            if (!string.IsNullOrWhiteSpace(signatureText))
            {
                signature = Absolute(apiUrl.ToString(), signatureText)
                    ?? throw new HytaleInstallException(
                        $"The json-index mirror produced an invalid patch signature URL "
                        + $"'{signatureText}'.");
                RequireHttps(signature, "json-index patch signature");
            }

            var digest = IndexEntryProperty(property.Value, "sha256", "sha", "digest");
            if (!string.IsNullOrWhiteSpace(digest) && !IsSha256(digest))
            {
                throw new HytaleInstallException(
                    $"The json-index patch '{property.Name}' publishes an invalid SHA-256 digest.");
            }

            if (!edges.TryGetValue(from, out var outgoing))
                edges[from] = outgoing = [];
            outgoing.Add(new IndexPatchEdge(from, to, url, digest, signature));
        }

        if (edges.Count == 0)
        {
            throw new HytaleInstallException(
                $"The json-index mirror publishes no readable patch entries for {branch}.");
        }

        target ??= HighestReachable(edges, baseline);
        if (target is null || target <= baseline)
        {
            throw new HytaleInstallException(
                $"The json-index mirror publishes no differential route after build {baseline} "
                + $"for {branch}.");
        }

        var targetBuild = target.GetValueOrDefault();
        var path = FindPatchPath(edges, baseline, targetBuild);
        if (path.Count == 0)
        {
            throw new HytaleInstallException(
                $"The json-index mirror publishes no differential route from build {baseline} "
                + $"to build {targetBuild} for {branch}.");
        }

        var steps = path.Select(edge => new ArtifactPatchStep(
            edge.From.ToString(CultureInfo.InvariantCulture),
            edge.To.ToString(CultureInfo.InvariantCulture),
            edge.Url,
            ProviderDigest: edge.Digest,
            Headers: null,
            SignatureUrl: edge.Signature)).ToArray();
        var plan = new ArtifactPatchPlan(
            baseline.ToString(CultureInfo.InvariantCulture),
            steps,
            targetBuild.ToString(CultureInfo.InvariantCulture),
            Headers: headers);
        ArtifactPolicy.ValidatePatchPlan(plan);
        return plan;
    }

    /// <summary>Resolves the newest full build, or the requested version, for one branch.</summary>
    public async Task<HytaleMirrorBuild> ResolveAsync(
        string descriptorJson,
        string branch,
        string? version = null,
        CancellationToken ct = default)
    {
        Validate(descriptorJson);
        using var document = Parse(descriptorJson);
        var root = document.RootElement;
        var headers = ReadHeaders(root);
        if (string.Equals(Text(root, "SourceType"), "json-index",
                StringComparison.OrdinalIgnoreCase))
        {
            return await ResolveJsonIndexAsync(root, branch, version, headers, ct)
                .ConfigureAwait(false);
        }

        var pattern = Object(root, "Pattern")
            ?? throw new HytaleInstallException("The mirror descriptor has no Pattern section.");
        var baseUrl = Text(pattern, "BaseUrl") ?? string.Empty;
        var mappedBranch = Map(pattern, "BranchMapping", branch);
        var mappedOs = Map(pattern, "OsMapping", _os);
        var mappedArch = Map(pattern, "ArchMapping", _arch);
        var selected = string.IsNullOrWhiteSpace(version)
            ? NewestFromStrings(await DiscoverVersionsAsync(
                pattern,
                baseUrl,
                mappedOs,
                mappedArch,
                mappedBranch,
                branch,
                headers,
                ReadCache(root).IndexTtl,
                ct).ConfigureAwait(false))
            : version.Trim();
        var template = Text(pattern, "FullBuildUrl")
            ?? throw new HytaleInstallException("The mirror descriptor has no Pattern.FullBuildUrl.");
        var url = Expand(
            template,
            baseUrl,
            mappedOs,
            mappedArch,
            mappedBranch,
            selected);
        var download = Absolute(baseUrl, url)
            ?? throw new HytaleInstallException(
                $"The mirror produced an invalid full-build URL '{url}'.");
        RequireHttps(download, "full-build download");
        var checksum = Text(pattern, "Sha256");
        if (checksum is not null)
        {
            checksum = Expand(
                checksum,
                baseUrl,
                mappedOs,
                mappedArch,
                mappedBranch,
                selected);
            if (!IsSha256(checksum))
            {
                if (Absolute(baseUrl, checksum) is not { } checksumUri)
                {
                    throw new HytaleInstallException(
                        $"The mirror's checksum reference '{checksum}' is not an absolute URL.");
                }
                RequireHttps(checksumUri, "checksum");
                checksum = await ReadChecksumAsync(checksumUri, headers, ct).ConfigureAwait(false);
            }
        }
        return new HytaleMirrorBuild(selected, branch, download, checksum, headers);
    }

    private async Task<HytaleMirrorBuild> ResolveJsonIndexAsync(
        JsonElement root,
        string branch,
        string? version,
        IReadOnlyDictionary<string, string>? headers,
        CancellationToken ct)
    {
        using var index = await LoadJsonIndexAsync(root, headers, ct).ConfigureAwait(false);
        var config = Object(root, "JsonIndex")
            ?? throw new HytaleInstallException("The mirror descriptor has no JsonIndex section.");
        var files = JsonIndexFiles(index.RootElement, config, branch);
        var pattern = Text(Object(config, "FileNamePattern"), "Full") ?? "v{version}-{os}-{arch}.pwr";
        var builds = JsonIndexBuilds(files, pattern);
        var selected = string.IsNullOrWhiteSpace(version)
            ? builds.OrderDescending().FirstOrDefault()
            : int.TryParse(version.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture,
                out var requested)
                ? requested
                : throw new HytaleInstallException(
                    $"The json-index mirror needs a numeric build; '{version}' is not one.");
        if (selected == 0 || !builds.Contains(selected))
        {
            throw new HytaleInstallException(
                $"The json-index mirror publishes no full build {selected} for {branch}.");
        }
        var key = Expand(pattern, string.Empty, _os, _arch, branch,
            selected.ToString(CultureInfo.InvariantCulture));
        var url = files.FirstOrDefault(item => string.Equals(
            item.Key, key, StringComparison.OrdinalIgnoreCase)).Value;
        if (string.IsNullOrWhiteSpace(url))
        {
            throw new HytaleInstallException(
                $"The json-index mirror has no file '{key}' for {branch}.");
        }
        var apiUrl = Absolute(string.Empty, Text(config, "ApiUrl") ?? string.Empty)
            ?? throw new HytaleInstallException("JsonIndex.ApiUrl is not an absolute URL.");
        RequireHttps(apiUrl, "json index");
        var download = Absolute(apiUrl.ToString(), url)
            ?? throw new HytaleInstallException(
                $"The json-index mirror produced an invalid download URL '{url}'.");
        RequireHttps(download, "json-index download");
        var checksum = Text(config, "Sha256");
        if (!string.IsNullOrWhiteSpace(checksum))
        {
            checksum = Expand(checksum, apiUrl.ToString(), _os, _arch, branch,
                selected.ToString(CultureInfo.InvariantCulture));
            if (!IsSha256(checksum))
            {
                if (Absolute(apiUrl.ToString(), checksum) is not { } checksumUri)
                {
                    throw new HytaleInstallException(
                        $"The json-index checksum reference '{checksum}' is not an absolute URL.");
                }
                RequireHttps(checksumUri, "json-index checksum");
                checksum = await ReadChecksumAsync(checksumUri, headers, ct).ConfigureAwait(false);
            }
        }
        return new HytaleMirrorBuild(
            selected.ToString(CultureInfo.InvariantCulture), branch, download, checksum, headers);
    }

    private async Task<IReadOnlyList<string>> ListJsonIndexVersionsAsync(
        JsonElement root,
        string branch,
        CancellationToken ct)
    {
        var headers = ReadHeaders(root);
        using var index = await LoadJsonIndexAsync(root, headers, ct).ConfigureAwait(false);
        var config = Object(root, "JsonIndex")
            ?? throw new HytaleInstallException("The mirror descriptor has no JsonIndex section.");
        var pattern = Text(Object(config, "FileNamePattern"), "Full") ?? "v{version}-{os}-{arch}.pwr";
        var builds = JsonIndexBuilds(JsonIndexFiles(index.RootElement, config, branch), pattern);
        var structure = Text(config, "Structure") ?? "flat";
        if (JsonIndexPatchNode(index.RootElement, config, branch, structure) is { } patch)
        {
            var regex = DiffNameRegex(config, branch);
            foreach (var property in patch.EnumerateObject())
            {
                var match = regex.Match(property.Name);
                if (match.Success
                    && int.TryParse(match.Groups["to"].Value, NumberStyles.Integer,
                        CultureInfo.InvariantCulture, out var to)
                    && to > 0)
                {
                    builds.Add(to);
                }
            }
        }

        return [.. builds
            .OrderDescending()
            .Select(build => build.ToString(CultureInfo.InvariantCulture))];
    }

    private async Task<JsonDocument> LoadJsonIndexAsync(
        JsonElement root,
        IReadOnlyDictionary<string, string>? headers,
        CancellationToken ct)
    {
        var config = Object(root, "JsonIndex")
            ?? throw new HytaleInstallException("The mirror descriptor has no JsonIndex section.");
        var apiUrl = Absolute(string.Empty, Text(config, "ApiUrl") ?? string.Empty)
            ?? throw new HytaleInstallException("JsonIndex.ApiUrl is not an absolute URL.");
        RequireHttps(apiUrl, "json index");
        var text = await ReadCachedTextAsync(
            apiUrl, headers, ReadCache(root).IndexTtl, "read the Hytale json index", ct)
            .ConfigureAwait(false);
        return JsonDocument.Parse(text);
    }

    private IReadOnlyDictionary<string, string> JsonIndexFiles(
        JsonElement index,
        JsonElement config,
        string branch)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var rootPath = Text(config, "RootPath") ?? "hytale";
        if (!TryProperty(index, rootPath, out var game)
            || game.ValueKind != JsonValueKind.Object
            || !TryProperty(game, branch, out var branchNode)
            || branchNode.ValueKind != JsonValueKind.Object)
        {
            return result;
        }
        var os = _os;
        if (TryProperty(config, "PlatformMapping", out var mapping)
            && mapping.ValueKind == JsonValueKind.Object)
        {
            os = MapValue(mapping, _os);
        }
        if (!TryProperty(branchNode, os, out var platform)
            || platform.ValueKind != JsonValueKind.Object)
        {
            return result;
        }
        var structure = Text(config, "Structure") ?? "flat";
        if (string.Equals(structure, "grouped", StringComparison.OrdinalIgnoreCase)
            && TryProperty(platform, "base", out var grouped))
        {
            platform = grouped;
        }
        if (platform.ValueKind != JsonValueKind.Object)
            return result;
        foreach (var file in platform.EnumerateObject())
        {
            if (file.Value.ValueKind == JsonValueKind.String)
            {
                var url = file.Value.GetString();
                if (!string.IsNullOrWhiteSpace(url))
                    result[file.Name] = url;
            }
            else if (file.Value.ValueKind == JsonValueKind.Object
                && TryProperty(file.Value, "url", out var nested)
                && nested.ValueKind == JsonValueKind.String)
            {
                var url = nested.GetString();
                if (!string.IsNullOrWhiteSpace(url))
                    result[file.Name] = url;
            }
        }
        return result;
    }

    private HashSet<int> JsonIndexBuilds(
        IReadOnlyDictionary<string, string> files,
        string pattern)
    {
        var escaped = Regex.Escape(pattern)
            .Replace(@"\{version}", "(?<version>\\d+)", StringComparison.Ordinal)
            .Replace(@"\{os}", Regex.Escape(_os), StringComparison.Ordinal)
            .Replace(@"\{arch}", Regex.Escape(_arch), StringComparison.Ordinal)
            .Replace(@"\{branch}", "[^/]+", StringComparison.Ordinal);
        var regex = new Regex(
            "^" + escaped + "$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
            TimeSpan.FromSeconds(1));
        var builds = new HashSet<int>();
        foreach (var name in files.Keys)
        {
            var match = regex.Match(name);
            if (match.Success
                && int.TryParse(match.Groups["version"].Value, NumberStyles.Integer,
                    CultureInfo.InvariantCulture, out var build))
            {
                builds.Add(build);
            }
        }
        return builds;
    }

    private static void RequireHttps(Uri uri, string context)
    {
        if (uri.Scheme == Uri.UriSchemeHttps)
            return;
        if (uri.Scheme == Uri.UriSchemeHttp && uri.IsLoopback)
            return;
        throw new HytaleInstallException(
            $"The Hytale mirror {context} URL '{uri}' must use HTTPS.");
    }

    private async Task<string> ReadChecksumAsync(
        Uri uri,
        IReadOnlyDictionary<string, string>? headers,
        CancellationToken ct)
    {
        using var response = await GetAsync(uri, headers, ct).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            throw new HytaleInstallException(
                $"Could not read the mirror checksum: HTTP {(int)response.StatusCode}.");
        }
        var text = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        var match = Regex.Match(text, "[0-9a-fA-F]{64}", RegexOptions.CultureInvariant);
        return match.Success
            ? match.Value.ToLowerInvariant()
            : throw new HytaleInstallException(
                "The mirror checksum reference did not contain a SHA-256 digest.");
    }

    private static bool IsSha256(string value) =>
        value.Length == 64 && value.All(char.IsAsciiHexDigit);

    private static int ParsePatchBuild(string? value, string label)
    {
        if (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var build)
            || build <= 0)
        {
            throw new HytaleInstallException(
                $"A differential patch route needs a numeric {label} build; '{value}' is not one.");
        }

        return build;
    }

    private static int? ParseOptionalPatchBuild(string? value, string label) =>
        string.IsNullOrWhiteSpace(value) ? null : ParsePatchBuild(value, label);

    private static int? HighestReachable(
        IReadOnlyDictionary<int, List<IndexPatchEdge>> edges,
        int baseline)
    {
        var seen = new HashSet<int> { baseline };
        var pending = new Stack<int>();
        pending.Push(baseline);
        var highest = baseline;
        var visited = 0;
        while (pending.Count > 0 && visited++ < 4096)
        {
            var current = pending.Pop();
            if (!edges.TryGetValue(current, out var outgoing))
                continue;
            foreach (var edge in outgoing.OrderBy(item => item.To))
            {
                highest = Math.Max(highest, edge.To);
                if (seen.Add(edge.To))
                    pending.Push(edge.To);
            }
        }

        return highest > baseline ? highest : null;
    }

    private static IReadOnlyList<IndexPatchEdge> FindPatchPath(
        IReadOnlyDictionary<int, List<IndexPatchEdge>> edges,
        int baseline,
        int target)
    {
        if (baseline == target)
            return [];
        var previous = new Dictionary<int, IndexPatchEdge>();
        var seen = new HashSet<int> { baseline };
        var queue = new Queue<int>();
        queue.Enqueue(baseline);
        var visited = 0;
        while (queue.Count > 0 && visited++ < 4096)
        {
            var current = queue.Dequeue();
            if (!edges.TryGetValue(current, out var outgoing))
                continue;
            foreach (var edge in outgoing.OrderBy(item => item.To))
            {
                if (!seen.Add(edge.To))
                    continue;
                previous[edge.To] = edge;
                if (edge.To == target)
                {
                    var path = new List<IndexPatchEdge>();
                    var node = target;
                    while (node != baseline
                        && previous.TryGetValue(node, out var step))
                    {
                        path.Add(step);
                        node = step.From;
                    }

                    path.Reverse();
                    return path;
                }

                queue.Enqueue(edge.To);
            }
        }

        return [];
    }

    private JsonElement? JsonIndexPatchNode(
        JsonElement index,
        JsonElement config,
        string branch,
        string structure)
    {
        if (JsonIndexPlatformNode(index, config, branch) is not { } platform)
            return null;
        if (string.Equals(structure, "grouped", StringComparison.OrdinalIgnoreCase))
        {
            return TryProperty(platform, "patch", out var patch)
                && patch.ValueKind == JsonValueKind.Object
                ? patch
                : null;
        }

        return platform;
    }

    private JsonElement? JsonIndexPlatformNode(
        JsonElement index,
        JsonElement config,
        string branch)
    {
        var rootPath = Text(config, "RootPath") ?? "hytale";
        if (!TryProperty(index, rootPath, out var game)
            || game.ValueKind != JsonValueKind.Object
            || !TryProperty(game, branch, out var branchNode)
            || branchNode.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        var os = _os;
        if (TryProperty(config, "PlatformMapping", out var mapping)
            && mapping.ValueKind == JsonValueKind.Object)
        {
            os = MapValue(mapping, _os);
        }

        return TryProperty(branchNode, os, out var mapped) && mapped.ValueKind == JsonValueKind.Object
            ? mapped
            : null;
    }

    private Regex DiffNameRegex(JsonElement config, string branch)
    {
        var pattern = Text(Object(config, "FileNamePattern"), "Diff")
            ?? "v{from}~{to}-{os}-{arch}.pwr";
        var escaped = Regex.Escape(pattern)
            .Replace(@"\{from}", "(?<from>\\d+)", StringComparison.Ordinal)
            .Replace(@"\{to}", "(?<to>\\d+)", StringComparison.Ordinal)
            .Replace(@"\{version}", "(?<version>\\d+)", StringComparison.Ordinal)
            .Replace(@"\{os}", Regex.Escape(_os), StringComparison.Ordinal)
            .Replace(@"\{arch}", Regex.Escape(_arch), StringComparison.Ordinal)
            .Replace(@"\{branch}", Regex.Escape(branch), StringComparison.Ordinal);
        return new Regex(
            "^" + escaped + "$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
            TimeSpan.FromSeconds(1));
    }

    private static string? IndexEntryValue(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.String => value.GetString(),
        JsonValueKind.Object => IndexEntryProperty(value, "url", "download", "path"),
        _ => null,
    };

    private static string? IndexEntryProperty(JsonElement value, params string[] names)
    {
        if (value.ValueKind != JsonValueKind.Object)
            return null;
        foreach (var name in names)
        {
            if (TryProperty(value, name, out var property)
                && property.ValueKind == JsonValueKind.String
                && !string.IsNullOrWhiteSpace(property.GetString()))
            {
                return property.GetString()!.Trim();
            }
        }

        return null;
    }

    private static void ReadDiffBasedBranches(JsonElement root)
    {
        if (!TryProperty(root, "DiffBasedBranches", out var list)
            || list.ValueKind == JsonValueKind.Null)
        {
            return;
        }

        if (list.ValueKind != JsonValueKind.Array
            || list.EnumerateArray().Any(item => item.ValueKind != JsonValueKind.String))
        {
            throw new HytaleInstallException(
                "DiffBasedBranches must be an array of branch names.");
        }
    }

    private sealed record IndexPatchEdge(
        int From,
        int To,
        Uri Url,
        string? Digest,
        Uri? Signature);

    /// <summary>Lists every full-build version a stored mirror advertises for one branch, newest
    /// first. The list is exactly what the descriptor's discovery method exposes: a static list or
    /// an index yields its rows, while a head probe can only name the one build it found.</summary>
    public async Task<IReadOnlyList<string>> ListVersionsAsync(
        string descriptorJson,
        string branch,
        CancellationToken ct = default)
    {
        Validate(descriptorJson);
        using var document = Parse(descriptorJson);
        var root = document.RootElement;
        if (string.Equals(Text(root, "SourceType"), "json-index",
                StringComparison.OrdinalIgnoreCase))
        {
            return await ListJsonIndexVersionsAsync(root, branch, ct).ConfigureAwait(false);
        }

        var pattern = Object(root, "Pattern")
            ?? throw new HytaleInstallException("The mirror descriptor has no Pattern section.");
        var baseUrl = Text(pattern, "BaseUrl") ?? string.Empty;
        return await DiscoverVersionsAsync(
            pattern,
            baseUrl,
            Map(pattern, "OsMapping", _os),
            Map(pattern, "ArchMapping", _arch),
            Map(pattern, "BranchMapping", branch),
            branch,
            ReadHeaders(root),
            ReadCache(root).IndexTtl,
            ct).ConfigureAwait(false);
    }

    private async Task<IReadOnlyList<string>> DiscoverVersionsAsync(
        JsonElement pattern,
        string baseUrl,
        string os,
        string arch,
        string branch,
        string displayBranch,
        IReadOnlyDictionary<string, string>? headers,
        TimeSpan indexTtl,
        CancellationToken ct)
    {
        var discovery = Object(pattern, "VersionDiscovery");
        var method = Text(discovery, "Method") ?? "json-api";
        if (string.Equals(method, "static-list", StringComparison.OrdinalIgnoreCase))
        {
            return OrderedFromElements(
                discovery is { } value && TryProperty(value, "StaticVersions", out var list)
                    ? Flatten(list)
                    : []);
        }

        if (string.Equals(method, "json-api", StringComparison.OrdinalIgnoreCase))
        {
            var url = Text(discovery, "Url")
                ?? throw new HytaleInstallException(
                    "The mirror's json-api discovery has no Url.");
            var requestUrl = Absolute(
                baseUrl,
                Expand(url, baseUrl, os, arch, branch, "0"))
                ?? throw new HytaleInstallException("The mirror's version URL is invalid.");
            RequireHttps(requestUrl, "version discovery");
            using var document = JsonDocument.Parse(
                await ReadCachedTextAsync(
                    requestUrl,
                    headers,
                    indexTtl,
                    "list Hytale mirror versions",
                    ct).ConfigureAwait(false));
            var path = Text(discovery, "BuildJsonPath") ?? Text(discovery, "JsonPath");
            var values = Select(document.RootElement, path);
            return OrderedFromElements(values);
        }

        if (string.Equals(method, "manifest", StringComparison.OrdinalIgnoreCase))
        {
            var url = Text(discovery, "Url")
                ?? throw new HytaleInstallException(
                    "The mirror's manifest discovery has no Url.");
            var requestUrl = Absolute(
                baseUrl,
                Expand(url, baseUrl, os, arch, branch, "0"))
                ?? throw new HytaleInstallException("The mirror's manifest URL is invalid.");
            RequireHttps(requestUrl, "manifest discovery");
            using var document = JsonDocument.Parse(
                await ReadCachedTextAsync(
                    requestUrl,
                    headers,
                    indexTtl,
                    "read the Hytale mirror manifest",
                    ct).ConfigureAwait(false));
            if (!TryProperty(document.RootElement, "files", out var files)
                || files.ValueKind != JsonValueKind.Object)
            {
                throw new HytaleInstallException(
                    "The Hytale mirror manifest has no files index.");
            }

            var prefix = $"{os}/{arch}/{branch}/";
            var versions = new List<string>();
            foreach (var file in files.EnumerateObject())
            {
                if (!file.Name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    continue;
                var full = FullBuildRegex().Match(file.Name);
                if (full.Success)
                    versions.Add(full.Groups[1].Value);
            }
            return OrderedFromElements(versions);
        }

        if (string.Equals(method, "head-probe", StringComparison.OrdinalIgnoreCase))
        {
            var fullBuildUrl = Text(pattern, "FullBuildUrl")
                ?? throw new HytaleInstallException(
                    "The mirror's head-probe discovery needs Pattern.FullBuildUrl.");
            var maximum = OptionalInt(discovery, "MaxProbeVersion") ?? 256;
            var minimum = OptionalInt(discovery, "MinFileSizeBytes") ?? 0;
            for (var candidate = maximum; candidate >= 1; candidate--)
            {
                var url = Expand(
                    fullBuildUrl,
                    baseUrl,
                    os,
                    arch,
                    branch,
                    candidate.ToString(CultureInfo.InvariantCulture));
                if (Absolute(baseUrl, url) is not { } probe)
                    continue;
                RequireHttps(probe, "head probe");
                using var request = new HttpRequestMessage(HttpMethod.Head, probe);
                try
                {
                    using var response = await _http.SendAsync(request, ct).ConfigureAwait(false);
                    if (!response.IsSuccessStatusCode)
                        continue;
                    if (minimum > 0 && response.Content.Headers.ContentLength is { } length
                        && length < minimum)
                    {
                        continue;
                    }
                    return [candidate.ToString(CultureInfo.InvariantCulture)];
                }
                catch (HttpRequestException)
                {
                    // A probe miss is not a failure of the whole mirror.
                }
            }
            throw new HytaleInstallException(
                $"The Hytale mirror has no full build for {displayBranch}.");
        }

        if (string.Equals(method, "html-autoindex", StringComparison.OrdinalIgnoreCase))
        {
            var url = Text(discovery, "Url")
                ?? throw new HytaleInstallException(
                    "The mirror's html-autoindex discovery has no Url.");
            var requestUrl = Absolute(
                baseUrl,
                Expand(url, baseUrl, os, arch, branch, "0"))
                ?? throw new HytaleInstallException("The mirror's index URL is invalid.");
            RequireHttps(requestUrl, "html index");
            var html = await ReadCachedTextAsync(
                requestUrl, headers, indexTtl, "read the Hytale mirror index", ct)
                .ConfigureAwait(false);
            var htmlPattern = Text(discovery, "HtmlPattern") ?? @"(?<version>\d+)\.pwr";
            var regex = new Regex(htmlPattern, RegexOptions.IgnoreCase, TimeSpan.FromSeconds(2));
            var values = regex.Matches(html).Select(match =>
                match.Groups["version"].Success
                    ? match.Groups["version"].Value
                    : match.Groups[1].Value).ToArray();
            return OrderedFromElements(values);
        }

        throw new HytaleInstallException(
            $"Mirror version discovery '{method}' is not supported; use static-list, json-api, "
            + "manifest, head-probe or html-autoindex.");
    }

    private static IReadOnlyList<string> OrderedFromElements(IEnumerable<JsonElement> values) =>
        OrderedFromStrings(values.Select(ValueText));

    private static IReadOnlyList<string> OrderedFromElements(IEnumerable<string> values) =>
        OrderedFromStrings(values);

    private static IReadOnlyList<string> OrderedFromStrings(IEnumerable<string?> values)
    {
        var clean = values
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .Select(value => value!.Trim())
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        var numeric = clean
            .Select(value => int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture,
                out var parsed) ? parsed : (int?)null)
            .Where(value => value is not null)
            .Select(value => value!.Value)
            .ToArray();
        if (numeric.Length != 0)
            return [.. numeric.Distinct().OrderDescending().Select(
                value => value.ToString(CultureInfo.InvariantCulture))];
        return [.. clean.OrderDescending(StringComparer.Ordinal)];
    }

    private static string NewestFromStrings(IEnumerable<string?> values)
    {
        var ordered = OrderedFromStrings(values);
        return ordered.Count == 0
            ? throw new HytaleInstallException(
                "The Hytale mirror did not publish a numeric build version.")
            : ordered[0];
    }

    private static IReadOnlyList<JsonElement> Select(JsonElement root, string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || path == "$root")
            return Flatten(root);
        var current = new List<JsonElement> { root };
        foreach (var raw in path.Split('.', StringSplitOptions.RemoveEmptyEntries))
        {
            var array = raw.EndsWith("[]", StringComparison.Ordinal);
            var name = array ? raw[..^2] : raw;
            var next = new List<JsonElement>();
            foreach (var element in current)
            {
                if (element.ValueKind == JsonValueKind.Array)
                {
                    next.AddRange(Flatten(element));
                    continue;
                }
                if (TryProperty(element, name, out var value))
                {
                    if (value.ValueKind == JsonValueKind.Array)
                        next.AddRange(value.EnumerateArray());
                    else
                        next.Add(value);
                }
            }
            current = next;
        }

        return Flatten(current.ToArray());
    }

    private static IReadOnlyList<JsonElement> Flatten(JsonElement element) =>
        Flatten([element]);

    private static IReadOnlyList<JsonElement> Flatten(IEnumerable<JsonElement> elements)
    {
        var result = new List<JsonElement>();
        foreach (var element in elements)
        {
            switch (element.ValueKind)
            {
                case JsonValueKind.Array:
                    result.AddRange(Flatten(element.EnumerateArray()));
                    break;
                case JsonValueKind.Object:
                    result.AddRange(Flatten(element.EnumerateObject().Select(property => property.Value)));
                    break;
                case JsonValueKind.String:
                case JsonValueKind.Number:
                    result.Add(element);
                    break;
            }
        }

        return result;
    }

    private static string? ValueText(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.String => value.GetString(),
        JsonValueKind.Number => value.GetRawText(),
        _ => null,
    };

    private static string MapValue(JsonElement mappings, string value)
    {
        if (mappings.ValueKind != JsonValueKind.Object)
            return value;
        foreach (var mapping in mappings.EnumerateObject())
        {
            if (string.Equals(mapping.Name, value, StringComparison.OrdinalIgnoreCase)
                && mapping.Value.ValueKind == JsonValueKind.String)
            {
                return mapping.Value.GetString() ?? value;
            }
        }
        return value;
    }

    private static string Map(JsonElement pattern, string property, string value)
    {
        if (!TryObject(pattern, property, out var mappings))
            return value;
        foreach (var mapping in mappings.EnumerateObject())
        {
            if (string.Equals(mapping.Name, value, StringComparison.OrdinalIgnoreCase)
                && mapping.Value.ValueKind == JsonValueKind.String)
            {
                return mapping.Value.GetString() ?? value;
            }
        }
        return value;
    }

    private static string Expand(
        string template,
        string baseUrl,
        string os,
        string arch,
        string branch,
        string version) => Expand(
        template,
        baseUrl,
        os,
        arch,
        branch,
        version,
        from: "0",
        to: version);

    private static string Expand(
        string template,
        string baseUrl,
        string os,
        string arch,
        string branch,
        string version,
        string from,
        string to) => template
        .Replace("{base}", baseUrl.TrimEnd('/'), StringComparison.OrdinalIgnoreCase)
        .Replace("{os}", os, StringComparison.OrdinalIgnoreCase)
        .Replace("{arch}", arch, StringComparison.OrdinalIgnoreCase)
        .Replace("{branch}", branch, StringComparison.OrdinalIgnoreCase)
        .Replace("{version}", version, StringComparison.OrdinalIgnoreCase)
        .Replace("{from}", from, StringComparison.OrdinalIgnoreCase)
        .Replace("{to}", to, StringComparison.OrdinalIgnoreCase);

    private static Uri? Absolute(string baseUrl, string value)
    {
        if (Uri.TryCreate(value, UriKind.Absolute, out var absolute))
            return absolute;
        if (!Uri.TryCreate(baseUrl, UriKind.Absolute, out var root))
            return null;
        return Uri.TryCreate(root, value, out var combined) ? combined : null;
    }

    private static JsonDocument Parse(string json)
    {
        try
        {
            return JsonDocument.Parse(json);
        }
        catch (JsonException)
        {
            throw new HytaleInstallException("The Hytale mirror descriptor is not valid JSON.");
        }
    }

    private static JsonElement? Object(JsonElement root, string name)
    {
        return TryProperty(root, name, out var value) && value.ValueKind == JsonValueKind.Object
            ? value
            : null;
    }

    private static HytaleMirrorPolicy ReadPolicy(JsonElement root)
    {
        var priority = OptionalInt(root, "Priority") ?? 0;
        if (priority is < -1000 or > 1000)
        {
            throw new HytaleInstallException(
                "A mirror Priority must be between -1000 and 1000.");
        }

        var enabled = true;
        if (TryProperty(root, "Enabled", out var enabledValue))
        {
            enabled = enabledValue.ValueKind switch
            {
                JsonValueKind.True => true,
                JsonValueKind.False => false,
                _ => throw new HytaleInstallException(
                    "A mirror Enabled value must be true or false."),
            };
        }

        return new HytaleMirrorPolicy(
            priority,
            enabled,
            ReadHeaders(root),
            ReadSpeedTest(root),
            ReadCache(root));
    }

    private static HytaleMirrorSpeedTest ReadSpeedTest(JsonElement root)
    {
        var section = Object(root, "SpeedTest");
        var baseUrl = Text(Object(root, "Pattern"), "BaseUrl")
            ?? Text(Object(root, "JsonIndex"), "ApiUrl")
            ?? string.Empty;
        var pingText = Text(section, "PingUrl");
        var ping = Absolute(
            baseUrl,
            string.IsNullOrWhiteSpace(pingText) ? baseUrl : pingText!);
        // An unreachable or non-HTTPS ping is a failed probe, not a reason to reject an
        // otherwise valid install source. The shared tester applies the transport policy.
        var timeout = Math.Clamp(OptionalInt(section, "PingTimeoutSeconds") ?? 5, 1, 30);
        var sample = Math.Clamp(
            OptionalInt(section, "SpeedTestSizeBytes") ?? 10 * 1024 * 1024,
            0,
            64 * 1024 * 1024);
        return new HytaleMirrorSpeedTest(
            ping,
            TimeSpan.FromSeconds(timeout),
            sample);
    }

    private static HytaleMirrorCache ReadCache(JsonElement root)
    {
        var section = Object(root, "Cache");
        var index = Math.Clamp(OptionalInt(section, "IndexTtlMinutes") ?? 30, 0, 1440);
        var speed = Math.Clamp(
            OptionalInt(section, "SpeedTestTtlMinutes") ?? 60,
            0,
            1440);
        return new HytaleMirrorCache(
            TimeSpan.FromMinutes(index),
            TimeSpan.FromMinutes(speed));
    }

    private async Task<string> ReadCachedTextAsync(
        Uri uri,
        IReadOnlyDictionary<string, string>? headers,
        TimeSpan ttl,
        string action,
        CancellationToken ct)
    {
        var key = $"artifact-index:{uri.AbsoluteUri}";
        if (_cache.TryGet<string>(key, out var cached))
            return cached;
        using var response = await GetAsync(uri, headers, ct).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            throw new HytaleInstallException(
                $"Could not {action}: HTTP {(int)response.StatusCode} {response.ReasonPhrase}.");
        }
        var text = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        _cache.Set(key, text, ttl);
        return text;
    }

    private async Task<HttpResponseMessage> GetAsync(
        Uri uri,
        IReadOnlyDictionary<string, string>? headers,
        CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        ApplyHeaders(request, headers);
        return await _http.SendAsync(request, ct).ConfigureAwait(false);
    }

    private static void ApplyHeaders(
        HttpRequestMessage request,
        IReadOnlyDictionary<string, string>? headers)
    {
        if (headers is null)
            return;
        foreach (var header in headers)
        {
            if (!request.Headers.TryAddWithoutValidation(header.Key, header.Value))
            {
                throw new HytaleInstallException(
                    $"Mirror header '{header.Key}' cannot be applied to a GET request.");
            }
        }
    }

    private static IReadOnlyDictionary<string, string>? ReadHeaders(JsonElement root)
    {
        if (!TryObject(root, "Headers", out var section))
            return null;
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in section.EnumerateObject())
        {
            if (string.IsNullOrWhiteSpace(item.Name)
                || item.Value.ValueKind != JsonValueKind.String
                || string.IsNullOrWhiteSpace(item.Value.GetString()))
            {
                throw new HytaleInstallException(
                    $"Mirror header '{item.Name}' must be a non-empty string.");
            }
            headers[item.Name] = item.Value.GetString()!;
        }
        return headers.Count == 0 ? null : headers;
    }

    private static bool TryObject(JsonElement root, string name, out JsonElement value)
    {
        value = default;
        return TryProperty(root, name, out value) && value.ValueKind == JsonValueKind.Object;
    }

    private static bool TryProperty(JsonElement root, string name, out JsonElement value)
    {
        if (root.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in root.EnumerateObject())
            {
                if (!string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
                    continue;
                value = property.Value;
                return true;
            }
        }
        value = default;
        return false;
    }

    private static string? Text(JsonElement? root, string name) =>
        root is { } value ? Text(value, name) : null;

    private static string? Text(JsonElement root, string name) =>
        TryProperty(root, name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static int? OptionalInt(JsonElement? root, string name)
    {
        if (root is not { } value || !TryProperty(value, name, out var property))
            return null;
        if (property.ValueKind == JsonValueKind.Number && property.TryGetInt32(out var number))
            return number;
        if (property.ValueKind == JsonValueKind.String
            && int.TryParse(property.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture,
                out number))
        {
            return number;
        }
        return null;
    }

    [GeneratedRegex(@"(?:^|/)0_to_(\d+)\.pwr$", RegexOptions.IgnoreCase)]
    private static partial Regex FullBuildRegex();
}
