using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using Re.GameKit;

namespace Re.Eco.Drg;

/// <summary>The DRG mod library and the profile entries that point into it. Sources are local
/// <c>.pak</c>/<c>.zip</c> files or direct HTTP(S) URLs; mod.io catalogue links are deliberately not
/// resolved, because the external loader does not depend on a mod.io account or token.</summary>
public sealed class DrgMods
{
    /// <summary>The largest single download or pak this loader accepts.</summary>
    public const long MaxSourceBytes = 2L * 1024 * 1024 * 1024;

    private readonly DrgLayout _layout;
    private readonly DrgProfiles _profiles;
    private readonly DrgIntegrator _integrator;
    private readonly HttpClient _http;
    private readonly Func<bool> _isGameRunning;

    /// <summary>Creates the library over a layout, its profiles, the integrator and an HTTP client.</summary>
    public DrgMods(
        DrgLayout layout,
        DrgProfiles profiles,
        DrgIntegrator integrator,
        HttpClient http,
        Func<bool>? isGameRunning = null)
    {
        _layout = layout ?? throw new ArgumentNullException(nameof(layout));
        _profiles = profiles ?? throw new ArgumentNullException(nameof(profiles));
        _integrator = integrator ?? throw new ArgumentNullException(nameof(integrator));
        _http = http ?? throw new ArgumentNullException(nameof(http));
        _isGameRunning = isGameRunning ?? DrgProcess.IsRunning;
    }

    /// <summary>The layout these mods belong to.</summary>
    public DrgLayout Layout => _layout;

    /// <summary>Adds sources to the active profile. Pak bytes are stored once by SHA-256.</summary>
    public async Task<DrgModAddResult> AddAsync(
        IReadOnlyList<DrgModSource> sources,
        bool allowNetwork,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(sources);
        if (sources.Count == 0)
            throw new ArgumentException("At least one mod source is required.", nameof(sources));
        var active = _profiles.EnsureDefaultActive();
        var document = _profiles.Read(active);
        var added = new List<DrgProfileMod>();
        var warnings = new List<string>();
        var names = document.Mods.Select(mod => mod.Name).ToHashSet(StringComparer.Ordinal);
        var working = document.Mods.ToList();
        foreach (var source in sources)
        {
            ct.ThrowIfCancellationRequested();
            using var fetched = await FetchAsync(source, allowNetwork, ct).ConfigureAwait(false);
            var info = DrgPak.Inspect(fetched.PakPath);
            var name = NameFor(source, fetched, info.Sha256);
            if (!names.Add(name))
            {
                throw new InvalidOperationException(
                    $"A mod named '{name}' is already in profile '{active}'. Pass --name to add "
                    + "a second copy under a different name.");
            }
            var entry = new DrgProfileMod(
                name,
                true,
                info.Sha256,
                info.Size,
                source.Value,
                fetched.Url,
                info.PakVersion,
                info.MountPoint,
                info.InitSpacerig,
                info.InitCave,
                DateTimeOffset.UtcNow);
            StoreInLibrary(fetched.PakPath, info.Sha256);
            working.Add(entry);
            added.Add(entry);
            warnings.AddRange(fetched.Warnings);
        }
        _profiles.Save(document with { Mods = working });
        return new DrgModAddResult(added, warnings);
    }

    /// <summary>Lists the active profile's entries.</summary>
    public DrgModsViewResult List()
    {
        var active = _profiles.EnsureDefaultActive();
        var document = _profiles.Read(active);
        var mods = document.Mods
            .Select((mod, index) => new DrgInstalledMod(
                mod.Name,
                mod.Enabled,
                index,
                mod.Size,
                mod.Sha256,
                mod.Source,
                mod.Url,
                mod.PakVersion,
                InspectEntry(mod)?.Entries ?? 0))
            .ToArray();
        return new DrgModsViewResult(mods, active, _integrator.Inspect(active));
    }

    /// <summary>Enables or disables entries by name.</summary>
    public DrgModsViewResult SetEnabled(IReadOnlyCollection<string> names, bool enabled)
    {
        ArgumentNullException.ThrowIfNull(names);
        var active = _profiles.EnsureDefaultActive();
        var document = _profiles.Read(active);
        var wanted = Expand(document, names);
        var updated = document.Mods
            .Select(mod => wanted.Contains(mod.Name) ? mod with { Enabled = enabled } : mod)
            .ToList();
        _profiles.Save(document with { Mods = updated });
        return List();
    }

