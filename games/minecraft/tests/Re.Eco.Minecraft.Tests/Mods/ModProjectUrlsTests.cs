using FluentAssertions;
using Re.Eco.Minecraft.Mods;

namespace Re.Eco.Minecraft.Tests.Mods;

/// <summary>Project links are derived only onto fixed official hosts or accepted from a provider
/// response after host/scheme/path validation, so a catalog fact can never become an arbitrary
/// external URL.</summary>
public sealed class ModProjectUrlsTests
{
    [Fact]
    public void ModrinthDerivesCanonicalProjectPageFromIdOrSlug()
    {
        ModProjectUrls.Modrinth("sodium")
            .Should().Be(new Uri("https://modrinth.com/project/sodium"));
        ModProjectUrls.Modrinth("AANobbMI")
            .Should().Be(new Uri("https://modrinth.com/project/AANobbMI"));
        ModProjectUrls.Modrinth("two words").Should().BeNull();
        ModProjectUrls.Modrinth(" ").Should().BeNull();
    }

    [Fact]
    public void CurseForgePrefersValidatedWebsiteLinkThenOfficialSlugFallback()
    {
        ModProjectUrls.CurseForge(
                "https://www.curseforge.com/minecraft/mc-mods/jei?tab=files#top",
                slug: "ignored",
                classId: 6)
            .Should().Be(new Uri("https://www.curseforge.com/minecraft/mc-mods/jei"));
        ModProjectUrls.CurseForge(
                "https://curseforge.com/minecraft/mc-mods/jei/",
                slug: null,
                classId: 6)
            .Should().Be(new Uri("https://www.curseforge.com/minecraft/mc-mods/jei"));
        ModProjectUrls.CurseForge(
                "https://evil.example/minecraft/mc-mods/jei",
                slug: "jei",
                classId: 6)
            .Should().Be(new Uri("https://www.curseforge.com/minecraft/mc-mods/jei"));
        ModProjectUrls.CurseForge(
                "https://evil.example/minecraft/mc-mods/jei",
                slug: "jei",
                classId: 12)
            .Should().BeNull("a pack project is not assumed to live on the mods path");
    }

    [Theory]
    [InlineData("http://www.curseforge.com/minecraft/mc-mods/jei")]
    [InlineData("https://user:secret@www.curseforge.com/minecraft/mc-mods/jei")]
    [InlineData("https://www.curseforge.com:8443/minecraft/mc-mods/jei")]
    [InlineData("https://www.curseforge.com.evil.example/minecraft/mc-mods/jei")]
    [InlineData("https://www.curseforge.com/minecraft/mc-mods/jei/versions")]
    [InlineData("https://modrinth.com/project/sodium")]
    public void NonOfficialOrNonProjectUrlIsRejected(string value)
    {
        ModProjectUrls.Resolve(
                ModSearchSources.CurseForge,
                "238222",
                Uri.TryCreate(value, UriKind.Absolute, out var parsed) ? parsed : null)
            .Should().BeNull();
    }

    [Fact]
    public void ResolveValidatesKnownLinkAndFallsBackOnlyForModrinth()
    {
        ModProjectUrls.Resolve(
                ModSearchSources.Modrinth,
                "sodium",
                new Uri("https://evil.example/project/sodium"))
            .Should().Be(new Uri("https://modrinth.com/project/sodium"));
        ModProjectUrls.Resolve(
                ModSearchSources.CurseForge,
                "238222",
                "https://www.curseforge.com/projects/238222")
            .Should().BeNull("CurseForge numeric ids do not prove a canonical slug page");
        ModProjectUrls.Resolve(
                ModSearchSources.CurseForge,
                "238222",
                "https://www.curseforge.com/minecraft/mc-mods/jei")
            .Should().Be(new Uri("https://www.curseforge.com/minecraft/mc-mods/jei"));
    }
}
