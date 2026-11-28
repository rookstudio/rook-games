using System.Text.Json;
using System.Text.Json.Serialization;
using Re.Kernel.Contracts;
using Re.Vocab.Core;
using ReLib.Engine.Abstractions.Java;

namespace Re.Eco.Minecraft.Java;

/// <summary>Produces the kernel's neutral immutable artifact-tree projection protocol.</summary>
internal static class ManagedJavaProjection
{
    internal const string SchemaId = "re.artifact-tree/project@1";
    internal const string PromisePrefix = "artifact-tree-projection-v1:";

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() },
    };

    public static PlannedStep Build(
        string target,
        JavaRuntimeTreeRecipeKind kind,
        IReadOnlyList<ManagedJavaArtifact> artifacts,
        int stripLeadingComponents,
        string executablePath,
        int executableMode)
    {
        var projectionKind = kind switch
        {
            JavaRuntimeTreeRecipeKind.Files => ProjectionKind.Files,
            JavaRuntimeTreeRecipeKind.Zip => ProjectionKind.Zip,
            JavaRuntimeTreeRecipeKind.TarGzip => ProjectionKind.TarGzip,
            _ => throw new InvalidOperationException("The managed Java tree recipe kind is unsupported."),
        };
        var sources = artifacts.Select(artifact => new ProjectionSource(
            artifact.Target,
            artifact.Promise,
            artifact.Size,
            projectionKind == ProjectionKind.Files ? artifact.RelativePath : null,
            projectionKind == ProjectionKind.Files
                ? artifact.UnixMode ?? (artifact.Executable ? 0x1ED : 0x1A4)
                : null)).ToArray();
        var recipe = new ProjectionRecipe(
            projectionKind, sources, stripLeadingComponents, executablePath, executableMode);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(recipe, Json);
        var promise = PromisePrefix + Base64Url(bytes);
        var effects = sources.Select(source =>
                new Effect("fs", source.Target, Write: false, ExactBytes: source.ExactBytes))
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
        string RequiredExecutablePath,
        int ExecutableUnixMode);

    private sealed record ProjectionSource(
        string Target,
        string Promise,
        long ExactBytes,
        string? OutputPath = null,
        int? UnixMode = null);
}
