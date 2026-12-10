using FluentAssertions;
using Re.Eco.Honkai;

namespace Re.Eco.Honkai.Tests;

public sealed class HonkaiConfigTests
{
    [Fact]
    public void ReadsGeneralSectionTolerantly()
    {
        var config = HonkaiConfig.Parse(
            "\uFEFF; comment\r\n"
            + "# another comment\r\n"
            + "[Other]\r\n"
            + "game_version = 1.0.0\r\n"
            + "[geNeRaL]\r\n"
            + "  GAME_VERSION = \"9.1.0\"  \r\n"
            + "channel='2'\r\n"
            + "sub_channel = 0\r\n"
            + "cps = bilibili ; inline text is kept\r\n"
            + "sdk_version = 5.3.0\r\n"
            + "game_version = 9.2.0\r\n");

        config.HasSection("General").Should().BeTrue();
        config.GameVersion.Should().Be("9.2.0", "duplicate keys keep the last value");
        config.Channel.Should().Be("2");
        config.SubChannel.Should().Be("0");
        config.Cps.Should().Be("bilibili ; inline text is kept");
        config.SdkVersion.Should().Be("5.3.0");
    }

    [Fact]
    public void KeepsATwoPartVersionExactlyAsWritten()
    {
        var config = HonkaiConfig.Parse("[General]\ngame_version = 9.1\n");

        config.GameVersion.Should().Be("9.1");
    }

    [Fact]
    public void MissingGeneralSectionLeavesEveryFactAbsent()
    {
        var config = HonkaiConfig.Parse("[Game]\ngame_version = 9.1.0\n");

        config.HasSection("General").Should().BeFalse();
        config.GameVersion.Should().BeNull();
    }

    [Fact]
    public void MalformedLinesAreSkippedInsteadOfThrowing()
    {
        var config = HonkaiConfig.Parse(
            "[General]\n"
            + "this line has no equals\n"
            + "= no key\n"
            + "game_version = 9.1.0\n");

        config.GameVersion.Should().Be("9.1.0");
    }

    [Fact]
    public void ReadsTheSameFactsFromAFile()
    {
        using var tree = new TempTree();
        var root = tree.Install(version: "9.1.0");

        HonkaiConfig.TryReadFile(
            Path.Combine(root, "config.ini"), out var config, out var error)
            .Should().BeTrue();

        error.Should().BeNull();
        config!.GameVersion.Should().Be("9.1.0");
        config.Channel.Should().Be("1");
    }
}
