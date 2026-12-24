using System.Security.Cryptography;
using System.Text.Json;
using ReLib.Meta.Abstractions;

namespace Re.Eco.Minecraft.Mods;

internal static class ModGeneration
{
    /// <summary>True for a loader that discovers its mods by scanning the instance's own
    /// <c>mods/</c> directory rather than through an addMods system property: Forge and NeoForge
    /// (both eras share the net.minecraftforge / net.neoforged uids) and LiteLoader. Such a loader's
    /// <c>mods/</c> is owned by the deployment engine; a knot loader's is user space.</summary>
    public static bool ScansModsDirectory(string? uid) =>
        uid is WellKnownUids.Forge or WellKnownUids.NeoForge or WellKnownUids.LiteLoader;

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    public static ModGenerationRecipe Build(IReadOnlyList<ModPin> pins)
    {
        var enabled = pins.Where(pin => pin.Enabled)
            .OrderBy(pin => pin.Artifact.Provider, StringComparer.Ordinal)
            .ThenBy(pin => pin.Artifact.ProjectId, StringComparer.Ordinal)
            .ToList();

        // A generation is the set of files that land in the mods directory. One mod reached by two
        // roots — added directly and also pulled in as another mod's required dependency, where a
        // slug and a canonical project id give it two project keys for the same file — is a single
        // file, not a clash. Collapse byte-identical files (same provider file id) by name; only a
        // name shared by genuinely different files is the ambiguity the generation must refuse.
        var distinct = new List<ModPin>();
        foreach (var group in enabled.GroupBy(
                     pin => pin.Artifact.FileName, StringComparer.OrdinalIgnoreCase))
        {
            var files = group
                .Select(pin => (pin.Artifact.Provider, pin.Artifact.FileId))
                .Distinct()
                .Count();
            if (files > 1)
                throw new ModResolutionException(
                    $"Mod file name collision '{group.Key}' in a complete generation.",
                    ModConflictKind.Incompatible,
                    group.Select(pin => $"{pin.Artifact.Provider}:{pin.Artifact.ProjectId}").ToArray());
            distinct.Add(group.First());
        }

        var canonical = distinct.Select(pin => Canonical(pin.Artifact)).ToList();
        var bytes = JsonSerializer.SerializeToUtf8Bytes(canonical, Json);
        var generation = Convert.ToHexStringLower(SHA256.HashData(bytes));
        var items = distinct.Select(pin => Item(pin.Artifact, generation)).ToList();
        return new ModGenerationRecipe(generation, items);
    }

    /// <summary>Where one generation's mods live, relative to the instance root: the directory a
    /// launch points the loader at, and the parent of every item written into it. A generation is
    /// content-addressed and immutable, so this path never changes while the generation is the one
    /// a launch trusts.</summary>
    public static string Directory(string generation) => $"mod-generations/{generation}/mods";

    private static ModGenerationItem Item(ModArtifact artifact, string generation)
    {
        var (algorithm, digest) = ModDesiredStatePlanner.PreferredHash(artifact);
        return new ModGenerationItem(
            $"{Directory(generation)}/{artifact.FileName}",
            artifact.DownloadUrl,
            artifact.ProvenanceUrl,
            $"{algorithm}:{digest}",
            artifact.ExactSize,
            artifact.Provider,
            artifact.ProjectId,
            artifact.FileId);
    }

    private static CanonicalItem Canonical(ModArtifact artifact)
    {
        var (algorithm, digest) = ModDesiredStatePlanner.PreferredHash(artifact);
        return new CanonicalItem(
            artifact.Provider,
            artifact.ProjectId,
            artifact.FileId,
            artifact.Version,
            artifact.FileName,
            artifact.DownloadUrl.AbsoluteUri,
            artifact.ProvenanceUrl.AbsoluteUri,
            algorithm,
            digest,
            artifact.ExactSize);
    }

    private sealed record CanonicalItem(
        string Provider,
        string ProjectId,
        string FileId,
        string Version,
        string FileName,
        string DownloadUrl,
        string ProvenanceUrl,
        string HashAlgorithm,
        string Hash,
        long ExactSize);
}
