using System.Security.Cryptography;
using System.Text.Json;
using ReLib.Meta.Abstractions;
using ReLib.Meta.Abstractions.Components;
using ReLib.Meta.Abstractions.Libraries;
using ReLib.Meta.Abstractions.Profiles;
using ReLib.Meta.Abstractions.Sourcing;

namespace Re.Eco.Minecraft;

/// <summary>Reads Minecraft's own published manifests and answers in the canonical component shape
/// the metadata engine merges.
///
/// <para>This class exists because the engine requires a source and ships none: every format detail
/// of somebody else's manifest is therefore ours to keep up with, and it is better that it sits in
/// the one plugin that already claims to know Minecraft. It is also the only place in this
/// ecosystem that reads the network at plan time, which makes it the single seam to put a governed
/// transport behind when plan-time reads stop being a recorded gap.</para>
///
/// <para>It speaks for Minecraft itself and for nothing else: asked about a loader it answers null
/// rather than guessing, so a Fabric source can be chained beside it later without either one
/// having to lie about its coverage. It holds no cache of its own either - the engine wraps every
/// source in one that persists across processes and serves a stale copy when the network is gone,
/// and a second uncoordinated memo in front of that would only add a way for the two to
/// disagree.</para></summary>
internal sealed class MojangMetaSource : IMetaSource
{
    /// <summary>The manifest listing every version Mojang publishes.</summary>
    public const string ManifestUrl = Layout.MetaHost + "mc/game/version_manifest_v2.json";

    // Mojang publishes digests but no byte sizes for these two metadata documents. A policy ceiling
    // is therefore the only honest bound available before parsing untrusted JSON into memory.
    internal const long MaxMetadataBytes = 16 * 1024 * 1024;

