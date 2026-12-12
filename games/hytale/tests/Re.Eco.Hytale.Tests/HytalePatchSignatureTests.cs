using System.IO.Compression;
using System.Security.Cryptography;
using FluentAssertions;

namespace Re.Eco.Hytale.Tests;

public sealed class HytalePatchSignatureTests
{
    [Fact]
    public async Task VerifiesTheNewContainerAgainstItsBlockHashes()
    {
        var root = TestTree.NewRoot();
        try
        {
            var content = new byte[70_000];
            Random.Shared.NextBytes(content);
            var tree = Directory.CreateDirectory(Path.Combine(root, "tree")).FullName;
            var file = Path.Combine(tree, "Client", "HytaleClient");
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            await File.WriteAllBytesAsync(file, content);
            var signature = Path.Combine(root, "patch.pwr.sig");
            await File.WriteAllBytesAsync(
                signature,
                Signature([("Client/HytaleClient", content)]));

            var parsed = HytalePatchSignature.Parse(signature);
            (await parsed.VerifyAsync(tree)).Should().Be(1);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task RejectsAChangedBlock()
    {
        var root = TestTree.NewRoot();
        try
        {
            var content = new byte[70_000];
            var tree = Directory.CreateDirectory(Path.Combine(root, "tree")).FullName;
            var file = Path.Combine(tree, "Client", "HytaleClient");
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            await File.WriteAllBytesAsync(file, content);
            var signature = Path.Combine(root, "patch.pwr.sig");
            await File.WriteAllBytesAsync(
                signature,
                Signature([("Client/HytaleClient", content)]));
            content[65_600] ^= 0xFF;
            await File.WriteAllBytesAsync(file, content);

            var parsed = HytalePatchSignature.Parse(signature);
            var act = () => parsed.VerifyAsync(tree);

            await act.Should().ThrowAsync<HytalePatchException>()
                .WithMessage("*mismatch*");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task ReadsABrotliCompressedSignature()
    {
        var root = TestTree.NewRoot();
        try
        {
            var content = "hello"u8.ToArray();
            var tree = Directory.CreateDirectory(Path.Combine(root, "tree")).FullName;
            var file = Path.Combine(tree, "a.dat");
            await File.WriteAllBytesAsync(file, content);
            var signature = Path.Combine(root, "patch.pwr.sig");
            await File.WriteAllBytesAsync(
                signature,
                Signature([("a.dat", content)], brotli: true));

            var parsed = HytalePatchSignature.Parse(signature);
            (await parsed.VerifyAsync(tree)).Should().Be(1);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void RefusesAPathThatEscapesTheTree()
    {
        var root = TestTree.NewRoot();
        try
        {
            var signature = Path.Combine(root, "patch.pwr.sig");
            File.WriteAllBytes(signature, Signature([("../evil", [1, 2, 3])]));

            var act = () => HytalePatchSignature.Parse(signature);

            act.Should().Throw<HytalePatchException>()
                .WithMessage("*unsafe path*");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private static byte[] Signature(
        (string Path, byte[] Content)[] files,
        bool brotli = false)
    {
        var container = Concat(files.Select(file => Field(
            1,
            Concat(
                Field(1, System.Text.Encoding.UTF8.GetBytes(file.Path)),
                VarintField(3, (ulong)file.Content.Length)))).ToArray());
        var hashes = Concat(files.SelectMany(file => Blocks(file.Content)
            .Select(hash => Frame(Field(2, hash)))).ToArray());
        var body = Frame(container).Concat(hashes).ToArray();
        var algorithm = brotli ? 1 : 0;
        var settings = algorithm == 0 ? [] : VarintField(1, (ulong)algorithm);
        var header = Field(1, settings);
        var payload = brotli ? Compress(body) : body;
        return Concat(
            new byte[] { 0x01, 0x5F, 0xEF, 0x0F },
            Frame(header),
            payload);
    }

    private static IEnumerable<byte[]> Blocks(byte[] content)
    {
        if (content.Length == 0)
        {
            yield return MD5.HashData(Array.Empty<byte>());
            yield break;
        }
        for (var offset = 0; offset < content.Length; offset += 65536)
        {
            var length = Math.Min(65536, content.Length - offset);
            yield return MD5.HashData(content.AsSpan(offset, length));
        }
    }

    private static byte[] Compress(byte[] body)
    {
        using var buffer = new MemoryStream();
        using (var brotli = new BrotliStream(buffer, CompressionLevel.Fastest, leaveOpen: true))
            brotli.Write(body);
        return buffer.ToArray();
    }

    private static byte[] Frame(byte[] message) =>
        Concat(Varint((ulong)message.Length), message);

    private static byte[] Field(int number, byte[] value) =>
        Concat(Varint((ulong)((number << 3) | 2)), Varint((ulong)value.Length), value);

    private static byte[] VarintField(int number, ulong value) =>
        Concat(Varint((ulong)(number << 3)), Varint(value));

    private static byte[] Varint(ulong value)
    {
        var bytes = new List<byte>();
        do
        {
            var current = (byte)(value & 0x7F);
            value >>= 7;
            if (value != 0)
                current |= 0x80;
            bytes.Add(current);
        }
        while (value != 0);
        return [.. bytes];
    }

    private static byte[] Concat(params byte[][] parts)
    {
        var length = parts.Sum(part => part.Length);
        var result = new byte[length];
        var offset = 0;
        foreach (var part in parts)
        {
            part.CopyTo(result, offset);
            offset += part.Length;
        }
        return result;
    }
}