    /// <summary>Removes profile entries by name. Library files stay for other profiles.</summary>
    public DrgModsViewResult Remove(IReadOnlyCollection<string> names)
    {
        ArgumentNullException.ThrowIfNull(names);
        var active = _profiles.EnsureDefaultActive();
        var document = _profiles.Read(active);
        var wanted = Expand(document, names);
        var updated = document.Mods.Where(mod => !wanted.Contains(mod.Name)).ToList();
        if (updated.Count == document.Mods.Count)
            throw new InvalidOperationException("None of the named mods are in the active profile.");
        _profiles.Save(document with { Mods = updated });
        return List();
    }

    /// <summary>Moves the named entries to the front in the given order (first wins conflicts).</summary>
    public DrgModsViewResult MoveToFront(IReadOnlyList<string> names)
    {
        ArgumentNullException.ThrowIfNull(names);
        var active = _profiles.EnsureDefaultActive();
        var document = _profiles.Read(active);
        var wanted = Expand(document, names);
        var ordered = new List<DrgProfileMod>(document.Mods.Count);
        foreach (var name in names)
        {
            var entry = document.Mods.FirstOrDefault(mod => string.Equals(
                mod.Name, name, StringComparison.Ordinal));
            if (entry is not null && !ordered.Any(existing => existing.Name == entry.Name))
                ordered.Add(entry);
        }
        ordered.AddRange(document.Mods.Where(mod => !wanted.Contains(mod.Name)));
        _profiles.Save(document with { Mods = ordered });
        return List();
    }

    /// <summary>Re-downloads URL-backed entries and updates changed library content.</summary>
    public async Task<DrgModAddResult> RefreshAsync(
        IReadOnlyCollection<string> names,
        bool allowNetwork,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(names);
        var active = _profiles.EnsureDefaultActive();
        var document = _profiles.Read(active);
        var wanted = Expand(document, names);
        var updated = new List<DrgProfileMod>();
        var warnings = new List<string>();
        var working = document.Mods.ToList();
        for (var index = 0; index < working.Count; index++)
        {
            var mod = working[index];
            if (!wanted.Contains(mod.Name) || string.IsNullOrWhiteSpace(mod.Url))
                continue;
            if (!Uri.TryCreate(mod.Url, UriKind.Absolute, out var uri)
                || uri.Scheme is not ("http" or "https"))
            {
                warnings.Add($"'{mod.Name}' has no usable URL; it was not updated.");
                continue;
            }
            using var fetched = await FetchUrlAsync(uri, allowNetwork, ct).ConfigureAwait(false);
            var info = DrgPak.Inspect(fetched.PakPath);
            StoreInLibrary(fetched.PakPath, info.Sha256);
            var replacement = mod with
            {
                Sha256 = info.Sha256,
                Size = info.Size,
                PakVersion = info.PakVersion,
                MountPoint = info.MountPoint,
                InitSpacerig = info.InitSpacerig,
                InitCave = info.InitCave,
                AddedAt = DateTimeOffset.UtcNow,
            };
            working[index] = replacement;
            updated.Add(replacement);
            warnings.AddRange(fetched.Warnings);
        }
        _profiles.Save(document with { Mods = working });
        return new DrgModAddResult(updated, warnings);
    }

    /// <summary>Builds and installs the active profile as <c>mods_P.pak</c>.</summary>
    public async Task<DrgApplyResult> ApplyAsync(bool force, CancellationToken ct)
    {
        if (_isGameRunning())
        {
            throw new InvalidOperationException(
                "Deep Rock Galactic is running. Close it before installing mods.");
        }
        var active = _profiles.EnsureDefaultActive();
        var document = _profiles.Read(active);
        var enabled = document.Mods.Where(mod => mod.Enabled).ToArray();
        if (enabled.Length == 0)
            throw new InvalidOperationException(
                $"Profile '{active}' has no enabled mods. Enable at least one, or use "
                + "'rl drg mods uninstall' to remove the integration.");
        foreach (var mod in enabled)
        {
            if (!File.Exists(_layout.LibraryFile(mod.Sha256)))
            {
                throw new InvalidOperationException(
                    $"The library file for '{mod.Name}' is missing. Re-add the mod or run "
                    + "'rl drg mods update --allow-network'.");
            }
        }
        return await _integrator.ApplyAsync(active, enabled, force, ct).ConfigureAwait(false);
    }

