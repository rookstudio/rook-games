using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Re.Kernel.Contracts;
using Re.Vocab.Core;
using ReLib.Meta.Abstractions;
using MetaPlatform = ReLib.Meta.Abstractions.Platform;
using ReLib.Meta.Abstractions.Libraries;
using ReLib.Meta.Abstractions.Profiles;

namespace Re.Eco.Minecraft;

/// <summary>Spells the platform's neutral archive-projection protocol for the native classifier
/// jars selected by this profile. The kernel understands archives, not Minecraft
/// metadata.</summary>
internal static class NativeProjection
{
    private const string SchemaId = "re.archive/project@1";
    private const string PromisePrefix = "archive-projection-v1:";

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    /// <summary>Builds the extraction step and its immutable generation target. Null means this
    /// profile publishes no native classifier for the current platform.</summary>
    public static NativeProjectionPlan Build(string subject, LaunchProfile profile)
    {
        var sources = profile.Libraries
            .Select(library => Source(subject, library))
            .Where(source => source is not null)
            .Cast<SourceRecipe>()
            .DistinctBy(source => source.Target, StringComparer.Ordinal)
            .ToList();
        var recipe = new Recipe(
            sources,
            [".so", ".dll", ".dylib"],
            Flatten: true,
            UnixExecutable: true);
        var json = JsonSerializer.SerializeToUtf8Bytes(recipe, Json);
        var promise = PromisePrefix + Base64Url(json);
        var generation = Convert.ToHexStringLower(SHA256.HashData(json))[..16];
        var target = $"{subject}/natives/{generation}";
        var step = new PlannedStep(
            new StepEnvelope(
                new StepId(target),
                sources.Select(source => new Effect("fs", source.Target, Write: false))
                    .Append(new Effect("fs", target, Write: true))
                    .ToList(),
                Reversibility.Compensable,
                Interruptible: true,
                new Payload(SchemaId, default)),
            new Dictionary<string, string>(StringComparer.Ordinal) { [target] = promise });

        return new NativeProjectionPlan(target, step);
    }

    private static SourceRecipe? Source(string subject, LibraryEntry library)
    {
        // Modern (LWJGL 3.x era, Mojang 1.19+): natives are standalone libraries whose own
        // coordinate carries a ":natives-<platform>" classifier and no per-OS `natives` map. The
        // library jar IS the native archive, so extract straight from it. Without this the native
        // tree comes out empty and the game self-extracts into it at launch, corrupting an immutable
        // projection and refusing the next launch.
        if (library.Natives is null)
            return ModernNativeSource(subject, library);

        // Legacy (LWJGL 2.x / old Mojang): a parent library declares a per-OS `natives` classifier
        // map and publishes the classifier jar under `classifiers`.
        var classifier = Layout.NativeClassifier(library.Natives.Natives, MetaPlatform.OsName);
        if (classifier is null)
            return null;

        var coordinate = Layout.WithClassifier(library.Name, classifier);
        var published = library.Classifiers is not null
            && library.Classifiers.TryGetValue(classifier, out var entry) ? entry : null;
        var digest = published?.Sha1 ?? throw new InvalidOperationException(
            $"'{coordinate}' publishes no SHA-1, so its extracted bytes cannot be tied to a "
            + "verified archive");

        return new SourceRecipe(
            Layout.Library(subject, coordinate),
            Promise.Published("sha1", digest),
            library.ExtractExcludes);
    }

    /// <summary>A native source for a standalone classifier-named native library, or null when the
    /// coordinate names no classifier or names another platform's. The jar at the coordinate's own
    /// path is the native archive; its published SHA-1 ties the extracted bytes to it.</summary>
    private static SourceRecipe? ModernNativeSource(string subject, LibraryEntry library)
    {
        // group:artifact:version[:classifier]; a native source is the classifier for this platform.
        var parts = library.Name.Split(':');
        if (parts.Length < 4 || !IsPlatformNativeClassifier(parts[3]))
            return null;

        var digest = library.Sha1 ?? throw new InvalidOperationException(
            $"'{library.Name}' publishes no SHA-1, so its extracted bytes cannot be tied to a "
            + "verified archive");

        return new SourceRecipe(
            Layout.Library(subject, library.Name),
            Promise.Published("sha1", digest),
            library.ExtractExcludes);
    }

    /// <summary>Whether a coordinate classifier names this platform's natives — the exact OS variant
    /// (<c>natives-linux-arm64</c>) or its family (<c>natives-linux</c>). Another OS's natives, and
    /// non-native classifiers such as <c>sources</c>, are not selected.</summary>
    private static bool IsPlatformNativeClassifier(string classifier) =>
        classifier == $"natives-{MetaPlatform.OsName}"
        || classifier == $"natives-{MetaPlatform.OsFamily(MetaPlatform.OsName)}";

    private static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes)
        .TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private sealed record Recipe(
        IReadOnlyList<SourceRecipe> Sources,
        IReadOnlyList<string> Suffixes,
        bool Flatten,
        bool UnixExecutable);

    private sealed record SourceRecipe(
        string Target,
        string Promise,
        IReadOnlyList<string> ExcludePrefixes);
}

/// <summary>One profile's native generation and the step that materializes it.</summary>
internal sealed record NativeProjectionPlan(string Target, PlannedStep Step);
