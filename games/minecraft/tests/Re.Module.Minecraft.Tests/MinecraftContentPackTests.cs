using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using Re.Eco.Minecraft;
using Re.Module.Sdk;
using Re.Product;

namespace Re.Module.Minecraft.Tests;

/// <summary>The content profile exposes installed resource packs and shader packs with stable
/// prefixed ids, and IContentEdit toggles them through the same options semantics the pack
/// commands use, refusing unsafe ids and skipping writes that would change nothing.</summary>
public sealed class MinecraftContentPackTests
{
    [Fact]
    public async Task ResourceAndShaderEntriesUseStableIdsAndStayInstanceScoped()
    {
        await using var fixture = await MinecraftModuleFixture.StartAsync();
        await fixture.CreateInstanceAsync("Demo");
        await fixture.CreateInstanceAsync("Other");
        await fixture.CreateInstanceAsync("Plain");

        var demo = fixture.StorageRoot("demo");
        Directory.CreateDirectory(Path.Combine(demo, "resourcepacks"));
        Directory.CreateDirectory(Path.Combine(demo, "shaderpacks"));
        var better = Path.Combine(demo, "resourcepacks", "Better.zip");
        WriteResourcePack(better, 15, "Better textures");
        var broken = Path.Combine(demo, "resourcepacks", "Broken.zip");
        File.WriteAllText(broken, "not a zip");
        WriteShaderPack(Path.Combine(demo, "shaderpacks", "Complementary.zip"));
        File.WriteAllText(
            Path.Combine(demo, "options.txt"),
            "fov:70\nresourcePacks:[\"file/Better.zip\"]\n");
        Directory.CreateDirectory(Path.Combine(demo, "config"));
        File.WriteAllText(
            Path.Combine(demo, "config", "iris.properties"),
            "shaderPack=Complementary.zip\nenableShaders=true\n");

        var other = fixture.StorageRoot("other");
        Directory.CreateDirectory(Path.Combine(other, "resourcepacks"));
        WriteResourcePack(Path.Combine(other, "resourcepacks", "Other.zip"), 8, "Other pack");
        File.WriteAllText(
            Path.Combine(other, "options.txt"),
            "resourcePacks:[\"file/Other.zip\"]\n");

        var plain = fixture.StorageRoot("plain");
        Directory.CreateDirectory(Path.Combine(plain, "shaderpacks"));
        WriteShaderPack(Path.Combine(plain, "shaderpacks", "NoOptions.zip"));

        var content = await ContentAsync(fixture);

        var demoProfile = await ProfileAsync(content, "demo");
        var demoIds = demoProfile.Entries.Select(entry => entry.Id).ToArray();
        demoIds.Should().Contain("resourcepack:Better.zip")
            .And.Contain("resourcepack:Broken.zip")
            .And.Contain("shaderpack:Complementary.zip")
            .And.NotContain("resourcepack:Other.zip")
            .And.NotContain("shaderpack:NoOptions.zip");

        var betterEntry = demoProfile.Entries.Single(entry =>
            entry.Id == "resourcepack:Better.zip");
        betterEntry.Name.Should().Be("Better.zip");
        betterEntry.Kind.Should().Be(ContentKinds.ResourcePack);
        betterEntry.Source.Should().Be("local");
        betterEntry.Enabled.Should().BeTrue();
        betterEntry.Pinned.Should().BeFalse();
        betterEntry.Facts["name"].Should().Be("Better.zip");
        betterEntry.Facts["packFormat"].Should().Be("15");
        betterEntry.Facts["description"].Should().Be("Better textures");
        betterEntry.Facts["editable"].Should().Be("true");
        long.Parse(betterEntry.Facts["size"], CultureInfo.InvariantCulture)
            .Should().BeGreaterThan(0);

        var brokenEntry = demoProfile.Entries.Single(entry =>
            entry.Id == "resourcepack:Broken.zip");
        brokenEntry.Enabled.Should().BeFalse();
        brokenEntry.Facts["editable"].Should().Be("true");
        brokenEntry.Facts.Should().ContainKey("error");

        var shaderEntry = demoProfile.Entries.Single(entry =>
            entry.Id == "shaderpack:Complementary.zip");
        shaderEntry.Name.Should().Be("Complementary.zip");
        shaderEntry.Kind.Should().Be(ContentKinds.ShaderPack);
        shaderEntry.Enabled.Should().BeTrue();
        shaderEntry.Facts["editable"].Should().Be("true");

        var otherProfile = await ProfileAsync(content, "other");
        otherProfile.Entries.Select(entry => entry.Id).Should().Equal("resourcepack:Other.zip");
        otherProfile.Entries.Single().Enabled.Should().BeTrue();

        var plainProfile = await ProfileAsync(content, "plain");
        var noOptions = plainProfile.Entries.Single(entry =>
            entry.Id == "shaderpack:NoOptions.zip");
        noOptions.Kind.Should().Be(ContentKinds.ShaderPack);
        noOptions.Enabled.Should().BeFalse();
        noOptions.Facts["editable"].Should().Be("false");
        noOptions.Facts["readOnlyReason"]
            .Should().Be(MinecraftContentGame.ShaderOptionsReadOnlyReason);
    }

