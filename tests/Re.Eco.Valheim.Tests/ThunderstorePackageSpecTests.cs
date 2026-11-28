using FluentAssertions;

namespace Re.Eco.Valheim.Tests;

public sealed class ThunderstorePackageSpecTests
{
    [Theory]
    [InlineData("denikson/BepInExPack_Valheim", "denikson", "BepInExPack_Valheim", null)]
    [InlineData("denikson/BepInExPack_Valheim@5.4.2360", "denikson", "BepInExPack_Valheim", "5.4.2360")]
    [InlineData("denikson-BepInExPack_Valheim", "denikson", "BepInExPack_Valheim", null)]
    [InlineData("denikson-BepInExPack_Valheim-5.4.2360", "denikson", "BepInExPack_Valheim", "5.4.2360")]
    [InlineData("Jotunn-Jotunn-2.30.3", "Jotunn", "Jotunn", "2.30.3")]
    [InlineData("BepInEx_ConfigurationManager", "BepInEx_ConfigurationManager", null, null)]
    public void ParsesAcceptedSpellings(
        string text,
        string expectedNamespace,
        string? expectedName,
        string? expectedVersion)
    {
        if (expectedName is null)
        {
            ThunderstorePackageSpec.TryParse(text, out _).Should().BeFalse();
            return;
        }
        var parsed = ThunderstorePackageSpec.Parse(text);
        parsed.Namespace.Should().Be(expectedNamespace);
        parsed.Name.Should().Be(expectedName);
        parsed.Version.Should().Be(expectedVersion);
    }

    [Theory]
    [InlineData("../evil")]
    [InlineData("Namespace/../Name")]
    [InlineData("/absolute")]
    [InlineData("Namespace/Name@x")]
    [InlineData("Namespace/Name@1..2")]
    [InlineData("Namespace/Name/Extra")]
    [InlineData("")]
    public void RejectsTraversalAndMalformedVersions(string text)
    {
        ThunderstorePackageSpec.TryParse(text, out _).Should().BeFalse();
    }
}
