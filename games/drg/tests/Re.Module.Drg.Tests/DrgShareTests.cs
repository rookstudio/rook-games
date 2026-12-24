using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using FluentAssertions;
using Re.Eco.Drg;
using Re.Product;
using Re.Product.Sharing;

namespace Re.Module.Drg.Tests;

/// <summary>Exercises the DRG share adapter over named profiles, exact mod.io pins, integration
/// provider requirements and isolated import/rollback against the real module host.</summary>
public sealed class DrgShareTests
{
    [Fact]
    public async Task CapturePinsModIoFilesAndRecordsIntegrationRequirementWithoutLocalPaths()
    {
        await using var fixture = await DrgModuleFixture.StartAsync(steam: false, withProvider: true);
        var layout = DrgLayout.Create(fixture.LayoutRoot, fixture.GameDirectory);
        var profiles = new DrgProfiles(layout);
        var now = DateTimeOffset.UnixEpoch;
        var sha = new string('a', 64);
        profiles.Save(new DrgProfileDocument("adventure", DrgProfileDocument.CurrentSchema, now,
        [
            new DrgProfileMod(
                "Alpha Mod", true, sha, 1111, "https://mod.io/g/drg/m/alpha",
                "https://mod.io/g/drg/m/alpha#111/222", "V11", "../../../", [], [], now,
                111, 222, "1.0.0", [333]),
            new DrgProfileMod(
                "Beta Mod", false, sha, 2222, "https://mod.io/g/drg/m/beta",
                "https://mod.io/g/drg/m/beta#444/555", "V11", "../../../", [], [], now,
                444, 555, "2.0.0"),
            new DrgProfileMod(
                "Local Off", false, sha, 3333, "/home/someone/private/LocalOff.pak",
                null, "V11", "../../../", [], [], now),
        ]));

        var share = fixture.Host.ShareGames.Find("eco:drg")!;
        share.Should().BeAssignableTo<IShareGamePayloadContract>()
            .Which.PayloadContract.Should().Be(SharePayloadContract.Normalized);
        var targets = await share.ListTargetsAsync();
        var target = targets.Should().ContainSingle().Subject;
        target.Id.Should().Be("adventure");
        target.Name.Should().Be("adventure");
        target.ContentCount.Should().Be(3);
        target.Detail.Should().Contain("3 mod(s)").And.Contain("1 enabled");

        var capture = await share.CaptureAsync(
            new ShareCaptureRequest(target, "Adventure", null, null, IncludeUserFiles: false));
        capture.Attachments.Should().BeEmpty();
        capture.Payload.Kind.Should().Be(DrgShareGame.PayloadKind);
        capture.Payload.Json.Should().NotContain("LocalOff")
            .And.NotContain("/home/someone")
            .And.NotContain("x3daudio1_7");
        capture.Warning.Should().Contain("disabled local or URL-only")
            .And.Contain(TestIntegrationContract.ProviderId);
        capture.Sources.Select(source => source.Prefix)
            .Should().Equal(DrgShareGame.ModIoApiPrefix, DrgShareGame.ModIoDownloadPrefix);
        capture.Manifest.Should().NotBeNull();
        capture.Manifest!.Entries.Select(entry => entry.Id)
            .Should().Equal("modio:111", "modio:444");
        var first = capture.Manifest.Entries[0];
        first.Provider.Should().Be("modio");
        first.ProjectId.Should().Be("111");
        first.FileId.Should().Be("222");
        first.Sha256.Should().Be(sha);
        first.Size.Should().Be(1111);
        first.Required.Should().BeFalse();
        capture.Payload.References.Should().NotBeNull();
        capture.Payload.References!.Should().Contain(entry =>
            entry.Kind == "provider"
            && entry.Provider == TestIntegrationContract.ProviderId
            && entry.ProjectId == TestIntegrationContract.ProviderVersion);

        using var document = JsonDocument.Parse(capture.Payload.Json);
        var root = document.RootElement;
        root.GetProperty("profile").GetString().Should().Be("adventure");
        root.GetProperty("mods").GetArrayLength().Should().Be(2);
        var alpha = root.GetProperty("mods")[0];
        alpha.GetProperty("name").GetString().Should().Be("Alpha Mod");
        alpha.GetProperty("enabled").GetBoolean().Should().BeTrue();
        alpha.GetProperty("nameId").GetString().Should().Be("alpha");
        alpha.GetProperty("sha256").GetString().Should().Be(sha);
        alpha.GetProperty("size").GetInt64().Should().Be(1111);
        root.GetProperty("mods")[1].GetProperty("enabled").GetBoolean().Should().BeFalse();
        var integration = root.GetProperty("integration");
        integration.GetProperty("providerId").GetString()
            .Should().Be(TestIntegrationContract.ProviderId);
        integration.GetProperty("providerVersion").GetString()
            .Should().Be(TestIntegrationContract.ProviderVersion);
        integration.TryGetProperty("runtimeFileName", out _).Should().BeFalse();
        integration.TryGetProperty("edits", out _).Should().BeFalse();
    }

