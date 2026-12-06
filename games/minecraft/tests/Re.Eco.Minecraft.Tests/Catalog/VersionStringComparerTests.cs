using FluentAssertions;
using Re.Eco.Minecraft.Catalog;

namespace Re.Eco.Minecraft.Tests.Catalog;

/// <summary>Calendar-numbered Minecraft versions (26.1, 26.4-snapshot-10) must order by year,
/// drop, hotfix, stage and revision — not by the text of the segment after the dot.</summary>
public sealed class VersionStringComparerTests
{
    private static VersionStringComparer Comparer => VersionStringComparer.Instance;

    [Theory]
    [InlineData("26.1", "1.21.11")]
    [InlineData("26.1.1", "26.1")]
    [InlineData("26.4-snapshot-10", "26.4-snapshot-9")]
    [InlineData("26.4-pre-1", "26.4-snapshot-10")]
    [InlineData("26.4-rc-1", "26.4-pre-3")]
    [InlineData("26.4", "26.4-rc-1")]
    [InlineData("26.4-snapshot-1", "26.3")]
    [InlineData("23w15a", "23w14a")]
    public void Compare_NewerVersionIsGreater(string newer, string older) =>
        Comparer.Compare(newer, older).Should().BePositive();

    [Fact]
    public void Compare_CalendarVersionsSortNewestFirstWithStageAndRevision()
    {
        string[] versions =
        [
            "1.21.11",
            "26.3",
            "26.4-snapshot-9",
            "26.4-snapshot-10",
            "26.4-pre-3",
            "26.4-rc-1",
            "26.4",
            "26.4.1",
        ];

        versions.OrderByDescending(version => version, Comparer).Should().Equal(
            "26.4.1",
            "26.4",
            "26.4-rc-1",
            "26.4-pre-3",
            "26.4-snapshot-10",
            "26.4-snapshot-9",
            "26.3",
            "1.21.11");
    }

    [Theory]
    [InlineData("[26.1,26.4-snapshot-9]", "26.4-snapshot-10", false)]
    [InlineData("[26.1,26.4]", "26.4-rc-1", true)]
    [InlineData("(26.1,26.4]", "26.1.1", true)]
    [InlineData("[26.1,26.4]", "26.4.1", false)]
    public void Contains_OrdersCalendarVersions(string range, string version, bool expected) =>
        VersionRange.Contains(range, version).Should().Be(expected);
}
