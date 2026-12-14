using System.Xml.Linq;
using FluentAssertions;
using Re.Product;
using Re.Product.Sharing;

namespace Re.Module.RimWorld.Tests;

/// <summary>The RimWorld share adapter emits normalized v2 references and hints while keeping
/// older v1 documents readable and refusing malformed documents before any write.</summary>
public sealed class RimWorldShareTests
{
    [Fact]
    public async Task CaptureV2RoundTripsWorkshopMetadataAndInstallHints()
    {
        using var fixture = new RimWorldFixture();
        fixture.CreateMod("Alpha", "author.alpha", name: "Alpha", modVersion: "1.3");
        fixture.CreateWorkshopMod(2557224146, "author.workshop", "Workshop Mod", "2.1");
        fixture.WriteConfig(["author.workshop", "author.alpha"]);
        await using var host = await fixture.StartAsync();
        var share = host.ShareGames.Find("eco:rimworld")!;
        var target = (await share.ListTargetsAsync()).Single(item => item.Id == "active");

        var capture = await share.CaptureAsync(
            new ShareCaptureRequest(target, "Workshop order", null, null, false));

        share.Should().BeAssignableTo<IShareGamePayloadContract>()
            .Which.PayloadContract.Should().Be(SharePayloadContract.Normalized);
        capture.Payload.Kind.Should().Be("rimworld/loadorder-v2");
        using (var document = System.Text.Json.JsonDocument.Parse(capture.Payload.Json))
        {
            var mods = document.RootElement.GetProperty("mods").EnumerateArray().ToArray();
            mods.Select(mod => mod.GetProperty("packageId").GetString())
                .Should().Equal("author.workshop", "author.alpha");
            mods[0].GetProperty("name").GetString().Should().Be("Workshop Mod");
            mods[0].GetProperty("version").GetString().Should().Be("2.1");
            mods[0].GetProperty("source").GetString().Should().Be("workshop");
            mods[0].GetProperty("publishedFileId").GetUInt64().Should().Be(2557224146);
            mods[1].GetProperty("source").GetString().Should().Be("local");
        }

        capture.Payload.References.Should().NotBeNull();
        var references = capture.Payload.References!;
        var workshop = references.Single(entry => entry.Id == "author.workshop");
        workshop.Name.Should().Be("Workshop Mod");
        workshop.Version.Should().Be("2.1");
        workshop.Provider.Should().Be("workshop");
        workshop.ProjectId.Should().Be("author.workshop");
        workshop.FileId.Should().Be("2557224146");
        workshop.Required.Should().BeTrue();
        workshop.Side.Should().BeNull();
        workshop.InstallHint.Should().Be("rl rimworld mods install 2557224146");
        var local = references.Single(entry => entry.Id == "author.alpha");
        local.InstallHint.Should().BeNull();
        local.FileId.Should().BeNull();

        var profile = ShareProfile(capture.Payload, "Roundtrip");
        var preview = await share.PreviewAsync(
            new SharePreviewRequest(profile, null, Replace: false));
        preview.CanApply.Should().BeTrue(string.Join("; ", preview.Conflicts));
        preview.Conflicts.Should().BeEmpty();

        var applied = await share.ApplyAsync(new ShareApplyRequest(
            profile, "roundtrip", AllowNetwork: false, AllowWrite: true,
            AllowUserData: false, Replace: false, Force: false, LocalTargetName: null));

        applied.Succeeded.Should().BeTrue(applied.Detail);
        applied.LocalTargetId.Should().Be("roundtrip");
        ReadActive(fixture.ModsConfigPath).Should().Equal("author.workshop", "author.alpha");
    }

    [Fact]
    public async Task V1LoadOrdersRemainReadableForPreviewAndApply()
    {
        using var fixture = new RimWorldFixture();
        fixture.CreateMod("Alpha", "author.alpha");
        fixture.CreateMod("Beta", "author.beta");
        fixture.WriteConfig(["author.beta"]);
        await using var host = await fixture.StartAsync();
        var share = host.ShareGames.Find("eco:rimworld")!;
        var payload = new ShareGamePayload(
            "rimworld/loadorder-v1",
            """
            {
              "profile": "legacy",
              "gameVersion": "1.6",
              "activeMods": ["author.alpha"]
            }
            """);
        payload.References.Should().BeNull();
        var profile = ShareProfile(payload, "Legacy");

        var preview = await share.PreviewAsync(
            new SharePreviewRequest(profile, "legacy-copy", Replace: false));
        preview.CanApply.Should().BeTrue(string.Join("; ", preview.Conflicts));

        var applied = await share.ApplyAsync(new ShareApplyRequest(
            profile, "legacy-copy", false, true, false, false, false, null));

        applied.Succeeded.Should().BeTrue(applied.Detail);
        ReadActive(fixture.ModsConfigPath).Should().Equal("author.alpha");
    }

