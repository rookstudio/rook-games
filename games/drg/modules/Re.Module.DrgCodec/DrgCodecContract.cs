using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Re.Abi;
using Re.Eco.Drg;
using UAssetAPI;

namespace Re.Module.DrgCodec;

/// <summary>Handles the bounded <c>inspect</c>, <c>extract</c> and <c>pack</c> operations of the
/// DRG pak codec contract. Every request and reply is strict bounded JSON; large listings and
/// manifests cross as bounded files under the caller's work directory and resolve through
/// <see cref="ExtensionOperationScope"/> when a guest caller is active.</summary>
internal static class DrgCodecContract
{
    internal const string DescriptorText =
        """{"name":"drg-pak-codec","kind":"unreal-pak","format":"v11-zlib"}""";

    internal static ValueTask<ExtensionOperationReply> HandleAsync(
        string cacheRoot,
        string operation,
        ReadOnlyMemory<byte> request,
        CancellationToken ct)
    {
        if (ct.IsCancellationRequested)
            return ValueTask.FromCanceled<ExtensionOperationReply>(ct);
        return operation switch
        {
            DrgPakCodecContract.InspectOperation =>
                ValueTask.FromResult(Inspect(cacheRoot, request, ct)),
            DrgPakCodecContract.ExtractOperation =>
                ValueTask.FromResult(Extract(cacheRoot, request, ct)),
            DrgPakCodecContract.PackOperation =>
                ValueTask.FromResult(Pack(cacheRoot, request, ct)),
            _ => ValueTask.FromResult(ExtensionOperationReply.Failure(
                "extension.operation-unknown",
                $"The DRG pak codec contract does not declare operation '{operation}'.")),
        };
    }

