using System.Buffers.Binary;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.Sqlite;
using Re.GameKit;
using ZstdSharp;

namespace Re.Eco.SS14;

/// <summary>Where the SS14 content database lives and how maintenance treats old versions.</summary>
public sealed record SS14ContentOptions
{
    /// <summary>The module data root; the database is <c>content.db</c> under it.</summary>
    public required string Root { get; init; }
    /// <summary>How many content versions culling keeps when the user does not say otherwise.</summary>
    public int KeepVersions { get; init; } = 8;
    /// <summary>Allow <c>file://</c> manifest and zip URLs. Tests use this; a remote server must
    /// never be able to make the launcher read a local file, so production leaves it false.</summary>
    public bool AllowLocalSources { get; init; }
    /// <summary>Optional PID/main-module probe for running-client protection. When null the store
    /// treats every recorded client as stale; the module supplies the real probe.</summary>
    public Func<int, string?, bool>? RunningProbe { get; init; }
}

/// <summary>One completed content install.</summary>
public sealed record SS14ContentInstall(SS14ContentVersion Version, bool Downloaded);

/// <summary>The result of a content integrity check.</summary>
public sealed record SS14ContentVerification(
    bool Healthy,
    int Versions,
    int Files,
    int MissingBlobs,
    int CorruptBlobs,
    IReadOnlyList<string> Problems);

/// <summary>The result of culling content and orphaned blobs.</summary>
public sealed record SS14ContentCleanup(
    int VersionsRemoved,
    int BlobsRemoved,
    long BytesReclaimed,
    IReadOnlyList<long> ProtectedVersions);
/// <summary>One engine process the content database says is reading a version.</summary>
public sealed record SS14RunningSession(
    int ProcessId,
    string MainModule,
    long VersionId,
    string ForkId,
    string ForkVersion,
    string? EngineVersion);

/// <summary>The result of repairing content and engine state.</summary>
public sealed record SS14RepairResult(
    int VersionsRemoved,
    int BlobsRemoved,
    int EnginesRemoved,
    bool Healthy,
    IReadOnlyList<string> Problems);


/// <summary>Disk usage of the module's engine, module, content and cache trees.</summary>
public sealed record SS14StorageReport(
    long DatabaseBytes,
    long EngineBytes,
    long ModuleBytes,
    long CacheBytes,
    int EngineCount,
    int ContentVersionCount,
    int BlobCount)
{
    /// <summary>Total bytes managed by the module.</summary>
    public long TotalBytes => DatabaseBytes + EngineBytes + ModuleBytes + CacheBytes;
}

/// <summary>The SS14 content database: the exact Robust-compatible schema the engine loader
/// reads, plus the launcher-owned maintenance queries. Blobs are de-duplicated by Blake2b-256
/// across forks and versions; manifests are materialized only once per hash.</summary>
public sealed class SS14ContentStore
{
    private const int ContentNone = 0;
    private const int ContentDeflate = 1;
    private const int ContentZstd = 2;
    private const int ManifestProtocol = 1;
    private const string ManifestTotalHeader = "X-Robust-Download-Total-Size";
    private const int MaxManifestBytes = 64 * 1024 * 1024;
    internal const int MaxContentBlobBytes = 128 * 1024 * 1024;

    private readonly HttpClient _http;
    private readonly SS14ContentOptions _options;

    /// <summary>Creates the store over the module data root.</summary>
    public SS14ContentStore(HttpClient http, SS14ContentOptions options)
    {
        _http = http ?? throw new ArgumentNullException(nameof(http));
        _options = options ?? throw new ArgumentNullException(nameof(options));
        Root = Path.GetFullPath(options.Root);
        Directory.CreateDirectory(Root);
    }

    /// <summary>The module data root.</summary>
    public string Root { get; }
    /// <summary>The SQLite content database path.</summary>
    public string DatabasePath => Path.Combine(Root, "content.db");