    [Fact]
    public async Task PreviewMissingModsCarriesInstallHintFromReferences()
    {
        using var fixture = new RimWorldFixture();
        fixture.CreateMod("Alpha", "author.alpha");
        fixture.WriteConfig(["author.alpha"]);
        await using var host = await fixture.StartAsync();
        var share = host.ShareGames.Find("eco:rimworld")!;
        var payload = new ShareGamePayload(
            "rimworld/loadorder-v2",
            """
            {
              "profile": "shared",
              "gameVersion": "1.6",
              "mods": [
                {
                  "packageId": "author.alpha",
                  "name": "Alpha",
                  "version": "1.0",
                  "source": "local",
                  "publishedFileId": null
                },
                {
                  "packageId": "ghost.mod",
                  "name": "Ghost",
                  "version": "1.0",
                  "source": "workshop",
                  "publishedFileId": 12345
                }
              ]
            }
            """)
        {
            References =
            [
                new ShareContentEntry(
                    "ghost.mod",
                    "Ghost",
                    ShareContentKinds.Mod,
                    Version: "1.0",
                    Provider: "workshop",
                    ProjectId: "ghost.mod",
                    FileId: "12345",
                    Required: true)
                {
                    InstallHint = "rl rimworld mods install 12345",
                },
            ],
        };
        var profile = ShareProfile(payload, "Shared");

        var preview = await share.PreviewAsync(
            new SharePreviewRequest(profile, "hinted", Replace: false));

        preview.CanApply.Should().BeTrue(string.Join("; ", preview.Conflicts));
        preview.Conflicts.Should().BeEmpty();
        preview.Warnings.Should().Contain(warning =>
            warning.Contains("ghost.mod")
            && warning.Contains("rl rimworld mods install 12345"));
    }

    [Fact]
    public async Task MalformedV2DocumentsAreRefusedBeforeAnyWrite()
    {
        using var fixture = new RimWorldFixture();
        fixture.WriteConfig(["ludeon.rimworld"]);
        await using var host = await fixture.StartAsync();
        var share = host.ShareGames.Find("eco:rimworld")!;
        var before = File.ReadAllBytes(fixture.ModsConfigPath);
        var cases = new (string Json, string Message)[]
        {
            ("not json", "not valid JSON"),
            ("""{"profile":"x","mods":null}""", "no mod list"),
            ("""{"profile":"x","mods":[{}]}""", "no package id"),
            ("""{"profile":"x","mods":[{"packageId":"  "}]}""", "no package id"),
        };

        foreach (var (json, expected) in cases)
        {
            var profile = ShareProfile(
                new ShareGamePayload("rimworld/loadorder-v2", json), "Malformed");
            var preview = await share.PreviewAsync(
                new SharePreviewRequest(profile, "malformed", Replace: false));
            preview.CanApply.Should().BeFalse();
            preview.Conflicts.Should().Contain(conflict => conflict.Contains(expected));

            var apply = await share.ApplyAsync(new ShareApplyRequest(
                profile, "malformed", false, true, false, false, false, null));
            apply.Succeeded.Should().BeFalse();
            apply.Detail.Should().Contain(expected);
        }

        File.ReadAllBytes(fixture.ModsConfigPath).Should().Equal(before);
    }

    private static ShareProfileDocument ShareProfile(
        ShareGamePayload payload,
        string name)
    {
        var now = DateTimeOffset.UtcNow;
        return new ShareProfileDocument(
            SchemaVersion: 1,
            ProfileId: "shared",
            Name: name,
            Description: null,
            Author: null,
            GameId: "eco:rimworld",
            GameName: "RimWorld",
            Revision: 1,
            RevisionId: "revision-1",
            CreatedAt: now,
            UpdatedAt: now,
            Payload: payload,
            Attachments: [],
            Sources: [],
            ApproximateBytes: 0);
    }

    private static IReadOnlyList<string> ReadActive(string path)
    {
        var document = XDocument.Load(path);
        return document.Root!
            .Element("activeMods")!
            .Elements("li")
            .Select(element => element.Value)
            .ToArray();
    }
}
