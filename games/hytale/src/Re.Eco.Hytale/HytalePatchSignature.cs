using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;

namespace Re.Eco.Hytale;

/// <summary>One file described by a wharf `.pwr.sig` signature: its relative path, size and the
/// MD5 of every 64 KiB block. The signature names the new container, so it is verified after a
/// patch is applied and before a completed build is recorded.</summary>
internal sealed record HytalePatchSignatureFile(
    string Path,
    long Size,
    IReadOnlyList<byte[]> Blocks);

/// <summary>Parses and enforces the wharf signature that Hytale publishes beside each PWR patch.
/// Wharf is a block signature, not a public-key signature: it detects a patch or tree that does
/// not produce the exact published container, not who published it.</summary>
internal sealed class HytalePatchSignature
{
    private const int Magic = 0x0FEF5F01;
    private const int BlockSize = 65536;
    private const int MaxContainerBytes = 32 * 1024 * 1024;
    private const int MaxBlockBytes = 64 * 1024 * 1024;

    private HytalePatchSignature(IReadOnlyList<HytalePatchSignatureFile> files) =>
        Files = files;

    public IReadOnlyList<HytalePatchSignatureFile> Files { get; }

    public static HytalePatchSignature Parse(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var bytes = File.ReadAllBytes(path);
        if (bytes.Length < 6
            || BinaryPrimitives.ReadInt32LittleEndian(bytes) != Magic)
        {
            throw new HytalePatchException(
                $"Patch signature '{System.IO.Path.GetFileName(path)}' has no wharf signature magic.");
        }

        var offset = 4;
        var header = ReadFrame(bytes, ref offset);
        var algorithm = ParseAlgorithm(header);
        using var decompressed = Decompress(bytes.AsSpan(offset), algorithm);
        var container = ReadFrame(decompressed)
            ?? throw new HytalePatchException("Patch signature has no container.");
        var files = ParseContainer(container);
        var expected = files.Sum(file => BlocksIn(file.Size));
        var blocks = new List<byte[]>(expected);
        while (ReadFrame(decompressed) is { } frame)
        {
            if (blocks.Count >= expected)
                throw new HytalePatchException("Patch signature contains extra block hashes.");
            blocks.Add(ParseBlockHash(frame));
        }

        if (blocks.Count != expected)
        {
            throw new HytalePatchException(
                $"Patch signature has {blocks.Count} block hashes, expected {expected}.");
        }

        var index = 0;
        var result = new List<HytalePatchSignatureFile>(files.Count);
        foreach (var file in files)
        {
            var count = BlocksIn(file.Size);
            result.Add(file with { Blocks = blocks.GetRange(index, count) });
            index += count;
        }

        return new HytalePatchSignature(ValidatePaths(result));
    }

    /// <summary>Hashes every file in the container and returns the number of files verified. The
    /// root is the exact tree the patch produced; a missing file, changed size or changed block
    /// hash is a mismatch.</summary>
    public async Task<int> VerifyAsync(string root, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        var fullRoot = System.IO.Path.GetFullPath(root);
        var prefix = fullRoot.EndsWith(
            System.IO.Path.DirectorySeparatorChar.ToString(),
            StringComparison.Ordinal)
            ? fullRoot
            : fullRoot + System.IO.Path.DirectorySeparatorChar;
        foreach (var file in Files)
        {
            ct.ThrowIfCancellationRequested();
            var relative = file.Path.Replace('/', System.IO.Path.DirectorySeparatorChar);
            var full = System.IO.Path.GetFullPath(System.IO.Path.Combine(fullRoot, relative));
            if (!full.StartsWith(prefix, PathComparison))
            {
                throw new HytalePatchException(
                    $"Patch signature path '{file.Path}' escapes the staged tree.");
            }

            var info = new FileInfo(full);
            if (!info.Exists)
            {
                throw new HytalePatchException(
                    $"Patch signature expects '{file.Path}', but the patched tree has no such file.");
            }
            if (info.Length != file.Size)
            {
                throw new HytalePatchException(
                    $"Patch signature expects '{file.Path}' to be {file.Size} bytes, but the "
                    + $"patched tree has {info.Length}.");
            }

            await using var stream = new FileStream(
                full,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read,
                64 * 1024,
                FileOptions.Asynchronous | FileOptions.SequentialScan);
            var buffer = new byte[BlockSize];
            for (var block = 0; block < file.Blocks.Count; block++)
            {
                var read = await ReadBlockAsync(stream, buffer, ct).ConfigureAwait(false);
                var actual = MD5.HashData(buffer.AsSpan(0, read));
                if (!actual.AsSpan().SequenceEqual(file.Blocks[block]))
                {
                    throw new HytalePatchException(
                        $"Patch signature mismatch in '{file.Path}' at block {block}.");
                }
            }
        }

        return Files.Count;
    }

