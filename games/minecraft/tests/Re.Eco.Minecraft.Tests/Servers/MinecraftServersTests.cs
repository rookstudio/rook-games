using FluentAssertions;
using Re.Eco.Minecraft.Servers;

namespace Re.Eco.Minecraft.Tests.Servers;

public sealed class MinecraftServersTests
{
    [Fact]
    public void Adds_lists_and_removes_by_address()
    {
        using var temp = new TempDirectory();

        MinecraftServers.List(temp.Path).Should().BeEmpty();
        var added = MinecraftServers.Add(temp.Path, "Survival", "play.example.com");

        added.Count.Should().Be(1);
        added.Server.Name.Should().Be("Survival");
        added.Server.Port.Should().Be(25565);
        added.Server.Address.Should().Be("play.example.com");
        File.Exists(temp.Combine("servers.dat")).Should().BeTrue();

        var listed = MinecraftServers.List(temp.Path).Should().ContainSingle().Subject;
        listed.Name.Should().Be("Survival");
        listed.Address.Should().Be("play.example.com");

        var removed = MinecraftServers.Remove(temp.Path, "play.example.com");

        removed.Server.Name.Should().Be("Survival");
        removed.Count.Should().Be(0);
        MinecraftServers.List(temp.Path).Should().BeEmpty();
    }

    [Fact]
    public void Defaults_the_port_and_formats_ipv6()
    {
        using var temp = new TempDirectory();

        var local = MinecraftServers.Add(temp.Path, "Local", "[::1]:25566");
        local.Server.Host.Should().Be("::1");
        local.Server.Port.Should().Be(25566);
        local.Server.Address.Should().Be("[::1]:25566");

        var bare = MinecraftServers.Add(temp.Path, "Bare", "2001:db8::1");
        bare.Server.Port.Should().Be(25565);
        bare.Server.Address.Should().Be("[2001:db8::1]");

        var named = MinecraftServers.Add(temp.Path, "Named", "example.com", port: 25567);
        named.Server.Port.Should().Be(25567);
        named.Server.Address.Should().Be("example.com:25567");
    }

    [Fact]
    public void Refuses_a_duplicate_name_ignoring_case()
    {
        using var temp = new TempDirectory();
        MinecraftServers.Add(temp.Path, "Survival", "one.example.com");

        var failure = FluentActions.Invoking(() =>
                MinecraftServers.Add(temp.Path, "survival", "two.example.com"))
            .Should().Throw<MinecraftServerException>();

        failure.Which.Code.Should().Be(MinecraftServers.NameErrorCode);
        failure.Which.Message.Should().Contain("already exists");
        MinecraftServers.List(temp.Path).Should().ContainSingle();
    }

    [Fact]
    public void Preserves_the_icon_and_unknown_fields_of_other_entries()
    {
        using var temp = new TempDirectory();
        var path = temp.Combine("servers.dat");
        var icon = Convert.ToBase64String([1, 2, 3, 4, 5]);
        Write(path, Initial(icon));

        MinecraftServers.Add(temp.Path, "New", "new.example.com");

        var document = Read(path);
        var servers = Servers(document);
        servers.Should().HaveCount(2);
        var old = servers[0];
        ((NbtString)old.Get("icon")!).Value.Should().Be(icon);
        ((NbtLong)((NbtCompound)old.Get("custom")!).Get("value")!).Value.Should().Be(7);
        ((NbtByte)old.Get("hidden")!).Value.Should().Be(1);
        ((NbtByte)old.Get("acceptTextures")!).Value.Should().Be(0);

        MinecraftServers.Remove(temp.Path, "New");

        var after = Servers(Read(path));
        after.Should().ContainSingle();
        ((NbtString)after[0].Get("icon")!).Value.Should().Be(icon);
    }

