using System.Text.Json;
using FluentAssertions;
using Re.Eco.Hytale.Tests.Catalog;
using Re.Module.Hytale;
using Re.Product;
using Re.Product.Sharing;

namespace Re.Eco.Hytale.Tests;

/// <summary>A Hytale profile carries catalog identities, exact pins and the enabled set through
/// the platform's sharing contracts; applying it must use the same mods service a person's
/// <c>rl hytale mods install</c> uses.</summary>
public sealed class HytaleShareGameTests
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    [Fact]
    public async Task CaptureCarriesCatalogIdsPinsAndEnabledStateWithoutBytes()
    {
        var root = TestTree.NewRoot();
        try
        {
            var (state, game, instance) = TestTree.Instance(root);
            var bytes = CatalogFixtures.Archive("Test", "Alpha", "1.0");
            var sha = CatalogFixtures.Sha256(bytes);
            using var http = new HttpClient(CatalogFixtures.HandlerWithProject(
                "alpha", "Alpha", ("a1", "1.0", "alpha.jar", bytes, sha)));
            var mods = new HytaleModsService(game, new HytaleCatalogClient(http));
            await mods.InstallAsync(
                "play", [new HytaleModSelection("modifold", "alpha")], allowDownload: true);
            await mods.SetEnabledAsync("play", "alpha.jar", enabled: false);
            var modsDirectory = HytaleLayout.Mods(instance.UserDataDirectory);
            await File.WriteAllTextAsync(Path.Combine(modsDirectory, "local.jar"), "local");

            var share = new HytaleShareGame(game, mods);
            share.PayloadContract.Should().Be(SharePayloadContract.Normalized);
            var targets = await share.ListTargetsAsync();
            var target = targets.Should().ContainSingle().Subject;
            target.Id.Should().Be(instance.Id);
            target.ContentCount.Should().Be(1);

            var capture = await share.CaptureAsync(
                new ShareCaptureRequest(target, "alpha profile", null, null, false));

            capture.Attachments.Should().BeEmpty("a Hytale profile carries no mod or game bytes");
            capture.Payload.Kind.Should().Be(HytaleShareGame.PayloadKind);
            capture.Warning.Should().Contain("local mod");
            var payload = JsonSerializer.Deserialize<HytaleSharePayload>(
                capture.Payload.Json, Json)!;
            payload.Mods.Should().ContainSingle();
            var mod = payload.Mods[0];
            mod.Provider.Should().Be("modifold");
            mod.ProjectId.Should().Be("alpha");
            mod.FileId.Should().Be("a1");
            mod.Version.Should().Be("1.0");
            mod.Enabled.Should().BeFalse();
            mod.Sha256.Should().Be(sha);

            var manifest = capture.Manifest;
            manifest.Should().NotBeNull();
            var entry = manifest!.Entries.Should().ContainSingle().Subject;
            entry.Id.Should().Be("modifold:alpha");
            entry.FileId.Should().Be("a1");
            entry.Size.Should().Be(bytes.Length);
            entry.InstallHint.Should().Be("alpha.jar");
            var reference = capture.Payload.References.Should().ContainSingle().Subject;
            reference.Should().Be(entry);
            capture.Sources.Should().Contain(source =>
                source.Prefix == "https://api.modifold.com/");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task PreviewNamesTheMissingSetBeforeAnythingIsWritten()
    {
        var root = TestTree.NewRoot();
        try
        {
            var (state, game, instance) = TestTree.Instance(root);
            var payload = new HytaleSharePayload(
                instance.Name,
                instance.Branch,
                instance.Build,
                "72",
                [
                    new HytaleShareMod(
                        "modifold", "alpha", "a1", "1.0", "Alpha", "alpha.jar",
                        new string('a', 64), 128, Enabled: true),
                ]);
            var second = await state.AddInstanceAsync(
                new HytaleInstance(
                    "second", "Second", "custom", Path.Combine(root, "game2"),
                    Path.Combine(root, "second-data"), OwnsUserData: true, null,
                    "release", "72", null, "test"),
                select: false);
            var share = new HytaleShareGame(
                game,
                new HytaleModsService(
                    game, new HytaleCatalogClient(new HttpClient(new UnexpectedHandler()))));

            var preview = await share.PreviewAsync(
                new SharePreviewRequest(Document(payload), second.Id, Replace: false));

            preview.CanApply.Should().BeTrue();
            preview.DownloadBytes.Should().Be(128);
            var row = preview.Files.Should().ContainSingle().Subject;
            row.Change.Should().Be(ShareFileChanges.Add);
            row.Id.Should().Be("modifold:alpha");
            preview.Steps.Should().Contain(step => step.Contains("Install 1 new"));
            File.Exists(Path.Combine(
                HytaleLayout.Mods(second.UserDataDirectory), "alpha.jar")).Should().BeFalse();
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task ApplyInstallsPinsAndTheDisabledState()
    {
        var root = TestTree.NewRoot();
        try
        {
            var (state, game, instance) = TestTree.Instance(root);
            var payload = new HytaleSharePayload(
                instance.Name,
                instance.Branch,
                instance.Build,
                "72",
                [
                    new HytaleShareMod(
                        "modifold", "alpha", "a1", "1.0", "Alpha", "alpha.jar",
                        null, 0, Enabled: false),
                ]);
            var second = await state.AddInstanceAsync(
                new HytaleInstance(
                    "second", "Second", "custom", Path.Combine(root, "game2"),
                    Path.Combine(root, "second-data"), OwnsUserData: true, null,
                    "release", "72", null, "test"),
                select: false);
            var bytes = CatalogFixtures.Archive("Test", "Alpha", "1.0");
            var sha = CatalogFixtures.Sha256(bytes);
            using var http = new HttpClient(CatalogFixtures.HandlerWithProject(
                "alpha", "Alpha", ("a1", "1.0", "alpha.jar", bytes, sha)));
            var mods = new HytaleModsService(game, new HytaleCatalogClient(http));
            var share = new HytaleShareGame(game, mods);

            var before = await share.FingerprintAsync(second.Id);
            var result = await share.ApplyAsync(new ShareApplyRequest(
                Document(payload),
                second.Id,
                AllowNetwork: true,
                AllowWrite: true,
                AllowUserData: false,
                Replace: false,
                Force: false,
                LocalTargetName: null)
            {
                Sources = ShareSourceConsent.All,
            });

            result.Succeeded.Should().BeTrue(result.Detail);
            result.LocalTargetId.Should().Be(second.Id);
            var modsDirectory = HytaleLayout.Mods(second.UserDataDirectory);
            File.Exists(Path.Combine(modsDirectory, "alpha.jar")).Should().BeFalse();
            File.Exists(Path.Combine(modsDirectory, "alpha.jar.disabled")).Should().BeTrue();
            new HytaleContentState(state).Read(second.Id).Entries
                .Should().ContainSingle().Which.FileId.Should().Be("a1");
            var after = await share.FingerprintAsync(second.Id);
            after.Should().NotBeNull().And.NotBe(before);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task ATamperedPayloadOrMissingConsentIsRefused()
    {
        var root = TestTree.NewRoot();
        try
        {
            var (_, game, _) = TestTree.Instance(root);
            var mods = new HytaleModsService(
                game, new HytaleCatalogClient(new HttpClient(new UnexpectedHandler())));
            var share = new HytaleShareGame(game, mods);

            var tampered = await share.ApplyAsync(new ShareApplyRequest(
                Document(new HytaleSharePayload("Play", "release", "72", "72", [])) with
                {
                    Payload = new ShareGamePayload("other/game-v9", "{}"),
                },
                "play", false, true, false, false, false, null));
            tampered.Succeeded.Should().BeFalse();
            tampered.Detail.Should().Contain("does not understand");

            var payload = new HytaleSharePayload(
                "Play", "release", "72", "72",
                [new HytaleShareMod("modifold", "alpha", "a1", "1.0", "Alpha", "alpha.jar")]);
            var noWrite = await share.ApplyAsync(new ShareApplyRequest(
                Document(payload), "play", false, false, false, false, false, null));
            noWrite.Succeeded.Should().BeFalse();
            noWrite.Detail.Should().Contain("write consent");

            var noNetwork = () => share.ApplyAsync(new ShareApplyRequest(
                Document(payload), "play", false, true, false, false, false, null));
            var refusal = await noNetwork.Should().ThrowAsync<ShareException>();
            refusal.Which.Code.Should().Be(ShareCodes.SourcesNotAllowed);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task TargetDeclaresTheShareCapability()
    {
        var root = TestTree.NewRoot();
        try
        {
            var (_, game, _) = TestTree.Instance(root);
            var status = await new HytaleGameStatus(game).InspectAsync();

            status.Targets.Should().ContainSingle()
                .Which.HasCapability(GameTargetCapabilities.Share).Should().BeTrue();
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private static ShareProfileDocument Document(HytaleSharePayload payload)
    {
        var text = JsonSerializer.Serialize(payload, Json);
        return new ShareProfileDocument(
            SchemaVersion: 1,
            ProfileId: "test-profile",
            Name: "Test profile",
            Description: null,
            Author: null,
            GameId: HytaleShareGame.GameIdentifier,
            GameName: "Hytale",
            Revision: 1,
            RevisionId: new string('0', 64),
            CreatedAt: DateTimeOffset.UnixEpoch,
            UpdatedAt: DateTimeOffset.UnixEpoch,
            Payload: new ShareGamePayload(HytaleShareGame.PayloadKind, text),
            Attachments: [],
            Sources:
            [
                new ShareSource(
                    "https", "https://api.modifold.com/", "metadata"),
                new ShareSource("https", "https://cdn.modifold.com/", "downloads"),
            ],
            ApproximateBytes: text.Length);
    }
}
