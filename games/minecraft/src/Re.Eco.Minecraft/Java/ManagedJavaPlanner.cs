using System.Security.Cryptography;
using System.Text.Json;
using Re.Kernel.Contracts;
using Re.Vocab.Core;
using ReLib.Engine.Abstractions.Java;
using ReLib.Meta.Abstractions.Profiles;

namespace Re.Eco.Minecraft.Java;

/// <summary>Translates ReLib's pure runtime description into neutral bounded effects and promises.</summary>
internal sealed class ManagedJavaPlanner(IJavaRuntimeService runtimes)
{
    private const long MaxSourceBytes = 2L << 30;
    private static readonly JsonSerializerOptions CanonicalJson = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    private readonly IJavaRuntimeService _runtimes =
        runtimes ?? throw new ArgumentNullException(nameof(runtimes));

    public async Task<ManagedJavaPlan> PlanAsync(
        string subject,
        JavaRequirement requirement,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(subject);
        ArgumentNullException.ThrowIfNull(requirement);
        var described = await _runtimes.DescribeAsync(requirement, ct).ConfigureAwait(false);
        return Translate(subject, requirement, described);
    }

    internal static ManagedJavaPlan Translate(
        string subject,
        JavaRequirement requirement,
        JavaRuntimePlan described)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(subject);
        ArgumentNullException.ThrowIfNull(requirement);
        ArgumentNullException.ThrowIfNull(described);
        ArgumentException.ThrowIfNullOrWhiteSpace(described.Provider);
        ArgumentException.ThrowIfNullOrWhiteSpace(described.RuntimeId);
        ArgumentNullException.ThrowIfNull(described.Recipe);
        if (described.MajorVersion <= 0)
            throw Refused("The managed Java major version must be positive.");
        if (requirement.MajorVersions.Count > 0
            && !requirement.MajorVersions.Contains(described.MajorVersion))
        {
            throw Refused(
                $"Managed Java {described.MajorVersion} does not satisfy the required major version.");
        }
        if (described.Recipe.StripLeadingPathComponents is < 0 or > 256)
            throw Refused("The managed Java tree recipe has an invalid strip count.");
        if (described.Artifacts.Count is 0 or > 256)
            throw Refused("The managed Java runtime describes an invalid artifact count.");
        ValidateMode(described.ExecutableMode, "Java executable");

        var executable = Confined(described.ExecutablePath, "Java executable");
        var normalized = described.Artifacts.Select(ValidateArtifact).ToArray();
        long totalBytes = 0;
        foreach (var artifact in normalized)
        {
            if (totalBytes > MaxSourceBytes - artifact.Size)
                throw Refused("The managed Java artifacts exceed the total size bound.");
            totalBytes += artifact.Size;
        }
        var collisions = normalized.GroupBy(artifact => artifact.RelativePath, StringComparer.Ordinal)
            .FirstOrDefault(group => group.Count() > 1);
        if (collisions is not null)
            throw Refused($"Managed Java artifacts collide at '{collisions.Key}'.");

        if (described.Recipe.Kind == JavaRuntimeTreeRecipeKind.Files
            && !normalized.Any(artifact => string.Equals(
                Strip(artifact.RelativePath, described.Recipe.StripLeadingPathComponents),
                executable,
                StringComparison.Ordinal)))
        {
            throw Refused("The managed Java executable is outside the described file tree.");
        }

        var ordered = normalized.OrderBy(artifact => artifact.RelativePath, StringComparer.Ordinal)
            .ToArray();
        var canonical = new CanonicalRuntime(
            described.Provider,
            described.RuntimeId,
            described.MajorVersion,
            described.Recipe.Kind,
            described.Recipe.StripLeadingPathComponents,
            executable,
            described.ExecutableMode,
            ordered);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(canonical, CanonicalJson);
        var generation = Convert.ToHexStringLower(SHA256.HashData(bytes))[..24];
        var generationTarget = $"{subject}/runtime/{generation}";
        var sources = normalized.Select(artifact => artifact.SourcePrefix)
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .Select(prefix => new SourceDeclaration("net", prefix, "managed Java runtime"))
            .ToArray();
        var artifacts = ordered.Select((artifact, index) =>
        {
            var target = $"{subject}/runtime-sources/{generation}/{index:D4}-{FileName(artifact.RelativePath)}";
            return new ManagedJavaArtifact(
                artifact.Url,
                artifact.SourcePrefix,
                target,
                artifact.RelativePath,
                artifact.Promise,
                artifact.Size,
                artifact.Executable,
                artifact.UnixMode);
        }).ToArray();
        // One durable generation, one place that turns it into steps. The planner and an offline
        // re-plan both call ManagedJavaSteps.Build, so an interrupted install resumes with the same
        // ids and promises rather than a fresh, differently-numbered plan.
        var durable = new ManagedJavaGeneration(
            described.Provider,
            described.RuntimeId,
            described.MajorVersion,
            generation,
            generationTarget,
            $"{generationTarget}/{executable}",
            described.ExecutableMode,
            ManagedJavaSteps.FromRecipeKind(described.Recipe.Kind),
            described.Recipe.StripLeadingPathComponents,
            sources,
            artifacts);