    [Fact]
    public async Task ResourcePackToggleRequiresConsentSkipsNoOpWritesAndRefusesUnknownIds()
    {
        await using var fixture = await MinecraftModuleFixture.StartAsync();
        await fixture.CreateInstanceAsync("Demo");
        await fixture.CreateInstanceAsync("Other");

        var demo = fixture.StorageRoot("demo");
        Directory.CreateDirectory(Path.Combine(demo, "resourcepacks"));
        var better = Path.Combine(demo, "resourcepacks", "Better.zip");
        var maybe = Path.Combine(demo, "resourcepacks", "Maybe.zip");
        WriteResourcePack(better, 15, "Better");
        WriteResourcePack(maybe, 15, "Maybe");
        var options = Path.Combine(demo, "options.txt");
        File.WriteAllText(options, "fov:70\nresourcePacks:[]\n");

        var other = fixture.StorageRoot("other");
        Directory.CreateDirectory(Path.Combine(other, "resourcepacks"));
        var otherOptions = Path.Combine(other, "options.txt");
        File.WriteAllText(otherOptions, "fov:80\nresourcePacks:[]\n");

        var edit = await ContentEditAsync(fixture);

        var unconfirmed = () => edit.SetEnabledAsync(
            new ContentToggleRequest(
                "demo", ["resourcepack:Better.zip"], Enabled: true));
        var refused = await FluentActions.Awaiting(unconfirmed)
            .Should().ThrowAsync<ContentCapabilityException>();
        refused.Which.Code.Should().Be(ContentErrorCodes.ConsentRequired);
        File.ReadAllText(options).Should().Be("fov:70\nresourcePacks:[]\n");

        var enabled = await edit.SetEnabledAsync(
            new ContentToggleRequest(
                "demo", ["resourcepack:Better.zip"], Enabled: true, Confirmed: true));
        enabled.Edit.Should().Be(new ContentEditView(Enabled: true));
        enabled.Entries.Single(entry => entry.Id == "resourcepack:Better.zip")
            .Enabled.Should().BeTrue();
        File.ReadAllText(options).Should().Be(
            "fov:70\nresourcePacks:[\"file/Better.zip\"]\n");
        File.ReadAllText(otherOptions).Should().Be("fov:80\nresourcePacks:[]\n");

        var before = Stamp(options);
        var again = await edit.SetEnabledAsync(
            new ContentToggleRequest(
                "demo", ["resourcepack:Better.zip"], Enabled: true, Confirmed: true));
        again.Entries.Single(entry => entry.Id == "resourcepack:Better.zip")
            .Enabled.Should().BeTrue();
        File.GetLastWriteTimeUtc(options).Should().Be(
            before, "an already-enabled pack must not rewrite options.txt");

        var both = await edit.SetEnabledAsync(
            new ContentToggleRequest(
                "demo",
                ["resourcepack:Maybe.zip", "resourcepack:Maybe.zip"],
                Enabled: true,
                Confirmed: true));
        both.Entries.Single(entry => entry.Id == "resourcepack:Maybe.zip")
            .Enabled.Should().BeTrue();
        File.ReadAllText(options).Should().Be(
            "fov:70\nresourcePacks:[\"file/Better.zip\",\"file/Maybe.zip\"]\n");

        var disabled = await edit.SetEnabledAsync(
            new ContentToggleRequest(
                "demo",
                ["resourcepack:Better.zip", "resourcepack:Maybe.zip"],
                Enabled: false,
                Confirmed: true));
        disabled.Entries.Should().NotContain(entry =>
            entry.Kind == ContentKinds.ResourcePack && entry.Enabled);
        File.ReadAllText(options).Should().Be("fov:70\nresourcePacks:[]\n");

        var afterDisable = Stamp(options);
        await edit.SetEnabledAsync(
            new ContentToggleRequest(
                "demo", ["resourcepack:Better.zip"], Enabled: false, Confirmed: true));
        File.GetLastWriteTimeUtc(options).Should().Be(
            afterDisable, "an already-disabled pack must not rewrite options.txt");

        foreach (var id in new[]
        {
            "resourcepack:Missing.zip",
            "resourcepack:../Better.zip",
            "resourcepack:Better.zip/../Escape.zip",
            "shaderpack:Better.zip",
            "",
        })
        {
            var invalid = () => edit.SetEnabledAsync(
                new ContentToggleRequest("demo", [id], Enabled: true, Confirmed: true));
            var error = await FluentActions.Awaiting(invalid)
                .Should().ThrowAsync<ContentCapabilityException>();
            error.Which.Code.Should().Be(ContentErrorCodes.InvalidPackage, $"id '{id}'");
        }
        File.ReadAllText(options).Should().Be("fov:70\nresourcePacks:[]\n");
    }

