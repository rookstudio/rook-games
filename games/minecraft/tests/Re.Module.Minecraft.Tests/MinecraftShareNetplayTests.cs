using FluentAssertions;
using Re.Abi;
using Re.Eco.Minecraft.Mods;
using Re.Product;
using Re.Product.Sharing;

namespace Re.Module.Minecraft.Tests;

/// <summary>The two module adapters that are not a CLI command: shared-profile capture/apply and
/// the netplay join seam. Both are registered through the module, so a test resolves them from the
/// host registries and drives their real implementations.</summary>
public sealed class MinecraftShareNetplayTests
{
    [Fact]
    public async Task ShareCaptureAndApplyRoundTripAHandBuiltInstance()
    {
        await using var fixture = await MinecraftModuleFixture.StartAsync();
        await fixture.CreateInstanceAsync("Demo", loader: "fabric", loaderVersion: "0.15.11");
        var share = fixture.Host.ShareGames.Find("eco:minecraft")
            ?? throw new InvalidOperationException("Minecraft share adapter is not registered.");
        var contract = share.Should().BeAssignableTo<IShareGamePayloadContract>().Subject;
        contract.PayloadContract.NormalizedReferences.Should().BeFalse();
        contract.PayloadContract.AcceptedGap.Should().Contain("game-owned");

        var targets = await share.ListTargetsAsync();
        var target = targets.Should().ContainSingle().Subject;
        target.Id.Should().Be("demo");
        target.GameId.Should().Be("eco:minecraft");
        target.ContentCount.Should().Be(0);

        var capture = await share.CaptureAsync(
            new ShareCaptureRequest(target, "Shared Demo", null, null, IncludeUserFiles: false));
        capture.Payload.Kind.Should().Be("minecraft.mrpack");
        capture.Payload.References.Should().BeNull(
            "the game-owned payload carries no normalized reference list; the manifest does");
        capture.Attachments.Should().ContainSingle();
        var attachment = capture.Attachments[0];
        attachment.Path.Should().EndWith(".mrpack");
        attachment.Size.Should().BeGreaterThan(0);
        attachment.Data.Should().NotBeNullOrEmpty();
        capture.Sources.Should().NotBeEmpty();
        (await share.FingerprintAsync("demo")).Should().NotBeNull();
        (await share.FingerprintAsync("missing")).Should().BeNull();

        var now = DateTimeOffset.UtcNow;
        var profile = new ShareProfileDocument(
            SchemaVersion: 1,
            ProfileId: "shared-demo",
            Name: "Shared Demo",
            Description: null,
            Author: null,
            GameId: "eco:minecraft",
            GameName: "Minecraft",
            Revision: 1,
            RevisionId: "revision-1",
            CreatedAt: now,
            UpdatedAt: now,
            Payload: capture.Payload,
            Attachments: capture.Attachments,
            Sources: capture.Sources,
            ApproximateBytes: capture.ApproximateBytes);

        var preview = await share.PreviewAsync(
            new SharePreviewRequest(profile, LocalTargetId: null, Replace: false));
        preview.CanApply.Should().BeTrue(string.Join("; ", preview.Conflicts));
        preview.Conflicts.Should().BeEmpty();
        preview.Stage.Should().NotBeNull();
        preview.Stage!.Kind.Should().Be(GameTargetKind.Instance);
        preview.Stage.Options!["version"].Should().NotBeNullOrWhiteSpace();

        // A full apply plans the imported instance's game files, which needs live Mojang metadata;
        // the adapter's own write-consent refusal is the hermetic half of that path.
        var refused = await share.ApplyAsync(new ShareApplyRequest(
            profile,
            LocalTargetId: "shared-demo",
            AllowNetwork: false,
            AllowWrite: false,
            AllowUserData: false,
            Replace: false,
            Force: false,
            LocalTargetName: "Shared Demo"));
        refused.Succeeded.Should().BeFalse();
        refused.Detail.Should().Contain("--allow-write");
    }