        return new ManagedJavaPlan(
            described.Provider,
            described.RuntimeId,
            described.MajorVersion,
            generation,
            generationTarget,
            durable.ExecutableTarget,
            described.ExecutableMode,
            described.Recipe.Kind,
            described.Recipe.StripLeadingPathComponents,
            sources,
            artifacts,
            ManagedJavaSteps.Build(durable));
    }

    private static NormalizedArtifact ValidateArtifact(JavaRuntimeArtifact artifact)
    {
        ArgumentNullException.ThrowIfNull(artifact);
        if (!Uri.TryCreate(artifact.Url, UriKind.Absolute, out var uri)
            || !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)
            || string.IsNullOrEmpty(uri.Host)
            || uri.UserInfo.Length != 0)
        {
            throw Refused("A managed Java artifact must use an absolute HTTPS URL without user info.");
        }
        if (artifact.Size < 0 || artifact.Size > MaxSourceBytes)
            throw Refused("A managed Java artifact must publish a bounded exact size.");

        var relative = Confined(artifact.RelativePath, "Managed Java artifact");
        if (artifact.UnixMode is { } mode)
            ValidateMode(mode, "Managed Java artifact");
        var (algorithm, length) = artifact.DigestAlgorithm switch
        {
            JavaRuntimeDigestAlgorithm.Sha1 => ("sha1", 40),
            JavaRuntimeDigestAlgorithm.Sha256 => ("sha256", 64),
            _ => throw Refused("The managed Java artifact uses an unsupported digest algorithm."),
        };
        if (artifact.Digest.Length != length
            || artifact.Digest.Any(character => !Uri.IsHexDigit(character)))
        {
            throw Refused($"The managed Java artifact has an invalid {algorithm} digest.");
        }

        var source = uri.GetLeftPart(UriPartial.Authority) + "/";
        return new NormalizedArtifact(
            uri.AbsoluteUri,
            source,
            relative,
            $"{algorithm}:{artifact.Digest.ToLowerInvariant()}",
            artifact.Size,
            artifact.Executable,
            artifact.UnixMode);
    }

    private static void ValidateMode(int mode, string description)
    {
        if (mode is < 0 or > 0x1FF)
            throw Refused($"The {description} mode must contain only low 0777 bits.");
    }

    private static string Confined(string path, string description)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var normalized = path.Replace('\\', '/');
        if (normalized.StartsWith("/", StringComparison.Ordinal)
            || normalized.Split('/', StringSplitOptions.None)
                .Any(segment => segment is "" or "." or "..")
            || Path.IsPathRooted(path))
        {
            throw Refused($"{description} path must be confined to the runtime tree.");
        }
        return normalized;
    }

    private static string? Strip(string path, int count)
    {
        var segments = path.Split('/');
        return segments.Length <= count ? null : string.Join('/', segments[count..]);
    }

    private static string FileName(string path) => path[(path.LastIndexOf('/') + 1)..];

    private static InvalidOperationException Refused(string message) => new(message);

    private sealed record NormalizedArtifact(
        string Url,
        string SourcePrefix,
        string RelativePath,
        string Promise,
        long Size,
        bool Executable,
        int? UnixMode);

    private sealed record CanonicalRuntime(
        string Provider,
        string RuntimeId,
        int MajorVersion,
        JavaRuntimeTreeRecipeKind RecipeKind,
        int StripLeadingPathComponents,
        string ExecutablePath,
        int ExecutableMode,
        IReadOnlyList<NormalizedArtifact> Artifacts);
}
