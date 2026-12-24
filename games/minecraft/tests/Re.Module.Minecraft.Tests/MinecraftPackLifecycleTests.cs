using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using Re.Abi;
using Re.Application.Reconciliation;
using Re.Eco.Minecraft;
using Re.Eco.Minecraft.Instances;
using Re.Eco.Minecraft.Packs;
using Re.Product;

namespace Re.Module.Minecraft.Tests;

/// <summary>The modpack lifecycle a person relies on: an import into an existing instance refuses a
/// pack built for another game or loader before it writes anything, a successful import records the
/// pack's identity on the instance, and <c>pack update</c> resolves a newer Modrinth version, applies
/// it through the same path with publisher-owned overrides only, and leaves user data and the old
/// generation untouched on refusal. The archives are hand-built from real bytes and Modrinth is a
/// canned HTTP route, so a wrong field or a lost write fails here rather than against a live service.</summary>
public sealed class MinecraftPackLifecycleTests
{
    [Theory]
    [InlineData("resourcepacks")]
    [InlineData("shaderpacks")]
    public async Task PackSeedsMissingZipsWithoutGivingRepairOwnershipOfPlayerFiles(string folder)
    {
        await using var fixture = await MinecraftModuleFixture.StartAsync();
        var id = await fixture.CreateInstanceAsync("Demo", "1.20.1", "fabric", "0.15.11");
        var relative = $"eco.minecraft/instance/{id}";
        var target = $"{folder}/sky.zip";
        var recipe = new PackGenerationRecipe("gen", [],
            [new(target, [new Uri("https://cdn.modrinth.com/data/sky.zip")],
                "sha512:" + new string('a', 128), 4)], []);
        var step = PackGenerationSteps.Build(recipe, relative).Single();
        var staged = step.Step.Effects.Single(effect => effect.Write).Target;
        staged.Should().NotStartWith($"{relative}/{folder}/");
        WriteFile(fixture.Workspace.World, staged, "pack"u8.ToArray());
        await PackAssetDelivery.SeedAsync(fixture.Workspace, relative, recipe, default);
        var live = Path.Combine(fixture.StorageRoot(id), target);
        File.ReadAllText(live).Should().Be("pack");
        File.WriteAllText(live, "local");
        await PackAssetDelivery.SeedAsync(fixture.Workspace, relative, recipe, default);
        File.ReadAllText(live).Should().Be("local");
    }

    [Fact]
    public async Task MismatchedPackIsRefusedBeforeAnyPackStateIsWritten()
    {
        await using var fixture = await MinecraftModuleFixture.StartAsync();
        var instance = await fixture.CreateInstanceAsync(
            "Demo", "1.20.1", "fabric", "0.15.11");
        var archive = WriteFile(
            fixture.Paths.Data, "packs/mismatch.mrpack",
            Mrpack("1.0.0", "Other Pack", "1.21.1", ("fabric-loader", "0.16.0"),
                ("scripts/hello.js", Encoding.UTF8.GetBytes("hi"))));

        var run = await fixture.Host.RunAsync(
            "minecraft", "pack", "import", archive, "--instance", "Demo");

        run.Succeeded.Should().BeFalse();
        var output = run.StandardOutput + run.StandardError;
        output.Should().Contain("minecraft.pack.compatibility")
            .And.Contain("1.21.1").And.Contain("1.20.1")
            .And.Contain("Other Pack").And.Contain("demo");

        // Refused before the compatibility gate: no pending revision, no provenance, no staged file.
        var state = await fixture.Host.ModuleStore.GetAsync<MinecraftPackDesiredState>(
            new EntityRef(MinecraftPackDesiredState.ComponentId, instance));
        state.Should().BeNull();
        var stored = await fixture.Host.ModuleStore.GetAsync<MinecraftInstance>(
            new EntityRef(MinecraftInstance.ComponentId, instance));
        stored!.Pack.Should().BeNull();
        File.Exists(Path.Combine(fixture.StorageRoot(instance), "scripts", "hello.js"))
            .Should().BeFalse();
        fixture.Http.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task SuccessfulLocalImportRecordsProvenanceAndMaterializesPublisherOverrides()
    {
        await using var fixture = await MinecraftModuleFixture.StartAsync();
        MapMojangMetadata(fixture);
        var instance = await fixture.CreateInstanceAsync("Demo", "1.20.1");
        var body = Encoding.UTF8.GetBytes("console.log('hello')\n");
        var archive = WriteFile(
            fixture.Paths.Data, "packs/example.mrpack",
            Mrpack("1.2.3", "Test Pack", "1.20.1", null,
                ("scripts/hello.js", body)));

        // A local archive inspects with no network read at all.
        await fixture.Ok("--json", "minecraft", "pack", "inspect", archive);
        fixture.Http.Requests.Should().BeEmpty();

        await fixture.Ok(
            "minecraft", "pack", "import", archive, "--instance", "Demo",
            "--allow-sources", "https://piston-meta.mojang.com/");
        var stored = await fixture.Host.ModuleStore.GetAsync<MinecraftInstance>(
            new EntityRef(MinecraftInstance.ComponentId, instance));
        stored!.Pack.Should().NotBeNull();
        stored.Pack!.Format.Should().Be("mrpack");
        stored.Pack.ProjectId.Should().Be("test-pack");
        stored.Pack.Version.Should().Be("1.2.3");
        stored.Pack.Name.Should().Be("Test Pack");
        var sha256 = Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(archive)));
        stored.Pack.Digest.Should().Be("sha256:" + sha256);