    [Fact]
    public async Task ShareCaptureCarriesPerFileManifestAndSelectionIsValidated()
    {
        await using var fixture = await MinecraftModuleFixture.StartAsync();
        var instanceId = await fixture.CreateInstanceAsync("Demo");
        await fixture.Host.ModuleStore.SetAsync(
            new EntityRef(MinecraftModDesiredState.ComponentId, instanceId),
            new MinecraftModDesiredState
            {
                Requested = [new RequestedModRoot("modrinth", "sodium")],
                Active = new ResolvedModLock(
                    1,
                    [new ModPin(Artifact())],
                    new ModGenerationRecipe(
                        "generation",
                        [
                            new ModGenerationItem(
                                "mods/sodium.jar",
                                new Uri("https://example.invalid/sodium.jar"),
                                new Uri("https://example.invalid/project/sodium"),
                                "sha256:" + new string('a', 64),
                                123,
                                "modrinth",
                                "sodium",
                                "file-1"),
                        ])),
            });
        var share = fixture.Host.ShareGames.Find("eco:minecraft")!;
        var target = (await share.ListTargetsAsync()).Should().ContainSingle().Subject;
        var capture = await share.CaptureAsync(
            new ShareCaptureRequest(target, "Demo", null, null, IncludeUserFiles: false));

        capture.Manifest.Should().NotBeNull();
        var entry = capture.Manifest!.Entries.Should().ContainSingle().Subject;
        var game = (await fixture.Host.ListGamesAsync()).Single(row => row.Id == share.GameId);
        var instance = (await game.InspectAsync()).Targets.Single(row => row.Id == instanceId);
        instance.ContentCount.Should().Be(capture.Manifest.Entries.Count,
            "the share action for an instance must count its active mods, not advertise an empty profile");
        entry.Id.Should().Be("mods/sodium.jar");
        entry.Kind.Should().Be(ShareContentKinds.Mod);
        entry.Required.Should().BeTrue();
        entry.Sha256.Should().NotBeNullOrWhiteSpace();

        var now = DateTimeOffset.UtcNow;
        var profile = new ShareProfileDocument(
            2, "shared-manifest", "Shared Manifest", null, null, "eco:minecraft", "Minecraft",
            1, "revision-1", now, now, capture.Payload, capture.Attachments,
            capture.Sources, capture.ApproximateBytes)
        {
            Manifest = capture.Manifest,
        };
        var preview = await share.PreviewAsync(
            new SharePreviewRequest(profile, LocalTargetId: instanceId, Replace: false));
        preview.CanApply.Should().BeTrue(string.Join("; ", preview.Conflicts));
        preview.Files.Should().ContainSingle(file =>
            file.Id == "mods/sodium.jar" && file.Change == ShareFileChanges.Add);

        var refused = await share.ApplyAsync(new ShareApplyRequest(
            profile,
            LocalTargetId: instanceId,
            AllowNetwork: false,
            AllowWrite: true,
            AllowUserData: false,
            Replace: false,
            Force: false,
            LocalTargetName: "Demo",
            Include: ["mods/missing.jar"]));
        refused.Succeeded.Should().BeFalse();
        refused.Detail.Should().Contain("no content entry");
        fixture.Http.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task ShareApplyRefusesWithoutWriteConsent()
    {
        await using var fixture = await MinecraftModuleFixture.StartAsync();
        var share = fixture.Host.ShareGames.Find("eco:minecraft")!;
        var now = DateTimeOffset.UtcNow;
        var profile = new ShareProfileDocument(
            1, "p", "P", null, null, "eco:minecraft", "Minecraft", 1, "r",
            now, now,
            new ShareGamePayload("minecraft.mrpack", "{}"),
            [],
            [],
            0);

        var applied = await share.ApplyAsync(new ShareApplyRequest(
            profile, null, AllowNetwork: false, AllowWrite: false,
            AllowUserData: false, Replace: false, Force: false, LocalTargetName: null));

        applied.Succeeded.Should().BeFalse();
        applied.Detail.Should().Contain("--allow-write");
    }

    [Fact]
    public async Task NetplayJoinUsesTheProductLaunchPathAndRefusesWithoutInstanceState()
    {
        await using var fixture = await MinecraftModuleFixture.StartAsync();
        var netplay = fixture.Host.Services.Find<Re.Module.Sdk.NetplayGameRegistry>()!
            .Find("minecraft")
            ?? throw new InvalidOperationException("Minecraft netplay adapter is not registered.");

        var noInstance = await netplay.LaunchJoinAsync(
            null, "127.0.0.1", 25565, fixture.Context(), CancellationToken.None);
        noInstance.Started.Should().BeFalse();
        noInstance.Error.Should().Contain("No Minecraft instance is selected");
        noInstance.Next.Should().Be("rl minecraft instance use NAME");

        await fixture.CreateInstanceAsync("Demo");
        var noAccount = await netplay.LaunchJoinAsync(
            "demo", "127.0.0.1", 25565, fixture.Context(), CancellationToken.None);
        noAccount.Started.Should().BeFalse();
        noAccount.Error.Should().Contain(
            "No Microsoft account that owns Minecraft: Java Edition");
        fixture.Http.Requests.Should().BeEmpty();
    }

    private static ModArtifact Artifact() => new(
        "modrinth",
        "sodium",
        "file-1",
        "0.5.0",
        new Uri("https://example.invalid/sodium.jar"),
        new Uri("https://example.invalid/project/sodium"),
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["sha256"] = new string('a', 64),
        },
        ExactSize: 123,
        FileName: "sodium.jar",
        Compatibility: new ModCompatibility(["1.20.1"], ["fabric"]),
        Dependencies: [],
        Rank: 0,
        DependencyClosureKnown: true);
}
