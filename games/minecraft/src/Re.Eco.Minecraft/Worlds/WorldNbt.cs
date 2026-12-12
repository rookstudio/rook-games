using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;

namespace Re.Eco.Minecraft.Worlds;

/// <summary>The fields a launcher reads from a world's <c>level.dat</c>. It is deliberately a small
/// projection of NBT: enough to list, identify, re-import and copy a world, never a general NBT
/// model a game could write back through.</summary>
internal sealed record WorldLevelData(
    string? LevelName,
    long? Seed,
    int? GameType,
    int? Difficulty,
    bool Hardcore,
    string? VersionName,
    int? DataVersion,
    long? LastPlayedMillis);

/// <summary>Reads the bounded subset of Minecraft's NBT <c>level.dat</c> this product needs. The
/// reader is hardened like every other parser here: depth, node count, string length and total
/// decompressed bytes are capped before allocation, arrays are skipped instead of materialized,
/// and a malformed world is reported as an unreadable world rather than failing a whole listing.</summary>
internal static class WorldNbt
{
    private const int MaxDepth = 64;
    private const int MaxNodes = 500_000;
    private const long MaxDecompressedBytes = 64L << 20;

    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);

    /// <summary>Reads one world's <c>level.dat</c>, or explains why it could not be read.</summary>
    public static bool TryRead(
        string levelDatPath,
        out WorldLevelData? data,
        out string? error)
    {
        data = null;
        error = null;
        try
        {
            using var file = new FileStream(
                levelDatPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            data = Read(file);
            return true;
        }
        catch (Exception exception) when (exception is IOException
            or InvalidDataException
            or UnauthorizedAccessException
            or ArgumentException)
        {
            error = exception.Message;
            return false;
        }
    }

    /// <summary>Reads a <c>level.dat</c> stream, decompressing gzip when the header asks for it.
    /// The stream is consumed and left open by the caller; the returned projection carries only
    /// scalar values.</summary>
    public static WorldLevelData Read(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        if (!stream.CanSeek)
        {
            // The reader has to peek two bytes to recognize gzip; a non-seekable stream is buffered
            // once under the same budget rather than requiring every caller to provide a file.
            using var buffer = new MemoryStream();
            var chunk = new byte[8192];
            long total = 0;
            int read;
            while ((read = stream.Read(chunk, 0, chunk.Length)) > 0)
            {
                total += read;
                if (total > MaxDecompressedBytes)
                    throw new InvalidDataException(
                        $"The level.dat expands past the {MaxDecompressedBytes}-byte read budget.");
                buffer.Write(chunk, 0, read);
            }
            buffer.Position = 0;
            return Read(buffer);
        }

        Span<byte> magic = stackalloc byte[2];
        var length = stream.Read(magic);
        if (length < 2)
            throw new InvalidDataException("The level.dat is shorter than its NBT header.");

        GZipStream? gzip = null;
        Stream payload = stream;
        try
        {
            if (stream.CanSeek)
                stream.Position = 0;
            else if (magic[0] != 0x1f || magic[1] != 0x8b)
                throw new InvalidDataException(
                    "A non-seekable level.dat must be gzip-compressed.");

            if (magic[0] == 0x1f && magic[1] == 0x8b)
            {
                gzip = new GZipStream(stream, CompressionMode.Decompress, leaveOpen: true);
                payload = gzip;
            }

            var reader = new NbtReader(payload);
            if (reader.ReadByte() != 10)
                throw new InvalidDataException("The level.dat root is not an NBT compound.");
            reader.ReadString(); // the root compound's own name is conventionally empty
            var root = reader.ReadCompound(0);
            if (root is not Dictionary<string, object?> rootValues
                || !rootValues.TryGetValue("Data", out var dataValue)
                || dataValue is not Dictionary<string, object?> data)
            {
                throw new InvalidDataException("The level.dat has no Data compound.");
            }

            return new WorldLevelData(
                String(data, "LevelName"),
                Long(data, "RandomSeed"),
                Int(data, "GameType"),
                Int(data, "Difficulty"),
                IsPositive(data, "hardcore"),
                data.TryGetValue("Version", out var version)
                    && version is Dictionary<string, object?> versionValues
                    ? String(versionValues, "Name")
                    : null,
                Int(data, "DataVersion"),
                Long(data, "LastPlayed"));
        }
        finally
        {
            gzip?.Dispose();
        }
    }

    private static string? String(Dictionary<string, object?> values, string name) =>
        values.TryGetValue(name, out var value) ? value as string : null;

    private static long? Long(Dictionary<string, object?> values, string name) =>
        values.TryGetValue(name, out var value) ? value as long? : null;

    private static int? Int(Dictionary<string, object?> values, string name) =>
        values.TryGetValue(name, out var value)
            ? value switch
            {
                sbyte number => number,
                byte number => number,
                short number => number,
                int number => number,
                long number when number is >= int.MinValue and <= int.MaxValue => (int)number,
                _ => null,
            }
            : null;

    /// <summary>Minecraft writes several booleans as a TAG_Byte, while older or third-party tools
    /// write a TAG_Int; accepting every integral width keeps a world readable without mislabelling a
    /// hardcore save.</summary>
    private static bool IsPositive(Dictionary<string, object?> values, string name) =>
        Int(values, name) is > 0;

    /// <summary>One sequential NBT cursor: every primitive is read exactly, every array is skipped,
    /// and the three budgets (nodes, depth, bytes) are charged before a collection is allocated.</summary>
    private sealed class NbtReader(Stream stream)
    {
        private readonly byte[] _scratch = new byte[8192];
        private long _bytes;
        private int _nodes;

        public byte ReadByte()
        {
            Charge(1);
            var value = stream.ReadByte();
            if (value < 0)
                throw new InvalidDataException("The level.dat ended mid-tag.");
            return (byte)value;
        }

        public string ReadString()
        {
            var length = ReadUInt16();
            if (length == 0)
                return string.Empty;
            var buffer = new byte[length];
            ReadExactly(buffer);
            return Utf8.GetString(buffer);
        }

        public object? ReadCompound(int depth)
        {
            if (depth > MaxDepth)
                throw new InvalidDataException("The level.dat nests compounds too deeply.");
            ChargeNode();
            var values = new Dictionary<string, object?>(StringComparer.Ordinal);
            while (true)
            {
                var type = ReadByte();
                if (type == 0)
                    return values;
                var name = ReadString();
                values[name] = ReadPayload(type, depth + 1);
            }
        }

        private object? ReadPayload(byte type, int depth)
        {
            switch (type)
            {
                case 1:
                    return (sbyte)ReadByte();
                case 2:
                    return ReadInt16();
                case 3:
                    return ReadInt32();
                case 4:
                    return ReadInt64();
                case 5:
                    return BitConverter.Int32BitsToSingle(ReadInt32());
                case 6:
                    return BitConverter.Int64BitsToDouble(ReadInt64());
                case 7:
                    return SkipArray(1);
                case 8:
                    return ReadString();
                case 9:
                    return ReadList(depth);
                case 10:
                    return ReadCompound(depth);
                case 11:
                    return SkipArray(4);
                case 12:
                    return SkipArray(8);
                default:
                    throw new InvalidDataException($"Unknown NBT tag type {type}.");
            }
        }

        private object? ReadList(int depth)
        {
            if (depth > MaxDepth)
                throw new InvalidDataException("The level.dat nests lists too deeply.");
            ChargeNode();
            var elementType = ReadByte();
            var count = ReadInt32();
            if (count < 0 || count > MaxNodes)
                throw new InvalidDataException("An NBT list declares an invalid length.");
            // The declared length is attacker-controlled and is not proof the bytes exist. A small
            // initial capacity grows lazily, and every element is charged to the node budget before
            // it can add to the list, so nested huge declared lengths cost bytes, not 4 MB each.
            var items = new List<object?>(Math.Min(count, 16));
            for (var index = 0; index < count; index++)
            {
                ChargeNode();
                items.Add(ReadPayload(elementType, depth + 1));
            }
            return items;
        }

        private object? SkipArray(int elementSize)
        {
            var count = ReadInt32();
            if (count < 0)
                throw new InvalidDataException("An NBT array declares a negative length.");
            var length = (long)count * elementSize;
            if (length > MaxDecompressedBytes)
                throw new InvalidDataException("An NBT array is larger than the read budget.");
            Skip(length);
            return null;
        }

        private short ReadInt16()
        {
            Span<byte> buffer = stackalloc byte[2];
            ReadExactly(buffer);
            return BinaryPrimitives.ReadInt16BigEndian(buffer);
        }

        private ushort ReadUInt16()
        {
            Span<byte> buffer = stackalloc byte[2];
            ReadExactly(buffer);
            return BinaryPrimitives.ReadUInt16BigEndian(buffer);
        }

        private int ReadInt32()
        {
            Span<byte> buffer = stackalloc byte[4];
            ReadExactly(buffer);
            return BinaryPrimitives.ReadInt32BigEndian(buffer);
        }

        private long ReadInt64()
        {
            Span<byte> buffer = stackalloc byte[8];
            ReadExactly(buffer);
            return BinaryPrimitives.ReadInt64BigEndian(buffer);
        }

        private void ReadExactly(Span<byte> destination)
        {
            Charge(destination.Length);
            while (!destination.IsEmpty)
            {
                var read = stream.Read(destination);
                if (read == 0)
                    throw new InvalidDataException("The level.dat ended mid-value.");
                destination = destination[read..];
            }
        }

        private void Skip(long length)
        {
            Charge(length);
            while (length > 0)
            {
                var chunk = (int)Math.Min(length, _scratch.Length);
                var read = stream.Read(_scratch, 0, chunk);
                if (read == 0)
                    throw new InvalidDataException("The level.dat ended inside an array.");
                length -= read;
            }
        }

        private void ChargeNode()
        {
            if (++_nodes > MaxNodes)
                throw new InvalidDataException("The level.dat declares too many tags.");
        }

        private void Charge(long bytes)
        {
            _bytes += bytes;
            if (_bytes > MaxDecompressedBytes)
                throw new InvalidDataException(
                    $"The level.dat expands past the {MaxDecompressedBytes}-byte read budget.");
        }
    }
}
