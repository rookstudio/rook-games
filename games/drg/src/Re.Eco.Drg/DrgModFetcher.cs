using Re.GameKit;

namespace Re.Eco.Drg;

/// <summary>Acquires mod sources: local paks, direct URLs and mod.io catalogue links. Verified
/// and observed downloads, retry, resume and transfer progress are delegated to the shared
/// <see cref="ContentFetcher"/>; this type maps them into DRG's cache, materialization and
/// progress shapes. Profile mutation and library indexing stay in <see cref="DrgMods"/>.</summary>
internal sealed class DrgModFetcher
{
    /// <summary>The largest single download or pak this fetcher accepts.</summary>
    public const long MaxSourceBytes = 2L * 1024 * 1024 * 1024;

    private static readonly IReadOnlyDictionary<string, string> Headers =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["User-Agent"] = "Rook/1.0",
        };

    private readonly DrgLayout _layout;
    private readonly DrgModIoClient _modIo;
    private readonly ContentFetcher _content;
    private readonly IDrgPakCodec? _codec;
    private readonly IProgress<DrgTransferProgress>? _progress;

    public DrgModFetcher(
        DrgLayout layout,
        DrgModIoClient modIo,
        HttpClient http,
        IDrgPakCodec? codec = null,
        IProgress<DrgTransferProgress>? progress = null)
    {
        _layout = layout ?? throw new ArgumentNullException(nameof(layout));
        _modIo = modIo ?? throw new ArgumentNullException(nameof(modIo));
        ArgumentNullException.ThrowIfNull(http);
        _codec = codec;
        _content = new ContentFetcher(http);
        _progress = progress;
    }

    public async Task<IReadOnlyList<DrgFetchedSource>> FetchAsync(
        DrgModSource source,
        bool allowNetwork,
        Func<long, string?> existingMod,
        string profileName,
        ICollection<string> warnings,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (source.ReadPath is not null)
        {
            var staged = source.ReadPath.Trim();
            if (staged.Length == 0)
                throw new ArgumentException("A mod source cannot be empty.", nameof(source));
            var localPath = Path.GetFullPath(staged);
            if (!File.Exists(localPath))
                throw new FileNotFoundException(
                    $"Mod source '{source.Value}' does not exist.", localPath);
            if (new FileInfo(localPath).Length > MaxSourceBytes)
                throw new InvalidOperationException(
                    $"Mod source '{source.Value}' is larger than 2 GiB.");
            return [await MaterializeAsync(localPath, null, ct).ConfigureAwait(false)];
        }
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
                    if (existingMod(dependency.ModId) is { } installed)
                    {
                        warnings.Add($"Dependency '{installed}' is already in profile '{profileName}'; skipped.");
                        continue;
                    }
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

        if (!Uri.TryCreate(file.DownloadUrl, UriKind.Absolute, out var uri)
            || uri.Scheme is not ("http" or "https"))
        {
            throw new InvalidOperationException(
                $"'{file.DownloadUrl}' is not a usable download URL.");
        }
        VerifiedContent downloaded;
        try
        {
            downloaded = string.IsNullOrWhiteSpace(file.Md5)
                ? await FetchObservedAsync(uri, file.ProfileName, file.Size, ct).ConfigureAwait(false)
                : await _content.FetchAsync(
                    new ContentRequest(
                        uri,
                        _layout.CacheRoot,
                        file.Md5.Trim(),
                        Algorithm: ContentHashAlgorithms.Md5,
                        ExpectedBytes: file.Size > 0 ? file.Size : null,
                        AllowFileUri: false)
                    {
                        Options = new ContentFetchOptions { Headers = Headers },
                    },
                    ProgressFor(file.ProfileName),
                    ct).ConfigureAwait(false);
        }
        catch (ContentException exception)
        {
            if (exception.Code == "content.checksum-mismatch"
                && !string.IsNullOrWhiteSpace(file.Md5))
            {
                var actual = ActualHash(exception.Message);
                throw new InvalidDataException(
                    $"mod.io file '{file.FileName}' failed its MD5 check "
                    + $"(expected {file.Md5}, got {actual}).",
                    exception);
            }
            if (exception.Code == "content.invalid-hash"
                && !string.IsNullOrWhiteSpace(file.Md5))
            {
                throw new InvalidDataException(
                    $"mod.io file '{file.FileName}' failed its MD5 check: {exception.Message}",
                    exception);
            }
            if (exception.Code == "content.too-large")
            {
                throw new InvalidOperationException(
                    $"'{file.ProfileName}' is larger than 2 GiB.", exception);
            }
            if (exception.Code == "content.size-mismatch")
            {
                throw new InvalidDataException(
                    $"mod.io file '{file.FileName}' failed its size check: {exception.Message}",
                    exception);
            }
            throw;
        }

        var materialized = await MaterializeAsync(
            downloaded.Path,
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
            var info = await DrgPak.InspectAsync(
                DrgPak.RequireCodec(_codec),
                _layout,
                materialized.PakPath,
                ct: ct).ConfigureAwait(false);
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

    private async Task<DrgFetchedSource> FetchUrlAsync(
        Uri uri,
        bool allowNetwork,
        CancellationToken ct)
    {
        if (!allowNetwork)
            throw new InvalidOperationException("Downloading a mod requires --allow-network.");
        DrgConfinement.EnsureDirectory(_layout.LauncherRoot, "cache");
        var warnings = new List<string>();
        VerifiedContent downloaded;
        try
        {
            downloaded = await FetchObservedAsync(
                uri, Path.GetFileName(uri.LocalPath), 0, ct).ConfigureAwait(false);
        }
        catch (ContentException exception) when (exception.Code == "content.too-large")
        {
            throw new InvalidOperationException(
                $"'{uri}' is larger than 2 GiB.", exception);
        }
        return await MaterializeAsync(
            downloaded.Path,
            uri.ToString(),
            ct,
            Path.GetFileName(uri.LocalPath),
            warnings).ConfigureAwait(false);
    }

    private async Task<VerifiedContent> FetchObservedAsync(
        Uri uri,
        string item,
        long declaredSize,
        CancellationToken ct)
    {
        var request = new ObservedContentRequest(
            uri,
            _layout.CacheRoot,
            MaxBytes: MaxSourceBytes,
            ExpectedBytes: declaredSize > 0 ? declaredSize : null,
            Algorithm: ContentHashAlgorithms.Sha256,
            AllowFileUri: false)
        {
            Options = new ContentFetchOptions { Headers = Headers },
        };
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                return await _content
                    .FetchObservedAsync(request, ProgressFor(item), ct)
                    .ConfigureAwait(false);
            }
            catch (Exception exception) when (
                attempt < 2 && ShouldRetryObserved(exception))
            {
                await Task.Delay(TimeSpan.FromMilliseconds(200 * (attempt + 1)), ct)
                    .ConfigureAwait(false);
            }
        }
    }

    private static bool ShouldRetryObserved(Exception exception) => exception switch
    {
        ContentException { Code: "content.timeout" } => true,
        ContentException { Code: "content.http-status" } status => RetryableStatus(status.Message),
        HttpRequestException => true,
        IOException => true,
        _ => false,
    };

    private static bool RetryableStatus(string message)
    {
        const string marker = "HTTP ";
        var index = message.IndexOf(marker, StringComparison.Ordinal);
        if (index < 0)
            return false;
        var code = 0;
        var digits = 0;
        foreach (var character in message.AsSpan(index + marker.Length))
        {
            if (!char.IsAsciiDigit(character))
                break;
            code = code * 10 + (character - '0');
            if (++digits == 3)
                break;
        }
        return digits == 3 && (code == 408 || code == 429 || code >= 500);
    }

    private IProgress<ContentProgress>? ProgressFor(string item) =>
        _progress is null ? null : new TransferProgress(_progress, item);

    private static string ActualHash(string message)
    {
        const string marker = ", expected ";
        var end = message.IndexOf(marker, StringComparison.Ordinal);
        var start = message.IndexOf(" is ", StringComparison.Ordinal);
        return start >= 0 && end > start
            ? message[(start + 4)..end].Trim()
            : "unknown";
    }

    private sealed class TransferProgress(
        IProgress<DrgTransferProgress> progress,
        string item) : IProgress<ContentProgress>
    {
        public void Report(ContentProgress value) =>
            progress.Report(new DrgTransferProgress(
                "drg.mod.download", item, value.Bytes, value.Total ?? 0));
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
