using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using Re.GameKit;

namespace Re.Eco.Drg;

/// <summary>Acquires mod sources: local paks, direct URLs and mod.io catalogue links. The fetcher
/// owns download scratch files, cache reuse, MD5 verification and transfer progress; profile
/// mutation and library indexing stay in <see cref="DrgMods"/>.</summary>
internal sealed class DrgModFetcher
{
    /// <summary>The largest single download or pak this fetcher accepts.</summary>
    public const long MaxSourceBytes = 2L * 1024 * 1024 * 1024;

    private readonly DrgLayout _layout;
    private readonly DrgModIoClient _modIo;
    private readonly HttpClient _http;
    private readonly IProgress<DrgTransferProgress>? _progress;

    public DrgModFetcher(
        DrgLayout layout,
        DrgModIoClient modIo,
        HttpClient http,
        IProgress<DrgTransferProgress>? progress = null)
    {
        _layout = layout ?? throw new ArgumentNullException(nameof(layout));
        _modIo = modIo ?? throw new ArgumentNullException(nameof(modIo));
        _http = http ?? throw new ArgumentNullException(nameof(http));
        _progress = progress;
    }

    public async Task<IReadOnlyList<DrgFetchedSource>> FetchAsync(
        DrgModSource source,
        bool allowNetwork,
        Func<long, string?> existingMod,
        string profileName,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(source);
        var value = source.Value.Trim();
        if (value.Length == 0)
            throw new ArgumentException("A mod source cannot be empty.", nameof(source));
        if (DrgModIoLink.TryParse(value, out var modIo))
        {
            if (!allowNetwork)
            {
                throw new InvalidOperationException(
                    "Downloading a mod requires --allow-network.");
            }
            var resolved = await _modIo.ResolveAsync(modIo, ct).ConfigureAwait(false);
            if (existingMod(resolved.Main.ModId) is { } existing)
            {
                throw new InvalidOperationException(
                    $"mod.io mod '{resolved.Main.Name}' is already in profile '{profileName}' as "
                    + $"'{existing}'.");
            }
            var fetched = new List<DrgFetchedSource>(resolved.Dependencies.Count + 1);
            try
            {
                fetched.Add(await FetchModIoAsync(
                    resolved.Main,
                    source.Name,
                    isDependency: false,
                    resolved.Warnings,
                    resolved.DependenciesOf(resolved.Main.ModId),
                    ct).ConfigureAwait(false));
                foreach (var dependency in resolved.Dependencies)
                {
                    fetched.Add(await FetchModIoAsync(
                        dependency,
                        null,
                        isDependency: true,
                        [],
                        resolved.DependenciesOf(dependency.ModId),
                        ct).ConfigureAwait(false));
                }
                return fetched;
            }
            catch
            {
                foreach (var item in fetched)
                    item.Dispose();
                throw;
            }
        }
        if (Uri.TryCreate(value, UriKind.Absolute, out var uri)
            && uri.Scheme is "http" or "https")
        {
            if (DrgModIoLink.IsHost(uri))
            {
                throw new InvalidOperationException(
                    "Only Deep Rock Galactic mod.io catalogue links are supported; the link must "
                    + "look like https://mod.io/g/drg/m/<slug>.");
            }
            return [await FetchUrlAsync(uri, allowNetwork, ct).ConfigureAwait(false)];
        }
        var path = Path.GetFullPath(value);
        if (!File.Exists(path))
            throw new FileNotFoundException($"Mod source '{value}' does not exist.", path);
        if (new FileInfo(path).Length > MaxSourceBytes)
            throw new InvalidOperationException($"Mod source '{value}' is larger than 2 GiB.");
        return [await MaterializeAsync(path, null, ct).ConfigureAwait(false)];
    }

