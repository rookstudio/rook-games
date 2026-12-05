using System.Buffers.Binary;
using System.Text;
using UAssetAPI;
using UAssetAPI.ExportTypes;
using UAssetAPI.UnrealTypes;

namespace Re.Eco.Drg;

/// <summary>The cooked UE4 AssetRegistry, parsed and written byte-exactly for DRG's UE4.27 pak.
/// The merge adds name-table entries and asset records for mod assets; every existing name, tag,
/// pair and dependency is preserved. The serializer deliberately mirrors the game's quirky wide
/// string offset units (characters, not bytes) so a written registry is byte-identical to one
/// produced by the established integration tooling for the same input.</summary>
internal sealed class DrgAssetRegistry
{
    private const uint StoreMagicStart = 0x12345679;
    private const uint StoreMagicEnd = 0x87654321;
    private const int MaxNames = 10_000_000;
    private const int MaxAssets = 10_000_000;

    private readonly List<string> _names;
    private readonly Dictionary<string, uint> _nameIndex;
    private readonly Store _store;
    private readonly List<AssetData> _assets;
    private readonly Dependencies _dependencies;

    private DrgAssetRegistry(
        byte[] versionGuid,
        uint versionInt,
        ulong hashVersion,
        List<string> names,
        Store store,
        List<AssetData> assets,
        Dependencies dependencies)
    {
        VersionGuid = versionGuid;
        VersionInt = versionInt;
        HashVersion = hashVersion;
        _names = names;
        _nameIndex = new Dictionary<string, uint>(names.Count, StringComparer.Ordinal);
        for (var index = 0; index < names.Count; index++)
            _nameIndex[names[index]] = (uint)index;
        _store = store;
        _assets = assets;
        _dependencies = dependencies;
    }

    /// <summary>The registry version GUID, preserved verbatim.</summary>
    public byte[] VersionGuid { get; }

    /// <summary>The numeric registry version, preserved verbatim.</summary>
    public uint VersionInt { get; }

    /// <summary>The name hash format version, preserved verbatim.</summary>
    public ulong HashVersion { get; }

    /// <summary>The number of asset records, including newly merged ones.</summary>
    public int AssetCount => _assets.Count;