    /// <summary>Ensures the schema exists.</summary>
    public async Task InitializeAsync(CancellationToken ct = default)
    {
        await using var connection = await OpenAsync(ct).ConfigureAwait(false);
        using var command = connection.CreateCommand();
        command.CommandText = """
            CREATE TABLE IF NOT EXISTS Content (
                Id INTEGER PRIMARY KEY AUTOINCREMENT,
                Hash BLOB NOT NULL UNIQUE,
                Size INTEGER NOT NULL,
                Compression INTEGER NOT NULL DEFAULT 0,
                Data BLOB NOT NULL
            );
            CREATE TABLE IF NOT EXISTS ContentManifest (
                VersionId INTEGER NOT NULL,
                Path TEXT NOT NULL,
                ContentId INTEGER NOT NULL,
                PRIMARY KEY (VersionId, Path)
            );
            CREATE INDEX IF NOT EXISTS IX_ContentManifest_ContentId
                ON ContentManifest (ContentId);
            CREATE TABLE IF NOT EXISTS ContentVersion (
                Id INTEGER PRIMARY KEY AUTOINCREMENT,
                Hash BLOB NOT NULL,
                ForkId TEXT NOT NULL,
                ForkVersion TEXT NOT NULL,
                LastUsed TEXT NOT NULL,
                ZipHash BLOB
            );
            CREATE INDEX IF NOT EXISTS IX_ContentVersion_Hash ON ContentVersion (Hash);
            CREATE TABLE IF NOT EXISTS ContentEngineDependency (
                VersionId INTEGER NOT NULL,
                ModuleName TEXT NOT NULL,
                ModuleVersion TEXT NOT NULL,
                PRIMARY KEY (VersionId, ModuleName)
            );
            CREATE TABLE IF NOT EXISTS RunningClient (
                ProcessId INTEGER PRIMARY KEY,
                MainModule TEXT NOT NULL,
                UsedVersion INTEGER NOT NULL
            );
            CREATE TABLE IF NOT EXISTS ModuleMeta (
                Key TEXT PRIMARY KEY,
                Value TEXT NOT NULL
            );
            """;
        await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    /// <summary>Installs or reuses one server build's content. Manifest-based delivery is used
    /// when the build publishes a manifest; otherwise the legacy client zip is ingested.</summary>
    public async Task<SS14ContentInstall> InstallAsync(
        SS14ServerBuild build,
        string engineVersion,
        bool allowDownload,
        IProgress<SS14Progress>? progress = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(build);
        ArgumentException.ThrowIfNullOrWhiteSpace(engineVersion);
        // A pre-consent plan must not create the content database. With no database there is no
        // cached version to reuse, so the consent refusal is immediate and the preview writes
        // nothing.
        if (!allowDownload && !File.Exists(DatabasePath))
        {
            throw new SS14Exception(
                "ss14.content-download-consent",
                "The server's content is not cached. Re-run with --allow-download.")
            {
                Next = "rl ss14 play ADDRESS --allow-download",
            };
        }
        await InitializeAsync(ct).ConfigureAwait(false);

        if (!string.IsNullOrWhiteSpace(build.ManifestHash))
        {
            var existing = await FindByManifestHexAsync(build.ManifestHash, ct).ConfigureAwait(false);
            if (existing is not null)
            {
                await TouchAsync(existing.Id, ct).ConfigureAwait(false);
                return new SS14ContentInstall(existing, false);
            }
        }
        else if (!string.IsNullOrWhiteSpace(build.Hash))
        {
            var zipHash = TryHex(build.Hash);
            if (zipHash is not null)
            {
                var existing = await FindByZipAsync(zipHash, ct).ConfigureAwait(false);
                if (existing is not null)
                {
                    await TouchAsync(existing.Id, ct).ConfigureAwait(false);
                    return new SS14ContentInstall(existing, false);
                }
            }
        }
        if (!string.IsNullOrWhiteSpace(build.ForkId)
            && !string.IsNullOrWhiteSpace(build.Version))
        {
            var existing = await FindByForkAsync(build.ForkId!, build.Version!, ct)
                .ConfigureAwait(false);
            if (existing is not null)
            {
                await TouchAsync(existing.Id, ct).ConfigureAwait(false);
                return new SS14ContentInstall(existing, false);
            }
        }

        if (!allowDownload)
        {
            throw new SS14Exception(
                "ss14.content-download-consent",
                "The server's content is not cached. Re-run with --allow-download.")
            {
                Next = "rl ss14 play ADDRESS --allow-download",
            };
        }

        if (!string.IsNullOrWhiteSpace(build.ManifestUrl)
            && !string.IsNullOrWhiteSpace(build.ManifestDownloadUrl))
        {
            return await InstallManifestAsync(build, engineVersion, progress, ct)
                .ConfigureAwait(false);
        }
        if (!string.IsNullOrWhiteSpace(build.DownloadUrl))
        {
            return await InstallZipAsync(build, engineVersion, progress, ct).ConfigureAwait(false);
        }
        throw new SS14Exception(
            "ss14.content-no-source",
            "The server publishes neither a content manifest nor a client archive.");
    }

    /// <summary>Installs a content bundle zip that has no base build, or imports a legacy zip
    /// directly. The zip hash is the SHA-256 of the archive bytes.</summary>
    public async Task<SS14ContentInstall> InstallZipArchiveAsync(
        Stream zip,
        string? expectedSha256,
        string forkId,
        string forkVersion,
        string engineVersion,
        IProgress<SS14Progress>? progress = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(zip);
        await InitializeAsync(ct).ConfigureAwait(false);
        var temp = Path.Combine(Root, "bundle-" + Guid.NewGuid().ToString("n") + ".zip");
        try
        {
            await using (var file = new FileStream(
                temp, FileMode.Create, FileAccess.Write, FileShare.None, 96 * 1024,
                FileOptions.Asynchronous | FileOptions.SequentialScan))
            {
                await zip.CopyToAsync(file, ct).ConfigureAwait(false);
            }
            if (!string.IsNullOrWhiteSpace(expectedSha256)
                && !await SS14Signatures.Sha256MatchesAsync(temp, expectedSha256, ct)
                    .ConfigureAwait(false))
            {
                throw new SS14Exception(
                    "ss14.bundle-hash",
                    "The content bundle does not match its declared SHA-256.");
            }
            var zipHash = Convert.FromHexString(
                await ContentHashes.ComputeAsync(
                    temp, ContentHashAlgorithms.Sha256, ct).ConfigureAwait(false));
            var existing = await FindByZipAsync(zipHash, ct).ConfigureAwait(false);
            if (existing is not null)
            {
                await TouchAsync(existing.Id, ct).ConfigureAwait(false);
                return new SS14ContentInstall(existing, false);
            }
            return await IngestZipAsync(
                temp, zipHash, forkId, forkVersion, engineVersion, null, progress, ct)
                .ConfigureAwait(false);
        }
        finally
        {
            TryDelete(temp);
        }
    }

    /// <summary>Copies a base build's manifest rows into a new bundle version.</summary>
    public async Task CopyManifestAsync(
        long sourceVersion,
        long targetVersion,
        CancellationToken ct = default)
    {
        await using var connection = await OpenAsync(ct).ConfigureAwait(false);
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT OR REPLACE INTO ContentManifest (VersionId, Path, ContentId)
            SELECT @Target, Path, ContentId FROM ContentManifest WHERE VersionId = @Source
            """;
        command.Parameters.AddWithValue("@Target", targetVersion);
        command.Parameters.AddWithValue("@Source", sourceVersion);
        await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    /// <summary>Creates an empty anonymous bundle version and returns its id.</summary>
    public async Task<long> CreateBundleVersionAsync(
        string forkVersion,
        byte[] zipHash,
        string engineVersion,
        CancellationToken ct = default)
    {
        await using var connection = await OpenAsync(ct).ConfigureAwait(false);
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO ContentVersion (Hash, ForkId, ForkVersion, LastUsed, ZipHash)
            VALUES (zeroblob(32), 'AnonymousContentBundle', @Version, @Now, @Zip)
            RETURNING Id
            """;
        command.Parameters.AddWithValue("@Version", forkVersion);
        command.Parameters.AddWithValue("@Now", DateTimeOffset.UtcNow.ToString("O"));
        command.Parameters.AddWithValue("@Zip", zipHash);
        var id = (long)(await command.ExecuteScalarAsync(ct).ConfigureAwait(false) ?? 0L);
        await SetEngineDependencyAsync(connection, id, engineVersion, [], ct).ConfigureAwait(false);
        return id;
    }

    /// <summary>Finishes a bundle version by writing its canonical manifest hash and module
    /// dependencies. The rows must already be copied or ingested.</summary>
    public async Task<SS14ContentVersion> CompleteBundleVersionAsync(
        long versionId,
        string engineVersion,
        IReadOnlyList<string> modules,
        CancellationToken ct = default)
    {
        await using var connection = await OpenAsync(ct).ConfigureAwait(false);
        var entries = await ReadEntriesAsync(connection, versionId, ct).ConfigureAwait(false);
        var manifest = SS14ContentManifests.Generate(entries);
        using (var update = connection.CreateCommand())
        {
            update.CommandText = "UPDATE ContentVersion SET Hash=@Hash, LastUsed=@Now WHERE Id=@Id";
            update.Parameters.AddWithValue("@Hash", manifest.Hash);
            update.Parameters.AddWithValue("@Now", DateTimeOffset.UtcNow.ToString("O"));
            update.Parameters.AddWithValue("@Id", versionId);
            await update.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }
        await SetEngineDependencyAsync(connection, versionId, engineVersion, modules, ct)
            .ConfigureAwait(false);
        return await ReadVersionAsync(connection, versionId, ct).ConfigureAwait(false)
            ?? throw new SS14Exception("ss14.content-missing", "The bundle version disappeared.");
    }

    /// <summary>Finds a content version by its server-published fork and version. This is the
    /// fallback for a legacy server that publishes a stable version but no archive hash.</summary>
    public async Task<SS14ContentVersion?> FindByForkAsync(
        string forkId, string forkVersion, CancellationToken ct = default)
    {
        await InitializeAsync(ct).ConfigureAwait(false);
        await using var connection = await OpenAsync(ct).ConfigureAwait(false);
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT Id FROM ContentVersion
            WHERE ForkId=@Fork AND ForkVersion=@Version
            ORDER BY LastUsed DESC LIMIT 1
            """;
        command.Parameters.AddWithValue("@Fork", forkId);
        command.Parameters.AddWithValue("@Version", forkVersion);
        var id = await command.ExecuteScalarAsync(ct).ConfigureAwait(false);
        return id is long value
            ? await ReadVersionAsync(connection, value, ct).ConfigureAwait(false)
            : null;
    }

    /// <summary>Finds a content version by the SHA-256 of its legacy zip or bundle archive.</summary>
    public async Task<SS14ContentVersion?> FindByZipHexAsync(
        string hex, CancellationToken ct = default)
    {
        var hash = TryHex(hex);
        if (hash is null || !File.Exists(DatabasePath))
            return null;
        await InitializeAsync(ct).ConfigureAwait(false);
        return await FindByZipAsync(hash, ct).ConfigureAwait(false);
    }

    /// <summary>Writes the resolved engine-module versions a content version depends on. The
    /// content manifest names modules by name; the engine manifest resolves versions per engine.</summary>
    public async Task SetResolvedModulesAsync(
        long versionId,
        IReadOnlyDictionary<string, string> modules,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(modules);
        await using var connection = await OpenAsync(ct).ConfigureAwait(false);
        foreach (var (name, version) in modules)
        {
            using var command = connection.CreateCommand();
            command.CommandText = """
                INSERT OR REPLACE INTO ContentEngineDependency
                    (VersionId, ModuleName, ModuleVersion)
                VALUES (@Version, @Name, @ModuleVersion)
                """;
            command.Parameters.AddWithValue("@Version", versionId);
            command.Parameters.AddWithValue("@Name", name);
            command.Parameters.AddWithValue("@ModuleVersion", version);
            await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }
    }

    /// <summary>Finds a content version by manifest hash.</summary>
    public async Task<SS14ContentVersion?> FindByManifestHexAsync(
        string hex, CancellationToken ct = default)
    {
        var hash = TryHex(hex);
        if (hash is null)
            return null;
        await using var connection = await OpenAsync(ct).ConfigureAwait(false);
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT Id FROM ContentVersion WHERE Hash=@Hash ORDER BY LastUsed DESC LIMIT 1";
        command.Parameters.AddWithValue("@Hash", hash);
        var id = await command.ExecuteScalarAsync(ct).ConfigureAwait(false);
        return id is long value
            ? await ReadVersionAsync(connection, value, ct).ConfigureAwait(false)
            : null;
    }

    /// <summary>Reads one version with counts and size.</summary>
    public async Task<SS14ContentVersion?> VersionAsync(long id, CancellationToken ct = default)
    {
        await InitializeAsync(ct).ConfigureAwait(false);
        await using var connection = await OpenAsync(ct).ConfigureAwait(false);
        return await ReadVersionAsync(connection, id, ct).ConfigureAwait(false);
    }

    /// <summary>Lists cached versions, newest use first.</summary>
    public async Task<IReadOnlyList<SS14ContentVersion>> ListVersionsAsync(
        CancellationToken ct = default)
    {
        await InitializeAsync(ct).ConfigureAwait(false);
        await using var connection = await OpenAsync(ct).ConfigureAwait(false);
        var ids = new List<long>();
        using (var command = connection.CreateCommand())
        {
            command.CommandText = "SELECT Id FROM ContentVersion ORDER BY LastUsed DESC";
            await using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
                ids.Add(reader.GetInt64(0));
        }
        var versions = new List<SS14ContentVersion>();
        foreach (var id in ids)
        {
            if (await ReadVersionAsync(connection, id, ct).ConfigureAwait(false) is { } version)
                versions.Add(version);
        }
        return versions;
    }

    /// <summary>Engine versions still referenced by cached content.</summary>
    public async Task<IReadOnlyList<string>> ReferencedEnginesAsync(CancellationToken ct = default)
    {
        await InitializeAsync(ct).ConfigureAwait(false);
        await using var connection = await OpenAsync(ct).ConfigureAwait(false);
        var values = new List<string>();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT DISTINCT ModuleVersion FROM ContentEngineDependency WHERE ModuleName='Robust'
            ORDER BY ModuleVersion
            """;
        await using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
            values.Add(reader.GetString(0));
        return values;
    }

    /// <summary>Module versions still referenced by cached content.</summary>
    public async Task<IReadOnlyList<(string Name, string Version)>> ReferencedModulesAsync(
        CancellationToken ct = default)
    {
        await InitializeAsync(ct).ConfigureAwait(false);
        await using var connection = await OpenAsync(ct).ConfigureAwait(false);
        var values = new List<(string, string)>();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT DISTINCT ModuleName, ModuleVersion FROM ContentEngineDependency
            WHERE ModuleName <> 'Robust' ORDER BY ModuleName, ModuleVersion
            """;
        await using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
            values.Add((reader.GetString(0), reader.GetString(1)));
        return values;
    }

    /// <summary>Reads one cached version's engine-module dependencies, including the exact module
    /// version that was resolved for it.</summary>
    public async Task<IReadOnlyList<(string Name, string Version)>> ModuleDependenciesAsync(
        long versionId,
        CancellationToken ct = default)
    {
        await InitializeAsync(ct).ConfigureAwait(false);
        await using var connection = await OpenAsync(ct).ConfigureAwait(false);
        var values = new List<(string, string)>();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT ModuleName, ModuleVersion FROM ContentEngineDependency
            WHERE VersionId=@Id AND ModuleName <> 'Robust' ORDER BY ModuleName
            """;
        command.Parameters.AddWithValue("@Id", versionId);
        await using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
            values.Add((reader.GetString(0), reader.GetString(1)));
        return values;
    }

    /// <summary>Reads the engine version and module list a cached content version declares.</summary>
    public async Task<(string EngineVersion, IReadOnlyList<string> Modules)> DependenciesAsync(
        long versionId, CancellationToken ct = default)
    {
        await InitializeAsync(ct).ConfigureAwait(false);
        await using var connection = await OpenAsync(ct).ConfigureAwait(false);
        var engine = string.Empty;
        var modules = new List<string>();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT ModuleName, ModuleVersion FROM ContentEngineDependency
            WHERE VersionId=@Id ORDER BY ModuleName
            """;
        command.Parameters.AddWithValue("@Id", versionId);
        await using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            var name = reader.GetString(0);
            if (name == "Robust")
                engine = reader.GetString(1);
            else
                modules.Add(name);
        }
        return (engine, modules);
    }

    /// <summary>Reads the paths of one version's manifest for diagnostics.</summary>
    public async Task<IReadOnlyList<string>> PathsAsync(
        long versionId, int limit = 200, CancellationToken ct = default)
    {
        await InitializeAsync(ct).ConfigureAwait(false);
        await using var connection = await OpenAsync(ct).ConfigureAwait(false);
        var paths = new List<string>();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT Path FROM ContentManifest WHERE VersionId=@Id ORDER BY Path LIMIT @Limit
            """;
        command.Parameters.AddWithValue("@Id", versionId);
        command.Parameters.AddWithValue("@Limit", limit);
        await using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
            paths.Add(reader.GetString(0));
        return paths;
    }

    /// <summary>Lists live engine processes recorded in the content database. Stale rows are
    /// pruned first, so a recycled PID never appears as a session.</summary>
    public async Task<IReadOnlyList<SS14RunningSession>> RunningClientsAsync(
        CancellationToken ct = default)
    {
        await InitializeAsync(ct).ConfigureAwait(false);
        await PruneRunningClientsAsync(ct).ConfigureAwait(false);
        await using var connection = await OpenAsync(ct).ConfigureAwait(false);
        var rows = new List<(int Pid, string Module, long Version)>();
        using (var command = connection.CreateCommand())
        {
            command.CommandText = "SELECT ProcessId, MainModule, UsedVersion FROM RunningClient ORDER BY ProcessId";
            await using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                rows.Add((
                    reader.GetInt32(0),
                    reader.IsDBNull(1) ? string.Empty : reader.GetString(1),
                    reader.GetInt64(2)));
            }
        }
        var sessions = new List<SS14RunningSession>();
        foreach (var (pid, module, versionId) in rows)
        {
            var version = await ReadVersionAsync(connection, versionId, ct).ConfigureAwait(false);
            sessions.Add(new SS14RunningSession(
                pid,
                module,
                versionId,
                version?.ForkId ?? "unknown",
                version?.ForkVersion ?? "unknown",
                version?.EngineVersion));
        }
        return sessions;
    }