    public async Task<DrgFetchedSource> FetchUriAsync(
        string value,
        bool allowNetwork,
        CancellationToken ct)
    {
        if (DrgModIoLink.TryParse(value, out var modIo))
        {
            if (!allowNetwork)
            {
                throw new InvalidOperationException(
                    "Downloading a mod requires --allow-network.");
            }
            var resolved = await _modIo.ResolveAsync(modIo, ct).ConfigureAwait(false);
            return await FetchModIoAsync(
                resolved.Main,
                null,
                isDependency: false,
                resolved.Warnings,
                resolved.DependenciesOf(resolved.Main.ModId),
                ct).ConfigureAwait(false);
        }
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri)
            || uri.Scheme is not ("http" or "https")
            || DrgModIoLink.IsHost(uri))
        {
            throw new InvalidOperationException($"'{value}' is not a usable download URL.");
        }
        return await FetchUrlAsync(uri, allowNetwork, ct).ConfigureAwait(false);
    }

    public async Task<DrgFetchedSource> FetchModIoAsync(
        DrgModIoFile file,
        string? requestedName,
        bool isDependency,
        IReadOnlyList<string> extraWarnings,
        IReadOnlyList<long> dependencies,
        CancellationToken ct)
    {
        if (file.Size > MaxSourceBytes)
            throw new InvalidOperationException($"'{file.ProfileName}' is larger than 2 GiB.");
        DrgConfinement.EnsureDirectory(_layout.LauncherRoot, "cache");
        var temporary = Path.Combine(_layout.CacheRoot, "download-" + Guid.NewGuid().ToString("n"));
        var warnings = new List<string>(extraWarnings);
        var cache = DrgModIoCache.Load(
            Path.Combine(_layout.CacheRoot, "modio-files.json"), _layout.LauncherRoot);
        if (cache.Find(file.ModId, file.FileId) is { } cached)
        {
            var cachedPath = _layout.LibraryFile(cached.Sha256);
            if (File.Exists(cachedPath) && new FileInfo(cachedPath).Length == cached.Size)
            {
                return new DrgFetchedSource(
                    cachedPath,
                    file.PageUrl,
                    file.FileName,
                    warnings,
                    requestedName ?? file.ProfileName,
                    isDependency,
                    file,
                    dependencies,
                    ownsPath: false);
            }
        }
        try
        {
            await DownloadAsync(
                new Uri(file.DownloadUrl), temporary, file.ProfileName, ct).ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(file.Md5))
            {
                await using var stream = new FileStream(
                    temporary, FileMode.Open, FileAccess.Read, FileShare.Read,
                    81920, FileOptions.Asynchronous | FileOptions.SequentialScan);
                var actual = Convert.ToHexString(
                    await MD5.HashDataAsync(stream, ct).ConfigureAwait(false)).ToLowerInvariant();
                if (!string.Equals(actual, file.Md5, StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidDataException(
                        $"mod.io file '{file.FileName}' failed its MD5 check "
                        + $"(expected {file.Md5}, got {actual}).");
                }
            }
            var materialized = await MaterializeAsync(
                temporary,
                file.PageUrl,
                ct,
                file.FileName,
                warnings,
                requestedName ?? file.ProfileName,
                isDependency,
                file,
                dependencies).ConfigureAwait(false);
            try
            {
                var info = DrgPak.Inspect(materialized.PakPath);
                cache.Record(file, info.Sha256, info.Size);
            }
            catch (Exception exception) when (exception is DrgPakException
                or IOException
                or UnauthorizedAccessException
                or InvalidDataException)
            {
                // Add/update inspects the same pak and reports the failure with its own context.
            }
            return materialized;
        }
        finally
        {
            DrgConfinement.TryDeleteFile(_layout.LauncherRoot, temporary);
        }
    }

    private async Task<DrgFetchedSource> FetchUrlAsync(
        Uri uri,
        bool allowNetwork,
        CancellationToken ct)
    {
        if (!allowNetwork)
            throw new InvalidOperationException("Downloading a mod requires --allow-network.");
        DrgConfinement.EnsureDirectory(_layout.LauncherRoot, "cache");
        var temporary = Path.Combine(_layout.CacheRoot, "download-" + Guid.NewGuid().ToString("n"));
        var warnings = new List<string>();
        try
        {
            await DownloadAsync(uri, temporary, Path.GetFileName(uri.LocalPath), ct)
                .ConfigureAwait(false);
            return await MaterializeAsync(
                temporary,
                uri.ToString(),
                ct,
                Path.GetFileName(uri.LocalPath),
                warnings).ConfigureAwait(false);
        }
        finally
        {
            DrgConfinement.TryDeleteFile(_layout.LauncherRoot, temporary);
        }
    }

    private async Task DownloadAsync(
        Uri uri,
        string destination,
        string item,
        CancellationToken ct)
    {
        for (var attempt = 0; ; attempt++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            request.Headers.UserAgent.Add(new ProductInfoHeaderValue("Rook", "1.0"));
            var response = await _http.SendAsync(
                request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            if (DrgHttpRetry.ShouldRetry(response, attempt))
            {
                var delay = DrgHttpRetry.Delay(response, attempt);
                response.Dispose();
                await Task.Delay(delay, ct).ConfigureAwait(false);
                continue;
            }
            using (response)
            {
                await WriteDownloadAsync(response, uri, destination, item, ct)
                    .ConfigureAwait(false);
            }
            return;
        }
    }

    private async Task WriteDownloadAsync(
        HttpResponseMessage response,
        Uri uri,
        string destination,
        string item,
        CancellationToken ct)
    {
        if (!response.IsSuccessStatusCode)
        {
            throw new HttpRequestException(
                $"HTTP {(int)response.StatusCode} {response.ReasonPhrase} from {uri}.");
        }
        if (response.Content.Headers.ContentLength is > MaxSourceBytes)
            throw new InvalidOperationException($"'{uri}' is larger than 2 GiB.");
        var expected = response.Content.Headers.ContentLength ?? 0;
        _progress?.Report(new DrgTransferProgress("drg.mod.download", item, 0, expected));
        var relative = DrgConfinement.Relative(_layout.LauncherRoot, destination);
        using var set = DrgConfinement.Files(_layout.LauncherRoot);
        await using var input = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        await using var limited = new DownloadReadStream(
            input, uri, item, expected, MaxSourceBytes, _progress);
        await set.WriteAsync(
            relative,
            limited,
            DrgConfinement.DefaultMode,
            replace: true,
            ct: ct).ConfigureAwait(false);
        await set.CommitAsync(ct).ConfigureAwait(false);
        _progress?.Report(new DrgTransferProgress(
            "drg.mod.download", item, limited.Total, expected));
    }

    private async Task<DrgFetchedSource> MaterializeAsync(
        string path,
        string? url,
        CancellationToken ct,
        string? downloadedName = null,
        List<string>? warnings = null,
        string? displayName = null,
        bool isDependency = false,
        DrgModIoFile? modIo = null,
        IReadOnlyList<long>? modIoDependencies = null)
    {
        warnings ??= [];
        DrgConfinement.EnsureDirectory(_layout.LauncherRoot, "cache");
        var limits = new ArchiveLimits
        {
            MaxTotalBytes = MaxSourceBytes,
            MaxEntryBytes = MaxSourceBytes,
        };
        if (await IsZipAsync(path, ct).ConfigureAwait(false))
        {
            IReadOnlyList<ArchiveEntryInfo> entries;
            try
            {
                entries = await Archives.ListAsync(path, limits, ct).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is PathSafetyException
                or ArchiveLimitException)
            {
                throw new InvalidDataException(exception.Message, exception);
            }
            var paks = entries.Where(entry => !entry.IsDirectory
                && entry.Path.EndsWith(".pak", StringComparison.OrdinalIgnoreCase)).ToArray();
            if (paks.Length == 0)
                throw new InvalidDataException("The zip archive contains no .pak file.");
            if (paks.Length > 1)
                warnings.Add($"The zip archive contains {paks.Length} paks; using '{paks[0].Path}'.");
            var scratchName = "extract-" + Guid.NewGuid().ToString("n");
            var scratch = Path.Combine(_layout.CacheRoot, scratchName);
            var temporary = Path.Combine(_layout.CacheRoot, "source-" + Guid.NewGuid().ToString("n") + ".pak");
            try
            {
                await Archives.ExtractAsync(
                    path,
                    _layout.LauncherRoot,
                    DrgConfinement.Relative(_layout.LauncherRoot, scratch),
                    limits,
                    ct: ct).ConfigureAwait(false);
                var relative = paks[0].Path
                    .Replace('\\', '/')
                    .Replace('/', Path.DirectorySeparatorChar);
                var extracted = Path.Combine(scratch, relative);
                if (!File.Exists(extracted))
                    throw new InvalidDataException(
                        $"The archive entry '{paks[0].Path}' was not extracted.");
                DrgConfinement.MoveFile(_layout.LauncherRoot, extracted, temporary);
            }
            catch (Exception exception) when (exception is PathSafetyException
                or ArchiveLimitException)
            {
                throw new InvalidDataException(exception.Message, exception);
            }
            finally
            {
                DrgConfinement.TryDeleteDirectory(_layout.LauncherRoot, scratch);
            }
            return new DrgFetchedSource(
                temporary,
                url,
                Path.GetFileNameWithoutExtension(downloadedName ?? path) + ".pak",
                warnings,
                displayName,
                isDependency,
                modIo,
                modIoDependencies);
        }
        var copy = Path.Combine(_layout.CacheRoot, "source-" + Guid.NewGuid().ToString("n") + ".pak");
        try
        {
            await CopyAsync(path, copy, ct).ConfigureAwait(false);
        }
        catch
        {
            DrgConfinement.TryDeleteFile(_layout.LauncherRoot, copy);
            throw;
        }
        return new DrgFetchedSource(
            copy,
            url,
            downloadedName ?? Path.GetFileName(path),
            warnings,
            displayName,
            isDependency,
            modIo,
            modIoDependencies);
    }

    private static async Task<bool> IsZipAsync(string path, CancellationToken ct)
    {
        await using var stream = new FileStream(
            path, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, FileOptions.Asynchronous);
        var header = new byte[2];
        var read = await stream.ReadAsync(header, ct).ConfigureAwait(false);
        return read == 2 && header[0] == 0x50 && header[1] == 0x4B;
    }

    private async Task CopyAsync(string source, string destination, CancellationToken ct)
    {
        var relative = DrgConfinement.Relative(_layout.LauncherRoot, destination);
        await using var input = new FileStream(
            source, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, FileOptions.Asynchronous);
        using var set = DrgConfinement.Files(_layout.LauncherRoot);
        await set.WriteAsync(
            relative,
            input,
            DrgConfinement.ExistingMode(source) ?? DrgConfinement.DefaultMode,
            replace: true,
            ct: ct).ConfigureAwait(false);
        await set.CommitAsync(ct).ConfigureAwait(false);
        DrgConfinement.CopyTimestamp(source, destination);
    }

    private sealed class DownloadReadStream(
        Stream inner,
        Uri uri,
        string item,
        long expected,
        long max,
        IProgress<DrgTransferProgress>? progress) : Stream
    {
        private long _reported;

        public long Total { get; private set; }

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count) =>
            Advance(inner.Read(buffer, offset, count));

        public override int Read(Span<byte> buffer) => Advance(inner.Read(buffer));

        public override Task<int> ReadAsync(
            byte[] buffer,
            int offset,
            int count,
            CancellationToken cancellationToken) =>
            ReadCoreAsync(() => inner.ReadAsync(buffer, offset, count, cancellationToken));

        public override async ValueTask<int> ReadAsync(
            Memory<byte> buffer,
            CancellationToken cancellationToken = default) =>
            Advance(await inner.ReadAsync(buffer, cancellationToken).ConfigureAwait(false));

        public override void Flush() => throw new NotSupportedException();

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) =>
            throw new NotSupportedException();

        private async Task<int> ReadCoreAsync(Func<Task<int>> read) =>
            Advance(await read().ConfigureAwait(false));

        private int Advance(int read)
        {
            if (read <= 0)
                return read;
            Total += read;
            if (Total > max)
                throw new InvalidOperationException($"'{uri}' is larger than 2 GiB.");
            if (progress is not null
                && (Total - _reported >= 1024 * 1024 || (expected > 0 && Total >= expected)))
            {
                progress.Report(new DrgTransferProgress("drg.mod.download", item, Total, expected));
                _reported = Total;
            }
            return read;
        }
    }
}

internal sealed class DrgFetchedSource(
        string pakPath,
        string? url,
        string name,
        IReadOnlyList<string> warnings,
        string? displayName = null,
        bool isDependency = false,
        DrgModIoFile? modIo = null,
        IReadOnlyList<long>? modIoDependencies = null,
        bool ownsPath = true) : IDisposable
    {
        public string PakPath { get; } = pakPath;

        public string? Url { get; } = url;

        public string Name { get; } = name;

        public string? DisplayName { get; } = displayName;

        public bool IsDependency { get; } = isDependency;

        public DrgModIoFile? ModIo { get; } = modIo;

        public IReadOnlyList<long> ModIoDependencies { get; } = modIoDependencies ?? [];

        public IReadOnlyList<string> Warnings { get; } = warnings;

        public void Dispose()
        {
            if (ownsPath)
                DrgFileSystem.TryDelete(PakPath);
        }
}