    [Fact]
    public void Refuses_a_malformed_file_without_touching_it()
    {
        using var temp = new TempDirectory();
        var path = temp.Combine("servers.dat");
        var garbage = new byte[] { 0x1f, 0x8b, 0x08, 0x00, 0x01, 0x02, 0x03 };
        File.WriteAllBytes(path, garbage);

        var failure = FluentActions.Invoking(() =>
                MinecraftServers.Add(temp.Path, "Anything", "example.com"))
            .Should().Throw<MinecraftServerException>();

        failure.Which.Code.Should().Be(MinecraftServers.FileErrorCode);
        File.ReadAllBytes(path).Should().Equal(garbage);
        File.Exists(path + ".bak").Should().BeFalse();
        Directory.GetFiles(temp.Path, "*.tmp").Should().BeEmpty();
        FluentActions.Invoking(() => MinecraftServers.List(temp.Path))
            .Should().Throw<MinecraftServerException>()
            .Which.Code.Should().Be(MinecraftServers.FileErrorCode);
    }

    [Theory]
    [InlineData("http://example.com")]
    [InlineData("example.com/path")]
    [InlineData("example.com?query")]
    [InlineData("exa mple.com")]
    [InlineData("example.com:0")]
    [InlineData("example.com:70000")]
    [InlineData("[::1")]
    [InlineData("[not-an-ipv6]:25565")]
    public void Rejects_invalid_addresses(string address)
    {
        using var temp = new TempDirectory();

        FluentActions.Invoking(() => MinecraftServers.Add(temp.Path, "Bad", address))
            .Should().Throw<MinecraftServerException>()
            .Which.Code.Should().Be(MinecraftServers.AddressErrorCode);
        Directory.Exists(temp.Combine("servers.dat")).Should().BeFalse();
    }

    [Fact]
    public void Refuses_a_port_that_the_address_already_names()
    {
        using var temp = new TempDirectory();

        FluentActions.Invoking(() =>
                MinecraftServers.Add(temp.Path, "Bad", "example.com:25566", port: 25567))
            .Should().Throw<MinecraftServerException>()
            .Which.Message.Should().Contain("already names a port");
    }

    [Fact]
    public void Removes_by_name_ignoring_case_and_reports_a_missing_target()
    {
        using var temp = new TempDirectory();
        MinecraftServers.Add(temp.Path, "Survival", "one.example.com");

        var removed = MinecraftServers.Remove(temp.Path, "SURVIVAL");
        removed.Server.Name.Should().Be("Survival");

        FluentActions.Invoking(() => MinecraftServers.Remove(temp.Path, "Survival"))
            .Should().Throw<MinecraftServerException>()
            .Which.Code.Should().Be(MinecraftServers.NotFoundErrorCode);
    }

    [Fact]
    public void Keeps_a_backup_of_the_previous_file()
    {
        using var temp = new TempDirectory();
        var path = temp.Combine("servers.dat");
        MinecraftServers.Add(temp.Path, "First", "one.example.com");
        var first = File.ReadAllBytes(path);

        MinecraftServers.Add(temp.Path, "Second", "two.example.com");

        File.ReadAllBytes(path + ".bak").Should().Equal(first);
        MinecraftServers.List(temp.Path).Should().HaveCount(2);
    }

    private static NbtCompound Initial(string icon) =>
        NbtCompound.Empty.Set(
            "servers",
            new NbtList(
                NbtTag.Compound,
                [
                    NbtCompound.Of(
                        ("name", new NbtString("Old")),
                        ("ip", new NbtString("old.example.com")),
                        ("icon", new NbtString(icon)),
                        ("hidden", new NbtByte(1)),
                        ("acceptTextures", new NbtByte(0)),
                        ("custom", NbtCompound.Of(("value", new NbtLong(7))))),
                ]));

    private static void Write(string path, NbtCompound root)
    {
        using var stream = File.Create(path);
        ServerNbt.Write(stream, root);
    }

    private static NbtCompound Read(string path)
    {
        ServerNbt.TryReadFile(path, out var root, out var error).Should().BeTrue(error);
        return root!;
    }

    private static IReadOnlyList<NbtCompound> Servers(NbtCompound root) =>
        ((NbtList)root.Get("servers")!).Items.Cast<NbtCompound>().ToArray();
}