    [Fact]
    public async Task CaptureRefusesEnabledNonPortableModsWithoutLeakingPaths()
    {
        await using var fixture = await DrgModuleFixture.StartAsync(steam: false, withProvider: true);
        var layout = DrgLayout.Create(fixture.LayoutRoot, fixture.GameDirectory);
        var profiles = new DrgProfiles(layout);
        var now = DateTimeOffset.UnixEpoch;
        profiles.Save(new DrgProfileDocument("local", DrgProfileDocument.CurrentSchema, now,
        [
            new DrgProfileMod(
                "Local On", true, new string('b', 64), 1234,
                "/secret/path/LocalOn.pak", null, "V11", "../../../", [], [], now),
        ]));
        var share = fixture.Host.ShareGames.Find("eco:drg")!;
        var before = SnapshotTree(fixture.LayoutRoot);

        var refused = await share
            .Invoking(value => value.CaptureAsync(new ShareCaptureRequest(
                new ShareLocalTarget(
                    "eco:drg", "Deep Rock Galactic", "local", "local", null, string.Empty, 1),
                "Local", null, null, IncludeUserFiles: false)))
            .Should().ThrowAsync<ShareException>();

        refused.Which.Code.Should().Be(ShareCodes.InvalidProfile);
        refused.Which.Message.Should().Contain("Local On")
            .And.Contain("mod.io")
            .And.NotContain("/secret/path");
        SnapshotTree(fixture.LayoutRoot).Should().Be(before);
    }

    [Fact]
    public async Task PreviewAndApplyRefuseMissingIntegrationProviderWithoutSideEffects()
    {
        await using var source = await DrgModuleFixture.StartAsync(steam: false, withProvider: true);
        await using var destination = await DrgModuleFixture.StartAsync(
            steam: false, withProvider: false);
        var document = await CaptureDocumentAsync(source, "Adventure");
        var layout = DrgLayout.Create(destination.LayoutRoot, destination.GameDirectory);
        var profiles = new DrgProfiles(layout);
        profiles.EnsureDefaultActive();
        var share = destination.Host.ShareGames.Find("eco:drg")!;
        var before = SnapshotTree(destination.LayoutRoot);

        var preview = await share.PreviewAsync(
            new SharePreviewRequest(document, LocalTargetId: null, Replace: false));
        preview.CanApply.Should().BeFalse();
        preview.RefusesProvider(TestIntegrationContract.ProviderId);
        preview.Stage.Should().BeNull();
        preview.RequiresUserData.Should().BeFalse();

        var applied = await share.ApplyAsync(new ShareApplyRequest(
            document, "Imported", AllowNetwork: true, AllowWrite: true, AllowUserData: false,
            Replace: false, Force: false, LocalTargetName: "Imported"));
        applied.Succeeded.Should().BeFalse();
        applied.Detail.Should().Contain(TestIntegrationContract.ProviderId)
            .And.Contain("Open Modules");
        profiles.TryRead("Imported").Should().BeNull();
        File.ReadAllText(layout.ActiveProfileFile).Trim().Should().Be("default");
        SnapshotTree(destination.LayoutRoot).Should().Be(before);
    }