    /// <summary>Removes the Rook-built integration pak.</summary>
    public DrgUninstallResult Uninstall(bool force)
    {
        if (_isGameRunning())
        {
            throw new InvalidOperationException(
                "Deep Rock Galactic is running. Close it before removing mods.");
        }
        return _integrator.Uninstall(force);
    }

    /// <summary>Reads the active profile and returns the enabled entries paired with their files.</summary>
    public IReadOnlyList<(DrgProfileMod Mod, string Path)> EnabledFiles(string profile)
    {
        var document = _profiles.Read(profile);
        return document.Mods
            .Where(mod => mod.Enabled)
            .Select(mod =>
            {
                var path = _layout.LibraryFile(mod.Sha256);
                if (!File.Exists(path))
                {
                    throw new InvalidOperationException(
                        $"The library file for '{mod.Name}' is missing ({path}).");
                }
                return (mod, path);
            })
            .ToArray();
    }

    private DrgPakInfo? InspectEntry(DrgProfileMod mod)
    {
        var path = _layout.LibraryFile(mod.Sha256);
        if (!File.Exists(path))
            return null;
        try
        {
            return DrgPak.Inspect(path, mod.Sha256);
        }
        catch (DrgPakException)
        {
            return null;
        }
    }

    private static HashSet<string> Expand(
        DrgProfileDocument document,
        IReadOnlyCollection<string> names)
    {
        var all = document.Mods.Select(mod => mod.Name).ToArray();
        var wanted = new HashSet<string>(StringComparer.Ordinal);
        foreach (var name in names)
        {
            if (string.Equals(name, "all", StringComparison.OrdinalIgnoreCase))
            {
                wanted.UnionWith(all);
                continue;
            }
            if (!all.Contains(name, StringComparer.Ordinal))
                throw new InvalidOperationException($"No mod named '{name}' is in the active profile.");
            wanted.Add(name);
        }
        return wanted;
    }

    private async Task<FetchedSource> FetchAsync(
        DrgModSource source,
        bool allowNetwork,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(source);
        var value = source.Value.Trim();
        if (value.Length == 0)
            throw new ArgumentException("A mod source cannot be empty.", nameof(source));
        if (Uri.TryCreate(value, UriKind.Absolute, out var uri)
            && uri.Scheme is "http" or "https")
        {
            if (value.Contains("mod.io/g/drg", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException(
                    "mod.io catalogue links need a mod.io account and are not part of the "
                    + "external loader. Download the mod's .pak/.zip and add that path instead.");
            }
            return await FetchUrlAsync(uri, allowNetwork, ct).ConfigureAwait(false);
        }
        var path = Path.GetFullPath(value);
        if (!File.Exists(path))
            throw new FileNotFoundException($"Mod source '{value}' does not exist.", path);
        if (new FileInfo(path).Length > MaxSourceBytes)
            throw new InvalidOperationException($"Mod source '{value}' is larger than 2 GiB.");
        return await MaterializeAsync(path, null, ct).ConfigureAwait(false);
    }

    private async Task<FetchedSource> FetchUrlAsync(
        Uri uri,
        bool allowNetwork,
        CancellationToken ct)
    {
        if (!allowNetwork)
            throw new InvalidOperationException("Downloading a mod requires --allow-network.");
        Directory.CreateDirectory(_layout.CacheRoot);
        var temporary = Path.Combine(_layout.CacheRoot, "download-" + Guid.NewGuid().ToString("n"));
        var warnings = new List<string>();
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            request.Headers.UserAgent.Add(new ProductInfoHeaderValue("Rook", "1.0"));
            using var response = await _http.SendAsync(
                request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                throw new HttpRequestException(
                    $"HTTP {(int)response.StatusCode} {response.ReasonPhrase} from {uri}.");
            }
            if (response.Content.Headers.ContentLength is > MaxSourceBytes)
                throw new InvalidOperationException($"'{uri}' is larger than 2 GiB.");
            await using (var input = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false))
            await using (var output = new FileStream(
                temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                81920, FileOptions.Asynchronous))
            {
                var buffer = new byte[81920];
                long total = 0;
                int read;
                while ((read = await input.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
                {
                    total += read;
                    if (total > MaxSourceBytes)
                        throw new InvalidOperationException($"'{uri}' is larger than 2 GiB.");
                    await output.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                }
            }
            return await MaterializeAsync(
                temporary,
                uri.ToString(),
                ct,
                Path.GetFileName(uri.LocalPath),
                warnings).ConfigureAwait(false);
        }
        finally
        {
            TryDelete(temporary);
        }
    }

    private async Task<FetchedSource> MaterializeAsync(
        string path,
        string? url,
        CancellationToken ct,
        string? downloadedName = null,
        List<string>? warnings = null)
    {
        warnings ??= [];
        Directory.CreateDirectory(_layout.CacheRoot);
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
            var scratch = Path.Combine(_layout.CacheRoot, "extract-" + Guid.NewGuid().ToString("n"));
            var temporary = Path.Combine(_layout.CacheRoot, "source-" + Guid.NewGuid().ToString("n") + ".pak");
            try
            {
                await Archives.ExtractAsync(path, scratch, limits, ct: ct).ConfigureAwait(false);
                var relative = paks[0].Path
                    .Replace('\\', '/')
                    .Replace('/', Path.DirectorySeparatorChar);
                var extracted = Path.Combine(scratch, relative);
                if (!File.Exists(extracted))
                    throw new InvalidDataException(
                        $"The archive entry '{paks[0].Path}' was not extracted.");
                File.Move(extracted, temporary);
            }
            catch (Exception exception) when (exception is PathSafetyException
                or ArchiveLimitException)
            {
                throw new InvalidDataException(exception.Message, exception);
            }
            finally
            {
                TryDeleteDirectory(scratch);
            }
            return new FetchedSource(
                temporary,
                url,
                Path.GetFileNameWithoutExtension(downloadedName ?? path) + ".pak",
                warnings);
        }
        var copy = Path.Combine(_layout.CacheRoot, "source-" + Guid.NewGuid().ToString("n") + ".pak");
        try
        {
            await CopyAsync(path, copy, ct).ConfigureAwait(false);
        }
        catch
        {
            TryDelete(copy);
            throw;
        }
        return new FetchedSource(
            copy,
            url,
            downloadedName ?? Path.GetFileName(path),
            warnings);
    }