    /// <summary>Parses a cooked registry.</summary>
    public static DrgAssetRegistry Read(byte[] data)
    {
        ArgumentNullException.ThrowIfNull(data);
        var reader = new RegistryReader(data);
        if (data.Length < 16 + 4 + 4 + 4 + 8)
            throw new InvalidDataException("The AssetRegistry header is truncated.");
        var guid = reader.ReadBytes(16);
        var versionInt = reader.ReadUInt32();
        var nameCount = reader.ReadUInt32();
        reader.ReadUInt32(); // number of string bytes, recomputed on write
        var hashVersion = reader.ReadUInt64();
        if (nameCount > MaxNames)
            throw new InvalidDataException($"The AssetRegistry declares {nameCount} names.");

        reader.Skip(checked((int)nameCount * 8));
        var lengths = new short[nameCount];
        for (var index = 0; index < nameCount; index++)
            lengths[index] = reader.ReadInt16BigEndian();
        var names = new List<string>((int)nameCount);
        for (var index = 0; index < nameCount; index++)
            names.Add(reader.ReadName(lengths[index]));

        if (reader.ReadUInt32() != StoreMagicStart)
            throw new InvalidDataException("The AssetRegistry name store magic is missing.");
        var nblNames = reader.ReadUInt32();
        var namesCount = reader.ReadUInt32();
        var nblExportPaths = reader.ReadUInt32();
        var exportPaths = reader.ReadUInt32();
        var textsCount = reader.ReadUInt32();
        var ansiCount = reader.ReadUInt32();
        var wideCount = reader.ReadUInt32();
        reader.Skip(4); // ansi string bytes
        reader.Skip(4); // wide string bytes
        var nblPairCount = reader.ReadUInt32();
        var pairCount = reader.ReadUInt32();
        reader.Skip(4); // text bytes

        var texts = new List<string>((int)textsCount);
        for (var index = 0; index < textsCount; index++)
            texts.Add(reader.ReadLengthPrefixedString());
        var nblNameValues = new List<FlaggedName>((int)nblNames);
        for (var index = 0; index < nblNames; index++)
            nblNameValues.Add(reader.ReadFlaggedName());
        var nameValues = new List<FlaggedName>((int)namesCount);
        for (var index = 0; index < namesCount; index++)
            nameValues.Add(reader.ReadFlaggedName());
        var nblExportValues = new List<ExportPath>((int)nblExportPaths);
        for (var index = 0; index < nblExportPaths; index++)
            nblExportValues.Add(reader.ReadExportPath());
        var exportValues = new List<ExportPath>((int)exportPaths);
        for (var index = 0; index < exportPaths; index++)
            exportValues.Add(reader.ReadExportPath());
        reader.Skip(checked((int)ansiCount * 4));
        reader.Skip(checked((int)wideCount * 4));
        var ansi = new List<string>((int)ansiCount);
        for (var index = 0; index < ansiCount; index++)
            ansi.Add(reader.ReadCString());
        var wide = new List<string>((int)wideCount);
        for (var index = 0; index < wideCount; index++)
            wide.Add(reader.ReadWideCString());
        var pairs = new List<Pair>((int)nblPairCount);
        for (var index = 0; index < nblPairCount; index++)
        {
            var name = reader.ReadUInt32();
            var packed = reader.ReadUInt32();
            pairs.Add(new Pair(name, (uint)((packed << 29) >> 29), packed >> 3));
        }
        if (reader.ReadUInt32() != StoreMagicEnd)
            throw new InvalidDataException("The AssetRegistry name store is malformed.");

        var store = new Store(
            pairCount,
            texts,
            nblNameValues,
            nameValues,
            nblExportValues,
            exportValues,
            ansi,
            wide,
            pairs);

        var assetCount = reader.ReadUInt32();
        if (assetCount > MaxAssets)
            throw new InvalidDataException($"The AssetRegistry declares {assetCount} assets.");
        var assets = new List<AssetData>((int)assetCount);
        for (var index = 0; index < assetCount; index++)
            assets.Add(reader.ReadAssetData());

        var dependencySize = reader.ReadUInt64();
        var dependencyCount = reader.ReadUInt32();
        if (dependencyCount > MaxAssets)
            throw new InvalidDataException($"The AssetRegistry declares {dependencyCount} dependencies.");
        var dependencyNames = new uint[dependencyCount];
        for (var index = 0; index < dependencyCount; index++)
            dependencyNames[index] = reader.ReadUInt32();
        var dependencyBuffer = reader.ReadUInt32();
        if (reader.Remaining != 0)
            throw new InvalidDataException(
                $"The AssetRegistry has {reader.Remaining} trailing bytes.");

        return new DrgAssetRegistry(
            guid,
            versionInt,
            hashVersion,
            names,
            store,
            assets,
            new Dependencies(dependencySize, dependencyNames, dependencyBuffer));
    }