    [Fact]
    public async Task ShaderToggleUsesIrisSelectionAndDisableSemantics()
    {
        await using var fixture = await MinecraftModuleFixture.StartAsync();
        await fixture.CreateInstanceAsync("Demo");
        var demo = fixture.StorageRoot("demo");
        Directory.CreateDirectory(Path.Combine(demo, "shaderpacks"));
        WriteShaderPack(Path.Combine(demo, "shaderpacks", "A.zip"));
        WriteShaderPack(Path.Combine(demo, "shaderpacks", "B.zip"));
        var iris = Path.Combine(demo, "config", "iris.properties");
        var edit = await ContentEditAsync(fixture);

        var missing = () => edit.SetEnabledAsync(
            new ContentToggleRequest(
                "demo", ["shaderpack:A.zip"], Enabled: true, Confirmed: true));
        var refused = await FluentActions.Awaiting(missing)
            .Should().ThrowAsync<ContentCapabilityException>();
        refused.Which.Code.Should().Be(ContentErrorCodes.Unresolvable);
        File.Exists(iris).Should().BeFalse();
        File.Exists(Path.Combine(demo, "optionsshaders.txt")).Should().BeFalse();

        Directory.CreateDirectory(Path.Combine(demo, "config"));
        File.WriteAllText(iris, "shaderPack=\nenableShaders=false\n");

        var enabled = await edit.SetEnabledAsync(
            new ContentToggleRequest(
                "demo", ["shaderpack:A.zip"], Enabled: true, Confirmed: true));
        enabled.Entries.Single(entry => entry.Id == "shaderpack:A.zip").Enabled.Should().BeTrue();
        enabled.Entries.Single(entry => entry.Id == "shaderpack:B.zip").Enabled.Should().BeFalse();
        File.ReadAllText(iris).Should()
            .Contain("shaderPack=A.zip")
            .And.Contain("enableShaders=true");

        var beforeInactiveDisable = Stamp(iris);
        await edit.SetEnabledAsync(
            new ContentToggleRequest(
                "demo", ["shaderpack:B.zip"], Enabled: false, Confirmed: true));
        File.ReadAllText(iris).Should()
            .Contain("shaderPack=A.zip")
            .And.Contain("enableShaders=true");
        File.GetLastWriteTimeUtc(iris).Should().Be(
            beforeInactiveDisable, "disabling an unselected shader pack writes nothing");

        var disabled = await edit.SetEnabledAsync(
            new ContentToggleRequest(
                "demo", ["shaderpack:A.zip"], Enabled: false, Confirmed: true));
        disabled.Entries.Should().NotContain(entry =>
            entry.Kind == ContentKinds.ShaderPack && entry.Enabled);
        File.ReadAllText(iris).Should()
            .Contain("shaderPack=A.zip")
            .And.Contain("enableShaders=false");

        var afterDisable = Stamp(iris);
        await edit.SetEnabledAsync(
            new ContentToggleRequest(
                "demo", ["shaderpack:A.zip"], Enabled: false, Confirmed: true));
        File.GetLastWriteTimeUtc(iris).Should().Be(afterDisable);

        var reselected = await edit.SetEnabledAsync(
            new ContentToggleRequest(
                "demo", ["shaderpack:A.zip"], Enabled: true, Confirmed: true));
        reselected.Entries.Single(entry => entry.Id == "shaderpack:A.zip").Enabled.Should().BeTrue();
        File.ReadAllText(iris).Should()
            .Contain("shaderPack=A.zip")
            .And.Contain("enableShaders=true");

        var switched = await edit.SetEnabledAsync(
            new ContentToggleRequest(
                "demo", ["shaderpack:B.zip"], Enabled: true, Confirmed: true));
        switched.Entries.Single(entry => entry.Id == "shaderpack:B.zip").Enabled.Should().BeTrue();
        switched.Entries.Single(entry => entry.Id == "shaderpack:A.zip").Enabled.Should().BeFalse();
        File.ReadAllText(iris).Should()
            .Contain("shaderPack=B.zip")
            .And.Contain("enableShaders=true");

        var snapshot = File.ReadAllText(iris);
        var multiple = () => edit.SetEnabledAsync(
            new ContentToggleRequest(
                "demo",
                ["shaderpack:A.zip", "shaderpack:B.zip"],
                Enabled: true,
                Confirmed: true));
        var multipleRefusal = await FluentActions.Awaiting(multiple)
            .Should().ThrowAsync<ContentCapabilityException>();
        multipleRefusal.Which.Code.Should().Be(ContentErrorCodes.InvalidPackage);
        File.ReadAllText(iris).Should().Be(snapshot);

        var traversal = () => edit.SetEnabledAsync(
            new ContentToggleRequest(
                "demo", ["shaderpack:../A.zip"], Enabled: true, Confirmed: true));
        var traversalRefusal = await FluentActions.Awaiting(traversal)
            .Should().ThrowAsync<ContentCapabilityException>();
        traversalRefusal.Which.Code.Should().Be(ContentErrorCodes.InvalidPackage);
        File.ReadAllText(iris).Should().Be(snapshot);
    }