    private void StoreInLibrary(string source, string sha256)
    {
        Directory.CreateDirectory(_layout.LibraryRoot);
        var destination = _layout.LibraryFile(sha256);
        if (File.Exists(destination))
            return;
        var temporary = destination + ".tmp-" + Guid.NewGuid().ToString("n");
        try
        {
            File.Copy(source, temporary);
            try
            {
                File.Move(temporary, destination);
            }
            catch (IOException) when (File.Exists(destination))
            {
                // Another process stored the same content first; the library is content-addressed.
            }
        }
        finally
        {
            TryDelete(temporary);
        }
    }

    private string NameFor(DrgModSource source, FetchedSource fetched, string sha256)
    {
        var name = source.Name;
        if (string.IsNullOrWhiteSpace(name))
        {
            name = Path.GetFileNameWithoutExtension(fetched.Name);
            if (string.IsNullOrWhiteSpace(name))
                name = "mod-" + sha256[..12];
        }
        name = name.Trim();
        if (!PathSafety.TryFileStem(name, 80, out var reason))
            throw new InvalidOperationException($"Invalid mod name '{name}': {reason}");
        return name;
    }

    private static async Task<bool> IsZipAsync(string path, CancellationToken ct)
    {
        await using var stream = new FileStream(
            path, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, FileOptions.Asynchronous);
        var header = new byte[2];
        var read = await stream.ReadAsync(header, ct).ConfigureAwait(false);
        return read == 2 && header[0] == 0x50 && header[1] == 0x4B;
    }

    private static async Task CopyAsync(string source, string destination, CancellationToken ct)
    {
        await using var input = new FileStream(
            source, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, FileOptions.Asynchronous);
        await using var output = new FileStream(
            destination, FileMode.CreateNew, FileAccess.Write, FileShare.None,
            81920, FileOptions.Asynchronous);
        await input.CopyToAsync(output, 81920, ct).ConfigureAwait(false);
        await output.FlushAsync(ct).ConfigureAwait(false);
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
            // Best effort; the download result is the useful diagnostic.
        }
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
                Directory.Delete(path, recursive: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Best effort; cache cleanup must not mask the source result.
        }
    }

    private sealed class FetchedSource(
        string pakPath,
        string? url,
        string name,
        IReadOnlyList<string> warnings) : IDisposable
    {
        public string PakPath { get; } = pakPath;

        public string? Url { get; } = url;

        public string Name { get; } = name;

        public IReadOnlyList<string> Warnings { get; } = warnings;

        public void Dispose() => TryDelete(PakPath);
    }
}