    /// <summary>How this source names itself in a refusal.</summary>
    private const string SourceName = "mojang";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
    };

    private readonly HttpClient _http;

    /// <summary>Creates a source reading through <paramref name="http"/>.</summary>
    /// <param name="http">The transport. Not owned: whoever created it disposes it.</param>
    public MojangMetaSource(HttpClient http) => _http = http;

    /// <inheritdoc />
    public async Task<IReadOnlyList<MetaComponentRef>> GetIndexAsync(CancellationToken ct = default)
    {
        var index = await LoadIndexAsync(ct);

        return index.Values
            .Select(entry => new MetaComponentRef
            {
                Uid = WellKnownUids.Minecraft,
                Version = entry.Id!,
                Name = "Minecraft",
                Kind = ComponentKind.Game,
                ReleaseType = entry.Type,
                ReleaseTime = entry.ReleaseTime,
                McVersion = entry.Id,
                // "Recommended" is a stronger word than Mojang publishes, so it is read as the
                // release channel and nothing more - a snapshot is offered, never recommended.
                Recommended = string.Equals(entry.Type, "release", StringComparison.Ordinal),
            })
            .ToList();
    }

    /// <inheritdoc />
    public async Task<MetaComponent?> GetComponentAsync(
        string uid, string version, CancellationToken ct = default)
    {
        if (!string.Equals(uid, WellKnownUids.Minecraft, StringComparison.Ordinal))
            return null;

        var index = await LoadIndexAsync(ct);
        if (!index.TryGetValue(version, out var entry))
            return null;

        var json = await ReadAsync<VersionJson>(entry.Url!, entry.Sha1, ct);
        return Component(json, entry);
    }

    private async Task<Dictionary<string, ManifestEntryJson>> LoadIndexAsync(CancellationToken ct)
    {
        var manifest = await ReadAsync<ManifestJson>(ManifestUrl, expectedSha1: null, ct);
        var entries = new Dictionary<string, ManifestEntryJson>(StringComparer.Ordinal);

        foreach (var entry in manifest.Versions ?? [])
            if (entry is { Id: not null, Url: not null })
                entries[entry.Id] = entry;

        return entries.Count > 0
            ? entries
            : throw new MalformedResponseException(
                SourceName, $"{ManifestUrl} listed no version this source could address");
    }

    private async Task<T> ReadAsync<T>(string url, string? expectedSha1, CancellationToken ct)
    {
        var bytes = await GetAsync(url, ct);

        // The manifest publishes a digest for each version's JSON, and metadata is the input the
        // whole plan is derived from: a plan built from corrupted metadata would promise the wrong
        // bytes with complete confidence, and the platform would then hold it to that promise.
        // So it is verified here even though not one of these bytes ever reaches the world.
        if (expectedSha1 is not null)
        {
            var actual = Convert.ToHexStringLower(SHA1.HashData(bytes));
            if (!string.Equals(actual, expectedSha1, StringComparison.OrdinalIgnoreCase))
                throw new MalformedResponseException(
                    SourceName,
                    $"{url} hashed to {actual} while the manifest published {expectedSha1}");
        }

        try
        {
            return JsonSerializer.Deserialize<T>(bytes, JsonOptions)
                ?? throw new MalformedResponseException(SourceName, $"{url} was the JSON null");
        }
        catch (JsonException ex)
        {
            throw new MalformedResponseException(
                SourceName, $"{url} is not the shape expected", ex);
        }
    }

    private async Task<byte[]> GetAsync(string url, CancellationToken ct)
    {
        // Declared() is checked here as well as at every planned step, because this read happens
        // before any plan exists and therefore before any capability could have been issued. The
        // remaining enforcement gap is recorded in docs/known-gaps.md.
        using var response = await _http.GetAsync(
            Layout.Declared(url), HttpCompletionOption.ResponseHeadersRead, ct);

        if (!response.IsSuccessStatusCode)
            throw new MetaSourceUnavailableException(
                WellKnownUids.Minecraft,
                $"{url} answered {(int)response.StatusCode}",
                new HttpRequestException(
                    $"{url} answered {(int)response.StatusCode}", null, response.StatusCode));

        if (response.Content.Headers.ContentLength is > MaxMetadataBytes)
            throw new MalformedResponseException(
                SourceName,
                $"{url} announced more than the {MaxMetadataBytes}-byte metadata ceiling");

        await using var body = await response.Content.ReadAsStreamAsync(ct);
        using var buffer = new MemoryStream();
        var chunk = new byte[81920];
        long copied = 0;

        while (true)
        {
            var wanted = (int)Math.Min(chunk.Length, MaxMetadataBytes + 1 - copied);
            var read = await body.ReadAsync(chunk.AsMemory(0, wanted), ct);
            if (read == 0)
                return buffer.ToArray();

            copied += read;
            if (copied > MaxMetadataBytes)
                throw new MalformedResponseException(
                    SourceName, $"{url} exceeded the {MaxMetadataBytes}-byte metadata ceiling");

            await buffer.WriteAsync(chunk.AsMemory(0, read), ct);
        }
    }

    // The mapping half: Mojang's shape onto the engine's canonical one. Everything above reads,
    // everything below interprets, and the line between them is where a change upstream lands.

    /// <summary>Maps one version's JSON onto a component, taking from the manifest entry only what
    /// the version JSON itself leaves out.</summary>
    private static MetaComponent Component(VersionJson version, ManifestEntryJson entry)
    {
        var name = version.Id ?? entry.Id!;

        // A version with no entry point is not one this ecosystem can install. The refusal is
        // worded here, next to the missing field, rather than several layers later where it would
        // surface as a profile that quietly merged to a default main class.
        if (version.MainClass is null)
            throw new MalformedResponseException(
                SourceName, $"version '{name}' published no mainClass");

        var client = version.Downloads is not null
            && version.Downloads.TryGetValue("client", out var found) ? found : null;

        return new MetaComponent
        {
            Uid = WellKnownUids.Minecraft,
            Version = name,
            Kind = ComponentKind.Game,
            Name = "Minecraft",
            // The game merges first and anything else overrides it, which is what the engine's
            // ordering convention means by a negative order for vanilla.
            Order = -2,
            ReleaseTime = version.ReleaseTime ?? entry.ReleaseTime,
            ReleaseType = version.Type ?? entry.Type,
            MainJarUrl = client?.Url,
            MainJarSha1 = client?.Sha1,
            MainJarSize = client?.Size,
            AssetIndex = AssetIndexOf(version.AssetIndex),
            JavaRequirement = version.JavaVersion is { } java
                ? new JavaRequirement
                {
                    ComponentName = java.Component,
                    MajorVersions = java.MajorVersion > 0
                        ? new[] { java.MajorVersion }
                        : Array.Empty<int>(),
                }
                : null,
            Fragment = new LaunchFragment
            {
                MainClass = version.MainClass,
                Tier = LaunchTier.Vanilla,
                // Old versions publish one argument string; 1.13 and later publish ruled lists.
                // Both are carried through, and the engine picks whichever the tier needs.
                LegacyArguments = version.MinecraftArguments,
                GameArguments = Arguments(version.Arguments?.Game),
                JvmArguments = Arguments(version.Arguments?.Jvm),
                Libraries = Libraries(version.Libraries),
            },
        };
    }

    /// <summary>Maps the pointer to the asset index, which the oldest versions omit.</summary>
    private static AssetEntry? AssetIndexOf(AssetIndexJson? index)
    {
        if (index is not { Id: not null, Sha1: not null, Url: not null })
            return null;
        if (index.Size is not { } size || size < 0)
            throw new MalformedResponseException(
                SourceName, $"asset index '{index.Id}' published no valid byte size");
        if (index.TotalSize is not { } totalSize || totalSize < 0)
            throw new MalformedResponseException(
                SourceName, $"asset index '{index.Id}' published no valid total byte size");

        return new AssetEntry
        {
            Id = index.Id,
            Sha1 = index.Sha1,
            Url = index.Url,
            Size = size,
            TotalSize = totalSize,
        };
    }
    /// <summary>Maps every library, natives and all, without deciding which apply: the rules travel
    /// with each entry and the engine evaluates them against one platform.</summary>
    private static IReadOnlyList<LibraryEntry> Libraries(IReadOnlyList<LibraryJson>? libraries)
    {
        if (libraries is null)
            return [];

        var result = new List<LibraryEntry>(libraries.Count);
        foreach (var library in libraries)
        {
            // The Maven coordinate is the only thing that says where a library's bytes go, so one
            // without a name is a version this ecosystem cannot lay out - refused rather than
            // silently dropped, because a missing jar surfaces as a game that will not start.
            if (library.Name is null)
                throw new MalformedResponseException(
                    SourceName, "a library published no Maven coordinate to place it by");

            var artifact = library.Downloads?.Artifact;
            result.Add(new LibraryEntry
            {
                Name = library.Name,
                Url = artifact?.Url,
                Sha1 = artifact?.Sha1,
                Size = artifact?.Size,
                // Only when there is no resolved artifact: a base url beside one would be two
                // answers to where a single file comes from.
                MavenBaseUrl = artifact?.Url is null ? library.Url : null,
                Classifiers = Classifiers(library.Downloads?.Classifiers),
                Natives = library.Natives is { Count: > 0 } natives
                    ? new NativeLibrarySpec { Natives = natives }
                    : null,
                Rules = Rules(library.Rules),
                ExtractExcludes = library.Extract?.Exclude ?? [],
            });
        }

        return result;
    }

    /// <summary>Maps the classified artifacts, which is where native binaries live.</summary>
    private static IReadOnlyDictionary<string, ClassifierEntry>? Classifiers(
        IReadOnlyDictionary<string, ArtifactJson>? classifiers)
    {
        if (classifiers is null || classifiers.Count == 0)
            return null;

        var result = new Dictionary<string, ClassifierEntry>(StringComparer.Ordinal);
        foreach (var (classifier, artifact) in classifiers)
            if (artifact.Url is not null)
                result[classifier] = new ClassifierEntry
                {
                    Url = artifact.Url,
                    Sha1 = artifact.Sha1,
                    Size = artifact.Size,
                    Path = artifact.Path,
                };

        return result.Count > 0 ? result : null;
    }

    /// <summary>Maps the rules under which a library or an argument applies.</summary>
    private static IReadOnlyList<LaunchRule> Rules(IReadOnlyList<RuleJson>? rules)
    {
        if (rules is null || rules.Count == 0)
            return [];

        var result = new List<LaunchRule>(rules.Count);
        foreach (var rule in rules)
        {
            // A rule with no action neither allows nor disallows, and guessing either way is how a
            // native for the wrong platform gets installed.
            if (rule.Action is null)
                throw new MalformedResponseException(
                    SourceName, "a rule published no action, so it decides nothing");

            result.Add(new LaunchRule
            {
                Action = rule.Action,
                OsName = rule.Os?.Name,
                OsVersion = rule.Os?.Version,
                OsArch = rule.Os?.Arch,
                Features = rule.Features,
            });
        }

        return result;
    }

    /// <summary>Maps one argument list, whose entries are either a bare string or an object
    /// carrying the rules under which it applies.</summary>
    private static IReadOnlyList<RuledArgument> Arguments(JsonElement? list)
    {
        if (list is not { ValueKind: JsonValueKind.Array } array)
            return [];

        var result = new List<RuledArgument>();
        foreach (var item in array.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.String)
            {
                result.Add(RuledArgument.FromValues(item.GetString()!));
                continue;
            }

            if (item.ValueKind != JsonValueKind.Object)
                continue;

            var values = Values(item);
            if (values.Count == 0)
                continue;

            result.Add(new RuledArgument
            {
                Values = values,
                Rules = item.TryGetProperty("rules", out var rules)
                    ? Rules(rules.Deserialize<List<RuleJson>>(JsonOptions))
                    : [],
            });
        }

        return result;
    }

    /// <summary>Reads one ruled argument's values, which are one string or a list of
    /// them.</summary>
    private static List<string> Values(JsonElement argument)
    {
        var values = new List<string>();
        if (!argument.TryGetProperty("value", out var value))
            return values;

        if (value.ValueKind == JsonValueKind.String)
        {
            values.Add(value.GetString()!);
        }
        else if (value.ValueKind == JsonValueKind.Array)
        {
            foreach (var entry in value.EnumerateArray())
                if (entry.ValueKind == JsonValueKind.String)
                    values.Add(entry.GetString()!);
        }

        return values;
    }
}