    /// <summary>Adds the root export of one cooked asset to the registry. Existing records are not
    /// duplicated, and a generated class also gets its non-class alias row.</summary>
    public void AddAsset(string gamePath, UAsset asset)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(gamePath);
        ArgumentNullException.ThrowIfNull(asset);
        var rootIndex = asset.Exports.FindIndex(export =>
            export.OuterIndex.IsNull() && (export.ObjectFlags & EObjectFlags.RF_Public) != 0);
        if (rootIndex < 0)
            return;
        var root = asset.Exports[rootIndex];
        var assetName = root.ObjectName.Value.Value;
        if (string.IsNullOrWhiteSpace(assetName))
            return;
        var packagePath = gamePath[..gamePath.LastIndexOf('/')];
        var objectPath = gamePath + "." + assetName;
        var assetClass = ClassName(asset, root.ClassIndex);
        var objectIndex = GetName(objectPath);
        if (_assets.Any(row => row.ObjectPath.Index == objectIndex.Index))
            return;
        var packagePathIndex = GetName(packagePath);
        var classIndex = GetName(assetClass);
        var packageNameIndex = GetName(gamePath);
        var assetNameIndex = GetName(assetName);
        _assets.Add(new AssetData(
            objectIndex,
            packagePathIndex,
            classIndex,
            packageNameIndex,
            assetNameIndex,
            new MapHandle(true, 0, 0),
            0,
            [],
            0));
        if (assetName.EndsWith("_C", StringComparison.Ordinal)
            && objectPath.EndsWith("_C", StringComparison.Ordinal)
            && assetClass.EndsWith("GeneratedClass", StringComparison.Ordinal))
        {
            _assets.Add(new AssetData(
                GetName(objectPath[..^2]),
                packagePathIndex,
                GetName(assetClass[..^"GeneratedClass".Length]),
                packageNameIndex,
                GetName(assetName[..^2]),
                new MapHandle(true, 0, 0),
                0,
                [],
                0));
        }
    }

    /// <summary>Serializes the full registry.</summary>
    public byte[] Write()
    {
        using var stream = new MemoryStream(32 * 1024 * 1024);
        using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);
        writer.Write(VersionGuid);
        writer.Write(VersionInt);
        writer.Write((uint)_names.Count);
        writer.Write((uint)_names.Sum(name => (long)EncodedByteLength(name)));
        writer.Write(HashVersion);
        foreach (var name in _names)
            writer.Write(HashName(name));
        foreach (var name in _names)
        {
            var length = ReadNameLength(name);
            writer.Write((byte)((length >> 8) & 0xFF));
            writer.Write((byte)(length & 0xFF));
        }
        foreach (var name in _names)
            WriteName(writer, name);

        writer.Write(StoreMagicStart);
        writer.Write((uint)_store.NblNames.Count);
        writer.Write((uint)_store.Names.Count);
        writer.Write((uint)_store.NblExportPaths.Count);
        writer.Write((uint)_store.ExportPaths.Count);
        writer.Write((uint)_store.Texts.Count);
        writer.Write((uint)_store.Ansi.Count);
        writer.Write((uint)_store.Wide.Count);
        writer.Write((uint)_store.Ansi.Sum(text => Encoding.UTF8.GetByteCount(text) + 1));
        // The game's serializer counts wide-string characters, not bytes.
        writer.Write((uint)_store.Wide.Sum(text => text.Length + 1));
        writer.Write((uint)_store.Pairs.Count);
        writer.Write(_store.PairCount);
        writer.Write((uint)_store.Texts.Sum(text => Encoding.UTF8.GetByteCount(text) + 1 + 4));
        foreach (var text in _store.Texts)
            WriteLengthPrefixedString(writer, text);
        foreach (var value in _store.NblNames)
            WriteFlaggedName(writer, value);
        foreach (var value in _store.Names)
            WriteFlaggedName(writer, value);
        foreach (var value in _store.NblExportPaths)
            WriteExportPath(writer, value);
        foreach (var value in _store.ExportPaths)
            WriteExportPath(writer, value);

        var offset = 0u;
        foreach (var text in _store.Ansi)
        {
            writer.Write(offset);
            offset += (uint)Encoding.UTF8.GetByteCount(text) + 1;
        }
        offset = 0;
        foreach (var text in _store.Wide)
        {
            writer.Write(offset);
            offset += (uint)text.Length + 1;
        }
        foreach (var text in _store.Ansi)
        {
            writer.Write(Encoding.UTF8.GetBytes(text));
            writer.Write((byte)0);
        }
        foreach (var text in _store.Wide)
        {
            writer.Write(Encoding.Unicode.GetBytes(text));
            writer.Write((ushort)0);
        }
        foreach (var pair in _store.Pairs)
        {
            writer.Write(pair.Name);
            writer.Write(pair.Type | pair.Index << 3);
        }
        writer.Write(StoreMagicEnd);

        writer.Write((uint)_assets.Count);
        foreach (var asset in _assets)
        {
            WriteFlaggedName(writer, asset.ObjectPath);
            WriteFlaggedName(writer, asset.PackagePath);
            WriteFlaggedName(writer, asset.AssetClass);
            WriteFlaggedName(writer, asset.PackageName);
            WriteFlaggedName(writer, asset.AssetName);
            writer.Write(
                (asset.Tags.HasNumberlessKeys ? 1UL << 63 : 0)
                | ((ulong)asset.Tags.Count << 32)
                | asset.Tags.PairBegin);
            writer.Write(asset.BundleCount);
            writer.Write((uint)asset.ChunkIds.Length);
            foreach (var chunk in asset.ChunkIds)
                writer.Write(chunk);
            writer.Write(asset.Flags);
        }

        writer.Write(_dependencies.Size);
        writer.Write((uint)_dependencies.Names.Length);
        foreach (var dependency in _dependencies.Names)
            writer.Write(dependency);
        writer.Write(_dependencies.BufferSize);
        writer.Flush();
        return stream.ToArray();
    }

    private FlaggedName GetName(string value)
    {
        if (_nameIndex.TryGetValue(value, out var index))
            return new FlaggedName(index, false, null);
        index = (uint)_names.Count;
        _names.Add(value);
        _nameIndex[value] = index;
        return new FlaggedName(index, false, null);
    }

    private static string ClassName(UAsset asset, FPackageIndex classIndex)
    {
        if (classIndex.IsImport())
            return asset.Imports[-classIndex.Index - 1].ObjectName.Value.Value;
        if (classIndex.IsExport())
            return asset.Exports[classIndex.Index - 1].ObjectName.Value.Value;
        return "Object";
    }

    private static uint EncodedByteLength(string value) =>
        IsAscii(value)
            ? (uint)Encoding.ASCII.GetByteCount(value)
            : (uint)Encoding.Unicode.GetByteCount(value);

    private static short ReadNameLength(string value) =>
        IsAscii(value)
            ? (short)Encoding.ASCII.GetByteCount(value)
            : (short)(value.Length + short.MinValue);

    private static void WriteName(BinaryWriter writer, string value)
    {
        if (IsAscii(value))
            writer.Write(Encoding.ASCII.GetBytes(value));
        else
            writer.Write(Encoding.Unicode.GetBytes(value));
    }

    private static void WriteLengthPrefixedString(BinaryWriter writer, string value)
    {
        writer.Write((uint)Encoding.UTF8.GetByteCount(value) + 1);
        writer.Write(Encoding.UTF8.GetBytes(value));
        writer.Write((byte)0);
    }

    private static bool IsAscii(string value) =>
        value.All(character => character < 128);

    private static ulong HashName(string value)
    {
        var lower = value.ToLowerInvariant();
        var bytes = IsAscii(lower)
            ? Encoding.ASCII.GetBytes(lower)
            : Encoding.Unicode.GetBytes(lower);
        // CityHash.Net takes a string and encodes it as ISO-8859-1; mapping each byte to one
        // character therefore hashes the exact byte sequence, including UTF-16LE names.
        return CityHash.CityHash.CityHash64(Encoding.Latin1.GetString(bytes));
    }

    private static void WriteFlaggedName(BinaryWriter writer, FlaggedName value)
    {
        if (value.HasFlag)
        {
            writer.Write(value.Index | 0x80000000);
            writer.Write(value.Flag ?? 0);
        }
        else
        {
            writer.Write(value.Index);
        }
    }

    private static void WriteExportPath(BinaryWriter writer, ExportPath value)
    {
        WriteFlaggedName(writer, value.ObjectPath);
        WriteFlaggedName(writer, value.PackagePath);
        WriteFlaggedName(writer, value.Class);
    }

    private readonly record struct FlaggedName(uint Index, bool HasFlag, uint? Flag);

    private readonly record struct Pair(uint Name, uint Type, uint Index);

    private readonly record struct MapHandle(bool HasNumberlessKeys, ushort Count, uint PairBegin);

    private readonly record struct ExportPath(
        FlaggedName ObjectPath,
        FlaggedName PackagePath,
        FlaggedName Class);

    private sealed record Store(
        uint PairCount,
        List<string> Texts,
        List<FlaggedName> NblNames,
        List<FlaggedName> Names,
        List<ExportPath> NblExportPaths,
        List<ExportPath> ExportPaths,
        List<string> Ansi,
        List<string> Wide,
        List<Pair> Pairs);

    private sealed record AssetData(
        FlaggedName ObjectPath,
        FlaggedName PackagePath,
        FlaggedName AssetClass,
        FlaggedName PackageName,
        FlaggedName AssetName,
        MapHandle Tags,
        uint BundleCount,
        uint[] ChunkIds,
        uint Flags);

    private sealed record Dependencies(ulong Size, uint[] Names, uint BufferSize);

    /// <summary>A bounds-checked little-endian reader for the registry format.</summary>
    private sealed class RegistryReader
    {
        private readonly byte[] _data;
        private int _offset;

        public RegistryReader(byte[] data) => _data = data;

        public int Remaining => _data.Length - _offset;

        public byte[] ReadBytes(int count)
        {
            if (count < 0 || Remaining < count)
                throw new InvalidDataException("The AssetRegistry is truncated.");
            var result = _data.AsSpan(_offset, count).ToArray();
            _offset += count;
            return result;
        }

        public uint ReadUInt32()
        {
            if (Remaining < 4)
                throw new InvalidDataException("The AssetRegistry is truncated.");
            var value = BinaryPrimitives.ReadUInt32LittleEndian(_data.AsSpan(_offset));
            _offset += 4;
            return value;
        }

        public ulong ReadUInt64()
        {
            if (Remaining < 8)
                throw new InvalidDataException("The AssetRegistry is truncated.");
            var value = BinaryPrimitives.ReadUInt64LittleEndian(_data.AsSpan(_offset));
            _offset += 8;
            return value;
        }

        public short ReadInt16BigEndian()
        {
            if (Remaining < 2)
                throw new InvalidDataException("The AssetRegistry is truncated.");
            var value = BinaryPrimitives.ReadInt16BigEndian(_data.AsSpan(_offset));
            _offset += 2;
            return value;
        }

        public void Skip(int count)
        {
            if (count < 0 || Remaining < count)
                throw new InvalidDataException("The AssetRegistry is truncated.");
            _offset += count;
        }

        public string ReadName(short length)
        {
            if (length < 0)
            {
                var count = (length - short.MinValue) * 2;
                if (Remaining < count)
                    throw new InvalidDataException("The AssetRegistry name table is truncated.");
                var text = Encoding.Unicode.GetString(_data, _offset, count);
                _offset += count;
                return text.TrimEnd('\0');
            }
            if (Remaining < length)
                throw new InvalidDataException("The AssetRegistry name table is truncated.");
            var ascii = Encoding.UTF8.GetString(_data, _offset, length);
            _offset += length;
            return ascii.TrimEnd('\0');
        }

        public string ReadLengthPrefixedString()
        {
            var length = ReadUInt32();
            if (length == 0 || Remaining < length)
                throw new InvalidDataException("The AssetRegistry text table is truncated.");
            var text = Encoding.UTF8.GetString(_data, _offset, (int)length - 1);
            _offset += (int)length;
            return text.TrimEnd('\0');
        }

        public FlaggedName ReadFlaggedName()
        {
            var value = ReadUInt32();
            if ((value & 0x80000000) != 0)
            {
                var flag = ReadUInt32();
                return new FlaggedName(value & 0x7FFFFFFF, true, flag);
            }
            return new FlaggedName(value, false, null);
        }

        public ExportPath ReadExportPath() =>
            new(ReadFlaggedName(), ReadFlaggedName(), ReadFlaggedName());

        public string ReadCString()
        {
            var start = _offset;
            while (_offset < _data.Length && _data[_offset] != 0)
                _offset++;
            if (_offset >= _data.Length)
                throw new InvalidDataException("The AssetRegistry string is unterminated.");
            var text = Encoding.UTF8.GetString(_data, start, _offset - start);
            _offset++;
            return text;
        }

        public string ReadWideCString()
        {
            var start = _offset;
            while (_offset + 1 < _data.Length)
            {
                if (BinaryPrimitives.ReadUInt16LittleEndian(_data.AsSpan(_offset)) == 0)
                    break;
                _offset += 2;
            }
            if (_offset + 1 >= _data.Length)
                throw new InvalidDataException("The AssetRegistry wide string is unterminated.");
            var text = Encoding.Unicode.GetString(_data, start, _offset - start);
            _offset += 2;
            return text;
        }

        public AssetData ReadAssetData()
        {
            var objectPath = ReadFlaggedName();
            var packagePath = ReadFlaggedName();
            var assetClass = ReadFlaggedName();
            var packageName = ReadFlaggedName();
            var assetName = ReadFlaggedName();
            var packed = ReadUInt64();
            var tags = new MapHandle(
                (packed >> 63) != 0,
                (ushort)(packed >> 32),
                (uint)packed);
            var bundleCount = ReadUInt32();
            var chunkCount = ReadUInt32();
            if (chunkCount > MaxAssets)
                throw new InvalidDataException("The AssetRegistry chunk list is implausible.");
            var chunks = new uint[chunkCount];
            for (var index = 0; index < chunkCount; index++)
                chunks[index] = ReadUInt32();
            var flags = ReadUInt32();
            return new AssetData(
                objectPath,
                packagePath,
                assetClass,
                packageName,
                assetName,
                tags,
                bundleCount,
                chunks,
                flags);
        }
    }
}
