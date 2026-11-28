using System.Text.Json;

namespace Re.Eco.Minecraft;

// Mojang's published JSON, one record per shape, with nothing derived and nothing interpreted. They
// are deliberately dumb: every property is nullable because this is somebody else's schema and a
// required property would turn a field they stopped sending into a crash rather than a refusal we
// worded ourselves. The mapping onto ReLib's canonical shape - the part that is our judgement - all
// lives in MojangMetaSource, so a change upstream is read here and interpreted there.

/// <summary>The version manifest: every version Mojang publishes, and where each one's JSON
/// is.</summary>
internal sealed record ManifestJson
{
    /// <summary>Each published version.</summary>
    public IReadOnlyList<ManifestEntryJson>? Versions { get; init; }
}

/// <summary>One line of the version manifest.</summary>
internal sealed record ManifestEntryJson
{
    /// <summary>The version's own name, e.g. <c>1.20.1</c>.</summary>
    public string? Id { get; init; }

    /// <summary><c>release</c>, <c>snapshot</c>, <c>old_beta</c> or <c>old_alpha</c>.</summary>
    public string? Type { get; init; }

    /// <summary>Where this version's own JSON lives.</summary>
    public string? Url { get; init; }

    /// <summary>The digest of that JSON, which is why a plan can be built from verified
    /// input.</summary>
    public string? Sha1 { get; init; }

    /// <summary>When it was published.</summary>
    public string? ReleaseTime { get; init; }
}

/// <summary>One version's own JSON: everything the game is made of.</summary>
internal sealed record VersionJson
{
    /// <summary>The version's name, which should equal the manifest entry's.</summary>
    public string? Id { get; init; }

    /// <summary>Release channel.</summary>
    public string? Type { get; init; }

    /// <summary>Publication timestamp.</summary>
    public string? ReleaseTime { get; init; }

    /// <summary>The JVM entry point.</summary>
    public string? MainClass { get; init; }

    /// <summary>The pre-1.13 single argument string, still the only form for old
    /// versions.</summary>
    public string? MinecraftArguments { get; init; }

    /// <summary>The 1.13-and-later argument form, whose entries are strings or rule
    /// objects.</summary>
    public ArgumentsJson? Arguments { get; init; }

    /// <summary>Where the asset index for this version lives.</summary>
    public AssetIndexJson? AssetIndex { get; init; }

    /// <summary>Downloadable artifacts by role; <c>client</c> is the one a launcher
    /// wants.</summary>
    public IReadOnlyDictionary<string, ArtifactJson>? Downloads { get; init; }

    /// <summary>Everything the game links against, natives included.</summary>
    public IReadOnlyList<LibraryJson>? Libraries { get; init; }

    /// <summary>Which Java runtime Mojang ships this version against.</summary>
    public JavaVersionJson? JavaVersion { get; init; }
}

/// <summary>The 1.13-and-later argument lists. Held as raw JSON because their entries are
/// heterogeneous - a bare string or an object carrying rules - and a typed model would have to
/// choose one.</summary>
internal sealed record ArgumentsJson
{
    /// <summary>Arguments passed to the game.</summary>
    public JsonElement Game { get; init; }

    /// <summary>Arguments passed to the JVM.</summary>
    public JsonElement Jvm { get; init; }
}

/// <summary>The asset index's own address and digest.</summary>
internal sealed record AssetIndexJson
{
    /// <summary>The index's name, which several versions share.</summary>
    public string? Id { get; init; }

    /// <summary>The index JSON's digest.</summary>
    public string? Sha1 { get; init; }

    /// <summary>The index JSON's size; null when the publisher omitted it.</summary>
    public long? Size { get; init; }

    /// <summary>The total size of every object it lists; null when omitted.</summary>
    public long? TotalSize { get; init; }

    /// <summary>Where the index JSON lives.</summary>
    public string? Url { get; init; }
}

