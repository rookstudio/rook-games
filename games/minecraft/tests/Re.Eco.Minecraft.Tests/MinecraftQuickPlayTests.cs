using FluentAssertions;

namespace Re.Eco.Minecraft.Tests;

/// <summary>The join flag shape follows the game version: 1.20 (23w14a) replaced
/// <c>--server</c>/<c>--port</c> with <c>--quickPlayMultiplayer</c>, and the 2026 calendar scheme
/// (<c>26.1</c>, <c>26.4-snapshot-10</c>) keeps the modern flag. The boundaries and the conservative
/// refusal of versions the launcher cannot place are what these pin.</summary>
public sealed class MinecraftQuickPlayTests
{
    [Theory]
    [InlineData("1.20", true)]
    [InlineData("1.20.1", true)]
    [InlineData("1.20.4", true)]
    [InlineData("1.21", true)]
    [InlineData("1.21.11", true)]
    [InlineData("26.1", true)]
    [InlineData("26.1.1", true)]
    [InlineData("26.3", true)]
    [InlineData("26.4-snapshot-10", true)]
    [InlineData("26.4-pre-3", true)]
    [InlineData("26.4-rc-1", true)]
    [InlineData("25.4-snapshot-1", true)]
    [InlineData("25.3-snapshot-1", false)]
    [InlineData("25.4", false)]
    [InlineData("1.19.4", false)]
    [InlineData("1.19", false)]
    [InlineData("1.12.2", false)]
    [InlineData("23w14a", true)]
    [InlineData("23w14b", true)]
    [InlineData("23w15a", true)]
    [InlineData("24w01a", true)]
    [InlineData("23w13a", false)]
    [InlineData("22w42a", false)]
    [InlineData("1.20-pre1", false)]
    [InlineData("1.20.1-rc1", false)]
    [InlineData("b1.7.3", false)]
    [InlineData("a1.2.6", false)]
    [InlineData("not-a-version", false)]
    [InlineData("", false)]
    public void Supports_reads_releases_and_snapshots_at_the_1_20_boundary(
        string version, bool expected) =>
        MinecraftQuickPlay.Supports(version).Should().Be(expected);
}
