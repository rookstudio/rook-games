using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;

namespace Re.Eco.Minecraft.Servers;

/// <summary>The NBT tag kinds <c>servers.dat</c> can contain. Only the twelve payload kinds matter:
/// the end marker is a sentinel, never a value.</summary>
internal enum NbtTag : byte
{
    End = 0,
    Byte = 1,
    Short = 2,
    Int = 3,
    Long = 4,
    Float = 5,
    Double = 6,
    ByteArray = 7,
    String = 8,
    List = 9,
    Compound = 10,
    IntArray = 11,
    LongArray = 12,
}

/// <summary>One typed NBT payload. The model is deliberately general: a server entry may carry
/// tags this launcher does not understand, and an edit has to round-trip them byte-for-byte instead
/// of dropping a newer game's field.</summary>
internal abstract record NbtValue;

internal sealed record NbtByte(sbyte Value) : NbtValue;

internal sealed record NbtShort(short Value) : NbtValue;

internal sealed record NbtInt(int Value) : NbtValue;

internal sealed record NbtLong(long Value) : NbtValue;

internal sealed record NbtFloat(float Value) : NbtValue;

internal sealed record NbtDouble(double Value) : NbtValue;

internal sealed record NbtByteArray(byte[] Bytes) : NbtValue;

internal sealed record NbtString(string Value) : NbtValue;

internal sealed record NbtList(NbtTag ElementType, IReadOnlyList<NbtValue> Items) : NbtValue;

internal sealed record NbtIntArray(int[] Values) : NbtValue;

internal sealed record NbtLongArray(long[] Values) : NbtValue;

/// <summary>An ordered compound. Order and duplicate names are preserved because two tools can
/// disagree about which duplicate the game reads; mutating a known field replaces the first match
/// in place and leaves every other field alone.</summary>
internal sealed record NbtCompound(IReadOnlyList<KeyValuePair<string, NbtValue>> Fields) : NbtValue
{
    public static readonly NbtCompound Empty = new([]);

    public static NbtCompound Of(params (string Name, NbtValue Value)[] fields) =>
        new(fields.Select(field => new KeyValuePair<string, NbtValue>(field.Name, field.Value))
            .ToArray());

    public NbtValue? Get(string name) => TryGet(name, out var value) ? value : null;

    public bool TryGet(string name, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out NbtValue? value)
    {
        foreach (var field in Fields)
        {
            if (string.Equals(field.Key, name, StringComparison.Ordinal))
            {
                value = field.Value;
                return true;
            }
        }
        value = null;
        return false;
    }

    public NbtCompound Set(string name, NbtValue value)
    {
        var fields = new List<KeyValuePair<string, NbtValue>>(Fields.Count + 1);
        var replaced = false;
        foreach (var field in Fields)
        {
            if (!string.Equals(field.Key, name, StringComparison.Ordinal))
            {
                fields.Add(field);
            }
            else if (!replaced)
            {
                fields.Add(new KeyValuePair<string, NbtValue>(name, value));
                replaced = true;
            }
        }
        if (!replaced)
            fields.Add(new KeyValuePair<string, NbtValue>(name, value));
        return new NbtCompound(fields);
    }

    public NbtCompound Remove(string name) =>
        new(Fields.Where(field => !string.Equals(field.Key, name, StringComparison.Ordinal))
            .ToArray());
}

/// <summary>A malformed or oversized <c>servers.dat</c>. The caller maps it to one stable refusal;
/// it never leaves a half-written file behind because parsing finishes before anything is staged.</summary>
internal sealed class ServerNbtException(string message, Exception? inner = null)
    : IOException(message, inner);