    private static ExtensionOperationReply Inspect(
        string cacheRoot,
        ReadOnlyMemory<byte> request,
        CancellationToken ct)
    {
        string pakPath;
        string workDirectory;
        try
        {
            (pakPath, workDirectory) = DrgPakCodecContract.ParseInspectRequest(request);
        }
        catch (Exception exception) when (exception is InvalidDataException or ArgumentException)
        {
            return Failure(DrgPakCodecContract.RequestInvalidCode, exception.Message);
        }
        try
        {
            ct.ThrowIfCancellationRequested();
            var pak = ResolveReadableFile(pakPath);
            var workDir = EnsureWritableDirectory(workDirectory);
            var sha256 = Sha256File(pak);
            var size = new FileInfo(pak).Length;
            DrgCodecNative.Ensure(cacheRoot);
            string version;
            string mountPoint;
            IReadOnlyList<string> files;
            using (var stream = new FileStream(
                pak, FileMode.Open, FileAccess.Read, FileShare.Read, 81920,
                FileOptions.SequentialScan))
            {
                var reader = new PakBuilder().Reader(stream);
                try
                {
                    version = reader.GetVersion().ToString();
                    mountPoint = reader.GetMountPoint();
                    files = reader.Files();
                }
                finally
                {
                    reader.Dispose();
                }
            }
            var listingBytes = DrgPakCodecContract.SerializeListing(files);
            var listingPath = Path.Combine(
                workDir, "pak-listing-" + Guid.NewGuid().ToString("n") + ".json");
            var resolvedListing = ResolveWritableFile(listingPath);
            if (!IsWithin(workDir, resolvedListing))
                throw new InvalidDataException("The pak listing path escapes the work directory.");
            WriteAtomic(resolvedListing, listingBytes);
            return ExtensionOperationReply.Success(
                DrgPakCodecContract.SerializeInspectReply(
                    resolvedListing, version, mountPoint, sha256, size, files.Count));
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (exception is not OperationCanceledException
            and not OutOfMemoryException)
        {
            return Failure(DrgPakCodecContract.InspectInvalidCode, exception.Message);
        }
    }

    private static ExtensionOperationReply Extract(
        string cacheRoot,
        ReadOnlyMemory<byte> request,
        CancellationToken ct)
    {
        string pakPath;
        string manifestPath;
        string outputRoot;
        try
        {
            (pakPath, manifestPath, outputRoot) = DrgPakCodecContract.ParseExtractRequest(request);
        }
        catch (Exception exception) when (exception is InvalidDataException or ArgumentException)
        {
            return Failure(DrgPakCodecContract.RequestInvalidCode, exception.Message);
        }
        try
        {
            ct.ThrowIfCancellationRequested();
            var pak = ResolveReadableFile(pakPath);
            var manifest = ResolveReadableFile(manifestPath);
            var root = EnsureWritableDirectory(outputRoot);
            var manifestBytes = ReadBoundedFile(
                manifest, DrgPakCodecContract.MaxManifestBytes, "manifest");
            var entries = DrgPakCodecContract.ParseManifest(manifestBytes);
            DrgCodecNative.Ensure(cacheRoot);
            using var stream = new FileStream(
                pak, FileMode.Open, FileAccess.Read, FileShare.Read, 81920,
                FileOptions.SequentialScan);
            var reader = new PakBuilder().Reader(stream);
            try
            {
                foreach (var entry in entries)
                {
                    ct.ThrowIfCancellationRequested();
                    var target = PrepareTarget(root, entry.RelativePath);
                    byte[]? bytes;
                    try
                    {
                        bytes = reader.Get(stream, entry.RawPath);
                    }
                    catch (Exception exception) when (exception is not OperationCanceledException
                        and not OutOfMemoryException)
                    {
                        throw new InvalidDataException(
                            $"Cannot read pak entry '{entry.RawPath}'.", exception);
                    }
                    if (bytes is null)
                    {
                        throw new InvalidDataException(
                            $"The pak does not contain entry '{entry.RawPath}'.");
                    }
                    WriteAtomic(target, bytes);
                }
            }
            finally
            {
                reader.Dispose();
            }
            return ExtensionOperationReply.Success(
                DrgPakCodecContract.SerializeExtractReply(entries.Count));
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (exception is not OperationCanceledException
            and not OutOfMemoryException)
        {
            return Failure(DrgPakCodecContract.ExtractInvalidCode, exception.Message);
        }
    }

    private static ExtensionOperationReply Pack(
        string cacheRoot,
        ReadOnlyMemory<byte> request,
        CancellationToken ct)
    {
        string inputRoot;
        string outputPath;
        string mountPoint;
        try
        {
            (inputRoot, outputPath, mountPoint) = DrgPakCodecContract.ParsePackRequest(request);
        }
        catch (Exception exception) when (exception is InvalidDataException or ArgumentException)
        {
            return Failure(DrgPakCodecContract.RequestInvalidCode, exception.Message);
        }
        try
        {
            ct.ThrowIfCancellationRequested();
            var input = ResolveReadableDirectory(inputRoot);
            var output = ResolveWritableFile(outputPath);
            if (IsWithin(input, output))
                throw new InvalidDataException("The pak output path is inside the input directory.");
            var files = EnumerateInputFiles(input, ct);
            DrgCodecNative.Ensure(cacheRoot);
            var outputDirectory = Path.GetDirectoryName(output)
                ?? throw new InvalidDataException("The pak output path has no parent directory.");
            var temporary = Path.Combine(
                outputDirectory,
                "." + Path.GetFileName(output) + ".tmp-" + Guid.NewGuid().ToString("n"));
            var resolvedTemporary = ResolveWritableFile(temporary);
            if (!IsWithin(outputDirectory, resolvedTemporary))
                throw new InvalidDataException("The temporary pak path escapes the output directory.");
            try
            {
                using (var stream = new FileStream(
                    resolvedTemporary, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
                {
                    var writer = new PakBuilder()
                        .Compression([PakCompression.Zlib])
                        .Writer(stream, PakVersion.V11, mountPoint);
                    foreach (var (relative, path) in files)
                    {
                        ct.ThrowIfCancellationRequested();
                        byte[] bytes;
                        try
                        {
                            bytes = File.ReadAllBytes(path);
                        }
                        catch (Exception exception) when (exception is IOException
                            or UnauthorizedAccessException)
                        {
                            throw new InvalidDataException(
                                $"Cannot read pak input '{relative}'.", exception);
                        }
                        writer.WriteFile(relative, bytes);
                    }
                    writer.WriteIndex();
                    stream.Flush(flushToDisk: true);
                }
                File.Move(resolvedTemporary, output, overwrite: true);
            }
            catch
            {
                TryDelete(resolvedTemporary);
                throw;
            }
            var size = new FileInfo(output).Length;
            var sha256 = Sha256File(output);
            return ExtensionOperationReply.Success(
                DrgPakCodecContract.SerializePackReply(size, sha256));
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (exception is not OperationCanceledException
            and not OutOfMemoryException)
        {
            return Failure(DrgPakCodecContract.PackInvalidCode, exception.Message);
        }
    }

    private static string PrepareTarget(string outputRoot, string relative)
    {
        var segments = relative.Split('/');
        var current = outputRoot;
        for (var index = 0; index < segments.Length - 1; index++)
        {
            var child = Path.Combine(current, segments[index]);
            current = EnsureWritableDirectory(child);
            if (!IsWithin(outputRoot, current))
                throw new InvalidDataException("The extract target escapes the output directory.");
        }
        var target = Path.Combine(current, segments[^1]);
        var resolved = ResolveWritableFile(target);
        if (!IsWithin(outputRoot, resolved))
            throw new InvalidDataException("The extract target escapes the output directory.");
        return resolved;
    }

    private static List<(string Relative, string Path)> EnumerateInputFiles(
        string root,
        CancellationToken ct)
    {
        var files = new List<(string Relative, string Path)>();
        var pending = new Stack<string>();
        pending.Push(root);
        while (pending.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            var directory = pending.Pop();
            string[] entries;
            try
            {
                entries = Directory.GetFileSystemEntries(directory);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                throw new InvalidDataException(
                    "Cannot enumerate the pak input directory.", exception);
            }
            Array.Sort(entries, StringComparer.Ordinal);
            foreach (var entry in entries)
            {
                ct.ThrowIfCancellationRequested();
                if (IsLink(entry))
                    throw new InvalidDataException("The pak input contains a symbolic link.");
                if (Directory.Exists(entry))
                {
                    pending.Push(entry);
                    continue;
                }
                if (!IsRegularFile(entry))
                    throw new InvalidDataException("The pak input contains a special file.");
                if (files.Count >= DrgPakCodecContract.MaxEntries)
                {
                    throw new InvalidDataException(
                        $"The pak input exceeds {DrgPakCodecContract.MaxEntries} files.");
                }
                var relative = Path.GetRelativePath(root, entry).Replace('\\', '/');
                relative = DrgPakCodecContract.NormalizeRelativePath(relative);
                files.Add((relative, entry));
            }
        }
        files.Sort((left, right) => StringComparer.Ordinal.Compare(left.Relative, right.Relative));
        return files;
    }

    private static string ResolveReadableFile(string path)
    {
        if (!Path.IsPathFullyQualified(path))
            throw new InvalidDataException("The path is not absolute.");
        var resolved = ExtensionOperationScope.Current is { } scope
            ? scope.ResolveReadableFile(path)
            : Path.GetFullPath(path);
        if (!Path.IsPathFullyQualified(resolved))
            throw new InvalidDataException("The resolved path is not absolute.");
        EnsureNoLinks(resolved);
        if (!File.Exists(resolved) || Directory.Exists(resolved))
            throw new InvalidDataException("The readable file does not exist.");
        return resolved;
    }

    private static string ResolveReadableDirectory(string path)
    {
        if (!Path.IsPathFullyQualified(path))
            throw new InvalidDataException("The path is not absolute.");
        var resolved = ExtensionOperationScope.Current is { } scope
            ? scope.ResolveReadableDirectory(path)
            : Path.GetFullPath(path);
        if (!Path.IsPathFullyQualified(resolved))
            throw new InvalidDataException("The resolved path is not absolute.");
        EnsureNoLinks(resolved);
        if (!Directory.Exists(resolved))
            throw new InvalidDataException("The readable directory does not exist.");
        return resolved;
    }

    private static string EnsureWritableDirectory(string path)
    {
        if (!Path.IsPathFullyQualified(path))
            throw new InvalidDataException("The path is not absolute.");
        var scope = ExtensionOperationScope.Current;
        var resolved = scope is null
            ? Path.GetFullPath(path)
            : scope.ResolveWritableDirectory(path);
        if (!Path.IsPathFullyQualified(resolved))
            throw new InvalidDataException("The resolved path is not absolute.");
        EnsureNoLinks(resolved);
        if (File.Exists(resolved))
            throw new InvalidDataException("The writable directory target is a file.");
        if (!Directory.Exists(resolved))
        {
            var parent = Path.GetDirectoryName(resolved);
            if (parent is null || !Directory.Exists(parent))
                throw new InvalidDataException("The writable directory parent does not exist.");
            Directory.CreateDirectory(resolved);
            resolved = scope is null
                ? Path.GetFullPath(resolved)
                : scope.ResolveWritableDirectory(resolved);
            if (!Path.IsPathFullyQualified(resolved))
                throw new InvalidDataException("The resolved path is not absolute.");
            EnsureNoLinks(resolved);
        }
        return resolved;
    }

    private static string ResolveWritableFile(string path)
    {
        if (!Path.IsPathFullyQualified(path))
            throw new InvalidDataException("The path is not absolute.");
        var resolved = ExtensionOperationScope.Current is { } scope
            ? scope.ResolveWritableFile(path)
            : Path.GetFullPath(path);
        if (!Path.IsPathFullyQualified(resolved))
            throw new InvalidDataException("The resolved path is not absolute.");
        EnsureNoLinks(resolved);
        if (Directory.Exists(resolved))
            throw new InvalidDataException("The writable file target is a directory.");
        var parent = Path.GetDirectoryName(resolved);
        if (parent is null || !Directory.Exists(parent))
            throw new InvalidDataException("The writable file parent does not exist.");
        return resolved;
    }

    private static void EnsureNoLinks(string fullPath)
    {
        var root = Path.GetPathRoot(fullPath);
        if (string.IsNullOrEmpty(root))
            throw new InvalidDataException("The path has no filesystem root.");
        var current = root;
        foreach (var segment in fullPath[root.Length..].Split(
                     [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar],
                     StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Combine(current, segment);
            if (IsLink(current))
                throw new InvalidDataException("The path traverses a symbolic link.");
        }
    }

    private static bool IsLink(string path)
    {
        try
        {
            if (new FileInfo(path).LinkTarget is not null
                || new DirectoryInfo(path).LinkTarget is not null)
            {
                return true;
            }
            if (!File.Exists(path) && !Directory.Exists(path))
                return false;
            return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or NotSupportedException)
        {
            throw new InvalidDataException("The path cannot be inspected for links.", exception);
        }
    }

    private static bool IsRegularFile(string path)
    {
        if (OperatingSystem.IsLinux() && LinuxFileType.TryGetType(path, out var type))
            return type == LinuxFileType.RegularFile;
        if (!File.Exists(path) || Directory.Exists(path))
            return false;
        try
        {
            var info = new FileInfo(path);
            if (info.LinkTarget is not null)
                return false;
            var attributes = info.Attributes;
            return (attributes & (FileAttributes.ReparsePoint | FileAttributes.Device)) == 0;
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or NotSupportedException)
        {
            return false;
        }
    }

    private static byte[] ReadBoundedFile(string path, int maxBytes, string name)
    {
        if (new FileInfo(path).LinkTarget is not null)
            throw new InvalidDataException($"The {name} file is a symbolic link.");
        if (!File.Exists(path))
            throw new InvalidDataException($"The {name} file does not exist.");
        if (new FileInfo(path).Length > maxBytes)
            throw new InvalidDataException($"The {name} file exceeds {maxBytes} bytes.");
        using var stream = new FileStream(
            path, FileMode.Open, FileAccess.Read, FileShare.Read, 81920,
            FileOptions.SequentialScan);
        using var memory = new MemoryStream();
        var buffer = new byte[81920];
        int read;
        while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
        {
            if (memory.Length + read > maxBytes)
                throw new InvalidDataException($"The {name} file exceeds {maxBytes} bytes.");
            memory.Write(buffer, 0, read);
        }
        return memory.ToArray();
    }

    private static string Sha256File(string path)
    {
        using var stream = new FileStream(
            path, FileMode.Open, FileAccess.Read, FileShare.Read, 81920,
            FileOptions.SequentialScan);
        return Convert.ToHexStringLower(SHA256.HashData(stream));
    }

    private static void WriteAtomic(string path, byte[] bytes)
    {
        var directory = Path.GetDirectoryName(path)
            ?? throw new InvalidDataException("The target path has no parent directory.");
        var temporary = Path.Combine(
            directory, "." + Path.GetFileName(path) + ".tmp-" + Guid.NewGuid().ToString("n"));
        try
        {
            using (var stream = new FileStream(
                temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(bytes);
            }
            File.Move(temporary, path, overwrite: true);
        }
        catch
        {
            TryDelete(temporary);
            throw;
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
            // Best effort cleanup of a failed temporary file.
        }
    }

    private static bool IsWithin(string root, string path)
    {
        var rootFull = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        if (string.Equals(rootFull, full, StringComparison.Ordinal))
            return true;
        var relative = Path.GetRelativePath(rootFull, full);
        return relative != ".."
            && !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal)
            && !relative.StartsWith(".." + Path.AltDirectorySeparatorChar, StringComparison.Ordinal)
            && !Path.IsPathRooted(relative);
    }

    private static ExtensionOperationReply Failure(string code, string? message) =>
        ExtensionOperationReply.Failure(code, Bound(message));

    private static string Bound(string? message)
    {
        if (string.IsNullOrWhiteSpace(message))
            return "The DRG pak codec operation failed.";
        return message.Length <= 512 ? message : message[..512];
    }

    private static class LinuxFileType
    {
        internal const ushort RegularFile = 0x8000;

        private const int AtFdcwd = -100;
        private const int AtSymlinkNofollow = 0x100;
        private const uint StatxType = 0x1;
        private const ushort TypeMask = 0xF000;

        internal static bool TryGetType(string path, out ushort type)
        {
            type = 0;
            try
            {
                if (Statx(AtFdcwd, path, AtSymlinkNofollow, StatxType, out var buffer) != 0)
                    return false;
                if ((buffer.Mask & StatxType) == 0)
                    return false;
                type = (ushort)(buffer.Mode & TypeMask);
                return true;
            }
            catch (Exception exception) when (exception is DllNotFoundException
                or EntryPointNotFoundException
                or MarshalDirectiveException)
            {
                return false;
            }
        }

        [StructLayout(LayoutKind.Explicit, Size = 256)]
        private struct StatxBuffer
        {
            [FieldOffset(0)]
            public uint Mask;

            [FieldOffset(28)]
            public ushort Mode;
        }

        [DllImport("libc", EntryPoint = "statx", SetLastError = true, ExactSpelling = true)]
        private static extern int Statx(
            int dirfd,
            [MarshalAs(UnmanagedType.LPUTF8Str)] string pathname,
            int flags,
            uint mask,
            out StatxBuffer buffer);
    }
}