    [Fact]
    public async Task ShaderToggleFallsBackToOptiFineAndPrefersIrisWhenBothExist()
    {
        await using var fixture = await MinecraftModuleFixture.StartAsync();
        await fixture.CreateInstanceAsync("Demo");
        var demo = fixture.StorageRoot("demo");
        Directory.CreateDirectory(Path.Combine(demo, "shaderpacks"));
        WriteShaderPack(Path.Combine(demo, "shaderpacks", "Opti.zip"));
        var optifine = Path.Combine(demo, "optionsshaders.txt");
        File.WriteAllText(optifine, "shaderPack=\n");
        var edit = await ContentEditAsync(fixture);

        var enabled = await edit.SetEnabledAsync(
            new ContentToggleRequest(
                "demo", ["shaderpack:Opti.zip"], Enabled: true, Confirmed: true));
        enabled.Entries.Single(entry => entry.Id == "shaderpack:Opti.zip").Enabled.Should().BeTrue();
        File.ReadAllText(optifine).Should().Contain("shaderPack=Opti.zip");

        var disabled = await edit.SetEnabledAsync(
            new ContentToggleRequest(
                "demo", ["shaderpack:Opti.zip"], Enabled: false, Confirmed: true));
        disabled.Entries.Single(entry => entry.Id == "shaderpack:Opti.zip")
            .Enabled.Should().BeFalse();
        var optifineText = File.ReadAllText(optifine);
        optifineText.Should().NotContain("shaderPack=Opti.zip");

        Directory.CreateDirectory(Path.Combine(demo, "config"));
        var iris = Path.Combine(demo, "config", "iris.properties");
        File.WriteAllText(iris, "shaderPack=\nenableShaders=false\n");
        var beforeIris = File.ReadAllText(optifine);

        var viaIris = await edit.SetEnabledAsync(
            new ContentToggleRequest(
                "demo", ["shaderpack:Opti.zip"], Enabled: true, Confirmed: true));
        viaIris.Entries.Single(entry => entry.Id == "shaderpack:Opti.zip").Enabled.Should().BeTrue();
        File.ReadAllText(iris).Should()
            .Contain("shaderPack=Opti.zip")
            .And.Contain("enableShaders=true");
        File.ReadAllText(optifine).Should().Be(
            beforeIris, "Iris owns shader selection when both options files exist");
    }

