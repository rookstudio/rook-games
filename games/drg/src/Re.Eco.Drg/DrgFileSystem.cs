using System.Runtime.InteropServices;
using Re.GameKit;

namespace Re.Eco.Drg;

/// <summary>Best-effort file cleanup shared by the mod store and its fetcher.</summary>
internal static class DrgFileSystem
{
    public static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Best effort; the operation result is the useful diagnostic.
        }
    }
}

/// <summary>Confines first-party launcher writes to one root and refuses a root or a final
/// component that is a symbolic link. The no-follow parent walk itself lives in
/// <see cref="ConfinedFileSet"/>; this helper only normalizes a path into its relative form and
/// keeps directory creation and recursive deletion from following a link.</summary>
internal static class DrgConfinement
{
    /// <summary>A normal file mode for a newly created launcher file.</summary>
    public static UnixFileMode? DefaultMode =>
        OperatingSystem.IsWindows() ? null : (UnixFileMode)0x1A4;

    /// <summary>Opens a confined set over <paramref name="root"/>, refusing a linked root.</summary>
    public static ConfinedFileSet Files(string root)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        RefuseLinkedPath(root, string.Empty);
        return new ConfinedFileSet(root);
    }

    /// <summary>The normalized, slash-separated path of <paramref name="path"/> below
    /// <paramref name="root"/>. A path outside the root is refused.</summary>
    public static string Relative(string root, string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var rootFull = Path.GetFullPath(root);
        var full = Path.GetFullPath(path);
        var relative = Path.GetRelativePath(rootFull, full);
        if (relative == "."
            || relative == ".."
            || relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal)
            || Path.IsPathRooted(relative))
        {
            throw new PathSafetyException($"'{path}' is outside '{root}'.");
        }
        return Normalize(relative);
    }

    /// <summary>Refuses a linked root or any linked component of <paramref name="path"/> below it.
    /// A component that does not exist yet is allowed.</summary>
    public static void EnsureNoLinks(string root, string path)
    {
        var rootFull = Path.GetFullPath(root);
        var relative = Path.IsPathRooted(path) ? Relative(rootFull, path) : Normalize(path);
        RefuseLinkedPath(rootFull, relative);
    }

    /// <summary>Creates one directory below <paramref name="root"/> after refusing a linked root or
    /// linked component. A final component that does not exist yet is allowed.</summary>
    public static void EnsureDirectory(string root, string? relative = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        var rootFull = Path.GetFullPath(root);
        RefuseLinkedPath(rootFull, string.Empty);
        if (string.IsNullOrEmpty(relative))
        {
            Directory.CreateDirectory(rootFull);
            return;
        }
        var normalized = Normalize(relative);
        RefuseLinkedPath(rootFull, normalized);
        using var set = Files(rootFull);
        set.CreateDirectory(normalized);
        set.Commit();
    }

    /// <summary>Writes one byte payload through a confined set. The existing destination mode is
    /// kept, otherwise a normal file mode is used.</summary>
    public static void WriteFile(
        string root,
        string relative,
        ReadOnlySpan<byte> bytes,
        UnixFileMode? mode = null)
    {
        var rootFull = Path.GetFullPath(root);
        var normalized = Normalize(relative);
        RefuseLinkedPath(rootFull, normalized);
        var full = Path.Combine(rootFull, ToNative(normalized));
        using var set = Files(root);
        set.Write(normalized, bytes, mode ?? ExistingMode(full) ?? DefaultMode);
        set.Commit();
    }

    /// <summary>Copies one source file into a confined destination without buffering it in
    /// memory. A missing destination mode falls back to the source mode.</summary>
    public static void CopyFile(
        string root,
        string relative,
        string source,
        bool replace = true)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(source);
        var rootFull = Path.GetFullPath(root);
        var normalized = Normalize(relative);
        RefuseLinkedPath(rootFull, normalized);
        var full = Path.Combine(rootFull, ToNative(normalized));
        using var input = new FileStream(
            source, FileMode.Open, FileAccess.Read, FileShare.Read,
            81920, FileOptions.SequentialScan);
        using var set = Files(root);
        set.Write(normalized, input, ExistingMode(full) ?? SourceMode(source) ?? DefaultMode, replace);
        set.Commit();
        CopyTimestamp(source, full);
    }

    /// <summary>Moves one file within a root by staging its bytes at the destination and unlinking
    /// the source in the same commit. Both the source and the root are refused when linked.</summary>
    public static void MoveFile(
        string root,
        string source,
        string destination,
        bool replace = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(source);
        ArgumentException.ThrowIfNullOrWhiteSpace(destination);
        var rootFull = Path.GetFullPath(root);
        var sourceRelative = Relative(rootFull, source);
        var destinationRelative = Relative(rootFull, destination);
        var sourceFull = Path.Combine(rootFull, ToNative(sourceRelative));
        var destinationFull = Path.Combine(rootFull, ToNative(destinationRelative));
        RefuseLinkedPath(rootFull, string.Empty);
        RefuseLinkedPath(rootFull, sourceRelative);
        RefuseLinkedPath(rootFull, destinationRelative);
        var mode = SourceMode(sourceFull) ?? DefaultMode;
        var timestamp = LastWriteUtc(sourceFull);
        using var set = Files(rootFull);
        using (var input = new FileStream(
            sourceFull, FileMode.Open, FileAccess.Read, FileShare.Read,
            81920, FileOptions.SequentialScan))
        {
            set.Write(destinationRelative, input, mode, replace);
        }
        set.Remove(sourceRelative);
        set.Commit();
        if (timestamp is { } time)
            TrySetLastWriteUtc(destinationFull, time);
    }

    /// <summary>Deletes one file below <paramref name="root"/> through a confined set, so the
    /// final unlink runs through the same no-follow parent walk as a write.</summary>
    public static void DeleteFile(string root, string path)
    {
        var relative = Relative(root, path);
        RefuseLinkedPath(Path.GetFullPath(root), relative);
        using var set = Files(root);
        set.Remove(relative);
        set.Commit();
    }

    /// <summary>Best-effort <see cref="DeleteFile"/> for cleanup paths.</summary>
    public static void TryDeleteFile(string root, string path)
    {
        try
        {
            DeleteFile(root, path);
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or PathSafetyException)
        {
            // Best effort; the caller keeps the operation result.
        }
    }

    /// <summary>Recursively deletes one directory below <paramref name="root"/>. Files are
    /// unlinked by one confined set; each directory is removed with a non-recursive
    /// <c>unlinkat(..., AT_REMOVEDIR)</c> through the same no-follow parent walk on Linux. A tree
    /// containing a symbolic link, or a component swapped for one before commit, is refused
    /// instead of followed.</summary>
    public static void DeleteDirectory(string root, string relative)
    {
        var rootFull = Path.GetFullPath(root);
        RefuseLinkedPath(rootFull, string.Empty);
        var relativePath = Path.IsPathRooted(relative)
            ? Relative(rootFull, relative)
            : Normalize(relative);
        if (relativePath.Length == 0)
            throw new PathSafetyException($"Refusing to delete the confined root '{root}'.");
        RefuseLinkedPath(rootFull, relativePath);
        var full = Path.Combine(rootFull, ToNative(relativePath));
        if (!Directory.Exists(full))
            return;
        var files = new List<string>();
        var directories = new List<string>();
        CollectForDelete(full, relativePath, files, directories);
        if (files.Count > 0)
        {
            using var set = Files(rootFull);
            foreach (var file in files)
                set.Remove(file);
            set.Commit();
        }
        foreach (var directory in directories)
            RemoveDirectoryNoFollow(rootFull, directory);
    }

    /// <summary>Best-effort <see cref="DeleteDirectory"/> for cleanup paths.</summary>
    public static void TryDeleteDirectory(string root, string path)
    {
        try
        {
            var rootFull = Path.GetFullPath(root);
            var full = Path.IsPathRooted(path) ? path : Path.Combine(rootFull, path);
            DeleteDirectory(rootFull, Relative(rootFull, full));
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or PathSafetyException)
        {
            // Best effort; cache cleanup must not mask the source result.
        }
    }

    private static void CollectForDelete(
        string full,
        string relative,
        List<string> files,
        List<string> directories)
    {
        foreach (var entry in Directory.EnumerateFileSystemEntries(full))
        {
            if (IsLinked(entry))
                throw new PathSafetyException($"'{entry}' is a symbolic link.");
            var child = relative + "/" + Path.GetFileName(entry);
            if (Directory.Exists(entry))
                CollectForDelete(entry, child, files, directories);
            else if (File.Exists(entry))
                files.Add(child);
        }
        directories.Add(relative);
    }

    private static void RemoveDirectoryNoFollow(string root, string relative)
    {
        var rootFull = Path.GetFullPath(root);
        if (!OperatingSystem.IsLinux())
        {
            // Portable fallback: the component check above is lexical plus reparse inspection;
            // only Linux gets the descriptor-relative AT_REMOVEDIR walk.
            var portable = Path.Combine(rootFull, ToNative(relative));
            RefuseLinkedPath(rootFull, relative);
            if (Directory.Exists(portable))
                Directory.Delete(portable, recursive: false);
            return;
        }
        var nativeRelative = relative.Replace('/', Path.DirectorySeparatorChar);
        var parent = Path.GetDirectoryName(nativeRelative);
        var name = Path.GetFileName(nativeRelative);
        if (string.IsNullOrEmpty(name))
            throw new PathSafetyException($"'{relative}' has no directory name.");
        var handle = Native.open(
            rootFull, Native.ODirectory | Native.ONoFollow | Native.OCloseOnExec);
        if (handle < 0)
        {
            var error = Marshal.GetLastPInvokeError();
            if (error == Native.ENoEnt)
                return;
            throw Native.Error($"cannot open '{rootFull}'", error);
        }
        try
        {
            if (!string.IsNullOrEmpty(parent) && parent != ".")
            {
                foreach (var segment in parent.Split(
                    Path.DirectorySeparatorChar,
                    StringSplitOptions.RemoveEmptyEntries))
                {
                    var next = Native.openat(
                        handle,
                        segment,
                        Native.ODirectory | Native.ONoFollow | Native.OCloseOnExec,
                        0);
                    if (next < 0)
                        throw Native.Error($"cannot open '{segment}' below '{relative}'");
                    _ = Native.close(handle);
                    handle = next;
                }
            }
            if (Native.unlinkat(handle, name, Native.ATRemoveDir) != 0)
            {
                var error = Marshal.GetLastPInvokeError();
                if (error != Native.ENoEnt)
                    throw Native.Error($"cannot remove directory '{relative}'", error);
            }
        }
        finally
        {
            _ = Native.close(handle);
        }
    }

    /// <summary>The Unix mode of an existing file, or null on Windows or a missing path.</summary>
    public static UnixFileMode? ExistingMode(string path)
    {
        if (OperatingSystem.IsWindows())
            return null;
        try
        {
            return File.Exists(path) ? File.GetUnixFileMode(path) : null;
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or NotSupportedException)
        {
            return null;
        }
    }

    /// <summary>Copies the last-write time of <paramref name="source"/> to
    /// <paramref name="destination"/> when the destination exists.</summary>
    public static void CopyTimestamp(string source, string destination)
    {
        if (LastWriteUtc(source) is { } time)
            TrySetLastWriteUtc(destination, time);
    }

    private static UnixFileMode? SourceMode(string path) => ExistingMode(path);

    private static DateTime? LastWriteUtc(string path)
    {
        try
        {
            return File.Exists(path) ? File.GetLastWriteTimeUtc(path) : null;
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or NotSupportedException)
        {
            return null;
        }
    }

    private static void TrySetLastWriteUtc(string path, DateTime time)
    {
        try
        {
            File.SetLastWriteTimeUtc(path, time);
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or NotSupportedException)
        {
            // Timestamp restoration is advisory; the bytes are already committed.
        }
    }

    private static void RefuseLinkedPath(string root, string relative)
    {
        var current = Path.GetFullPath(root);
        if (IsLinked(current))
            throw new PathSafetyException($"'{current}' is a symbolic link.");
        if (string.IsNullOrEmpty(relative))
            return;
        foreach (var segment in Normalize(relative).Split('/'))
        {
            if (segment.Length == 0)
                continue;
            current = Path.Combine(current, segment);
            if (IsLinked(current))
                throw new PathSafetyException($"'{current}' is a symbolic link.");
        }
    }

    private static bool IsLinked(string path)
    {
        try
        {
            if (new FileInfo(path).LinkTarget is not null)
                return true;
            return Directory.Exists(path)
                ? (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0
                : File.Exists(path)
                    && (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or NotSupportedException)
        {
            return false;
        }
    }

    private static string Normalize(string relative)
    {
        var value = relative.Replace('\\', '/');
        if (value.Length == 0)
            return value;
        if (value.StartsWith('/') || Path.IsPathRooted(value))
            throw new PathSafetyException($"'{relative}' is an absolute path.");
        var segments = value.Split('/');
        if (segments.Any(segment => segment == ".."))
            throw new PathSafetyException($"'{relative}' escapes its confined root.");
        return string.Join('/', segments.Where(segment => segment.Length > 0 && segment != "."));
    }

    private static string ToNative(string relative) =>
        relative.Replace('/', Path.DirectorySeparatorChar);

    private static class Native
    {
        internal const int ODirectory = 0x10000;
        internal const int ONoFollow = 0x20000;
        internal const int OCloseOnExec = 0x80000;
        internal const int ATRemoveDir = 0x200;
        internal const int ENoEnt = 2;

        [DllImport("libc", SetLastError = true)]
        internal static extern int open(string path, int flags);

        [DllImport("libc", SetLastError = true)]
        internal static extern int openat(int dirfd, string path, int flags, int mode);

        [DllImport("libc", SetLastError = true)]
        internal static extern int unlinkat(int dirfd, string path, int flags);

        [DllImport("libc", SetLastError = true)]
        internal static extern int close(int fd);

        internal static IOException Error(string message, int? error = null) =>
            new(message, new System.ComponentModel.Win32Exception(
                error ?? Marshal.GetLastPInvokeError()));
    }
}