    [Fact]
    public async Task PreviewAndApplyRefuseChangedIntegrationProviderWithoutSideEffects()
    {
        await using var fixture = await DrgModuleFixture.StartAsync(steam: false, withProvider: true);
        var document = await CaptureDocumentAsync(fixture, "Adventure");
        var changed = document with
        {
            Payload = document.Payload with
            {
                Json = document.Payload.Json.Replace(
                    $"\"providerVersion\":\"{TestIntegrationContract.ProviderVersion}\"",
                    "\"providerVersion\":\"2.0.0\"",
                    StringComparison.Ordinal),
            },
        };
        changed.Payload.Json.Should().Contain("\"providerVersion\":\"2.0.0\"");
        var layout = DrgLayout.Create(fixture.LayoutRoot, fixture.GameDirectory);
        var profiles = new DrgProfiles(layout);
        profiles.EnsureDefaultActive();
        var share = fixture.Host.ShareGames.Find("eco:drg")!;
        var before = SnapshotTree(fixture.LayoutRoot);

        var preview = await share.PreviewAsync(
            new SharePreviewRequest(changed, LocalTargetId: null, Replace: false));
        preview.CanApply.Should().BeFalse();
        preview.Conflicts.Should().ContainSingle().Which
            .Should().Contain("installed provider is 'test-drg-provider' version '1.0.0'")
            .And.Contain("Open Modules");
        preview.Stage.Should().BeNull();

        var applied = await share.ApplyAsync(new ShareApplyRequest(
            changed, "Imported", AllowNetwork: false, AllowWrite: true, AllowUserData: false,
            Replace: false, Force: false, LocalTargetName: "Imported"));
        applied.Succeeded.Should().BeFalse();
        applied.Detail.Should().Contain("Open Modules");
        profiles.TryRead("Imported").Should().BeNull();
        SnapshotTree(fixture.LayoutRoot).Should().Be(before);
    }

