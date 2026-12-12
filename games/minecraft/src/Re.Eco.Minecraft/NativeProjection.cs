using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Re.Kernel.Contracts;
using Re.Vocab.Core;
using ReLib.Engine.Abstractions.Install;

namespace Re.Eco.Minecraft;

/// <summary>Spells the platform's neutral archive-projection protocol for the native classifier
/// jars ReLib selected for this profile. The kernel understands archives, not Minecraft metadata;
/// this class owns only the projection recipe, not the decision of which libraries are native.</summary>
internal static class NativeProjection
{
    private const string SchemaId = "re.archive/project@1";
    private const string PromisePrefix = "archive-projection-v1:";

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    /// <summary>Builds the extraction step and its immutable generation target. Null means the
    /// profile contributes no native classifier for the current platform.</summary>
    public static NativeProjectionPlan Build(
        string subject,
        IReadOnlyList<NativeLibrarySource> natives)
    {
        ArgumentNullException.ThrowIfNull(natives);
        var sources = natives
            .Select(native => Source(subject, native))
            .DistinctBy(source => source.Target, StringComparer.Ordinal)
            .ToList();
        var recipe = new Recipe(
            sources,
            [".so", ".dll", ".dylib", ".jnilib"],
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

    private static SourceRecipe Source(string subject, NativeLibrarySource native)
    {
        ArgumentNullException.ThrowIfNull(native);
        if (string.IsNullOrWhiteSpace(native.Digest))
            throw new InvalidOperationException(
                $"'{native.RelativePath}' publishes no digest, so its extracted bytes cannot be tied "
                + "to a verified archive");
        var algorithm = native.DigestAlgorithm switch
        {
            FileHashAlgorithm.Sha1 => "sha1",
            FileHashAlgorithm.Sha256 => "sha256",
            _ => throw new InvalidOperationException(
                $"Native digest algorithm '{native.DigestAlgorithm}' is unsupported."),
        };
        return new SourceRecipe(
            Layout.Target(subject, native.RelativePath),
            Promise.Published(algorithm, native.Digest),
            // ReLib leaves this null for a classifier that publishes no excludes. The archive
            // protocol requires a list, and a null one used to reach its validator as a
            // NullReferenceException after every asset had been fetched. Normalize at the boundary.
            native.ExtractExcludes ?? []);
    }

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

/// <summary>The native projection target and the one kernel step that materializes it.</summary>
internal sealed record NativeProjectionPlan(string Target, PlannedStep Step);