    /// <summary>Repairs reconstructible content state: removes versions with missing or corrupt
    /// blobs, orphaned blobs and stale temporary archives. A damaged SQLite file itself is never
    /// silently replaced; that is reported for a human decision.</summary>
    public async Task<SS14RepairResult> RepairAsync(
        bool deep = true, CancellationToken ct = default)
    {
        await InitializeAsync(ct).ConfigureAwait(false);
        var problems = new List<string>();
        await using var connection = await OpenAsync(ct).ConfigureAwait(false);
        using (var check = connection.CreateCommand())
        {
            check.CommandText = "PRAGMA integrity_check";
            var result = Convert.ToString(await check.ExecuteScalarAsync(ct).ConfigureAwait(false));
            if (!string.Equals(result, "ok", StringComparison.OrdinalIgnoreCase))
            {
                return new SS14RepairResult(0, 0, 0, false,
                    ["The content database failed integrity_check: " + result]);
            }
        }

        var badVersions = new HashSet<long>();
        using (var missing = connection.CreateCommand())
        {
            missing.CommandText = """
                SELECT DISTINCT cm.VersionId FROM ContentManifest cm
                LEFT JOIN Content c ON c.Id = cm.ContentId
                WHERE c.Id IS NULL
                """;
            await using var reader = await missing.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
                badVersions.Add(reader.GetInt64(0));
        }
        var corruptBlobs = new List<long>();
        if (deep)
        {
            using var command = connection.CreateCommand();
            command.CommandText = "SELECT Id, Hash, Size, Data FROM Content";
            await using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                ct.ThrowIfCancellationRequested();
                var id = reader.GetInt64(0);
                var hash = reader.GetFieldValue<byte[]>(1);
                var size = reader.GetInt64(2);
                var data = reader.GetFieldValue<byte[]>(3);
                if (!SS14ContentManifests.Blake2b256(data).AsSpan().SequenceEqual(hash)
                    || size != data.LongLength)
                {
                    corruptBlobs.Add(id);
                }
            }
            foreach (var id in corruptBlobs)
            {
                using var blobCommand = connection.CreateCommand();
                blobCommand.CommandText = "SELECT DISTINCT VersionId FROM ContentManifest WHERE ContentId=@Id";
                blobCommand.Parameters.AddWithValue("@Id", id);
                await using var blobReader = await blobCommand.ExecuteReaderAsync(ct).ConfigureAwait(false);
                while (await blobReader.ReadAsync(ct).ConfigureAwait(false))
                    badVersions.Add(blobReader.GetInt64(0));
            }
        }

