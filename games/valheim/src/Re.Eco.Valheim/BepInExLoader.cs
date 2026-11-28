namespace Re.Eco.Valheim;

/// <summary>Installs, inspects and removes the BepInEx loader pack that comes from Thunderstore.
/// Every written file is recorded with its SHA-256; removal deletes only files whose bytes still
/// match that record. Nothing here touches Steam's configuration.</summary>
public sealed class BepInExLoader(
    ValheimLayout layout,
    Func<bool>? isGameRunning = null)
{
    private static readonly string[] TopLevelLoaderFiles =
    [
        "doorstop_config.ini",
        "winhttp.dll",
        ValheimSteam.StartScript,
        ValheimSteam.ServerScript,
    ];

    private readonly Func<bool> _isGameRunning = isGameRunning ?? ValheimProcess.IsRunning;

    /// <summary>The layout this loader writes into.</summary>
    public ValheimLayout Layout { get; } = layout;

    /// <summary>Reads the current loader state without writing.</summary>
    public ValheimLoaderState Inspect()
    {
        if (Layout.GameDirectory is not { } game)
        {
            return new ValheimLoaderState(
                false,
                "Valheim is not installed; the loader has no game directory.",
                null,
                0,
                false,
                false,
                false);
        }
        var preloader = Path.Combine(game, "BepInEx", "core", "BepInEx.Preloader.dll");
        var doorstop = Path.Combine(game, "doorstop_config.ini");
        var script = Path.Combine(game, ValheimSteam.StartScript);
        var winhttp = Path.Combine(game, "winhttp.dll");
        var corePresent = File.Exists(preloader);
        var doorstopPresent = File.Exists(doorstop);
        var scriptPresent = OperatingSystem.IsWindows()
            ? File.Exists(winhttp)
            : File.Exists(script);
        var manifest = ValheimFiles.ReadJson<ValheimLoaderManifest>(Layout.LoaderFile);
        var installed = corePresent && doorstopPresent && scriptPresent;
        var detail = installed
            ? "BepInEx is installed and ready to load plugins."
            : !corePresent
                ? "BepInEx.Preloader.dll is missing."
                : !doorstopPresent
                    ? "doorstop_config.ini is missing."
                    : OperatingSystem.IsWindows()
                        ? "winhttp.dll is missing."
                        : $"{ValheimSteam.StartScript} is missing.";
        return new ValheimLoaderState(
            installed,
            detail,
            manifest?.Version,
            manifest?.Files.Count ?? 0,
            corePresent,
            doorstopPresent,
            scriptPresent);
    }

    /// <summary>Installs loader files from the pack zip, stripping its wrapper directory.</summary>
    public async Task<ValheimLoaderResult> InstallAsync(
        byte[] zip,
        string? version,
        bool force,
        CancellationToken ct)
    {
        if (Layout.GameDirectory is not { } game)
        {
            throw new InvalidOperationException(
                "Valheim is not installed; install the game through Steam first.");
        }
        if (_isGameRunning())
        {
            throw new InvalidOperationException(
                "Valheim is running. Close the game before installing the loader.");
        }
        var current = Inspect();
        if (!force && current.Installed && version is not null
            && string.Equals(current.Version, version, StringComparison.Ordinal))
        {
            return new ValheimLoaderResult(current, 0, 0, []) { AlreadyInstalled = true };
        }

        var entries = SafeZip.StripPrefix(
                SafeZip.Read(zip), ValheimSteam.LoaderName)
            .Where(entry => !IsRootDocumentation(entry.Path))
            .ToArray();
        var files = entries
            .Where(entry => !entry.IsDirectory)
            .GroupBy(entry => entry.Path, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.Last(), StringComparer.Ordinal);
        if (!files.ContainsKey("BepInEx/core/BepInEx.Preloader.dll"))
        {
            throw new InvalidDataException(
                "The archive is not a BepInEx pack: BepInEx/core/BepInEx.Preloader.dll "
                + "is absent.");
        }

        var previous = ValheimFiles.ReadJson<ValheimLoaderManifest>(Layout.LoaderFile);
        var managed = previous?.Files
            .Select(file => file.Path)
            .ToHashSet(StringComparer.Ordinal)
            ?? new HashSet<string>(StringComparer.Ordinal);
        var unknown = UnknownFiles(game, managed);
        if (unknown.Count > 0 && !force)
        {
            var sample = string.Join(", ", unknown.Take(3));
            throw new InvalidOperationException(
                $"The game directory already contains BepInEx files that this launcher did not "
                + $"install ({sample}). Re-run with --force to take ownership.");
        }

        var warnings = new List<string>();
        var removed = 0;
        if (previous is not null)
        {
            foreach (var file in previous.Files)
            {
                if (files.ContainsKey(file.Path))
                    continue;
                if (IsUnderLink(game, file.Path))
                    continue;
                var path = ValheimFiles.CombineChecked(game, file.Path);
                if (!File.Exists(path))
                    continue;
                if (string.Equals(ValheimFiles.Sha256(path), file.Sha256, StringComparison.Ordinal))
                {
                    File.Delete(path);
                    removed++;
                }
                else
                {
                    warnings.Add($"Kept changed file {file.Path}.");
                }
            }
        }

        var writtenFiles = new List<ValheimLoaderFile>();
        foreach (var (relative, entry) in files)
        {
            var path = ValheimFiles.CombineChecked(game, relative);
            await ValheimFiles.WriteAtomicAsync(path, entry.Content, ct).ConfigureAwait(false);
            MakeExecutable(path, relative);
            writtenFiles.Add(new ValheimLoaderFile(relative, ValheimFiles.Sha256(entry.Content)));
        }

        var manifest = new ValheimLoaderManifest(writtenFiles)
        {
            Version = version,
        };
        await ValheimFiles.WriteJsonAtomicAsync(Layout.LoaderFile, manifest, ct)
            .ConfigureAwait(false);
        return new ValheimLoaderResult(Inspect(), writtenFiles.Count, removed, warnings);
    }

    /// <summary>Deletes only files whose hash still matches the recorded installation.</summary>
    public async Task<ValheimLoaderRemoval> RemoveAsync(CancellationToken ct)
    {
        if (Layout.GameDirectory is not { } game)
        {
            throw new InvalidOperationException(
                "Valheim is not installed; there is no loader to remove.");
        }
        if (_isGameRunning())
        {
            throw new InvalidOperationException(
                "Valheim is running. Close the game before removing the loader.");
        }
        var manifest = ValheimFiles.ReadJson<ValheimLoaderManifest>(Layout.LoaderFile)
            ?? throw new InvalidOperationException(
                "No loader manifest was recorded; this launcher has no loader files to remove.");
        var kept = new List<string>();
        var deleted = 0;
        foreach (var file in manifest.Files)
        {
            if (IsUnderLink(game, file.Path))
            {
                kept.Add(file.Path + " (active profile)");
                continue;
            }
            var path = ValheimFiles.CombineChecked(game, file.Path);
            if (!File.Exists(path))
                continue;
            if (string.Equals(ValheimFiles.Sha256(path), file.Sha256, StringComparison.Ordinal))
            {
                File.Delete(path);
                deleted++;
            }
            else
            {
                kept.Add(file.Path);
            }
        }
        File.Delete(Layout.LoaderFile);
        return new ValheimLoaderRemoval(
            deleted,
            kept,
            kept.Count == 0
                ? []
                : [$"Kept {kept.Count} file(s) you changed after installation."]);
    }

    /// <summary>Whether the loader's own configuration file exists, for a new profile to copy.</summary>
    public string? BepInExConfigPath()
    {
        if (Layout.GameDirectory is not { } game)
            return null;
        var path = Path.Combine(game, "BepInEx", "config", "BepInEx.cfg");
        return File.Exists(path) ? path : null;
    }

    private static bool IsRootDocumentation(string path) =>
        !path.Contains('/', StringComparison.Ordinal)
        && (path.EndsWith(".md", StringComparison.OrdinalIgnoreCase)
            || path.Equals("manifest.json", StringComparison.OrdinalIgnoreCase)
            || path.StartsWith("icon.", StringComparison.OrdinalIgnoreCase));

    private static void MakeExecutable(string path, string relative)
    {
        if (OperatingSystem.IsWindows())
            return;
        if (!relative.EndsWith(".sh", StringComparison.OrdinalIgnoreCase))
            return;
        try
        {
            var mode = File.GetUnixFileMode(path);
            File.SetUnixFileMode(
                path,
                mode | UnixFileMode.UserExecute
                | UnixFileMode.GroupExecute
                | UnixFileMode.OtherExecute);
        }
        catch (PlatformNotSupportedException)
        {
            // A non-Unix runtime cannot carry execute bits; the file is still written.
        }
    }

    private static List<string> UnknownFiles(string game, HashSet<string> managed)
    {
        var unknown = new List<string>();
        foreach (var relative in TopLevelLoaderFiles)
        {
            var path = Path.Combine(game, relative);
            if (File.Exists(path) && !managed.Contains(relative))
                unknown.Add(relative);
        }
        var bepInEx = Path.Combine(game, "BepInEx");
        if (Directory.Exists(bepInEx) && !IsLink(bepInEx))
        {
            foreach (var file in EnumerateFilesWithoutLinks(bepInEx))
            {
                var relative = Path.GetRelativePath(game, file).Replace('\\', '/');
                if (!managed.Contains(relative))
                    unknown.Add(relative);
            }
        }
        var doorstopLibs = Path.Combine(game, "doorstop_libs");
        if (Directory.Exists(doorstopLibs) && !IsLink(doorstopLibs))
        {
            foreach (var file in EnumerateFilesWithoutLinks(doorstopLibs))
            {
                var relative = Path.GetRelativePath(game, file).Replace('\\', '/');
                if (!managed.Contains(relative))
                    unknown.Add(relative);
            }
        }
        return unknown;
    }

    private static IEnumerable<string> EnumerateFilesWithoutLinks(string root)
    {
        var pending = new Stack<string>();
        pending.Push(root);
        while (pending.Count > 0)
        {
            var directory = pending.Pop();
            foreach (var child in Directory.EnumerateDirectories(directory))
            {
                if (!IsLink(child))
                    pending.Push(child);
            }
            foreach (var file in Directory.EnumerateFiles(directory))
                yield return file;
        }
    }

    private static bool IsUnderLink(string game, string relative)
    {
        var current = game;
        var segments = relative.Replace('\\', '/').Split('/');
        for (var index = 0; index < segments.Length - 1; index++)
        {
            current = Path.Combine(current, segments[index]);
            if (!File.Exists(current) && !Directory.Exists(current))
                return false;
            if (IsLink(current))
                return true;
        }
        return false;
    }

    private static bool IsLink(string path) =>
        (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0
        || new DirectoryInfo(path).LinkTarget is not null;
}