    private static async Task<int> ReadBlockAsync(
        Stream stream,
        byte[] buffer,
        CancellationToken ct)
    {
        var total = 0;
        while (total < buffer.Length)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(total), ct).ConfigureAwait(false);
            if (read == 0)
                break;
            total += read;
        }
        return total;
    }

    private static IReadOnlyList<HytalePatchSignatureFile> ValidatePaths(
        IReadOnlyList<HytalePatchSignatureFile> files)
    {
        foreach (var file in files)
        {
            var path = file.Path.Replace('\\', '/');
            if (path.Length == 0 || path.StartsWith('/') || path.Split('/').Any(
                    part => part.Length == 0 || part == "." || part == ".."))
            {
                throw new HytalePatchException(
                    $"Patch signature contains an unsafe path '{file.Path}'.");
            }
        }
        return files;
    }

    private static int BlocksIn(long size) => size == 0
        ? 1
        : checked((int)((size + BlockSize - 1) / BlockSize));

    private static IReadOnlyList<HytalePatchSignatureFile> ParseContainer(
        ReadOnlySpan<byte> container)
    {
        var files = new List<HytalePatchSignatureFile>();
        var reader = new ProtoReader(container);
        while (reader.TryReadTag(out var field, out var wire))
        {
            if (field == 1 && wire == 2)
            {
                var file = reader.ReadBytes();
                files.Add(ParseFile(file));
            }
            else
            {
                reader.Skip(wire);
            }
        }
        return files;
    }

    private static HytalePatchSignatureFile ParseFile(ReadOnlySpan<byte> message)
    {
        string? path = null;
        long size = 0;
        var reader = new ProtoReader(message);
        while (reader.TryReadTag(out var field, out var wire))
        {
            if (field == 1 && wire == 2)
                path = Encoding.UTF8.GetString(reader.ReadBytes());
            else if (field == 3 && wire == 0)
                size = checked((long)reader.ReadVarint());
            else
                reader.Skip(wire);
        }

        if (string.IsNullOrWhiteSpace(path))
            throw new HytalePatchException("Patch signature contains a file without a path.");
        if (size < 0)
            throw new HytalePatchException($"Patch signature file '{path}' has a negative size.");
        return new HytalePatchSignatureFile(path, size, []);
    }

    private static byte[] ParseBlockHash(ReadOnlySpan<byte> message)
    {
        byte[]? strong = null;
        var reader = new ProtoReader(message);
        while (reader.TryReadTag(out var field, out var wire))
        {
            if (field == 2 && wire == 2)
                strong = reader.ReadBytes().ToArray();
            else
                reader.Skip(wire);
        }

        if (strong is not { Length: 16 })
        {
            throw new HytalePatchException(
                "Patch signature block has no 16-byte MD5 strong hash.");
        }
        return strong;
    }

    private static int ParseAlgorithm(ReadOnlySpan<byte> header)
    {
        var reader = new ProtoReader(header);
        while (reader.TryReadTag(out var field, out var wire))
        {
            if (field == 1 && wire == 2)
            {
                var settings = reader.ReadBytes();
                var settingsReader = new ProtoReader(settings);
                while (settingsReader.TryReadTag(out var setting, out var settingWire))
                {
                    if (setting == 1 && settingWire == 0)
                        return checked((int)settingsReader.ReadVarint());
                    settingsReader.Skip(settingWire);
                }
                return 0;
            }
            reader.Skip(wire);
        }
        return 0;
    }

    private static Stream Decompress(ReadOnlySpan<byte> payload, int algorithm) =>
        algorithm switch
        {
            0 => new MemoryStream(payload.ToArray(), writable: false),
            1 => new BrotliStream(new MemoryStream(payload.ToArray()), CompressionMode.Decompress),
            2 => new GZipStream(new MemoryStream(payload.ToArray()), CompressionMode.Decompress),
            _ => throw new HytalePatchException(
                $"Patch signature uses unsupported wharf compression {algorithm}."),
        };

    private static ReadOnlySpan<byte> ReadFrame(ReadOnlySpan<byte> bytes, ref int offset)
    {
        var length = ReadVarint(bytes, ref offset);
        if (length > MaxContainerBytes || length > bytes.Length - offset)
            throw new HytalePatchException("Patch signature frame is truncated or too large.");
        var frame = bytes.Slice(offset, checked((int)length));
        offset += checked((int)length);
        return frame;
    }

    private static byte[]? ReadFrame(Stream stream)
    {
        var length = ReadVarint(stream);
        if (length is null)
            return null;
        if (length > MaxBlockBytes)
            throw new HytalePatchException("Patch signature frame is too large.");
        var frame = new byte[length.Value];
        var read = 0;
        while (read < frame.Length)
        {
            var count = stream.Read(frame, read, frame.Length - read);
            if (count == 0)
                throw new HytalePatchException("Patch signature frame is truncated.");
            read += count;
        }
        return frame;
    }

    private static int ReadVarint(ReadOnlySpan<byte> bytes, ref int offset)
    {
        var value = 0;
        var shift = 0;
        while (true)
        {
            if (offset >= bytes.Length || shift > 28)
                throw new HytalePatchException("Patch signature contains an invalid varint.");
            var current = bytes[offset++];
            value |= (current & 0x7F) << shift;
            if ((current & 0x80) == 0)
                return value;
            shift += 7;
        }
    }

    private static int? ReadVarint(Stream stream)
    {
        var value = 0;
        var shift = 0;
        while (true)
        {
            var current = stream.ReadByte();
            if (current < 0)
                return shift == 0 && value == 0 ? null : throw new HytalePatchException(
                    "Patch signature ends inside a frame length.");
            value |= (current & 0x7F) << shift;
            if ((current & 0x80) == 0)
                return value;
            shift += 7;
            if (shift > 28)
                throw new HytalePatchException("Patch signature contains an invalid varint.");
        }
    }

    private static StringComparison PathComparison =>
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    private ref struct ProtoReader(ReadOnlySpan<byte> data)
    {
        private readonly ReadOnlySpan<byte> _data = data;
        private int _offset;

        public bool TryReadTag(out int field, out int wire)
        {
            field = 0;
            wire = 0;
            if (_offset >= _data.Length)
                return false;
            var tag = ReadVarint();
            field = checked((int)(tag >> 3));
            wire = checked((int)(tag & 7));
            if (field == 0)
                throw new HytalePatchException("Patch signature contains a zero protobuf field.");
            return true;
        }

        public ulong ReadVarint()
        {
            ulong value = 0;
            var shift = 0;
            while (true)
            {
                if (_offset >= _data.Length || shift > 63)
                    throw new HytalePatchException("Patch signature contains a truncated varint.");
                var current = _data[_offset++];
                value |= (ulong)(current & 0x7F) << shift;
                if ((current & 0x80) == 0)
                    return value;
                shift += 7;
            }
        }

        public ReadOnlySpan<byte> ReadBytes()
        {
            var length = checked((int)ReadVarint());
            if (length < 0 || length > _data.Length - _offset)
                throw new HytalePatchException("Patch signature contains a truncated field.");
            var value = _data.Slice(_offset, length);
            _offset += length;
            return value;
        }

        public void Skip(int wire)
        {
            switch (wire)
            {
                case 0:
                    ReadVarint();
                    return;
                case 1:
                    Advance(8);
                    return;
                case 2:
                    var length = checked((int)ReadVarint());
                    Advance(length);
                    return;
                case 5:
                    Advance(4);
                    return;
                default:
                    throw new HytalePatchException(
                        $"Patch signature contains unsupported protobuf wire type {wire}.");
            }
        }

        private void Advance(int count)
        {
            if (count < 0 || count > _data.Length - _offset)
                throw new HytalePatchException("Patch signature contains a truncated field.");
            _offset += count;
        }
    }
}