    [Fact]
    public async Task MatchingProviderStagesAndImportsIntoNamedProfileWithoutActivatingIt()
    {
        await using var source = await DrgModuleFixture.StartAsync(steam: false, withProvider: true);
        await using var destination = await DrgModuleFixture.StartAsync(
            steam: false, withProvider: true);
        var sourceLayout = DrgLayout.Create(source.LayoutRoot, source.GameDirectory);
        var sourceProfiles = new DrgProfiles(sourceLayout);
        var pak = source.CreatePak("Pinned.pak");
        var bytes = await File.ReadAllBytesAsync(pak);
        var sha = Convert.ToHexStringLower(SHA256.HashData(bytes));
        var now = DateTimeOffset.UnixEpoch;
        sourceProfiles.Save(new DrgProfileDocument("adventure", DrgProfileDocument.CurrentSchema, now,
        [
            new DrgProfileMod(
                "Pinned Mod", true, sha, bytes.LongLength, "https://mod.io/g/drg/m/alpha",
                "https://mod.io/g/drg/m/alpha#111/222", "V11", "../../../", [], [], now,
                111, 222, "1.0.0", [333]),
        ]));
        var sourceShare = source.Host.ShareGames.Find("eco:drg")!;
        var capture = await sourceShare.CaptureAsync(new ShareCaptureRequest(
            new ShareLocalTarget(
                "eco:drg", "Deep Rock Galactic", "adventure", "adventure", null, string.Empty, 1),
            "Adventure", null, null, IncludeUserFiles: false));
        var document = FromCapture(capture);

        var destLayout = DrgLayout.Create(destination.LayoutRoot, destination.GameDirectory);
        Directory.CreateDirectory(destination.LibraryRoot);
        await File.WriteAllBytesAsync(
            Path.Combine(destination.LibraryRoot, sha + ".pak"), bytes);
        var destProfiles = new DrgProfiles(destLayout);
        destProfiles.EnsureDefaultActive();
        var activeBefore = await File.ReadAllTextAsync(destLayout.ActiveProfileFile);
        var defaultBefore = SnapshotTree(destLayout.ProfileRoot(DrgProfiles.DefaultName));
        var destShare = destination.Host.ShareGames.Find("eco:drg")!;

        var preview = await destShare.PreviewAsync(
            new SharePreviewRequest(document, LocalTargetId: null, Replace: false));
        preview.CanApply.Should().BeTrue(
            string.Join("; ", preview.Conflicts));
        preview.DownloadBytes.Should().Be(0);
        preview.RequiresUserData.Should().BeFalse();
        preview.Stage.Should().NotBeNull();
        var stage = preview.Stage!;
        stage.Kind.Should().Be(GameTargetKind.Profile);
        stage.Name.Should().Be("Adventure");
        preview.Files.Should().ContainSingle().Which.Change.Should().Be(ShareFileChanges.Add);

        var game = destination.Host.Games.Single(item => item.Id == "eco:drg");
        var lifecycle = game.Should().BeAssignableTo<IGameTargetLifecycle>().Subject;
        var staged = await lifecycle.CreateTargetAsync(
            new GameTargetCreateRequest(stage.Name));
        var result = await destShare.ApplyAsync(new ShareApplyRequest(
            document, staged.Id, AllowNetwork: false, AllowWrite: true, AllowUserData: false,
            Replace: false, Force: false, LocalTargetName: staged.Name));
        result.Succeeded.Should().BeTrue(result.Detail);
        result.LocalTargetId.Should().Be(staged.Id);
        result.Applied.Should().ContainSingle().Which.Should().Be("installed Pinned Mod");

        var imported = destProfiles.Read(staged.Id);
        imported.Mods.Should().ContainSingle();
        var entry = imported.Mods[0];
        entry.Name.Should().Be("Pinned Mod");
        entry.Enabled.Should().BeTrue();
        entry.Sha256.Should().Be(sha);
        entry.Size.Should().Be(bytes.LongLength);
        entry.ModIoModId.Should().Be(111);
        entry.ModIoFileId.Should().Be(222);
        entry.ModIoVersion.Should().Be("1.0.0");
        entry.Dependencies.Should().Equal(333L);
        entry.Url.Should().Be("https://mod.io/g/drg/m/alpha#111/222");
        entry.Source.Should().Be("https://mod.io/g/drg/m/alpha#111/222");
        entry.PakVersion.Should().NotBeNullOrWhiteSpace();
        destProfiles.List().Should().ContainSingle(profile =>
            profile.Name == staged.Id && !profile.Active);
        (await File.ReadAllTextAsync(destLayout.ActiveProfileFile)).Should().Be(activeBefore);
        SnapshotTree(destLayout.ProfileRoot(DrgProfiles.DefaultName)).Should().Be(defaultBefore);

        var fingerprint = await destShare.FingerprintAsync(staged.Id);
        fingerprint.Should().NotBeNullOrWhiteSpace();
        (await destShare.FingerprintAsync(staged.Id)).Should().Be(fingerprint);
        (await destShare.FingerprintAsync("missing")).Should().BeNull();
    }