/// <summary>The bounded NBT reader/writer behind the server-list editor. Every input budget is
/// charged before a collection is allocated: depth, tag count, string length, array bytes and total
/// decompressed bytes. Reading a malformed file raises <see cref="ServerNbtException"/> rather than
/// guessing, so an edit can never rewrite data it failed to understand.</summary>
internal static class ServerNbt
{
    internal const int MaxDepth = 32;
    internal const int MaxNodes = 200_000;
    internal const int MaxStringBytes = ushort.MaxValue;
    internal const long MaxArrayBytes = 8L << 20;
    internal const long MaxBytes = 16L << 20;
    internal const int MaxServers = 4096;

    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);

    /// <summary>Reads a gzip (or, tolerantly, raw) NBT file, or explains why it cannot be read.</summary>
    public static bool TryReadFile(string path, out NbtCompound? root, out string? error)
    {
        root = null;
        error = null;
        try
        {
            using var file = new FileStream(
                path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            root = Read(file);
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

    /// <summary>Reads one NBT document and returns its root compound. The stream is consumed and
    /// left open; gzip is recognized from the header so a hand-unpacked file also reads.</summary>
    public static NbtCompound Read(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        if (!stream.CanSeek)
        {
            using var buffer = new MemoryStream();
            var chunk = new byte[8192];
            long total = 0;
            int read;
            while ((read = stream.Read(chunk, 0, chunk.Length)) > 0)
            {
                total += read;
                if (total > MaxBytes)
                    throw new ServerNbtException(
                        $"The server list exceeds the {MaxBytes}-byte read budget.");
                buffer.Write(chunk, 0, read);
            }
            buffer.Position = 0;
            return Read(buffer);
        }

        var magic = new byte[2];
        var length = stream.Read(magic, 0, 2);
        if (length < 2)
            throw new ServerNbtException("The server list is shorter than its NBT header.");
        stream.Position = 0;

        GZipStream? gzip = null;
        Stream payload = stream;
        try
        {
            if (magic[0] == 0x1f && magic[1] == 0x8b)
            {
                gzip = new GZipStream(stream, CompressionMode.Decompress, leaveOpen: true);
                payload = gzip;
            }

            var reader = new NbtReader(payload);
            var type = reader.ReadByte();
            if (type != (byte)NbtTag.Compound)
                throw new ServerNbtException("The server list root is not an NBT compound.");
            reader.ReadString(); // the root compound's own name is conventionally empty
            var root = reader.ReadCompound(0);
            if (payload.ReadByte() >= 0)
                throw new ServerNbtException("The server list has trailing bytes after its root.");
            return root;
        }
        finally
        {
            gzip?.Dispose();
        }
    }

    /// <summary>Serializes one gzip-compressed NBT document. The writer enforces the same budgets as
    /// the reader, so a document that would produce an unreadable file is refused before it is
    /// staged.</summary>
    public static void Write(Stream stream, NbtCompound root)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(root);
        using var gzip = new GZipStream(stream, CompressionLevel.Fastest, leaveOpen: true);
        var writer = new NbtWriter(gzip);
        writer.WriteByte((byte)NbtTag.Compound);
        writer.WriteString(string.Empty);
        writer.WriteCompound(root, 0);
        gzip.Flush();
    }

    private static NbtTag KindOf(NbtValue value) => value switch
    {
        NbtByte => NbtTag.Byte,
        NbtShort => NbtTag.Short,
        NbtInt => NbtTag.Int,
        NbtLong => NbtTag.Long,
        NbtFloat => NbtTag.Float,
        NbtDouble => NbtTag.Double,
        NbtByteArray => NbtTag.ByteArray,
        NbtString => NbtTag.String,
        NbtList => NbtTag.List,
        NbtCompound => NbtTag.Compound,
        NbtIntArray => NbtTag.IntArray,
        NbtLongArray => NbtTag.LongArray,
        _ => throw new ServerNbtException($"Unknown NBT value {value.GetType().Name}."),
    };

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
                throw new ServerNbtException("The server list ended mid-tag.");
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

        public NbtCompound ReadCompound(int depth)
        {
            if (depth > MaxDepth)
                throw new ServerNbtException("The server list nests compounds too deeply.");
            ChargeNode();
            var fields = new List<KeyValuePair<string, NbtValue>>();
            while (true)
            {
                var type = ReadByte();
                if (type == (byte)NbtTag.End)
                    return new NbtCompound(fields);
                var name = ReadString();
                fields.Add(new KeyValuePair<string, NbtValue>(name, ReadPayload(type, depth + 1)));
            }
        }

        private NbtValue ReadPayload(byte type, int depth)
        {
            switch ((NbtTag)type)
            {
                case NbtTag.Byte:
                    return new NbtByte((sbyte)ReadByte());
                case NbtTag.Short:
                    return new NbtShort(ReadInt16());
                case NbtTag.Int:
                    return new NbtInt(ReadInt32());
                case NbtTag.Long:
                    return new NbtLong(ReadInt64());
                case NbtTag.Float:
                    return new NbtFloat(BitConverter.Int32BitsToSingle(ReadInt32()));
                case NbtTag.Double:
                    return new NbtDouble(BitConverter.Int64BitsToDouble(ReadInt64()));
                case NbtTag.ByteArray:
                    return new NbtByteArray(ReadByteArray());
                case NbtTag.String:
                    return new NbtString(ReadString());
                case NbtTag.List:
                    return ReadList(depth);
                case NbtTag.Compound:
                    return ReadCompound(depth);
                case NbtTag.IntArray:
                    return new NbtIntArray(ReadIntArray());
                case NbtTag.LongArray:
                    return new NbtLongArray(ReadLongArray());
                default:
                    throw new ServerNbtException($"Unknown NBT tag type {type}.");
            }
        }

        private NbtValue ReadList(int depth)
        {
            if (depth > MaxDepth)
                throw new ServerNbtException("The server list nests lists too deeply.");
            ChargeNode();
            var elementType = ReadByte();
            var count = ReadInt32();
            if (count < 0 || count > MaxNodes)
                throw new ServerNbtException("An NBT list declares an invalid length.");
            if (count > 0 && elementType is < (byte)NbtTag.Byte or > (byte)NbtTag.LongArray)
                throw new ServerNbtException("An NBT list declares an unknown element type.");
            var items = new List<NbtValue>(Math.Min(count, 16));
            for (var index = 0; index < count; index++)
            {
                ChargeNode();
                items.Add(ReadPayload(elementType, depth + 1));
            }
            return new NbtList((NbtTag)elementType, items);
        }

        private byte[] ReadByteArray()
        {
            var values = ReadArrayCore(1, static count => new byte[count]);
            ReadExactly(values);
            return values;
        }

        private T[] ReadArrayCore<T>(int elementSize, Func<int, T[]> allocate)
        {
            var count = ReadInt32();
            if (count < 0)
                throw new ServerNbtException("An NBT array declares a negative length.");
            var length = (long)count * elementSize;
            if (length > MaxArrayBytes)
                throw new ServerNbtException("An NBT array is larger than the read budget.");
            if (_bytes + length > MaxBytes)
                throw new ServerNbtException(
                    $"The server list exceeds the {MaxBytes}-byte read budget.");
            return allocate(count);
        }

        private int[] ReadIntArray()
        {
            var values = ReadArrayCore(4, static count => new int[count]);
            for (var index = 0; index < values.Length; index++)
                values[index] = ReadInt32();
            return values;
        }

        private long[] ReadLongArray()
        {
            var values = ReadArrayCore(8, static count => new long[count]);
            for (var index = 0; index < values.Length; index++)
                values[index] = ReadInt64();
            return values;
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
                    throw new ServerNbtException("The server list ended mid-value.");
                destination = destination[read..];
            }
        }

        private void ChargeNode()
        {
            if (++_nodes > MaxNodes)
                throw new ServerNbtException("The server list declares too many tags.");
        }

        private void Charge(long bytes)
        {
            _bytes += bytes;
            if (_bytes > MaxBytes)
                throw new ServerNbtException(
                    $"The server list exceeds the {MaxBytes}-byte read budget.");
        }
    }

    private sealed class NbtWriter(Stream stream)
    {
        private long _bytes;
        private int _nodes;

        public void WriteByte(byte value)
        {
            Charge(1);
            stream.WriteByte(value);
        }

        public void WriteString(string value)
        {
            var bytes = Utf8.GetBytes(value);
            if (bytes.Length > MaxStringBytes)
                throw new ServerNbtException("An NBT string is larger than the write budget.");
            Span<byte> length = stackalloc byte[2];
            BinaryPrimitives.WriteUInt16BigEndian(
                length, checked((ushort)bytes.Length));
            Charge(2 + bytes.Length);
            stream.Write(length);
            stream.Write(bytes);
        }

        public void WriteCompound(NbtCompound compound, int depth)
        {
            if (depth > MaxDepth)
                throw new ServerNbtException("The server list nests compounds too deeply.");
            ChargeNode();
            foreach (var field in compound.Fields)
            {
                var kind = KindOf(field.Value);
                WriteByte((byte)kind);
                WriteString(field.Key);
                WritePayload(field.Value, kind, depth + 1);
            }
            WriteByte((byte)NbtTag.End);
        }

        private void WritePayload(NbtValue value, NbtTag kind, int depth)
        {
            switch (kind)
            {
                case NbtTag.Byte:
                    WriteByte((byte)((NbtByte)value).Value);
                    break;
                case NbtTag.Short:
                    WriteInt16(((NbtShort)value).Value);
                    break;
                case NbtTag.Int:
                    WriteInt32(((NbtInt)value).Value);
                    break;
                case NbtTag.Long:
                    WriteInt64(((NbtLong)value).Value);
                    break;
                case NbtTag.Float:
                    WriteInt32(BitConverter.SingleToInt32Bits(((NbtFloat)value).Value));
                    break;
                case NbtTag.Double:
                    WriteInt64(BitConverter.DoubleToInt64Bits(((NbtDouble)value).Value));
                    break;
                case NbtTag.ByteArray:
                {
                    var bytes = ((NbtByteArray)value).Bytes;
                    WriteArrayLength(bytes.Length, 1);
                    Charge(bytes.Length);
                    stream.Write(bytes);
                    break;
                }
                case NbtTag.String:
                    WriteString(((NbtString)value).Value);
                    break;
                case NbtTag.List:
                    WriteList((NbtList)value, depth);
                    break;
                case NbtTag.Compound:
                    WriteCompound((NbtCompound)value, depth);
                    break;
                case NbtTag.IntArray:
                {
                    var values = ((NbtIntArray)value).Values;
                    WriteArrayLength(values.Length, 4);
                    foreach (var item in values)
                        WriteInt32(item);
                    break;
                }
                case NbtTag.LongArray:
                {
                    var values = ((NbtLongArray)value).Values;
                    WriteArrayLength(values.Length, 8);
                    foreach (var item in values)
                        WriteInt64(item);
                    break;
                }
                default:
                    throw new ServerNbtException($"Unknown NBT tag type {(byte)kind}.");
            }
        }

        private void WriteList(NbtList list, int depth)
        {
            if (depth > MaxDepth)
                throw new ServerNbtException("The server list nests lists too deeply.");
            ChargeNode();
            if (list.Items.Count > MaxNodes)
                throw new ServerNbtException("An NBT list is larger than the write budget.");
            var elementType = list.Items.Count == 0 ? list.ElementType : KindOf(list.Items[0]);
            WriteByte((byte)elementType);
            WriteInt32(list.Items.Count);
            for (var index = 0; index < list.Items.Count; index++)
            {
                ChargeNode();
                var item = list.Items[index];
                var kind = KindOf(item);
                if (kind != elementType)
                    throw new ServerNbtException("An NBT list mixes element types.");
                WritePayload(item, kind, depth + 1);
            }
        }

        private void WriteArrayLength(int count, int elementSize)
        {
            if (count < 0 || (long)count * elementSize > MaxArrayBytes)
                throw new ServerNbtException("An NBT array is larger than the write budget.");
            WriteInt32(count);
        }

        private void WriteInt16(short value)
        {
            Span<byte> buffer = stackalloc byte[2];
            BinaryPrimitives.WriteInt16BigEndian(buffer, value);
            Charge(2);
            stream.Write(buffer);
        }

        private void WriteInt32(int value)
        {
            Span<byte> buffer = stackalloc byte[4];
            BinaryPrimitives.WriteInt32BigEndian(buffer, value);
            Charge(4);
            stream.Write(buffer);
        }

        private void WriteInt64(long value)
        {
            Span<byte> buffer = stackalloc byte[8];
            BinaryPrimitives.WriteInt64BigEndian(buffer, value);
            Charge(8);
            stream.Write(buffer);
        }

        private void ChargeNode()
        {
            if (++_nodes > MaxNodes)
                throw new ServerNbtException("The server list declares too many tags.");
        }

        private void Charge(long bytes)
        {
            _bytes += bytes;
            if (_bytes > MaxBytes)
                throw new ServerNbtException(
                    $"The server list exceeds the {MaxBytes}-byte write budget.");
        }
    }
}
