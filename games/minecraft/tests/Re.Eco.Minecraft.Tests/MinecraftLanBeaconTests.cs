using System.Text;
using FluentAssertions;

namespace Re.Eco.Minecraft.Tests;

/// <summary>The beacon is the only automatic host discovery Minecraft offers. Parsing must accept
/// the exact MOTD/AD envelope and reject anything that could point at a closed or arbitrary port.</summary>
public sealed class MinecraftLanBeaconTests
{
    private static bool Parse(string payload, out int port) =>
        MinecraftLanBeacon.TryParse(Encoding.UTF8.GetBytes(payload), out port);

    [Theory]
    [InlineData("[MOTD]A Minecraft Server[/MOTD][AD]25565[/AD]", 25565)]
    [InlineData("[MOTD]My world[/MOTD][AD]54321[/AD]", 54321)]
    [InlineData("[MOTD]Spaces[/MOTD][AD] 25566 [/AD]", 25566)]
    public void TryParse_ReadsTheLanEnvelope(string payload, int expected)
    {
        Parse(payload, out var port).Should().BeTrue();
        port.Should().Be(expected);
    }

    [Theory]
    [InlineData("")]
    [InlineData("[MOTD]no port[/MOTD]")]
    [InlineData("[AD]25565[/AD]")]
    [InlineData("[MOTD]x[/MOTD][AD]0[/AD]")]
    [InlineData("[MOTD]x[/MOTD][AD]65536[/AD]")]
    [InlineData("[MOTD]x[/MOTD][AD]not-a-port[/AD]")]
    [InlineData("[MOTD]x[/MOTD][AD]25565[/AD][AD]25566[/AD]")]
    public void TryParse_RejectsMalformedOrOutOfRange(string payload) =>
        Parse(payload, out _).Should().BeFalse();
}