    [Fact]
    public async Task ApplyDownloadsPinnedModIoFileAndRollsBackLibraryWhenAnotherModFails()
    {
        await using var source = await DrgModuleFixture.StartAsync(steam: false, withProvider: true);
        await using var destination = await DrgModuleFixture.StartAsync(
            steam: false, withProvider: true);
        var pak = source.CreatePak("Downloaded.pak");
        var bytes = await File.ReadAllBytesAsync(pak);
        var sha = Convert.ToHexStringLower(SHA256.HashData(bytes));
        var now = DateTimeOffset.UnixEpoch;
        var sourceLayout = DrgLayout.Create(source.LayoutRoot, source.GameDirectory);
        new DrgProfiles(sourceLayout).Save(new DrgProfileDocument(
            "downloadable", DrgProfileDocument.CurrentSchema, now,
            [
                new DrgProfileMod(
                    "Alpha Mod", true, sha, bytes.LongLength, "https://mod.io/g/drg/m/alpha",
                    "https://mod.io/g/drg/m/alpha#111/222", "V11", "../../../", [], [], now,
                    111, 222, "1.0.0"),
                new DrgProfileMod(
                    "Broken Mod", true, new string('d', 64), 4321, "https://mod.io/g/drg/m/broken",
                    "https://mod.io/g/drg/m/broken#999/888", "V11", "../../../", [], [], now,
                    999, 888, "9.0.0"),
            ]));
        var capture = await source.Host.ShareGames.Find("eco:drg")!.CaptureAsync(
            new ShareCaptureRequest(
                new ShareLocalTarget(
                    "eco:drg", "Deep Rock Galactic", "downloadable", "downloadable", null,
                    string.Empty, 2),
                "Downloadable", null, null, IncludeUserFiles: false));
        var document = FromCapture(capture);

        destination.Http.Map(
            "https://mod.io/v1/games/@drg/mods/@alpha",
            """
            {"id":111,"name":"Alpha Mod","name_id":"alpha","dependencies":false}
            """);
        destination.Http.Map(
            "https://mod.io/v1/games/@drg/mods/111/files/222",
            $$$"""
            {"id":222,"filename":"Alpha.pak","filesize":{{{bytes.Length}}},"version":"1.0.0","download":{"binary_url":"https://cdn.test/Alpha.pak"}}
            """);
        destination.Http.Map(
            request => request.RequestUri == new Uri("https://cdn.test/Alpha.pak"),
            _ => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(bytes),
            });
        destination.Http.Map(
            "https://mod.io/v1/games/@drg/mods/@broken",
            """
            {"id":999,"name":"Broken Mod","name_id":"broken","dependencies":false}
            """);
        destination.Http.Map(
            request => request.RequestUri
                == new Uri("https://mod.io/v1/games/@drg/mods/999/files/888"),
            _ => new HttpResponseMessage(HttpStatusCode.NotFound));

        var layout = DrgLayout.Create(destination.LayoutRoot, destination.GameDirectory);
        var profiles = new DrgProfiles(layout);
        profiles.EnsureDefaultActive();
        var activeBefore = await File.ReadAllTextAsync(layout.ActiveProfileFile);
        var share = destination.Host.ShareGames.Find("eco:drg")!;
        var result = await share.ApplyAsync(new ShareApplyRequest(
            document, "Imported", AllowNetwork: true, AllowWrite: true, AllowUserData: false,
            Replace: false, Force: false, LocalTargetName: "Imported")
        {
            Sources = new ShareSourceConsent(
                false, [DrgShareGame.ModIoApiPrefix, DrgShareGame.ModIoDownloadPrefix]),
        });

