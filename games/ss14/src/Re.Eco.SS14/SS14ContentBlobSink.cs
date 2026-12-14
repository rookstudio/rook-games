using Microsoft.Data.Sqlite;
using Re.GameKit;

namespace Re.Eco.SS14;

/// <summary>SQLite-backed <see cref="IContentBlobSink"/> over SS14's existing content database.
/// Staged bytes live in a temporary file under the module cache until commit; commit inserts the
/// blob row idempotently keyed by its Blake2b-256 hash, and discard deletes the staged file without
/// touching any published row. The schema is the upstream loader's and is unchanged.</summary>
internal sealed class SS14ContentBlobSink : IContentBlobSink
{
    private readonly SqliteConnection _connection;
    private readonly SqliteTransaction _transaction;
    private readonly string _stagingRoot;
    private readonly Dictionary<string, string> _staging = new(StringComparer.Ordinal);
    private readonly Dictionary<string, long> _ids = new(StringComparer.Ordinal);

    public SS14ContentBlobSink(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string stagingRoot)
    {
        _connection = connection ?? throw new ArgumentNullException(nameof(connection));
        _transaction = transaction ?? throw new ArgumentNullException(nameof(transaction));
        _stagingRoot = stagingRoot ?? throw new ArgumentNullException(nameof(stagingRoot));
    }

    public async Task<bool> ContainsAsync(ContentBlobSpec spec, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(spec);
        var key = Key(spec);
        if (_ids.ContainsKey(key))
            return true;
        using var command = _connection.CreateCommand();
        command.Transaction = _transaction;
        command.CommandText = "SELECT Id FROM Content WHERE Hash=@Hash";
        command.Parameters.AddWithValue("@Hash", Hash(key));
        var value = await command.ExecuteScalarAsync(ct).ConfigureAwait(false);
        if (value is not long id)
            return false;
        _ids[key] = id;
        return true;
    }

    public Task<Stream> OpenWriteAsync(ContentBlobSpec spec, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(spec);
        ct.ThrowIfCancellationRequested();
        var key = Key(spec);
        if (_staging.Remove(key, out var previous))
            TryDelete(previous);
        Directory.CreateDirectory(_stagingRoot);
        var path = Path.Combine(_stagingRoot, "blob-" + Guid.NewGuid().ToString("n") + ".tmp");
        var stream = new FileStream(
            path,
            FileMode.CreateNew,
            FileAccess.Write,
            FileShare.None,
            96 * 1024,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        _staging[key] = path;
        return Task.FromResult<Stream>(stream);
    }

    public async Task CommitAsync(ContentBlobSpec spec, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(spec);
        var key = Key(spec);
        if (!_staging.Remove(key, out var path))
        {
            // An already-present blob commits idempotently; no staged file is needed.
            if (await ContainsAsync(spec, ct).ConfigureAwait(false))
                return;
            throw new ContentException(
                "content.sink-unavailable",
                $"No staged bytes exist for content blob '{key}'.");
        }
        byte[] data;
        try
        {
            data = await File.ReadAllBytesAsync(path, ct).ConfigureAwait(false);
        }
        finally
        {
            TryDelete(path);
        }
        var id = await SS14ContentStore.InsertBlobAsync(
            _connection, _transaction, Hash(key), data, ct).ConfigureAwait(false);
        _ids[key] = id;
    }

    public Task DiscardAsync(ContentBlobSpec spec, CancellationToken ct = default)
    {
        if (spec is null)
            return Task.CompletedTask;
        var key = Key(spec);
        if (_staging.Remove(key, out var path))
            TryDelete(path);
        return Task.CompletedTask;
    }

    /// <summary>Returns the database id of one committed (or already present) blob.</summary>
    public async Task<long> ResolveIdAsync(ContentBlobSpec spec, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(spec);
        var key = Key(spec);
        if (_ids.TryGetValue(key, out var id))
            return id;
        using var command = _connection.CreateCommand();
        command.Transaction = _transaction;
        command.CommandText = "SELECT Id FROM Content WHERE Hash=@Hash";
        command.Parameters.AddWithValue("@Hash", Hash(key));
        var value = await command.ExecuteScalarAsync(ct).ConfigureAwait(false);
        if (value is long found)
        {
            _ids[key] = found;
            return found;
        }
        throw new SS14Exception(
            "ss14.content-missing",
            $"The content blob '{key}' is not stored after transfer.");
    }

    private static string Key(ContentBlobSpec spec) =>
        (spec.Checksum ?? string.Empty).Trim().ToLowerInvariant();

    private static byte[] Hash(string key) => Convert.FromHexString(key);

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
