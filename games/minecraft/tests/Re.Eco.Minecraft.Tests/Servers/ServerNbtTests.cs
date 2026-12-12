using FluentAssertions;
using Re.Eco.Minecraft.Servers;

namespace Re.Eco.Minecraft.Tests.Servers;

public sealed class ServerNbtTests
{
    [Fact]
    public void Writes_a_gzip_root_compound()
    {
        using var temp = new TempDirectory();
        var path = temp.Combine("servers.dat");
        File.WriteAllBytes(path, Bytes(Root()));

        var bytes = File.ReadAllBytes(path);
        bytes[0].Should().Be(0x1f);
        bytes[1].Should().Be(0x8b);
    }

    [Fact]
    public void Round_trips_unknown_fields_and_the_icon()
    {
        using var temp = new TempDirectory();
        var path = temp.Combine("servers.dat");
        var icon = Convert.ToBase64String([.. Enumerable.Range(0, 512).Select(value => (byte)value)]);
        File.WriteAllBytes(path, Bytes(Root(icon)));

        ServerNbt.TryReadFile(path, out var root, out var error).Should().BeTrue(error);

        var servers = Servers(root!).Should().ContainSingle().Subject;
        Name(servers).Should().Be("Alpha");
        ((NbtString)servers.Get("icon")!).Value.Should().Be(icon);
        ((NbtByte)servers.Get("acceptTextures")!).Value.Should().Be(1);
        var custom = (NbtCompound)servers.Get("custom")!;
        ((NbtLong)custom.Get("long")!).Value.Should().Be(42);
        ((NbtByteArray)custom.Get("bytes")!).Bytes.Should().Equal(1, 2, 3);
        ((NbtIntArray)custom.Get("ints")!).Values.Should().Equal(4, 5);
        var doubles = (NbtList)custom.Get("doubles")!;
        doubles.ElementType.Should().Be(NbtTag.Double);
        ((NbtDouble)doubles.Items.Single()).Value.Should().Be(1.5);
    }

    [Fact]
    public void Reports_a_truncated_file_instead_of_throwing()
    {
        using var temp = new TempDirectory();
        var path = temp.Combine("servers.dat");
        var bytes = Bytes(Root());
        File.WriteAllBytes(path, bytes[..(bytes.Length / 2)]);

        ServerNbt.TryReadFile(path, out var root, out var error).Should().BeFalse();

        root.Should().BeNull();
        error.Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public void Refuses_a_root_that_is_not_a_compound()
    {
        using var temp = new TempDirectory();
        var path = temp.Combine("servers.dat");
        File.WriteAllBytes(path, [8, 0, 0, 0, 1, (byte)'x']);

        ServerNbt.TryReadFile(path, out _, out var error).Should().BeFalse();
        error.Should().Contain("root");
    }

    private static byte[] Bytes(NbtCompound root)
    {
        using var stream = new MemoryStream();
        ServerNbt.Write(stream, root);
        return stream.ToArray();
    }

    private static NbtCompound Root(string? icon = null)
    {
        var fields = new List<(string Name, NbtValue Value)>
        {
            ("name", new NbtString("Alpha")),
            ("ip", new NbtString("example.com")),
            ("acceptTextures", new NbtByte(1)),
            ("hidden", new NbtByte(0)),
            ("custom", NbtCompound.Of(
                ("long", new NbtLong(42)),
                ("bytes", new NbtByteArray([1, 2, 3])),
                ("ints", new NbtIntArray([4, 5])),
                ("doubles", new NbtList(
                    NbtTag.Double, [new NbtDouble(1.5)])))),
        };
        if (icon is not null)
            fields.Insert(2, ("icon", new NbtString(icon)));
        return NbtCompound.Empty.Set(
            "servers",
            new NbtList(NbtTag.Compound, [NbtCompound.Of([.. fields])]));
    }

    private static IReadOnlyList<NbtCompound> Servers(NbtCompound root) =>
        ((NbtList)root.Get("servers")!).Items.Cast<NbtCompound>().ToArray();

    private static string Name(NbtCompound server) => ((NbtString)server.Get("name")!).Value;
}