/// <summary>One downloadable file.</summary>
internal sealed record ArtifactJson
{
    /// <summary>The relative path Mojang suggests, which we do not use: the layout is
    /// ours.</summary>
    public string? Path { get; init; }

    /// <summary>The digest a promise is made of.</summary>
    public string? Sha1 { get; init; }

    /// <summary>Size in bytes; null when the publisher omitted it.</summary>
    public long? Size { get; init; }

    /// <summary>Where it is published.</summary>
    public string? Url { get; init; }
}

/// <summary>One library, in Mojang's own shape.</summary>
internal sealed record LibraryJson
{
    /// <summary>The Maven coordinate that names it.</summary>
    public string? Name { get; init; }

    /// <summary>Its artifacts, main and classified.</summary>
    public LibraryDownloadsJson? Downloads { get; init; }

    /// <summary>Which platforms it applies to; absent means all of them.</summary>
    public IReadOnlyList<RuleJson>? Rules { get; init; }

    /// <summary>OS name to classifier, for a library whose real content is a native
    /// binary.</summary>
    public IReadOnlyDictionary<string, string>? Natives { get; init; }

    /// <summary>What not to unpack out of a native archive.</summary>
    public ExtractJson? Extract { get; init; }

    /// <summary>A Maven base url, used by third-party manifests instead of a download
    /// block.</summary>
    public string? Url { get; init; }
}

/// <summary>A library's artifacts.</summary>
internal sealed record LibraryDownloadsJson
{
    /// <summary>The main artifact, absent for a natives-only library.</summary>
    public ArtifactJson? Artifact { get; init; }

    /// <summary>Classified artifacts, which is where native binaries live.</summary>
    public IReadOnlyDictionary<string, ArtifactJson>? Classifiers { get; init; }
}

/// <summary>One rule: an action, and the platform it applies to.</summary>
internal sealed record RuleJson
{
    /// <summary><c>allow</c> or <c>disallow</c>.</summary>
    public string? Action { get; init; }

    /// <summary>Which OS it is about.</summary>
    public OsJson? Os { get; init; }

    /// <summary>Launcher features the rule is conditioned on, e.g. a demo session.</summary>
    public IReadOnlyDictionary<string, bool>? Features { get; init; }
}

/// <summary>An OS predicate inside a rule.</summary>
internal sealed record OsJson
{
    /// <summary>Mojang's OS name: <c>linux</c>, <c>windows</c> or <c>osx</c>.</summary>
    public string? Name { get; init; }

    /// <summary>A regular expression over the OS version.</summary>
    public string? Version { get; init; }

    /// <summary>Architecture, e.g. <c>x86</c> or <c>arm64</c>.</summary>
    public string? Arch { get; init; }
}

/// <summary>What to leave out when unpacking a native archive.</summary>
internal sealed record ExtractJson
{
    /// <summary>Path prefixes to skip, conventionally <c>META-INF/</c>.</summary>
    public IReadOnlyList<string>? Exclude { get; init; }
}

/// <summary>The Java runtime Mojang ships a version against.</summary>
internal sealed record JavaVersionJson
{
    /// <summary>Mojang's own runtime component name, e.g. <c>java-runtime-gamma</c>.</summary>
    public string? Component { get; init; }

    /// <summary>The major version, e.g. 17.</summary>
    public int MajorVersion { get; init; }
}

/// <summary>The asset index itself: names to digests. The layout - hashed, virtual or the
/// pre-1.6 resources directory - is decided from the index's own id, so the flags this body
/// also carries are not read here.</summary>
internal sealed record AssetIndexBodyJson
{
    /// <summary>Every object, keyed by the name the game asks for it under.</summary>
    public IReadOnlyDictionary<string, AssetObjectJson>? Objects { get; init; }
}

/// <summary>One asset object.</summary>
internal sealed record AssetObjectJson
{
    /// <summary>The digest that both names and verifies it.</summary>
    public string? Hash { get; init; }

    /// <summary>Size in bytes; null when the publisher omitted it.</summary>
    public long? Size { get; init; }
}