    [Fact]
    public async Task PackTogglePreflightsMixedRequestsBeforeWritingAnything()
    {
        await using var fixture = await MinecraftModuleFixture.StartAsync();
        await fixture.CreateInstanceAsync("Demo");
        var demo = fixture.StorageRoot("demo");
        Directory.CreateDirectory(Path.Combine(demo, "resourcepacks"));
        Directory.CreateDirectory(Path.Combine(demo, "shaderpacks"));
        WriteResourcePack(Path.Combine(demo, "resourcepacks", "Better.zip"), 15, "Better");
        WriteShaderPack(Path.Combine(demo, "shaderpacks", "A.zip"));
        WriteShaderPack(Path.Combine(demo, "shaderpacks", "B.zip"));
        var options = Path.Combine(demo, "options.txt");
        File.WriteAllText(options, "resourcePacks:[]\n");
        Directory.CreateDirectory(Path.Combine(demo, "config"));
        var iris = Path.Combine(demo, "config", "iris.properties");
        File.WriteAllText(iris, "shaderPack=\nenableShaders=false\n");
        var edit = await ContentEditAsync(fixture);

        var applied = await edit.SetEnabledAsync(
            new ContentToggleRequest(
                "demo",
                ["resourcepack:Better.zip", "shaderpack:A.zip"],
                Enabled: true,
                Confirmed: true));
        applied.Edit.Should().Be(new ContentEditView(Enabled: true));
        applied.Entries.Single(entry => entry.Id == "resourcepack:Better.zip")
            .Enabled.Should().BeTrue();
        applied.Entries.Single(entry => entry.Id == "shaderpack:A.zip").Enabled.Should().BeTrue();
        applied.Entries.Single(entry => entry.Id == "shaderpack:B.zip").Enabled.Should().BeFalse();
        File.ReadAllText(options).Should().Contain("[\"file/Better.zip\"]");
        File.ReadAllText(iris).Should()
            .Contain("shaderPack=A.zip")
            .And.Contain("enableShaders=true");

        var cleared = await edit.SetEnabledAsync(
            new ContentToggleRequest(
                "demo",
                ["resourcepack:Better.zip", "shaderpack:A.zip"],
                Enabled: false,
                Confirmed: true));
        cleared.Entries.Should().NotContain(entry => entry.Enabled);
        File.ReadAllText(options).Should().Contain("resourcePacks:[]");
        File.ReadAllText(iris).Should().Contain("enableShaders=false");

        File.WriteAllText(options, "resourcePacks:[]\n");
        var irisText = File.ReadAllText(iris);
        var multiple = () => edit.SetEnabledAsync(
            new ContentToggleRequest(
                "demo",
                ["resourcepack:Better.zip", "shaderpack:A.zip", "shaderpack:B.zip"],
                Enabled: true,
                Confirmed: true));
        var multipleRefusal = await FluentActions.Awaiting(multiple)
            .Should().ThrowAsync<ContentCapabilityException>();
        multipleRefusal.Which.Code.Should().Be(ContentErrorCodes.InvalidPackage);
        File.ReadAllText(options).Should().Be("resourcePacks:[]\n");
        File.ReadAllText(iris).Should().Be(irisText);

        File.Delete(iris);
        var missingShaderOptions = () => edit.SetEnabledAsync(
            new ContentToggleRequest(
                "demo",
                ["resourcepack:Better.zip", "shaderpack:A.zip"],
                Enabled: true,
                Confirmed: true));
        var preflight = await FluentActions.Awaiting(missingShaderOptions)
            .Should().ThrowAsync<ContentCapabilityException>();
        preflight.Which.Code.Should().Be(ContentErrorCodes.Unresolvable);
        File.ReadAllText(options).Should().Be(
            "resourcePacks:[]\n", "the resource pack must not be written when shader preflight fails");
        File.Exists(iris).Should().BeFalse();
    }

    private static async Task<IContentGame> ContentAsync(MinecraftModuleFixture fixture)
    {
        var game = (await fixture.Host.ListGamesAsync())
            .Single(status => status.Id == MinecraftPlugin.EcosystemId);
        return game.Should().BeAssignableTo<IContentGame>().Subject;
    }

    private static async Task<IContentEdit> ContentEditAsync(MinecraftModuleFixture fixture)
    {
        var game = (await fixture.Host.ListGamesAsync())
            .Single(status => status.Id == MinecraftPlugin.EcosystemId);
        return game.Should().BeAssignableTo<IContentEdit>().Subject;
    }

    private static async Task<ContentProfile> ProfileAsync(IContentGame content, string instanceId) =>
        (await content.ListProfilesAsync())
            .Single(profile => profile.InstanceId == instanceId);

    private static DateTime Stamp(string path)
    {
        var stamp = DateTime.UtcNow.AddMinutes(-5);
        File.SetLastWriteTimeUtc(path, stamp);
        return File.GetLastWriteTimeUtc(path);
    }

    private static void WriteResourcePack(string path, int format, string description)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        var entry = zip.CreateEntry("pack.mcmeta");
        using var stream = entry.Open();
        JsonSerializer.Serialize(stream, new { pack = new { pack_format = format, description } });
    }

    private static void WriteShaderPack(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        var entry = zip.CreateEntry("shaders/shader.fsh");
        using var stream = entry.Open();
        stream.Write([1, 2, 3]);
    }
}
