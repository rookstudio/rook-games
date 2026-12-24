using System.Text.Json;
using FluentAssertions;
using Re.Eco.Drg;

namespace Re.Eco.Drg.Tests;

/// <summary>Approval normalization must use only the DRG Approval Category tags and keep unknown
/// or ambiguous metadata honest across cache and profile round trips.</summary>
public sealed class DrgApprovalTests
{
    [Theory]
    [InlineData("Verified", DrgModApproval.Verified)]
    [InlineData(" verified ", DrgModApproval.Verified)]
    [InlineData("Approved", DrgModApproval.Approved)]
    [InlineData("Sandbox", DrgModApproval.Sandbox)]
    [InlineData("Auto-Verified", DrgModApproval.Unknown)]
    [InlineData("[AimedForVerified]", DrgModApproval.Unknown)]
    [InlineData("[AimedForApproved]", DrgModApproval.Unknown)]
    [InlineData("Gameplay", DrgModApproval.Unknown)]
    [InlineData("", DrgModApproval.Unknown)]
    public void FromTagsReadsOnlyTheApprovalCategoryTag(string tag, DrgModApproval expected)
    {
        DrgModApprovalTags.FromTags([tag, "1.40", "Cosmetic"]).Should().Be(expected);
    }

    [Fact]
    public void ConflictingOrMissingTagsStayUnknownInsteadOfGuessing()
    {
        DrgModApprovalTags.FromTags(null).Should().Be(DrgModApproval.Unknown);
        DrgModApprovalTags.FromTags([]).Should().Be(DrgModApproval.Unknown);
        DrgModApprovalTags.FromTags(["Verified", "Sandbox"]).Should().Be(DrgModApproval.Unknown);
        DrgModApprovalTags.FromTags(["Auto-Verified", "Verified"])
            .Should().Be(DrgModApproval.Verified);
    }

    [Fact]
    public void TokensRoundTripAndUnknownIsTheFallback()
    {
        foreach (var approval in Enum.GetValues<DrgModApproval>())
        {
            var token = DrgModApprovalTags.Token(approval);
            DrgModApprovalTags.IsKnownToken(token).Should().BeTrue();
            DrgModApprovalTags.Parse(token).Should().Be(approval);
            DrgModApprovalTags.Parse(token.ToUpperInvariant()).Should().Be(approval);
        }
        DrgModApprovalTags.Parse(null).Should().Be(DrgModApproval.Unknown);
        DrgModApprovalTags.Parse("something-new").Should().Be(DrgModApproval.Unknown);
        DrgModApprovalTags.IsKnownToken("something-new").Should().BeFalse();
    }

    [Fact]
    public void CacheRoundTripsByModIdAndPreservesExplicitUnknown()
    {
        using var temp = new TempDirectory();
        var layout = DrgLayout.Create(temp.Path, null);

        var cache = DrgModIoApprovalCache.Load(layout);
        cache.TryFind(11, out _).Should().BeFalse();
        cache.Record(11, DrgModApproval.Sandbox).Should().BeTrue();
        cache.Record(11, DrgModApproval.Sandbox).Should().BeFalse();
        cache.Record(12, DrgModApproval.Unknown).Should().BeTrue();
        cache.Save();

        var reloaded = DrgModIoApprovalCache.Load(layout);
        reloaded.TryFind(11, out var sandbox).Should().BeTrue();
        sandbox.Should().Be(DrgModApproval.Sandbox);
        reloaded.TryFind(12, out var unknown).Should().BeTrue();
        unknown.Should().Be(DrgModApproval.Unknown);
        reloaded.TryFind(13, out _).Should().BeFalse();
    }

    [Fact]
    public void MalformedCacheIsIgnoredAsEmpty()
    {
        using var temp = new TempDirectory();
        var layout = DrgLayout.Create(temp.Path, null);
        Directory.CreateDirectory(layout.CacheRoot);
        File.WriteAllText(
            Path.Combine(layout.CacheRoot, DrgModIoApprovalCache.FileName),
            "{ not json");

        var cache = DrgModIoApprovalCache.Load(layout);

        cache.TryFind(1, out _).Should().BeFalse();
    }

    [Fact]
    public void ProfilePersistsNormalizedApprovalAndTreatsAnUnknownTokenHonestly()
    {
        using var temp = new TempDirectory();
        var layout = DrgLayout.Create(temp.Path, null);
        var profiles = new DrgProfiles(layout);
        profiles.Create("default");
        var document = profiles.Read("default");
        var mod = new DrgProfileMod(
            "Mod",
            true,
            new string('a', 64),
            42,
            "https://mod.io/g/drg/m/mod",
            "https://mod.io/g/drg/m/mod",
            "V11",
            "../../../",
            [],
            [],
            DateTimeOffset.UtcNow,
            7,
            8,
            "1.0",
            [],
            DrgModApprovalTags.SandboxToken);
        profiles.Save(document with { Mods = [mod] });

        var read = profiles.Read("default").Mods.Should().ContainSingle().Subject;
        read.ModIoApproval.Should().Be("sandbox");
        read.Approval.Should().Be(DrgModApproval.Sandbox);

        File.WriteAllText(
            layout.ProfileFile("default"),
            JsonSerializer.Serialize(
                document with { Mods = [mod with { ModIoApproval = "not-a-token" }] },
                new JsonSerializerOptions(JsonSerializerDefaults.Web)));
        var readUnknown = profiles.Read("default").Mods.Should().ContainSingle().Subject;
        readUnknown.Approval.Should().Be(DrgModApproval.Unknown);
        DrgModApprovalTags.Parse("APPROVED").Should().Be(DrgModApproval.Approved);
    }
}
