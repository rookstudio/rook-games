using System.IO.Compression;
using System.Text.Json.Serialization;
using Re.GameKit;

namespace Re.Eco.SS14;

/// <summary>The inspection of one content bundle before any engine or content is materialized.</summary>
public sealed record SS14BundleInspection(
    string Path,
    string Sha256,
    bool HasManifest,
    SS14BundleMetadata Metadata);

/// <summary>A bundle whose base content and engine dependencies are ready to launch.</summary>
public sealed record SS14BundlePrepared(
    string Path,
    SS14BundleInspection Inspection,
    SS14ContentVersion Version,
    string EngineVersion,
    IReadOnlyList<string> Modules,
    string? OverlayZip);

/// <summary>Reads and materializes SS14 content bundles. The metadata file is
/// <c>rt_content_bundle.json</c>; a bundle without <c>manifest.yml</c> and with a base build uses
/// the upstream overlay model instead of re-ingesting hundreds of megabytes into the content DB.</summary>
public static class SS14Bundles
{
    /// <summary>The bundle metadata file name.</summary>
    public const string MetadataEntry = "rt_content_bundle.json";

    /// <summary>Reads the bundle metadata without extracting any content.</summary>
    public static async Task<SS14BundleInspection> InspectAsync(
        string path, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var full = System.IO.Path.GetFullPath(path);
        if (!File.Exists(full))
            throw new SS14Exception("ss14.bundle-missing", $"The bundle '{full}' does not exist.");
        var sha = (await ContentHashes.ComputeAsync(
            full, ContentHashAlgorithms.Sha256, ct).ConfigureAwait(false)).ToUpperInvariant();
        using var archive = ZipFile.OpenRead(full);
        var entry = archive.GetEntry(MetadataEntry);
        if (entry is null)
        {
            throw new SS14Exception(
                "ss14.bundle-invalid",
                $"'{full}' is not an SS14 content bundle: {MetadataEntry} is missing.");
        }
        SS14BundleMetadata? metadata;
        await using (var stream = entry.Open())
        {
            metadata = await System.Text.Json.JsonSerializer.DeserializeAsync<SS14BundleMetadata>(
                stream, SS14Json.Options, ct).ConfigureAwait(false);
        }
        if (metadata is null)
            throw new SS14Exception("ss14.bundle-invalid", "The bundle metadata is empty.");
        if (string.IsNullOrWhiteSpace(metadata.EngineVersion)
            && metadata.BaseBuild is null)
        {
            throw new SS14Exception(
                "ss14.bundle-invalid",
                "The bundle names neither an engine version nor a base build.");
        }
        return new SS14BundleInspection(
            full,
            sha,
            archive.GetEntry("manifest.yml") is not null
                || archive.GetEntry("manifest.yaml") is not null,
            metadata with
            {
                EngineVersion = string.IsNullOrWhiteSpace(metadata.EngineVersion)
                    ? metadata.BaseBuild?.Version
                    : metadata.EngineVersion,
            });
    }

    /// <summary>Installs the bundle's base content or ingests the full bundle and returns the
    /// launch-ready version. The overlay path is set only when the bundle is a replay over a base
    /// build, so the loader mounts the original zip without duplicating it in SQLite.</summary>
    public static async Task<SS14BundlePrepared> PrepareAsync(
        SS14BundleInspection inspection,
        SS14ContentStore content,
        bool allowDownload,
        IProgress<SS14Progress>? progress = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(inspection);
        ArgumentNullException.ThrowIfNull(content);
        var existing = await content.FindByZipHexAsync(inspection.Sha256, ct).ConfigureAwait(false);
        if (existing is not null)
        {
            var deps = await content.DependenciesAsync(existing.Id, ct).ConfigureAwait(false);
            return new SS14BundlePrepared(
                inspection.Path,
                inspection,
                existing,
                deps.EngineVersion,
                deps.Modules,
                inspection.HasManifest || inspection.Metadata.BaseBuild is null
                    ? null
                    : inspection.Path);
        }

        if (inspection.Metadata.BaseBuild is { } baseBuild
            && !inspection.HasManifest
            && !string.IsNullOrWhiteSpace(inspection.Metadata.EngineVersion))
        {
            var engineVersion = inspection.Metadata.EngineVersion!;
            var baseInstall = await content.InstallAsync(
                baseBuild.ToBuild(engineVersion),
                engineVersion,
                allowDownload,
                progress,
                ct).ConfigureAwait(false);
            var zipHash = Convert.FromHexString(inspection.Sha256.ToUpperInvariant());
            await using var stream = File.OpenRead(inspection.Path);
            var versionId = await content.CreateBundleVersionAsync(
                inspection.Sha256, zipHash, engineVersion, ct).ConfigureAwait(false);
            await content.CopyManifestAsync(baseInstall.Version.Id, versionId, ct)
                .ConfigureAwait(false);
            var version = await content.CompleteBundleVersionAsync(
                versionId, engineVersion, GetModules(inspection), ct).ConfigureAwait(false);
            return new SS14BundlePrepared(
                inspection.Path,
                inspection,
                version,
                engineVersion,
                GetModules(inspection),
                inspection.Path);
        }

        var engine = inspection.Metadata.EngineVersion
            ?? throw new SS14Exception(
                "ss14.bundle-engine",
                "The bundle has no engine version and no base build to inherit one from.");
        await using var zip = File.OpenRead(inspection.Path);
        var installed = await content.InstallZipArchiveAsync(
            zip,
            inspection.Sha256,
            "AnonymousContentBundle",
            inspection.Sha256,
            engine,
            progress,
            ct).ConfigureAwait(false);
        var dependencies = await content.DependenciesAsync(installed.Version.Id, ct)
            .ConfigureAwait(false);
        return new SS14BundlePrepared(
            inspection.Path,
            inspection,
            installed.Version,
            dependencies.EngineVersion,
            dependencies.Modules,
            null);
    }

    private static IReadOnlyList<string> GetModules(SS14BundleInspection inspection)
    {
        if (!inspection.HasManifest)
            return [];
        using var archive = ZipFile.OpenRead(inspection.Path);
        return SS14ContentManifests.ReadModules(archive);
    }
}