        if (badVersions.Count > 0)
        {
            using var transaction = connection.BeginTransaction();
            foreach (var version in badVersions)
            {
                using var command = connection.CreateCommand();
                command.Transaction = transaction;
                command.CommandText = """
                    DELETE FROM ContentManifest WHERE VersionId=@Id;
                    DELETE FROM ContentEngineDependency WHERE VersionId=@Id;
                    DELETE FROM ContentVersion WHERE Id=@Id;
                    """;
                command.Parameters.AddWithValue("@Id", version);
                await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            }
            transaction.Commit();
        }
        int blobsRemoved;
        using (var orphans = connection.CreateCommand())
        {
            orphans.CommandText = """
                DELETE FROM Content WHERE Id NOT IN
                    (SELECT DISTINCT ContentId FROM ContentManifest)
                """;
            blobsRemoved = await orphans.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }
        foreach (var corrupt in corruptBlobs)
        {
            using var command = connection.CreateCommand();
            command.CommandText = "DELETE FROM Content WHERE Id=@Id";
            command.Parameters.AddWithValue("@Id", corrupt);
            await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }
        using (var vacuum = connection.CreateCommand())
        {
            vacuum.CommandText = "VACUUM";
            await vacuum.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }
        if (badVersions.Count > 0)
            problems.Add($"{badVersions.Count} content version(s) removed for re-download.");
        if (blobsRemoved > 0)
            problems.Add($"{blobsRemoved} orphaned blob(s) removed.");
        return new SS14RepairResult(
            badVersions.Count, blobsRemoved, 0, true, problems);
    }

    /// <summary>Records that a client from a prior launcher process is gone.</summary>
    public async Task<int> PruneRunningClientsAsync(CancellationToken ct = default)
    {
        await InitializeAsync(ct).ConfigureAwait(false);
        await using var connection = await OpenAsync(ct).ConfigureAwait(false);
        var stale = new List<int>();
        using (var command = connection.CreateCommand())
        {
            command.CommandText = "SELECT ProcessId, MainModule FROM RunningClient";
            await using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                var pid = reader.GetInt32(0);
                var module = reader.IsDBNull(1) ? null : reader.GetString(1);
                if (!(_options.RunningProbe?.Invoke(pid, module) ?? false))
                    stale.Add(pid);
            }
        }
        foreach (var pid in stale)
        {
            using var delete = connection.CreateCommand();
            delete.CommandText = "DELETE FROM RunningClient WHERE ProcessId=@Pid";
            delete.Parameters.AddWithValue("@Pid", pid);
            await delete.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }
        return stale.Count;
    }

    /// <summary>Verifies the database, and optionally every blob's Blake2b digest.</summary>
    public async Task<SS14ContentVerification> VerifyAsync(
        bool deep = false, CancellationToken ct = default)
    {
        await InitializeAsync(ct).ConfigureAwait(false);
        var problems = new List<string>();
        await using var connection = await OpenAsync(ct).ConfigureAwait(false);
        using (var check = connection.CreateCommand())
        {
            check.CommandText = "PRAGMA integrity_check";
            var result = Convert.ToString(await check.ExecuteScalarAsync(ct).ConfigureAwait(false));
            if (!string.Equals(result, "ok", StringComparison.OrdinalIgnoreCase))
                problems.Add("SQLite integrity_check: " + result);
        }

        var files = 0;
        var missing = 0;
        var corrupt = 0;
        using (var count = connection.CreateCommand())
        {
            count.CommandText = "SELECT COUNT(*) FROM ContentManifest";
            files = Convert.ToInt32(await count.ExecuteScalarAsync(ct).ConfigureAwait(false));
        }
        using (var missingCommand = connection.CreateCommand())
        {
            missingCommand.CommandText = """
                SELECT COUNT(*) FROM ContentManifest cm
                LEFT JOIN Content c ON c.Id = cm.ContentId
                WHERE c.Id IS NULL
                """;
            missing = Convert.ToInt32(await missingCommand.ExecuteScalarAsync(ct).ConfigureAwait(false));
            if (missing > 0)
                problems.Add($"{missing} manifest rows reference missing blobs.");
        }

        if (deep)
        {
            var rows = new List<(long Id, byte[] Hash, long Size, byte[] Data)>();
            using (var command = connection.CreateCommand())
            {
                command.CommandText = "SELECT Id, Hash, Size, Data FROM Content";
                await using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
                while (await reader.ReadAsync(ct).ConfigureAwait(false))
                {
                    rows.Add((
                        reader.GetInt64(0),
                        reader.GetFieldValue<byte[]>(1),
                        reader.GetInt64(2),
                        reader.GetFieldValue<byte[]>(3)));
                }
            }
            foreach (var row in rows)
            {
                ct.ThrowIfCancellationRequested();
                var actual = SS14ContentManifests.Blake2b256(row.Data);
                if (!actual.AsSpan().SequenceEqual(row.Hash) || row.Size != row.Data.LongLength)
                {
                    corrupt++;
                    problems.Add($"Blob {row.Id} does not match its manifest hash.");
                }
            }
        }

        var versionCount = 0;
        using (var count = connection.CreateCommand())
        {
            count.CommandText = "SELECT COUNT(*) FROM ContentVersion";
            versionCount = Convert.ToInt32(await count.ExecuteScalarAsync(ct).ConfigureAwait(false));
        }
        return new SS14ContentVerification(
            problems.Count == 0, versionCount, files, missing, corrupt, problems);
    }

    /// <summary>Verifies one cached version's manifest rows and, when <paramref name="deep"/> is
    /// set, every blob that version references. Other cached versions are not touched.</summary>
    public async Task<SS14ContentVerification> VerifyVersionAsync(
        long versionId,
        bool deep,
        CancellationToken ct = default)
    {
        await InitializeAsync(ct).ConfigureAwait(false);
        var problems = new List<string>();
        await using var connection = await OpenAsync(ct).ConfigureAwait(false);
        using (var check = connection.CreateCommand())
        {
            check.CommandText = "PRAGMA integrity_check";
            var result = Convert.ToString(await check.ExecuteScalarAsync(ct).ConfigureAwait(false));
            if (!string.Equals(result, "ok", StringComparison.OrdinalIgnoreCase))
                problems.Add("SQLite integrity_check: " + result);
        }

        var missing = 0;
        var files = 0;
        using (var count = connection.CreateCommand())
        {
            count.CommandText = """
                SELECT COUNT(*) FROM ContentManifest
                WHERE VersionId=@Id
                """;
            count.Parameters.AddWithValue("@Id", versionId);
            files = Convert.ToInt32(await count.ExecuteScalarAsync(ct).ConfigureAwait(false));
            using var missingCommand = connection.CreateCommand();
            missingCommand.CommandText = """
                SELECT COUNT(*) FROM ContentManifest cm
                LEFT JOIN Content c ON c.Id = cm.ContentId
                WHERE cm.VersionId=@Id AND c.Id IS NULL
                """;
            missingCommand.Parameters.AddWithValue("@Id", versionId);
            missing = Convert.ToInt32(
                await missingCommand.ExecuteScalarAsync(ct).ConfigureAwait(false));
            if (missing > 0)
                problems.Add($"{missing} manifest rows in version {versionId} reference missing blobs.");
            if (!deep)
            {
                return new SS14ContentVerification(
                    problems.Count == 0, 1, files, missing, 0, problems);
            }
        }

        var corrupt = 0;
        using (var command = connection.CreateCommand())
        {
            command.CommandText = """
                SELECT DISTINCT c.Id, c.Hash, c.Size, c.Data FROM Content c
                JOIN ContentManifest cm ON cm.ContentId = c.Id
                WHERE cm.VersionId=@Id
                """;
            command.Parameters.AddWithValue("@Id", versionId);
            await using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                ct.ThrowIfCancellationRequested();
                var id = reader.GetInt64(0);
                var hash = reader.GetFieldValue<byte[]>(1);
                var size = reader.GetInt64(2);
                var data = reader.GetFieldValue<byte[]>(3);
                if (!SS14ContentManifests.Blake2b256(data).AsSpan().SequenceEqual(hash)
                    || size != data.LongLength)
                {
                    corrupt++;
                    problems.Add($"Version {versionId} blob {id} does not match its manifest hash.");
                }
            }
        }
        return new SS14ContentVerification(
            problems.Count == 0, 1, files, missing, corrupt, problems);
    }

    /// <summary>Deletes old versions, preserving running sessions and the newest
    /// <paramref name="keep"/>. Orphaned blobs are then removed.</summary>
    public async Task<SS14ContentCleanup> CleanAsync(
        int keep,
        CancellationToken ct = default)
    {
        if (keep < 0)
            throw new SS14Exception("ss14.clean-keep", "--keep cannot be negative.");
        await InitializeAsync(ct).ConfigureAwait(false);
        await PruneRunningClientsAsync(ct).ConfigureAwait(false);
        await using var connection = await OpenAsync(ct).ConfigureAwait(false);
        var protectedVersions = new HashSet<long>();
        using (var running = connection.CreateCommand())
        {
            running.CommandText = "SELECT DISTINCT UsedVersion FROM RunningClient";
            await using var reader = await running.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
                protectedVersions.Add(reader.GetInt64(0));
        }

        var versions = new List<long>();
        using (var command = connection.CreateCommand())
        {
            command.CommandText = "SELECT Id FROM ContentVersion ORDER BY LastUsed DESC";
            await using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
                versions.Add(reader.GetInt64(0));
        }

        var keepIds = new HashSet<long>(protectedVersions);
        var kept = 0;
        foreach (var id in versions)
        {
            if (kept < keep)
            {
                keepIds.Add(id);
                kept++;
            }
        }
        var remove = versions.Where(id => !keepIds.Contains(id)).ToArray();
        long before = await DatabaseBytesAsync(ct).ConfigureAwait(false);
        if (remove.Length > 0)
        {
            using var transaction = connection.BeginTransaction();
            foreach (var id in remove)
            {
                using var delete = connection.CreateCommand();
                delete.Transaction = transaction;
                delete.CommandText = "DELETE FROM ContentManifest WHERE VersionId=@Id; DELETE FROM ContentEngineDependency WHERE VersionId=@Id; DELETE FROM ContentVersion WHERE Id=@Id;";
                delete.Parameters.AddWithValue("@Id", id);
                await delete.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            }
            using (var orphans = connection.CreateCommand())
            {
                orphans.Transaction = transaction;
                orphans.CommandText = """
                    DELETE FROM Content WHERE Id NOT IN
                        (SELECT DISTINCT ContentId FROM ContentManifest)
                    """;
                await orphans.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            }
            transaction.Commit();
        }
        else
        {
            using var orphans = connection.CreateCommand();
            orphans.CommandText = """
                DELETE FROM Content WHERE Id NOT IN
                    (SELECT DISTINCT ContentId FROM ContentManifest)
                """;
            await orphans.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }
        using (var vacuum = connection.CreateCommand())
        {
            vacuum.CommandText = "VACUUM";
            await vacuum.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }
        long after = await DatabaseBytesAsync(ct).ConfigureAwait(false);
        return new SS14ContentCleanup(
            remove.Length,
            0,
            Math.Max(0, before - after),
            [.. protectedVersions.Order()]);
    }

    /// <summary>Collects disk usage without mutating anything.</summary>
    public async Task<SS14StorageReport> StorageAsync(
        string enginesRoot,
        string modulesRoot,
        string cacheRoot,
        CancellationToken ct = default)
    {
        await InitializeAsync(ct).ConfigureAwait(false);
        var database = DatabaseBytesAsync(ct);
        var engineBytes = Task.Run(() => DirectoryBytes(enginesRoot), ct);
        var moduleBytes = Task.Run(() => DirectoryBytes(modulesRoot), ct);
        var cacheBytes = Task.Run(() => DirectoryBytes(cacheRoot), ct);
        var versions = ListVersionsAsync(ct);
        await Task.WhenAll(database, engineBytes, moduleBytes, cacheBytes, versions)
            .ConfigureAwait(false);
        var blobCount = 0;
        await using (var connection = await OpenAsync(ct).ConfigureAwait(false))
        {
            using var command = connection.CreateCommand();
            command.CommandText = "SELECT COUNT(*) FROM Content";
            blobCount = Convert.ToInt32(await command.ExecuteScalarAsync(ct).ConfigureAwait(false));
        }
        return new SS14StorageReport(
            await database.ConfigureAwait(false),
            await engineBytes.ConfigureAwait(false),
            await moduleBytes.ConfigureAwait(false),
            await cacheBytes.ConfigureAwait(false),
            Directory.Exists(enginesRoot)
                ? Directory.EnumerateFiles(enginesRoot, "*.json").Count()
                : 0,
            (await versions.ConfigureAwait(false)).Count,
            blobCount);
    }

    private async Task<SS14ContentInstall> InstallManifestAsync(
        SS14ServerBuild build,
        string engineVersion,
        IProgress<SS14Progress>? progress,
        CancellationToken ct)
    {
        var (manifest, raw) = await FetchManifestAsync(build, progress, ct).ConfigureAwait(false);
        if (!string.IsNullOrWhiteSpace(build.ManifestHash)
            && !string.Equals(
                manifest.HashHex, build.ManifestHash.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            throw new SS14Exception(
                "ss14.content-manifest-hash",
                "The content manifest does not match the server's declared hash.");
        }

        await using var connection = await OpenAsync(ct).ConfigureAwait(false);
        var existing = await ReadVersionByHashAsync(connection, manifest.Hash, ct)
            .ConfigureAwait(false);
        if (existing is not null)
        {
            await TouchAsync(existing.Id, ct).ConfigureAwait(false);
            return new SS14ContentInstall(existing, false);
        }

        // Fetch the manifest body again only if the content version appears after the first read;
        // the bytes are already in memory here, so the retry is a no-op for this process.
        _ = raw;
        await using var transaction = connection.BeginTransaction();
        var ids = await ResolveContentIdsAsync(connection, transaction, manifest, ct)
            .ConfigureAwait(false);
        var missing = manifest.Entries
            .Select((entry, index) => (entry, index))
            .Where(pair => !ids.ContainsKey(pair.entry.Hex))
            .ToArray();
        if (missing.Length > 0)
        {
            await DownloadMissingAsync(
                connection, transaction, build, manifest, ids, missing, progress, ct)
                .ConfigureAwait(false);
        }

        var versionId = await InsertVersionAsync(
            connection,
            transaction,
            manifest.Hash,
            build.ForkId ?? "unknown",
            build.Version ?? manifest.HashHex,
            null,
            ct).ConfigureAwait(false);
        foreach (var entry in manifest.Entries)
        {
            using var insert = connection.CreateCommand();
            insert.Transaction = transaction;
            insert.CommandText = """
                INSERT OR REPLACE INTO ContentManifest (VersionId, Path, ContentId)
                VALUES (@Version, @Path, @Content)
                """;
            insert.Parameters.AddWithValue("@Version", versionId);
            insert.Parameters.AddWithValue("@Path", entry.Path);
            insert.Parameters.AddWithValue("@Content", ids[entry.Hex]);
            await insert.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }
        var modules = await ReadManifestModulesAsync(
            connection, transaction, versionId, ct).ConfigureAwait(false);
        await SetEngineDependencyAsync(
            connection, versionId, engineVersion, modules, transaction, ct).ConfigureAwait(false);
        transaction.Commit();
        var version = await ReadVersionAsync(connection, versionId, ct).ConfigureAwait(false)
            ?? throw new SS14Exception("ss14.content-missing", "The content version disappeared.");
        return new SS14ContentInstall(version, true);
    }

    private async Task<(SS14ContentManifest Manifest, byte[] Raw)> FetchManifestAsync(
        SS14ServerBuild build,
        IProgress<SS14Progress>? progress,
        CancellationToken ct)
    {
        if (!Uri.TryCreate(build.ManifestUrl, UriKind.Absolute, out var uri))
            throw new SS14Exception("ss14.manifest-url", "The content manifest URL is invalid.");
        progress?.Report(new SS14Progress("manifest", "fetching content manifest"));
        var bytes = await GetBytesAsync(uri, build.ManifestUrl!, MaxManifestBytes, ct)
            .ConfigureAwait(false);
        var manifest = SS14ContentManifests.Parse(bytes);
        if (!string.IsNullOrWhiteSpace(build.ManifestHash)
            && !string.Equals(
                manifest.HashHex,
                build.ManifestHash.Trim(),
                StringComparison.OrdinalIgnoreCase))
        {
            throw new SS14Exception(
                "ss14.content-manifest-hash",
                "The content manifest does not match the server's declared Blake2b hash.");
        }
        return (manifest, bytes);
    }

    private async Task<Dictionary<string, long>> ResolveContentIdsAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        SS14ContentManifest manifest,
        CancellationToken ct)
    {
        var ids = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (var hash in manifest.Entries.Select(entry => entry.Hex).Distinct(StringComparer.Ordinal))
        {
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "SELECT Id FROM Content WHERE Hash=@Hash";
            command.Parameters.AddWithValue("@Hash", Convert.FromHexString(hash));
            var value = await command.ExecuteScalarAsync(ct).ConfigureAwait(false);
            if (value is long id)
                ids[hash] = id;
        }
        return ids;
    }

    private async Task DownloadMissingAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        SS14ServerBuild build,
        SS14ContentManifest manifest,
        Dictionary<string, long> ids,
        IReadOnlyList<(SS14ContentEntry Entry, int Index)> missing,
        IProgress<SS14Progress>? progress,
        CancellationToken ct)
    {
        if (!Uri.TryCreate(build.ManifestDownloadUrl, UriKind.Absolute, out var uri))
            throw new SS14Exception("ss14.manifest-download-url", "The manifest download URL is invalid.");
        await CheckProtocolAsync(uri, ct).ConfigureAwait(false);

        var body = new byte[missing.Count * 4];
        for (var index = 0; index < missing.Count; index++)
            BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(index * 4, 4), missing[index].Index);

        using var request = new HttpRequestMessage(HttpMethod.Post, uri);
        request.Headers.Add("X-Robust-Download-Protocol", ManifestProtocol.ToString(
            System.Globalization.CultureInfo.InvariantCulture));
        request.Headers.TryAddWithoutValidation("Accept-Encoding", "identity");
        request.Content = new ByteArrayContent(body);
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        using var response = await _http.SendAsync(
            request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        var total = ReadTotalSize(response);
        Stream stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        if (response.Content.Headers.ContentEncoding.Contains("zstd"))
        {
            var decompressor = new Decompressor();
            stream = new DecompressionStream(stream, decompressor);
        }
        await using var owned = stream;
        var flagsBytes = await ReadExactAsync(stream, 4, ct).ConfigureAwait(false);
        var flags = BinaryPrimitives.ReadInt32LittleEndian(flagsBytes);
        var preCompressed = (flags & 1) != 0;
        var staging = Path.Combine(Root, "cache", "content-staging");
        var sink = new SS14ContentBlobSink(connection, transaction, staging);
        long bytesDone = 0;
        for (var index = 0; index < missing.Count; index++)
        {
            ct.ThrowIfCancellationRequested();
            var header = await ReadExactAsync(stream, preCompressed ? 8 : 4, ct)
                .ConfigureAwait(false);
            var length = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(0, 4));
            if (length < 0)
                throw Corrupt();
            if (length > MaxContentBlobBytes)
            {
                throw new SS14Exception(
                    "ss14.content-too-large",
                    $"The content blob for '{missing[index].Entry.Path}' declares {length} bytes, "
                    + $"above the {MaxContentBlobBytes} byte limit.");
            }
            var compressedLength = preCompressed
                ? BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(4, 4))
                : 0;
            if (compressedLength < 0)
                throw Corrupt();
            if (preCompressed && compressedLength > MaxContentBlobBytes)
            {
                throw new SS14Exception(
                    "ss14.content-too-large",
                    $"The compressed content blob for '{missing[index].Entry.Path}' declares "
                    + $"{compressedLength} bytes, above the {MaxContentBlobBytes} byte limit.");
            }
            var entry = missing[index].Entry;
            var spec = new ContentBlobSpec(
                ContentHashAlgorithms.Blake2b256,
                entry.Hex.ToLowerInvariant(),
                ExpectedBytes: length,
                MaxBytes: MaxContentBlobBytes);
            if (await sink.ContainsAsync(spec, ct).ConfigureAwait(false))
            {
                await DrainFrameAsync(
                    stream,
                    preCompressed && compressedLength > 0 ? compressedLength : length,
                    ct).ConfigureAwait(false);
                await ContentBlobTransfer.CopyAsync(
                    Stream.Null, spec, sink, progress: null, ct: ct).ConfigureAwait(false);
            }
            else
            {
                if (preCompressed && compressedLength > 0)
                {
                    var compressed = await ReadExactAsync(stream, compressedLength, ct)
                        .ConfigureAwait(false);
                    await using var compressedStream = new MemoryStream(compressed, writable: false);
                    using var decompressor = new Decompressor();
                    await using var payload = new DecompressionStream(compressedStream, decompressor);
                    await CopyBlobAsync(payload, spec, sink, ct).ConfigureAwait(false);
                }
                else
                {
                    await using var payload = new BoundedReadStream(stream, length);
                    await CopyBlobAsync(payload, spec, sink, ct).ConfigureAwait(false);
                }
            }
            var contentId = await sink.ResolveIdAsync(spec, ct).ConfigureAwait(false);
            ids[entry.Hex] = contentId;
            bytesDone += length;
            progress?.Report(new SS14Progress(
                "content", $"content {index + 1}/{missing.Count}", bytesDone, total));
        }
    }

    private static async Task CopyBlobAsync(
        Stream source,
        ContentBlobSpec spec,
        IContentBlobSink sink,
        CancellationToken ct)
    {
        try
        {
            await ContentBlobTransfer.CopyAsync(
                source, spec, sink, progress: null, ct: ct).ConfigureAwait(false);
        }
        catch (ContentException exception)
        {
            throw exception.Code == "content.too-large"
                ? new SS14Exception("ss14.content-too-large", exception.Message, exception)
                : new SS14Exception("ss14.content-protocol", exception.Message, exception);
        }
    }

    private static async Task DrainFrameAsync(Stream stream, int length, CancellationToken ct)
    {
        var buffer = new byte[64 * 1024];
        var remaining = length;
        while (remaining > 0)
        {
            var read = await stream.ReadAsync(
                buffer.AsMemory(0, Math.Min(buffer.Length, remaining)), ct).ConfigureAwait(false);
            if (read == 0)
                throw Corrupt();
            remaining -= read;
        }
    }

    private sealed class BoundedReadStream(Stream inner, int remaining) : Stream
    {
        private int _remaining = remaining;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            if (_remaining == 0)
                return 0;
            var read = inner.Read(buffer, offset, Math.Min(count, _remaining));
            _remaining -= read;
            return read;
        }

        public override async ValueTask<int> ReadAsync(
            Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (_remaining == 0)
                return 0;
            var read = await inner.ReadAsync(
                buffer[..Math.Min(buffer.Length, _remaining)], cancellationToken)
                .ConfigureAwait(false);
            _remaining -= read;
            return read;
        }

        public override Task<int> ReadAsync(
            byte[] buffer,
            int offset,
            int count,
            CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) =>
            throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) =>
            throw new NotSupportedException();
    }

    private async Task<SS14ContentInstall> InstallZipAsync(
        SS14ServerBuild build,
        string engineVersion,
        IProgress<SS14Progress>? progress,
        CancellationToken ct)
    {
        var temp = Path.Combine(Root, "client-" + Guid.NewGuid().ToString("n") + ".zip");
        try
        {
            if (!Uri.TryCreate(build.DownloadUrl, UriKind.Absolute, out var uri))
                throw new SS14Exception("ss14.content-url", "The client archive URL is invalid.");
            await DownloadFileAsync(uri, temp, progress, ct).ConfigureAwait(false);
            if (!await SS14Signatures.Sha256MatchesAsync(temp, build.Hash, ct).ConfigureAwait(false))
            {
                throw new SS14Exception(
                    "ss14.content-zip-hash",
                    "The client archive does not match the server's declared SHA-256.");
            }
            var zipHashBytes = Convert.FromHexString(
                await ContentHashes.ComputeAsync(
                    temp, ContentHashAlgorithms.Sha256, ct).ConfigureAwait(false));
            var existing = await FindByZipAsync(zipHashBytes, ct).ConfigureAwait(false);
            if (existing is not null)
            {
                await TouchAsync(existing.Id, ct).ConfigureAwait(false);
                return new SS14ContentInstall(existing, false);
            }
            return await IngestZipAsync(
                temp,
                zipHashBytes,
                build.ForkId ?? "unknown",
                build.Version ?? Convert.ToHexString(zipHashBytes),
                engineVersion,
                null,
                progress,
                ct).ConfigureAwait(false);
        }
        finally
        {
            TryDelete(temp);
        }
    }

    private async Task<SS14ContentInstall> IngestZipAsync(
        string path,
        byte[] zipHash,
        string forkId,
        string forkVersion,
        string engineVersion,
        IReadOnlyList<string>? knownModules,
        IProgress<SS14Progress>? progress,
        CancellationToken ct)
    {
        using var archive = ZipFile.OpenRead(path);
        var modules = knownModules ?? SS14ContentManifests.ReadModules(archive);
        await using var connection = await OpenAsync(ct).ConfigureAwait(false);
        await using var transaction = connection.BeginTransaction();
        var entries = await ReadEntriesByZipAsync(connection, transaction, zipHash, ct)
            .ConfigureAwait(false);
        long versionId;
        if (entries.Count > 0)
        {
            versionId = await ReadVersionIdByZipAsync(connection, transaction, zipHash, ct)
                .ConfigureAwait(false);
        }
        else
        {
            using (var insert = connection.CreateCommand())
            {
                insert.Transaction = transaction;
                insert.CommandText = """
                    INSERT INTO ContentVersion (Hash, ForkId, ForkVersion, LastUsed, ZipHash)
                    VALUES (zeroblob(32), @Fork, @Version, @Now, @Zip)
                    RETURNING Id
                    """;
                insert.Parameters.AddWithValue("@Fork", forkId);
                insert.Parameters.AddWithValue("@Version", forkVersion);
                insert.Parameters.AddWithValue("@Now", DateTimeOffset.UtcNow.ToString("O"));
                insert.Parameters.AddWithValue("@Zip", zipHash);
                versionId = (long)(await insert.ExecuteScalarAsync(ct).ConfigureAwait(false) ?? 0L);
            }
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var count = archive.Entries.Count(entry => entry.Name.Length > 0);
            var index = 0;
            foreach (var entry in archive.Entries)
            {
                ct.ThrowIfCancellationRequested();
                if (entry.Name.Length == 0)
                    continue;
                if (!SS14ContentManifests.SafePath(entry.FullName) || !seen.Add(entry.FullName))
                    throw Corrupt();
                byte[] data;
                await using (var input = entry.Open())
                {
                    data = await ReadAllAsync(input, ct).ConfigureAwait(false);
                }
                var hash = SS14ContentManifests.Blake2b256(data);
                var contentId = await InsertBlobAsync(
                    connection, transaction, hash, data, ct).ConfigureAwait(false);
                using var manifest = connection.CreateCommand();
                manifest.Transaction = transaction;
                manifest.CommandText = """
                    INSERT OR REPLACE INTO ContentManifest (VersionId, Path, ContentId)
                    VALUES (@Version, @Path, @Content)
                    """;
                manifest.Parameters.AddWithValue("@Version", versionId);
                manifest.Parameters.AddWithValue("@Path", entry.FullName);
                manifest.Parameters.AddWithValue("@Content", contentId);
                await manifest.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
                index++;
                progress?.Report(new SS14Progress(
                    "content", $"content {index}/{count}", index, count));
            }
        }
        var generated = SS14ContentManifests.Generate(entries.Count > 0
            ? entries
            : await ReadEntriesAsync(connection, versionId, transaction, ct).ConfigureAwait(false));
        using (var update = connection.CreateCommand())
        {
            update.Transaction = transaction;
            update.CommandText = "UPDATE ContentVersion SET Hash=@Hash, LastUsed=@Now WHERE Id=@Id";
            update.Parameters.AddWithValue("@Hash", generated.Hash);
            update.Parameters.AddWithValue("@Now", DateTimeOffset.UtcNow.ToString("O"));
            update.Parameters.AddWithValue("@Id", versionId);
            await update.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }
        await SetEngineDependencyAsync(
            connection, versionId, engineVersion, modules, transaction, ct).ConfigureAwait(false);
        transaction.Commit();
        var version = await ReadVersionAsync(connection, versionId, ct).ConfigureAwait(false)
            ?? throw new SS14Exception("ss14.content-missing", "The content version disappeared.");
        return new SS14ContentInstall(version, true);
    }

    private async Task<SS14ContentVersion?> ReadVersionByHashAsync(
        SqliteConnection connection, byte[] hash, CancellationToken ct)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT Id FROM ContentVersion WHERE Hash=@Hash ORDER BY LastUsed DESC LIMIT 1";
        command.Parameters.AddWithValue("@Hash", hash);
        var id = await command.ExecuteScalarAsync(ct).ConfigureAwait(false);
        return id is long value
            ? await ReadVersionAsync(connection, value, ct).ConfigureAwait(false)
            : null;
    }

    private async Task<SS14ContentVersion?> FindByZipAsync(
        byte[] zipHash, CancellationToken ct)
    {
        await using var connection = await OpenAsync(ct).ConfigureAwait(false);
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT Id FROM ContentVersion WHERE ZipHash=@Zip ORDER BY LastUsed DESC LIMIT 1";
        command.Parameters.AddWithValue("@Zip", zipHash);
        var id = await command.ExecuteScalarAsync(ct).ConfigureAwait(false);
        return id is long value
            ? await ReadVersionAsync(connection, value, ct).ConfigureAwait(false)
            : null;
    }

    private async Task<long> ReadVersionIdByZipAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        byte[] zipHash,
        CancellationToken ct)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT Id FROM ContentVersion WHERE ZipHash=@Zip ORDER BY LastUsed DESC LIMIT 1";
        command.Parameters.AddWithValue("@Zip", zipHash);
        return Convert.ToInt64(await command.ExecuteScalarAsync(ct).ConfigureAwait(false));
    }

    private async Task<long> InsertVersionAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        byte[] hash,
        string forkId,
        string forkVersion,
        byte[]? zipHash,
        CancellationToken ct)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO ContentVersion (Hash, ForkId, ForkVersion, LastUsed, ZipHash)
            VALUES (@Hash, @Fork, @Version, @Now, @Zip)
            RETURNING Id
            """;
        command.Parameters.AddWithValue("@Hash", hash);
        command.Parameters.AddWithValue("@Fork", forkId);
        command.Parameters.AddWithValue("@Version", forkVersion);
        command.Parameters.AddWithValue("@Now", DateTimeOffset.UtcNow.ToString("O"));
        command.Parameters.AddWithValue("@Zip", (object?)zipHash ?? DBNull.Value);
        return (long)(await command.ExecuteScalarAsync(ct).ConfigureAwait(false) ?? 0L);
    }

    internal static async Task<long> InsertBlobAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        byte[] hash,
        byte[] data,
        CancellationToken ct)
    {
        using (var find = connection.CreateCommand())
        {
            find.Transaction = transaction;
            find.CommandText = "SELECT Id FROM Content WHERE Hash=@Hash";
            find.Parameters.AddWithValue("@Hash", hash);
            var existing = await find.ExecuteScalarAsync(ct).ConfigureAwait(false);
            if (existing is long id)
                return id;
        }
        using var insert = connection.CreateCommand();
        insert.Transaction = transaction;
        insert.CommandText = """
            INSERT INTO Content (Hash, Size, Compression, Data)
            VALUES (@Hash, @Size, @Compression, @Data)
            RETURNING Id
            """;
        insert.Parameters.AddWithValue("@Hash", hash);
        insert.Parameters.AddWithValue("@Size", data.Length);
        insert.Parameters.AddWithValue("@Compression", ContentNone);
        insert.Parameters.AddWithValue("@Data", data);
        return (long)(await insert.ExecuteScalarAsync(ct).ConfigureAwait(false) ?? 0L);
    }

    private static async Task SetEngineDependencyAsync(
        SqliteConnection connection,
        long versionId,
        string engineVersion,
        IReadOnlyList<string> modules,
        SqliteTransaction? transaction,
        CancellationToken ct)
    {
        using var delete = connection.CreateCommand();
        delete.Transaction = transaction;
        delete.CommandText = "DELETE FROM ContentEngineDependency WHERE VersionId=@Id";
        delete.Parameters.AddWithValue("@Id", versionId);
        await delete.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        foreach (var name in new[] { "Robust" }.Concat(modules).Distinct(StringComparer.Ordinal))
        {
            using var insert = connection.CreateCommand();
            insert.Transaction = transaction;
            insert.CommandText = """
                INSERT OR REPLACE INTO ContentEngineDependency
                    (VersionId, ModuleName, ModuleVersion)
                VALUES (@Version, @Name, @ModuleVersion)
                """;
            insert.Parameters.AddWithValue("@Version", versionId);
            insert.Parameters.AddWithValue("@Name", name);
            insert.Parameters.AddWithValue(
                "@ModuleVersion", name == "Robust" ? engineVersion : "pending");
            await insert.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }
    }

    private async Task SetEngineDependencyAsync(
        SqliteConnection connection,
        long versionId,
        string engineVersion,
        IReadOnlyList<string> modules,
        CancellationToken ct)
    {
        await SetEngineDependencyAsync(connection, versionId, engineVersion, modules, null, ct)
            .ConfigureAwait(false);
    }

    private static async Task<IReadOnlyList<string>> ReadManifestModulesAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        long versionId,
        CancellationToken ct)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT c.Data FROM ContentManifest cm
            JOIN Content c ON c.Id = cm.ContentId
            WHERE cm.VersionId=@Id AND cm.Path IN ('manifest.yml', 'manifest.yaml')
            LIMIT 1
            """;
        command.Parameters.AddWithValue("@Id", versionId);
        var value = await command.ExecuteScalarAsync(ct).ConfigureAwait(false);
        if (value is not byte[] bytes)
            return [];
        return SS14ContentManifests.ParseModules(Encoding.UTF8.GetString(bytes));
    }

    private static async Task<List<SS14ContentEntry>> ReadEntriesAsync(
        SqliteConnection connection, long versionId, CancellationToken ct) =>
        await ReadEntriesAsync(connection, versionId, null, ct).ConfigureAwait(false);

    private static async Task<List<SS14ContentEntry>> ReadEntriesAsync(
        SqliteConnection connection,
        long versionId,
        SqliteTransaction? transaction,
        CancellationToken ct)
    {
        var entries = new List<SS14ContentEntry>();
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT cm.Path, c.Hash FROM ContentManifest cm
            JOIN Content c ON c.Id = cm.ContentId
            WHERE cm.VersionId=@Id ORDER BY cm.Path
            """;
        command.Parameters.AddWithValue("@Id", versionId);
        await using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            entries.Add(new SS14ContentEntry(
                reader.GetString(0),
                reader.GetFieldValue<byte[]>(1)));
        }
        return entries;
    }

    private static async Task<List<SS14ContentEntry>> ReadEntriesByZipAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        byte[] zipHash,
        CancellationToken ct)
    {
        using var find = connection.CreateCommand();
        find.Transaction = transaction;
        find.CommandText = "SELECT Id FROM ContentVersion WHERE ZipHash=@Zip";
        find.Parameters.AddWithValue("@Zip", zipHash);
        var id = await find.ExecuteScalarAsync(ct).ConfigureAwait(false);
        return id is long version
            ? await ReadEntriesAsync(connection, version, transaction, ct).ConfigureAwait(false)
            : [];
    }

    private static async Task<SS14ContentVersion?> ReadVersionAsync(
        SqliteConnection connection, long id, CancellationToken ct)
    {
        string forkId;
        string forkVersion;
        byte[] hash;
        string lastUsed;
        using (var command = connection.CreateCommand())
        {
            command.CommandText = """
                SELECT ForkId, ForkVersion, Hash, LastUsed FROM ContentVersion WHERE Id=@Id
                """;
            command.Parameters.AddWithValue("@Id", id);
            await using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
            if (!await reader.ReadAsync(ct).ConfigureAwait(false))
                return null;
            forkId = reader.GetString(0);
            forkVersion = reader.GetString(1);
            hash = reader.GetFieldValue<byte[]>(2);
            lastUsed = reader.GetString(3);
        }
        var engine = string.Empty;
        using (var command = connection.CreateCommand())
        {
            command.CommandText = """
                SELECT ModuleVersion FROM ContentEngineDependency
                WHERE VersionId=@Id AND ModuleName='Robust'
                """;
            command.Parameters.AddWithValue("@Id", id);
            engine = Convert.ToString(await command.ExecuteScalarAsync(ct).ConfigureAwait(false))
                ?? string.Empty;
        }
        int files;
        long bytes;
        using (var command = connection.CreateCommand())
        {
            command.CommandText = """
                SELECT COUNT(*), COALESCE(SUM(c.Size), 0)
                FROM ContentManifest cm JOIN Content c ON c.Id = cm.ContentId
                WHERE cm.VersionId=@Id
                """;
            command.Parameters.AddWithValue("@Id", id);
            await using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
            await reader.ReadAsync(ct).ConfigureAwait(false);
            files = reader.GetInt32(0);
            bytes = reader.GetInt64(1);
        }
        var inUse = false;
        using (var command = connection.CreateCommand())
        {
            command.CommandText = "SELECT COUNT(*) FROM RunningClient WHERE UsedVersion=@Id";
            command.Parameters.AddWithValue("@Id", id);
            inUse = Convert.ToInt32(await command.ExecuteScalarAsync(ct).ConfigureAwait(false)) > 0;
        }
        return new SS14ContentVersion(
            id,
            forkId,
            forkVersion,
            Convert.ToHexString(hash),
            string.IsNullOrWhiteSpace(engine) ? null : engine,
            DateTimeOffset.TryParse(lastUsed, out var parsed) ? parsed : DateTimeOffset.MinValue,
            files,
            bytes)
        {
            InUse = inUse,
        };
    }

    private async Task TouchAsync(long id, CancellationToken ct)
    {
        await using var connection = await OpenAsync(ct).ConfigureAwait(false);
        using var command = connection.CreateCommand();
        command.CommandText = "UPDATE ContentVersion SET LastUsed=@Now WHERE Id=@Id";
        command.Parameters.AddWithValue("@Now", DateTimeOffset.UtcNow.ToString("O"));
        command.Parameters.AddWithValue("@Id", id);
        await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private async Task CheckProtocolAsync(Uri uri, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Options, uri);
        using var response = await _http.SendAsync(request, ct).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
            return;
        var min = ReadProtocolHeader(response, "X-Robust-Download-Min-Protocol");
        var max = ReadProtocolHeader(response, "X-Robust-Download-Max-Protocol");
        if (min is null || max is null)
            return;
        if (ManifestProtocol < min || ManifestProtocol > max)
        {
            throw new SS14Exception(
                "ss14.manifest-protocol",
                $"The content download server speaks protocol {min}-{max}; this launcher speaks "
                + $"{ManifestProtocol}.");
        }
    }

    private static int? ReadProtocolHeader(HttpResponseMessage response, string name) =>
        response.Headers.TryGetValues(name, out var values)
        && int.TryParse(values.FirstOrDefault(), out var value)
            ? value
            : null;

    private static long? ReadTotalSize(HttpResponseMessage response) =>
        response.Headers.TryGetValues(ManifestTotalHeader, out var values)
        && long.TryParse(values.FirstOrDefault(), out var value)
            ? value
            : null;

    private async Task<byte[]> GetBytesAsync(Uri uri, string display, int limit, CancellationToken ct)
    {
        if (uri.IsFile)
        {
            if (!_options.AllowLocalSources)
                throw new SS14Exception(
                    "ss14.local-source",
                    $"Content source '{display}' uses a local file, which a remote server may not do.");
            var bytes = await File.ReadAllBytesAsync(uri.LocalPath, ct).ConfigureAwait(false);
            return bytes.Length > limit
                ? throw new SS14Exception("ss14.manifest-too-large", "The content manifest is too large.")
                : bytes;
        }
        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        request.Headers.TryAddWithoutValidation("Accept-Encoding", "identity");
        using var response = await _http.SendAsync(
            request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        Stream stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        if (response.Content.Headers.ContentEncoding.Contains("zstd"))
            stream = new DecompressionStream(stream, new Decompressor());
        await using var owned = stream;
        return await ReadAllAsync(stream, ct, limit).ConfigureAwait(false);
    }

    private async Task DownloadFileAsync(
        Uri uri,
        string destination,
        IProgress<SS14Progress>? progress,
        CancellationToken ct)
    {
        if (uri.IsFile)
        {
            if (!_options.AllowLocalSources)
                throw new SS14Exception(
                    "ss14.local-source",
                    "The client archive uses a local file, which a remote server may not do.");
            File.Copy(uri.LocalPath, destination, overwrite: true);
            return;
        }
        using var response = await _http.GetAsync(
            uri, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        var total = response.Content.Headers.ContentLength;
        await using var input = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        await using var output = new FileStream(
            destination, FileMode.Create, FileAccess.Write, FileShare.None, 96 * 1024,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        var buffer = new byte[96 * 1024];
        long done = 0;
        while (true)
        {
            var read = await input.ReadAsync(buffer, ct).ConfigureAwait(false);
            if (read == 0)
                break;
            await output.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
            done += read;
            progress?.Report(new SS14Progress("download", "client archive", done, total));
        }
    }

    private async Task<SqliteConnection> OpenAsync(CancellationToken ct)
    {
        var connection = new SqliteConnection(
            $"Data Source={DatabasePath};Mode=ReadWriteCreate;Cache=Private;Pooling=False");
        await connection.OpenAsync(ct).ConfigureAwait(false);
        using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA journal_mode=WAL; PRAGMA busy_timeout=10000; PRAGMA synchronous=NORMAL;";
        await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        return connection;
    }

    private async Task<long> DatabaseBytesAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return File.Exists(DatabasePath) ? new FileInfo(DatabasePath).Length : 0;
    }

    private static long DirectoryBytes(string path)
    {
        if (!Directory.Exists(path))
            return 0;
        long total = 0;
        try
        {
            foreach (var file in Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories))
            {
                try
                {
                    total += new FileInfo(file).Length;
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                }
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }
        return total;
    }

    private static async Task<byte[]> ReadAllAsync(
        Stream stream, CancellationToken ct, int limit = int.MaxValue)
    {
        using var memory = new MemoryStream();
        var buffer = new byte[64 * 1024];
        while (true)
        {
            var read = await stream.ReadAsync(buffer, ct).ConfigureAwait(false);
            if (read == 0)
                break;
            if (memory.Length + read > limit)
                throw new SS14Exception("ss14.content-too-large", "The downloaded content is too large.");
            memory.Write(buffer, 0, read);
        }
        return memory.ToArray();
    }

    private static async Task<byte[]> ReadExactAsync(
        Stream stream, int length, CancellationToken ct)
    {
        if (length < 0 || length > 128 * 1024 * 1024)
            throw Corrupt();
        var buffer = new byte[length];
        var offset = 0;
        while (offset < length)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(offset), ct).ConfigureAwait(false);
            if (read == 0)
                throw Corrupt();
            offset += read;
        }
        return buffer;
    }

    private static SS14Exception Corrupt() => new(
        "ss14.content-protocol",
        "The content download stream is truncated or malformed.");

    private static byte[]? TryHex(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;
        try
        {
            var bytes = Convert.FromHexString(value.Trim());
            return bytes.Length == 32 ? bytes : null;
        }
        catch (FormatException)
        {
            return null;
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }
    }
}