        var state = await fixture.Host.ModuleStore.GetAsync<MinecraftPackDesiredState>(
            new EntityRef(MinecraftPackDesiredState.ComponentId, instance));
        state!.ActiveGeneration.Should().NotBeNullOrEmpty();
        File.ReadAllBytes(Path.Combine(fixture.StorageRoot(instance), "scripts", "hello.js"))
            .Should().Equal(body);
    }

    [Fact]
    public async Task PrismPackImportKeepsNonLoaderComponentPins()
    {
        await using var fixture = await MinecraftModuleFixture.StartAsync();
        MapMojangMetadata(fixture);
        fixture.Http.Map(
            request => request.RequestUri!.AbsolutePath == "/v1/org.lwjgl3/3.3.6.json"
                && request.RequestUri.Host == "meta.prismlauncher.org",
            _ => Bytes(Encoding.UTF8.GetBytes("""
                {
                  "formatVersion": 1,
                  "uid": "org.lwjgl3",
                  "version": "3.3.6",
                  "name": "LWJGL 3",
                  "order": 20,
                  "libraries": []
                }
                """)));
        await fixture.CreateInstanceAsync("Pinned");
        var archive = Path.Combine(fixture.Paths.Data, "packs/component-pin.zip");
        Directory.CreateDirectory(Path.GetDirectoryName(archive)!);
        using (var zip = ZipFile.Open(archive, ZipArchiveMode.Create))
        {
            Write(zip, "mmc-pack.json", Encoding.UTF8.GetBytes("""
                {
                  "formatVersion": 1,
                  "components": [
                    { "uid": "net.minecraft", "version": "1.20.1" },
                    { "uid": "org.lwjgl3", "version": "3.3.6" }
                  ]
                }
                """));
        }

        await fixture.Ok(
            "minecraft", "pack", "import", archive, "--instance", "Pinned",
            "--allow-sources", "all");

        var stored = await fixture.Host.ModuleStore.GetAsync<MinecraftInstance>(
            new EntityRef(MinecraftInstance.ComponentId, "pinned"));
        stored!.Components.Should().ContainSingle()
            .Which.Should().BeEquivalentTo(new MinecraftComponent
            {
                Uid = "org.lwjgl3",
                Version = "3.3.6",
            });
    }

    [Fact]
    public async Task UpdateRefusesWithoutConfirmationConsentOrModrinthProvenance()
    {
        await using var fixture = await MinecraftModuleFixture.StartAsync();

        // An install reads Modrinth before anything else; no consent means no request at all.
        var install = await fixture.Host.RunAsync(
            "minecraft", "pack", "install", "abc", "--instance", "Demo");
        install.Succeeded.Should().BeFalse();
        (install.StandardOutput + install.StandardError).Should().Contain("--allow-sources");
        fixture.Http.Requests.Should().BeEmpty();

        var instance = await fixture.CreateInstanceAsync("Demo");
        var registry = new MinecraftInstanceRegistry(fixture.Host.ModuleStore);
        await registry.SetPackAsync(instance, new MinecraftPackProvenance(
            "modrinth", "abc", "v1", "sha512:" + new string('a', 128), "Pack One"));

        var noConsent = await fixture.Host.RunAsync(
            "minecraft", "pack", "update", "Demo", "--yes");
        noConsent.Succeeded.Should().BeFalse();
        (noConsent.StandardOutput + noConsent.StandardError).Should().Contain("--allow-sources");
        fixture.Http.Requests.Should().BeEmpty();

        var noConfirmation = await fixture.Host.RunAsync(
            "minecraft", "pack", "update", "Demo", "--allow-sources", "all");
        noConfirmation.Succeeded.Should().BeFalse();
        (noConfirmation.StandardOutput + noConfirmation.StandardError).Should().Contain("--yes");
        fixture.Http.Requests.Should().BeEmpty();

        await registry.SetPackAsync(instance, new MinecraftPackProvenance(
            "mrpack", "test-pack", "1.0.0", "sha256:" + new string('b', 64), "Test Pack"));
        var local = await fixture.Host.RunAsync(
            "minecraft", "pack", "update", "Demo", "--allow-sources", "all", "--yes");
        local.Succeeded.Should().BeFalse();
        (local.StandardOutput + local.StandardError)
            .Should().Contain("minecraft.pack.update.format");
        fixture.Http.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task UpdateChangesTheActiveGenerationAndPreservesUserFiles()
    {
        await using var fixture = await MinecraftModuleFixture.StartAsync();
        MapMojangMetadata(fixture);
        var versionOne = Mrpack("1.2.3", "Pack One", "1.20.1", null,
            ("scripts/old.js", Encoding.UTF8.GetBytes("old")));
        var versionTwo = Mrpack("2.0.0", "Pack Two", "1.20.1", null,
            ("scripts/new.js", Encoding.UTF8.GetBytes("new")),
            // A user-owned path the new archive names: an update must skip it rather than overwrite
            // the person's own config.
            ("config/update.cfg", Encoding.UTF8.GetBytes("publisher")));
        var archive = versionOne;
        var versionId = "v1";
        var versionNumber = "1.2.3";
        var packName = "Pack One";
        var archiveDownloads = 0;
        fixture.Http.Map(
            request => request.RequestUri!.AbsolutePath == "/v2/project/abc/version",
            _ => Json(VersionsJson(archive, versionId, versionNumber, packName)));
        fixture.Http.Map(
            request => request.RequestUri!.AbsolutePath.EndsWith(
                ".mrpack", StringComparison.Ordinal),
            _ =>
            {
                archiveDownloads++;
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(archive),
                };
            });

        await fixture.Ok(
            "minecraft", "pack", "install", "abc",
            "--instance", "Packed", "--allow-sources", "all");
        archiveDownloads.Should().Be(1);

        var instanceId = MinecraftInstanceRules.Canonicalize("Packed", "instance");
        var before = await fixture.Host.ModuleStore.GetAsync<MinecraftPackDesiredState>(
            new EntityRef(MinecraftPackDesiredState.ComponentId, instanceId));
        before!.ActiveGeneration.Should().NotBeNullOrEmpty();
        var stored = await fixture.Host.ModuleStore.GetAsync<MinecraftInstance>(
            new EntityRef(MinecraftInstance.ComponentId, instanceId));
        stored!.Pack!.Format.Should().Be("modrinth");
        stored.Pack.ProjectId.Should().Be("abc");
        stored.Pack.Version.Should().Be("v1");

        var root = fixture.StorageRoot(instanceId);
        var save = WriteFile(root, "saves/world/level.dat", "USER-SAVE"u8.ToArray());
        var options = WriteFile(root, "options.txt", "fov:70"u8.ToArray());
        var config = WriteFile(root, "config/update.cfg", "USER-CONFIG"u8.ToArray());

        archive = versionTwo;
        versionId = "v2";
        versionNumber = "2.0.0";
        packName = "Pack Two";
        var update = await fixture.Ok(
            "minecraft", "pack", "update", "Packed",
            "--allow-sources", "all", "--yes");
        var output = update.StandardOutput + update.StandardError;
        output.Should().Contain("v1").And.Contain("v2");

        var after = await fixture.Host.ModuleStore.GetAsync<MinecraftPackDesiredState>(
            new EntityRef(MinecraftPackDesiredState.ComponentId, instanceId));
        after!.ActiveGeneration.Should().NotBeNullOrEmpty()
            .And.NotBe(before.ActiveGeneration);
        var updated = await fixture.Host.ModuleStore.GetAsync<MinecraftInstance>(
            new EntityRef(MinecraftInstance.ComponentId, instanceId));
        updated!.Pack!.Version.Should().Be("v2");
        updated.Pack.Name.Should().Be("Pack Two");
        updated.Pack.Digest.Should().StartWith("sha512:");

        File.ReadAllText(save).Should().Be("USER-SAVE");
        File.ReadAllText(options).Should().Be("fov:70");
        File.ReadAllText(config).Should().Be("USER-CONFIG");
        File.Exists(Path.Combine(root, "scripts", "new.js")).Should().BeTrue();

        // The same resolved version is now current: a second update is a no-op success, not a
        // re-download.
        var upToDate = await fixture.Ok(
            "minecraft", "pack", "update", "Packed",
            "--allow-sources", "all", "--yes");
        (upToDate.StandardOutput + upToDate.StandardError).Should().Contain("Up to date");
        archiveDownloads.Should().Be(2);

        // A damaged archive that still matches its published digest downloads, then fails to
        // inspect: the active generation and the recorded provenance must be exactly what they were.
        archive = "not-a-modpack"u8.ToArray();
        versionId = "v3";
        versionNumber = "3.0.0";
        packName = "Broken Pack";
        var broken = await fixture.Host.RunAsync(
            "minecraft", "pack", "update", "Packed",
            "--allow-sources", "all", "--yes");
        broken.Succeeded.Should().BeFalse();
        var unchanged = await fixture.Host.ModuleStore.GetAsync<MinecraftPackDesiredState>(
            new EntityRef(MinecraftPackDesiredState.ComponentId, instanceId));
        unchanged!.ActiveGeneration.Should().Be(after.ActiveGeneration);
        var stillRecorded = await fixture.Host.ModuleStore.GetAsync<MinecraftInstance>(
            new EntityRef(MinecraftInstance.ComponentId, instanceId));
        stillRecorded!.Pack.Should().Be(updated.Pack);
    }

    [Fact]
    public async Task LifecycleCheckIsSideEffectFreeForALocalPack()
    {
        await using var fixture = await MinecraftModuleFixture.StartAsync();
        MapMojangMetadata(fixture);
        var instance = await fixture.CreateInstanceAsync("Demo");
        await ImportLocalPackAsync(fixture, instance, "1.0.0", "Pack One", "scripts/old.js", "old");
        var lifecycle = await LifecycleAsync(fixture);

        var before = await fixture.Host.ModuleStore.GetAsync<MinecraftPackDesiredState>(
            new EntityRef(MinecraftPackDesiredState.ComponentId, instance));
        var generations = await lifecycle.ListGenerationsAsync(instance);
        var generation = generations.Should().ContainSingle().Subject;
        generation.Version.Should().Be("1.0.0");
        generation.Active.Should().BeTrue();
        generation.Previous.Should().BeFalse();
        generation.Pinned.Should().BeFalse();
        generation.Source.Should().Be("mrpack");
        var requestsBefore = fixture.Http.Requests.Count;

        var check = await lifecycle.CheckAsync(instance, generation.PackId);

        check.GameId.Should().Be(MinecraftPlugin.EcosystemId);
        check.InstanceId.Should().Be(instance);
        check.PackId.Should().Be(generation.PackId);
        check.CurrentVersion.Should().Be("1.0.0");
        check.Available.Should().BeFalse();
        check.AvailableVersion.Should().BeNull();
        check.Pinned.Should().BeFalse();
        check.Changes.Should().BeEmpty();
        check.Summary.Should().NotBeNullOrWhiteSpace();
        fixture.Http.Requests.Should().HaveCount(requestsBefore,
            "a local pack check has no remote candidate and makes no network request");
        var after = await fixture.Host.ModuleStore.GetAsync<MinecraftPackDesiredState>(
            new EntityRef(MinecraftPackDesiredState.ComponentId, instance));
        after!.Revision.Should().Be(before!.Revision);
        after.ActiveGeneration.Should().Be(before.ActiveGeneration);
        after.Generations.Should().BeEquivalentTo(before.Generations);
        File.ReadAllText(Path.Combine(fixture.StorageRoot(instance), "scripts", "old.js"))
            .Should().Be("old");
    }

    [Fact]
    public async Task PinBlocksApplyAndUnpinAllowsTheMoveWithHistory()
    {
        await using var fixture = await MinecraftModuleFixture.StartAsync();
        MapMojangMetadata(fixture);
        var instance = await fixture.CreateInstanceAsync("Demo");
        await ImportLocalPackAsync(fixture, instance, "1.0.0", "Pack One", "scripts/old.js", "old");
        await ImportLocalPackAsync(fixture, instance, "2.0.0", "Pack One", "scripts/new.js", "new");
        var lifecycle = await LifecycleAsync(fixture);
        var generations = await lifecycle.ListGenerationsAsync(instance);
        var active = generations.Should().ContainSingle(item => item.Active).Subject;
        var previous = generations.Should().ContainSingle(item => item.Previous).Subject;
        active.Version.Should().Be("2.0.0");
        previous.Version.Should().Be("1.0.0");
        var packId = active.PackId;

        var pinned = await lifecycle.PinAsync(
            new ContentPackPinRequest(MinecraftPlugin.EcosystemId, instance, packId, Pinned: true));
        pinned.Succeeded.Should().BeTrue();
        (await lifecycle.ListGenerationsAsync(instance))
            .Should().ContainSingle(item => item.Generation == active.Generation && item.Pinned);

        var blocked = await FluentActions.Awaiting(() => lifecycle.ApplyAsync(
                new ContentPackApplyRequest(
                    MinecraftPlugin.EcosystemId,
                    instance,
                    packId,
                    Confirmed: true,
                    AllowNetwork: true,
                    Generation: previous.Generation)))
            .Should().ThrowAsync<ContentPackException>();
        blocked.Which.Code.Should().Be(ContentPackErrorCodes.PackPinned);
        var blockedState = await fixture.Host.ModuleStore.GetAsync<MinecraftPackDesiredState>(
            new EntityRef(MinecraftPackDesiredState.ComponentId, instance));
        blockedState!.ActiveGeneration.Should().Be(active.Generation);

        var unpinned = await lifecycle.PinAsync(
            new ContentPackPinRequest(MinecraftPlugin.EcosystemId, instance, packId, Pinned: false));
        unpinned.Succeeded.Should().BeTrue();

        var root = fixture.StorageRoot(instance);
        var save = WriteFile(root, "saves/world/level.dat", "USER-SAVE"u8.ToArray());
        var options = WriteFile(root, "options.txt", "fov:70"u8.ToArray());
        var applied = await lifecycle.ApplyAsync(
            new ContentPackApplyRequest(
                MinecraftPlugin.EcosystemId,
                instance,
                packId,
                Confirmed: true,
                AllowNetwork: true,
                Generation: previous.Generation));

        applied.Succeeded.Should().BeTrue();
        applied.FromVersion.Should().Be("2.0.0");
        applied.ToVersion.Should().Be("1.0.0");
        var state = await fixture.Host.ModuleStore.GetAsync<MinecraftPackDesiredState>(
            new EntityRef(MinecraftPackDesiredState.ComponentId, instance));
        state!.ActiveGeneration.Should().Be(previous.Generation);
        state.PreviousGeneration.Should().Be(active.Generation);
        state.Generations.Should().HaveCount(2);
        var stored = await fixture.Host.ModuleStore.GetAsync<MinecraftInstance>(
            new EntityRef(MinecraftInstance.ComponentId, instance));
        stored!.Pack!.Version.Should().Be("1.0.0");
        File.ReadAllText(Path.Combine(root, "scripts", "old.js")).Should().Be("old");
        File.ReadAllText(save).Should().Be("USER-SAVE");
        File.ReadAllText(options).Should().Be("fov:70");
    }

    [Fact]
    public async Task ApplyOfANewlyImportedGenerationRecordsPreviousAndPromotesIt()
    {
        await using var fixture = await MinecraftModuleFixture.StartAsync();
        MapMojangMetadata(fixture);
        var instance = await fixture.CreateInstanceAsync("Demo");
        await ImportLocalPackAsync(fixture, instance, "1.0.0", "Pack One", "scripts/old.js", "old");
        var before = await fixture.Host.ModuleStore.GetAsync<MinecraftPackDesiredState>(
            new EntityRef(MinecraftPackDesiredState.ComponentId, instance));
        var firstGeneration = before!.ActiveGeneration!;
        var pending = await StagePendingPackAsync(
            fixture, instance, "2.0.0", "Pack One", "scripts/new.js", "new");
        var lifecycle = await LifecycleAsync(fixture);
        var packId = PackGenerationIdentity.PackId(
            pending.State.Find(pending.Recipe.Generation)!.Provenance);

        var result = await lifecycle.ApplyAsync(new ContentPackApplyRequest(
            MinecraftPlugin.EcosystemId,
            instance,
            packId,
            Confirmed: true,
            AllowNetwork: true));

        result.Succeeded.Should().BeTrue();
        result.FromVersion.Should().Be("1.0.0");
        result.ToVersion.Should().Be("2.0.0");
        var state = await fixture.Host.ModuleStore.GetAsync<MinecraftPackDesiredState>(
            new EntityRef(MinecraftPackDesiredState.ComponentId, instance));
        state!.ActiveGeneration.Should().Be(pending.Recipe.Generation);
        state.PreviousGeneration.Should().Be(firstGeneration);
        state.PendingGeneration.Should().BeNull();
        state.Generations.Should().HaveCount(2);
        var stored = await fixture.Host.ModuleStore.GetAsync<MinecraftInstance>(
            new EntityRef(MinecraftInstance.ComponentId, instance));
        stored!.Pack!.Version.Should().Be("2.0.0");
        File.ReadAllText(Path.Combine(fixture.StorageRoot(instance), "scripts", "new.js"))
            .Should().Be("new");
    }

    [Fact]
    public async Task LocalImportRollbackRestoresPreviousGenerationAndPreservesUserData()
    {
        await using var fixture = await MinecraftModuleFixture.StartAsync();
        MapMojangMetadata(fixture);
        var instance = await fixture.CreateInstanceAsync("Demo");
        await ImportLocalPackAsync(fixture, instance, "1.0.0", "Pack One", "scripts/old.js", "old");
        await ImportLocalPackAsync(fixture, instance, "2.0.0", "Pack One", "scripts/new.js", "new");
        var root = fixture.StorageRoot(instance);
        var save = WriteFile(root, "saves/world/level.dat", "USER-SAVE"u8.ToArray());
        var options = WriteFile(root, "options.txt", "fov:70"u8.ToArray());
        var config = WriteFile(root, "config/update.cfg", "USER-CONFIG"u8.ToArray());
        var lifecycle = await LifecycleAsync(fixture);
        var generations = await lifecycle.ListGenerationsAsync(instance);
        var active = generations.Should().ContainSingle(item => item.Active).Subject;
        var previous = generations.Should().ContainSingle(item => item.Previous).Subject;

        var rolledBack = await lifecycle.RollbackAsync(new ContentPackRollbackRequest(
            MinecraftPlugin.EcosystemId,
            instance,
            active.PackId,
            Confirmed: true));

        rolledBack.Succeeded.Should().BeTrue();
        rolledBack.FromVersion.Should().Be("2.0.0");
        rolledBack.ToVersion.Should().Be("1.0.0");
        var state = await fixture.Host.ModuleStore.GetAsync<MinecraftPackDesiredState>(
            new EntityRef(MinecraftPackDesiredState.ComponentId, instance));
        state!.ActiveGeneration.Should().Be(previous.Generation);
        state.PreviousGeneration.Should().Be(active.Generation);
        var stored = await fixture.Host.ModuleStore.GetAsync<MinecraftInstance>(
            new EntityRef(MinecraftInstance.ComponentId, instance));
        stored!.Pack!.Version.Should().Be("1.0.0");
        File.ReadAllText(Path.Combine(root, "scripts", "old.js")).Should().Be("old");
        File.ReadAllText(save).Should().Be("USER-SAVE");
        File.ReadAllText(options).Should().Be("fov:70");
        File.ReadAllText(config).Should().Be("USER-CONFIG");
        var listed = await lifecycle.ListGenerationsAsync(instance);
        listed.Should().ContainSingle(item =>
            item.Generation == previous.Generation && item.Active && !item.Previous);
        listed.Should().ContainSingle(item =>
            item.Generation == active.Generation && !item.Active && item.Previous);
    }

    [Fact]
    public async Task LifecycleRequestsRefuseInvalidGameInstancePackConfirmationAndGeneration()
    {
        await using var fixture = await MinecraftModuleFixture.StartAsync();
        MapMojangMetadata(fixture);
        var instance = await fixture.CreateInstanceAsync("Demo");
        var lifecycle = await LifecycleAsync(fixture);

        (await FluentActions.Awaiting(() => lifecycle.ListGenerationsAsync("missing"))
                .Should().ThrowAsync<ContentPackException>())
            .Which.Code.Should().Be(ContentPackErrorCodes.NoInstance);
        (await FluentActions.Awaiting(() => lifecycle.CheckAsync(instance, "mrpack:none"))
                .Should().ThrowAsync<ContentPackException>())
            .Which.Code.Should().Be(ContentPackErrorCodes.NoPack);
        (await FluentActions.Awaiting(() => lifecycle.PinAsync(
                    new ContentPackPinRequest("eco:other", instance, "mrpack:none", true)))
                .Should().ThrowAsync<ContentPackException>())
            .Which.Code.Should().Be(ContentPackErrorCodes.NoCapability);

        await ImportLocalPackAsync(fixture, instance, "1.0.0", "Pack One", "scripts/old.js", "old");
        var generation = (await lifecycle.ListGenerationsAsync(instance))
            .Should().ContainSingle().Subject;
        var packId = generation.PackId;

        (await FluentActions.Awaiting(() => lifecycle.ApplyAsync(
                    new ContentPackApplyRequest(
                        MinecraftPlugin.EcosystemId,
                        instance,
                        packId,
                        Confirmed: false,
                        AllowNetwork: true,
                        Generation: generation.Generation)))
                .Should().ThrowAsync<ContentPackException>())
            .Which.Code.Should().Be(ContentPackErrorCodes.ConfirmationRequired);
        (await FluentActions.Awaiting(() => lifecycle.ApplyAsync(
                    new ContentPackApplyRequest(
                        MinecraftPlugin.EcosystemId,
                        instance,
                        packId,
                        Confirmed: true,
                        AllowNetwork: true,
                        Generation: "missing")))
                .Should().ThrowAsync<ContentPackException>())
            .Which.Code.Should().Be(ContentPackErrorCodes.GenerationMissing);
        (await FluentActions.Awaiting(() => lifecycle.ApplyAsync(
                    new ContentPackApplyRequest(
                        MinecraftPlugin.EcosystemId,
                        instance,
                        string.Empty,
                        Confirmed: true,
                        AllowNetwork: true)))
                .Should().ThrowAsync<ContentPackException>())
            .Which.Code.Should().Be(ContentPackErrorCodes.NoPack);
        (await FluentActions.Awaiting(() => lifecycle.RollbackAsync(
                    new ContentPackRollbackRequest(
                        MinecraftPlugin.EcosystemId,
                        instance,
                        packId,
                        Confirmed: true)))
                .Should().ThrowAsync<ContentPackException>())
            .Which.Code.Should().Be(ContentPackErrorCodes.GenerationMissing);
    }

    private static async Task<IContentPackLifecycle> LifecycleAsync(
        MinecraftModuleFixture fixture)
    {
        var game = (await fixture.Host.ListGamesAsync())
            .Single(status => status.Id == MinecraftPlugin.EcosystemId);
        return game.Should().BeAssignableTo<IContentPackLifecycle>().Subject;
    }

    private static async Task ImportLocalPackAsync(
        MinecraftModuleFixture fixture,
        string instance,
        string version,
        string name,
        string overrideName,
        string body)
    {
        var archive = WriteFile(
            fixture.Paths.Data,
            $"packs/{version}-{overrideName.Replace('/', '-')}.mrpack",
            Mrpack(
                version,
                name,
                "1.20.1",
                null,
                (overrideName, Encoding.UTF8.GetBytes(body))));
        await fixture.Ok(
            "minecraft", "pack", "import", archive,
            "--instance", instance, "--allow-sources", "all");
    }

    private static async Task<PendingPackRevision> StagePendingPackAsync(
        MinecraftModuleFixture fixture,
        string instance,
        string version,
        string name,
        string overrideName,
        string body)
    {
        var archive = WriteFile(
            fixture.Paths.Data,
            $"packs/staged-{version}-{overrideName.Replace('/', '-')}.mrpack",
            Mrpack(version, name, "1.20.1", null, (overrideName, Encoding.UTF8.GetBytes(body))));
        var inspected = await PackArchive.InspectAsync(archive, null, CancellationToken.None);
        var registry = new MinecraftPackRegistry(
            fixture.Host.ModuleStore,
            new MinecraftInstanceRegistry(fixture.Host.ModuleStore));
        var pending = await registry.ImportAsync(
            instance,
            inspected,
            provenance: new PackProvenance(
                inspected.Format,
                inspected.ProjectId,
                inspected.Version,
                "sha256:" + new string('b', 64),
                inspected.Name));
        if (pending.Recipe.Overrides.Count > 0)
        {
            var steps = await registry.OverrideStepsAsync(instance, pending.Recipe);
            var staged = await fixture.Host.Reconciliation.StageOverridesAsync(
                new ReconciliationTarget(instance, MinecraftPlugin.Kind),
                archive,
                steps);
            staged.Succeeded.Should().BeTrue();
        }
        return pending;
    }

    // ── Hand-built archives and canned Modrinth routes ─────────────────────────

    /// <summary>Maps the smallest honest Mojang metadata surface an offline import still plans
    /// against: a manifest and one version JSON. The version publishes no client jar and no asset
    /// index, so the plan names no game fetch and the module test never reaches the kernel's
    /// production network fetcher; the empty PrismLauncher index keeps the merged metadata source
    /// from asking the real repository.</summary>
    private static void MapMojangMetadata(MinecraftModuleFixture fixture)
    {
        // A version that publishes no client jar and no asset index: the plan then names no game
        // fetch at all, so an import's only effects are its own pack steps and the module test never
        // reaches the kernel's production network fetcher.
        var versionJson = JsonSerializer.SerializeToUtf8Bytes(new
        {
            id = "1.20.1",
            type = "release",
            mainClass = "net.minecraft.client.main.Main",
            arguments = new { game = Array.Empty<object>(), jvm = Array.Empty<object>() },
            libraries = Array.Empty<object>(),
            javaVersion = new { component = "jdk", majorVersion = 17 },
            releaseTime = "2023-06-12T00:00:00Z",
            time = "2023-06-12T00:00:00Z",
        });
        var manifest = JsonSerializer.SerializeToUtf8Bytes(new
        {
            latest = new { release = "1.20.1", snapshot = "1.20.1" },
            versions = new[]
            {
                new
                {
                    id = "1.20.1",
                    type = "release",
                    url = "https://piston-meta.mojang.com/v1/versions/1.20.1.json",
                    sha1 = Sha1(versionJson),
                    time = "2023-06-12T00:00:00Z",
                    releaseTime = "2023-06-12T00:00:00Z",
                },
            },
        });

        fixture.Http.Map(
            request => request.RequestUri!.AbsolutePath == "/v1/index.json"
                && request.RequestUri.Host == "meta.prismlauncher.org",
            _ => Bytes("{\"packages\":[]}"u8.ToArray()));
        fixture.Http.Map(
            request => request.RequestUri!.AbsolutePath == "/mc/game/version_manifest_v2.json",
            _ => Bytes(manifest));
        fixture.Http.Map(
            request => request.RequestUri!.AbsolutePath == "/v1/versions/1.20.1.json",
            _ => Bytes(versionJson));
    }

    private static string Sha1(byte[] body) => Convert.ToHexStringLower(SHA1.HashData(body));

    private static HttpResponseMessage Bytes(byte[] body) => new(HttpStatusCode.OK)
    {
        Content = new ByteArrayContent(body),
    };

    private static byte[] Mrpack(
        string versionId,
        string name,
        string minecraft,
        (string Key, string Version)? loader,
        params (string Name, byte[] Body)[] overrides)
    {
        var dependencies = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["minecraft"] = minecraft,
        };
        if (loader is { } value)
            dependencies[value.Key] = value.Version;
        var index = JsonSerializer.Serialize(new
        {
            formatVersion = 1,
            game = "minecraft",
            versionId,
            name,
            files = Array.Empty<object>(),
            dependencies,
        });

        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            Write(zip, "modrinth.index.json", Encoding.UTF8.GetBytes(index));
            foreach (var (entry, body) in overrides)
                Write(zip, "overrides/" + entry, body);
        }
        return buffer.ToArray();
    }

    private static void Write(ZipArchive archive, string name, byte[] body)
    {
        var entry = archive.CreateEntry(name);
        using var stream = entry.Open();
        stream.Write(body);
    }

    private static string WriteFile(string root, string name, byte[] body)
    {
        var path = Path.Combine(root, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, body);
        return path;
    }

    private static string VersionsJson(
        byte[] archive,
        string versionId,
        string versionNumber,
        string name) =>
        JsonSerializer.Serialize(new[]
        {
            new
            {
                id = versionId,
                project_id = "abc",
                name,
                version_number = versionNumber,
                game_versions = new[] { "1.20.1" },
                loaders = new[] { "fabric" },
                date_published = "2026-01-01T00:00:00Z",
                files = new[]
                {
                    new
                    {
                        url = "https://cdn.modrinth.com/data/abc/versions/"
                            + versionId + "/pack.mrpack",
                        filename = "pack.mrpack",
                        primary = true,
                        size = archive.Length,
                        hashes = new
                        {
                            sha512 = Convert.ToHexStringLower(SHA512.HashData(archive)),
                            sha1 = Convert.ToHexStringLower(SHA1.HashData(archive)),
                        },
                    },
                },
            },
        });

    private static HttpResponseMessage Json(string body) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(body, Encoding.UTF8, "application/json"),
    };
}
