using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.IO.Compression;
using Microsoft.Data.Sqlite;
using Robust.LoaderApi;
using ZstdSharp;

namespace Re.Eco.SS14;

/// <summary>A read-only <see cref="IFileApi"/> over the engine archive. The loader keeps assembly
/// bytes in memory only while they are being loaded; the archive itself stays open.</summary>
internal sealed class ZipFileApi(ZipArchive archive, string prefix = "") : IFileApi, IDisposable
{
    private readonly ZipArchive _archive = archive;

    public bool TryOpen(string path, [NotNullWhen(true)] out Stream? stream)
    {
        var entry = _archive.GetEntry(prefix + path);
        if (entry is null)
        {
            stream = null;
            return false;
        }
        stream = new MemoryStream();
        lock (_archive)
        {
            using var source = entry.Open();
            source.CopyTo(stream);
        }
        stream.Position = 0;
        return true;
    }

    public IEnumerable<string> AllFiles => prefix.Length == 0
        ? _archive.Entries.Where(entry => entry.Name.Length > 0).Select(entry => entry.FullName)
        : _archive.Entries
            .Where(entry => entry.Name.Length > 0
                && entry.FullName.StartsWith(prefix, StringComparison.Ordinal))
            .Select(entry => entry.FullName[prefix.Length..]);

    public void Dispose() => _archive.Dispose();
}

/// <summary>A read-only <see cref="IFileApi"/> over the launcher content database. It uses the
/// same schema the upstream loader reads and keeps a small connection pool so the engine can
/// open files from several threads without per-file SQLite handshakes.</summary>
internal sealed class ContentDbFileApi : IFileApi, IDisposable
{
    private readonly string _path;
    private readonly long _version;
    private readonly Dictionary<string, (long Id, int Size, int Compression)> _files =
        new(StringComparer.Ordinal);
    private readonly ConcurrentBag<SqliteConnection> _connections = [];
    private readonly SemaphoreSlim _limiter;
    private readonly int _poolSize;
    private bool _disposed;

    public ContentDbFileApi(string path, long version)
    {
        _path = path;
        _version = version;
        _poolSize = Math.Max(2, Environment.ProcessorCount);
        _limiter = new SemaphoreSlim(_poolSize, _poolSize);
        RegisterRunningClient(version);
        using var connection = Open(SqliteOpenMode.ReadOnly);
        LoadManifest(connection);
        for (var index = 0; index < _poolSize; index++)
            _connections.Add(Open(SqliteOpenMode.ReadOnly));
    }

    public bool TryOpen(string path, [NotNullWhen(true)] out Stream? stream)
    {
        stream = null;
        if (!_files.TryGetValue(path, out var file))
            return false;
        _limiter.Wait();
        SqliteConnection? connection = null;
        try
        {
            connection = _connections.TryTake(out var candidate)
                ? candidate
                : Open(SqliteOpenMode.ReadOnly);
            using var command = connection.CreateCommand();
            command.CommandText = "SELECT Data, Compression FROM Content WHERE Id=@Id";
            command.Parameters.AddWithValue("@Id", file.Id);
            using var reader = command.ExecuteReader();
            if (!reader.Read())
                return false;
            var data = reader.GetFieldValue<byte[]>(0);
            stream = reader.GetInt32(1) switch
            {
                0 => new MemoryStream(data, writable: false),
                1 => Inflate(data, file.Size),
                2 => Zstd(data),
                _ => throw new InvalidDataException("Unknown content compression scheme."),
            };
            return true;
        }
        finally
        {
            if (connection is not null)
                _connections.Add(connection);
            _limiter.Release();
        }
    }

    public IEnumerable<string> AllFiles => _files.Keys;

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        try
        {
            using var connection = Open(SqliteOpenMode.ReadWrite);
            using var command = connection.CreateCommand();
            command.CommandText = "DELETE FROM RunningClient WHERE ProcessId=@Pid";
            command.Parameters.AddWithValue("@Pid", Environment.ProcessId);
            command.ExecuteNonQuery();
        }
        catch (Exception exception) when (exception is SqliteException or InvalidOperationException)
        {
        }
        while (_connections.TryTake(out var connection))
            connection.Dispose();
        _limiter.Dispose();
    }

    private SqliteConnection Open(SqliteOpenMode mode)
    {
        var builder = new SqliteConnectionStringBuilder
        {
            DataSource = _path,
            Mode = mode,
            Pooling = false,
            Cache = SqliteCacheMode.Private,
        };
        var connection = new SqliteConnection(builder.ToString());
        connection.Open();
        return connection;
    }

    /// <summary>Records this process as a consumer of the content version on a writable
    /// connection. The pooled read connections stay read-only, so the registration is the one
    /// write this API performs.</summary>
    private void RegisterRunningClient(long version)
    {
        using var connection = Open(SqliteOpenMode.ReadWrite);
        AddRunningClient(connection, version);
    }

    private void LoadManifest(SqliteConnection connection)
    {
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT c.ROWID, c.Size, c.Compression, cm.Path
            FROM Content c, ContentManifest cm
            WHERE cm.ContentId = c.Id AND cm.VersionId = @Version
              AND cm.Path NOT LIKE '%/'
            """;
        command.Parameters.AddWithValue("@Version", _version);
        using var reader = command.ExecuteReader();
        while (reader.Read())
            _files[reader.GetString(3)] = (reader.GetInt64(0), reader.GetInt32(1), reader.GetInt32(2));
    }

    private static void AddRunningClient(SqliteConnection connection, long version)
    {
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT OR REPLACE INTO RunningClient (ProcessId, MainModule, UsedVersion)
            VALUES (@Pid, @Module, @Version)
            """;
        command.Parameters.AddWithValue("@Pid", Environment.ProcessId);
        command.Parameters.AddWithValue("@Module", Environment.ProcessPath ?? "rl");
        command.Parameters.AddWithValue("@Version", version);
        command.ExecuteNonQuery();
    }

    private static Stream Inflate(byte[] data, int size)
    {
        using var compressed = new MemoryStream(data, writable: false);
        using var inflater = new DeflateStream(compressed, CompressionMode.Decompress);
        var output = new byte[size];
        var offset = 0;
        while (offset < size)
        {
            var read = inflater.Read(output, offset, size - offset);
            if (read == 0)
                throw new InvalidDataException("The deflated content blob is truncated.");
            offset += read;
        }
        return new MemoryStream(output, writable: false);
    }

    private static Stream Zstd(byte[] data)
    {
        using var decompressor = new Decompressor();
        return new MemoryStream(decompressor.Unwrap(data).ToArray(), writable: false);
    }
}

/// <summary>The loader's per-process arguments, matching the upstream loader API exactly.</summary>
internal sealed class MainArgs(
    string[] args,
    IFileApi fileApi,
    IRedialApi? redialApi,
    IEnumerable<ApiMount>? apiMounts) : IMainArgs
{
    public string[] Args { get; } = args;
    public IFileApi FileApi { get; } = fileApi;
    public IRedialApi? RedialApi { get; } = redialApi;
    public IEnumerable<ApiMount>? ApiMounts { get; } = apiMounts;
}

/// <summary>Delegates the engine's redial call to the module's detached launcher handoff.</summary>
internal sealed class RedialBridge(Action<Uri, string> redial) : IRedialApi
{
    public void Redial(Uri uri, string text) => redial(uri, text);
}