        result.Succeeded.Should().BeFalse();
        result.Detail.Should().Contain("mod.io");
        profiles.TryRead("Imported").Should().BeNull();
        if (Directory.Exists(destination.LibraryRoot))
            Directory.EnumerateFiles(destination.LibraryRoot, "*.pak").Should().BeEmpty();
        (await File.ReadAllTextAsync(layout.ActiveProfileFile)).Should().Be(activeBefore);
    }

    [Fact]
    public async Task ApplyRequiresGrantedSourcesBeforeDownloadingOrWriting()
    {
        await using var source = await DrgModuleFixture.StartAsync(steam: false, withProvider: true);
        await using var destination = await DrgModuleFixture.StartAsync(
            steam: false, withProvider: true);
        var document = await CaptureDocumentAsync(source, "Adventure");
        var layout = DrgLayout.Create(destination.LayoutRoot, destination.GameDirectory);
        var profiles = new DrgProfiles(layout);
        profiles.EnsureDefaultActive();
        var share = destination.Host.ShareGames.Find("eco:drg")!;
        var preview = await share.PreviewAsync(
            new SharePreviewRequest(document, LocalTargetId: null, Replace: false));
        preview.CanApply.Should().BeTrue();
        preview.DownloadBytes.Should().BeGreaterThan(0);

        var before = SnapshotTree(destination.LayoutRoot);
        var refused = await share.Invoking(value => value.ApplyAsync(new ShareApplyRequest(
                document, "Imported", AllowNetwork: false, AllowWrite: true, AllowUserData: false,
                Replace: false, Force: false, LocalTargetName: "Imported")
            {
                Sources = new ShareSourceConsent(false, [DrgShareGame.ModIoApiPrefix]),
            }))
            .Should().ThrowAsync<ShareException>();
        refused.Which.Code.Should().Be(ShareCodes.SourcesNotAllowed);
        refused.Which.Message.Should().Contain(DrgShareGame.ModIoDownloadPrefix);
        profiles.TryRead("Imported").Should().BeNull();
        File.ReadAllText(layout.ActiveProfileFile).Trim().Should().Be("default");
        SnapshotTree(destination.LayoutRoot).Should().Be(before);
    }

    private static async Task<ShareProfileDocument> CaptureDocumentAsync(
        DrgModuleFixture fixture, string name)
    {
        var layout = DrgLayout.Create(fixture.LayoutRoot, fixture.GameDirectory);
        var profiles = new DrgProfiles(layout);
        var now = DateTimeOffset.UnixEpoch;
        var sha = new string('a', 64);
        profiles.Save(new DrgProfileDocument("adventure", DrgProfileDocument.CurrentSchema, now,
        [
            new DrgProfileMod(
                "Alpha Mod", true, sha, 1111, "https://mod.io/g/drg/m/alpha",
                "https://mod.io/g/drg/m/alpha#111/222", "V11", "../../../", [], [], now,
                111, 222, "1.0.0", [333]),
        ]));
        var share = fixture.Host.ShareGames.Find("eco:drg")!;
        var capture = await share.CaptureAsync(new ShareCaptureRequest(
            new ShareLocalTarget(
                "eco:drg", "Deep Rock Galactic", "adventure", "adventure", null, string.Empty, 1),
            name, null, null, IncludeUserFiles: false));
        return FromCapture(capture);
    }

    private static ShareProfileDocument FromCapture(ShareCapture capture) => new(
        SchemaVersion: 2,
        ProfileId: "drg-share-1",
        Name: "Adventure",
        Description: null,
        Author: null,
        GameId: "eco:drg",
        GameName: "Deep Rock Galactic",
        Revision: 1,
        RevisionId: "sha256:" + new string('c', 64),
        CreatedAt: DateTimeOffset.UnixEpoch,
        UpdatedAt: DateTimeOffset.UnixEpoch,
        Payload: capture.Payload,
        Attachments: capture.Attachments,
        Sources: capture.Sources,
        ApproximateBytes: capture.ApproximateBytes)
    {
        Manifest = capture.Manifest,
    };

    private static string SnapshotTree(string root)
    {
        if (!Directory.Exists(root))
            return "<absent>";
        var entries = Directory.EnumerateFileSystemEntries(
                root, "*", SearchOption.AllDirectories)
            .OrderBy(path => path, StringComparer.Ordinal)
            .Select(path => Directory.Exists(path)
                ? Path.GetRelativePath(root, path) + "/"
                : Path.GetRelativePath(root, path) + ":"
                    + Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(path))));
        return string.Join("\n", entries);
    }
}

internal static class DrgSharePreviewAssertions
{
    public static void RefusesProvider(this SharePreview preview, string providerId)
    {
        preview.Conflicts.Should().ContainSingle().Which
            .Should().Contain(providerId)
            .And.Contain("Open Modules")
            .And.Contain("no DRG integration provider");
    }
}
