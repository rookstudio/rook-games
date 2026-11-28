using System.Text.Json;
using System.Text.Json.Serialization;
using Re.Kernel.Contracts;
using Re.Vocab.Core;

namespace Re.Eco.Minecraft.Mods;

/// <summary>Projects a complete mod generation into the instance's <c>mods/</c> directory through
/// the kernel's neutral immutable artifact-tree protocol.
///
/// <para>A knot loader (Fabric, Quilt) is pointed at the external content-addressed generation
/// directory with an <c>addMods</c> system property, leaving <c>mods/</c> free. The ModLauncher
/// loaders (Forge, NeoForge) have no such property and scan <c>&lt;gameDir&gt;/mods/</c> directly,
/// so the generation has to appear there. It cannot be fetched into <c>mods/</c> file by file: the
/// apply model only ever creates, so a disabled or updated mod would leave its old jar behind and
/// the loader would load two versions of one mod. Projecting the whole generation as one immutable
/// tree replaces <c>mods/</c> atomically on every apply instead, so the directory always holds
/// exactly the active set. The tree declares no required executable — a mods directory is plain
/// jars — which is why the protocol makes that optional.</para></summary>
internal static class ModTreeProjection
{
    internal const string SchemaId = "re.artifact-tree/project@1";
    internal const string PromisePrefix = "artifact-tree-projection-v1:";

    // A mod jar is a read-only regular file (0644). Nothing in a mods directory is executable.
    private const int JarMode = 0x1A4;

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() },
    };

    /// <summary>The projection step that materializes <paramref name="recipe"/> into
    /// <c>&lt;subject&gt;/mods</c>, or null when the generation is empty — an empty set cannot be a
    /// tree source, and nothing needs projecting.</summary>
    public static PlannedStep? Build(string subject, ModGenerationRecipe recipe)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(subject);
        ArgumentNullException.ThrowIfNull(recipe);
        if (recipe.Items.Count == 0)
            return null;

        var target = Layout.Target(subject, "mods");
        var sources = recipe.Items
            .Select(item => new ProjectionSource(
                Layout.Target(subject, item.Target),
                item.Promise,
                item.ExactSize,
                Path.GetFileName(item.Target),
                JarMode))
            .ToArray();
        var projection = new ProjectionRecipe(
            ProjectionKind.Files, sources, StripLeadingComponents: 0,
            RequiredExecutablePath: null, ExecutableUnixMode: 0);
        var promise = PromisePrefix + Base64Url(JsonSerializer.SerializeToUtf8Bytes(projection, Json));

        var effects = sources
            .Select(source => new Effect("fs", source.Target, Write: false, ExactBytes: source.ExactBytes))
            .Append(new Effect("fs", target, Write: true))
            .ToArray();
        return new PlannedStep(
            new StepEnvelope(
                new StepId(target), effects, Reversibility.Compensable, Interruptible: true,
                new Payload(SchemaId, default)),
            new Dictionary<string, string>(StringComparer.Ordinal) { [target] = promise });
    }

    private static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes)
        .TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private enum ProjectionKind
    {
        Files,
        Zip,
        TarGzip,
    }

    private sealed record ProjectionRecipe(
        ProjectionKind Kind,
        IReadOnlyList<ProjectionSource> Sources,
        int StripLeadingComponents,
        string? RequiredExecutablePath,
        int ExecutableUnixMode);

    private sealed record ProjectionSource(
        string Target,
        string Promise,
        long ExactBytes,
        string? OutputPath = null,
        int? UnixMode = null);
}
