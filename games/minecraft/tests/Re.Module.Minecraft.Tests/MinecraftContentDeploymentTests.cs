using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using FluentAssertions;
using Re.Abi;
using Re.Eco.Minecraft.Instances;
using Re.Eco.Minecraft.Packs;
using Re.Kernel;
using Re.Product;

namespace Re.Module.Minecraft.Tests;

public sealed class MinecraftContentDeploymentTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(), "rook-mc-deploy-" + Guid.NewGuid().ToString("N"));
    private readonly MemoryStore _store = new();
    private readonly KernelWorkspace _workspace;
    private readonly MinecraftContentDeployment _deployment;

    public MinecraftContentDeploymentTests()
    {
        _workspace = new KernelWorkspace(_root);
        Directory.CreateDirectory(_workspace.World);
        _deployment = new MinecraftContentDeployment(
            () => _store, _workspace, Path.Combine(_root, "deployment"));
    }

    private async Task<ContentDeploymentRequest> ConfirmedAsync(
        string instanceId = "main",
        string method = ContentDeploymentMethods.Copy)
    {
        var plan = await _deployment.PlanAsync(instanceId, method);
        return new ContentDeploymentRequest(
            instanceId,
            Confirmed: true,
            Method: method,
            ExpectedPlanHash: plan.PlanHash);
    }

    [Fact]
    public async Task ApplyRefusesMissingAndMismatchedPlanHashesBeforeAnyEffect()
    {
        var bytes = "pack-value"u8.ToArray();
        var sha = Convert.ToHexStringLower(SHA256.HashData(bytes));
        Store(bytes);
        await SeedAsync(
            new PlannedPackOverride(
                "defaultconfigs/example.cfg",
                "defaultconfigs/example.cfg",
                "sha256:" + sha,
                bytes.Length,
                PackOverrideCustody.PublisherOwned,
                ReplaceExisting: false));

        var missing = () => _deployment.ApplyAsync(new ContentDeploymentRequest(
            "main", Confirmed: true, Method: ContentDeploymentMethods.Copy));
        await missing.Should().ThrowAsync<ContentCapabilityException>()
            .Where(exception => exception.Code == ContentDeploymentErrorCodes.PlanMismatch);
        File.Exists(Target("defaultconfigs/example.cfg")).Should().BeFalse();

        var plan = await _deployment.PlanAsync("main", ContentDeploymentMethods.Copy);
        var wrong = () => _deployment.ApplyAsync(new ContentDeploymentRequest(
            "main",
            Confirmed: true,
            Method: ContentDeploymentMethods.Copy,
            ExpectedPlanHash: new string('0', plan.PlanHash.Length)));
        await wrong.Should().ThrowAsync<ContentCapabilityException>()
            .Where(exception => exception.Code == ContentDeploymentErrorCodes.PlanMismatch);
        File.Exists(Target("defaultconfigs/example.cfg")).Should().BeFalse();

        var applied = await _deployment.ApplyAsync(new ContentDeploymentRequest(
            "main",
            Confirmed: true,
            Method: ContentDeploymentMethods.Copy,
            ExpectedPlanHash: plan.PlanHash));
        applied.Applied.Should().BeTrue();
        File.ReadAllText(Target("defaultconfigs/example.cfg")).Should().Be("pack-value");
    }

    [Fact]
    public async Task PublisherOverridesOutsideOtherWritersBecomeEngineOwned()
    {
        var bytes = "pack-value"u8.ToArray();
        Store(bytes);
        var sha = Convert.ToHexStringLower(SHA256.HashData(bytes));
        await SeedAsync(
            new PlannedPackOverride(
                "defaultconfigs/example.cfg",
                "defaultconfigs/example.cfg",
                "sha256:" + sha,
                bytes.Length,
                PackOverrideCustody.PublisherOwned,
                ReplaceExisting: false),
            new PlannedPackOverride(
                "mods/example.jar",
                "mods/example.jar",
                "sha256:" + sha,
                bytes.Length,
                PackOverrideCustody.PublisherOwned,
                ReplaceExisting: false));

        var applied = await _deployment.ApplyAsync(await ConfirmedAsync());
        applied.Applied.Should().BeTrue();
        File.ReadAllText(Target("defaultconfigs/example.cfg")).Should().Be("pack-value");
        File.Exists(Target("mods/example.jar")).Should().BeFalse();

        var state = await _deployment.InspectAsync("main");
        state.Files.Should().ContainSingle()
            .Which.Target.RelativePath.Should().Be("defaultconfigs/example.cfg");
    }

    [Fact]
    public async Task PurgeRemovesOnlyEngineOwnedTargetsAndTheRecord()
    {
        var bytes = "pack-value"u8.ToArray();
        var sha = Convert.ToHexStringLower(SHA256.HashData(bytes));
        Store(bytes);
        await SeedAsync(
            new PlannedPackOverride(
                "defaultconfigs/example.cfg",
                "defaultconfigs/example.cfg",
                "sha256:" + sha,
                bytes.Length,
                PackOverrideCustody.PublisherOwned,
                ReplaceExisting: false));
        await _deployment.ApplyAsync(await ConfirmedAsync());
        var local = Target("defaultconfigs/local.cfg");
        Directory.CreateDirectory(Path.GetDirectoryName(local)!);
        File.WriteAllText(local, "mine");

        await _deployment.PurgeAsync(new ContentDeploymentPurgeRequest("main", Confirmed: true));

        File.Exists(Target("defaultconfigs/example.cfg")).Should().BeFalse();
        File.ReadAllText(local).Should().Be("mine");
        File.Exists(Path.Combine(_root, "deployment", "main", "lockfile.json"))
            .Should().BeFalse();
    }

    [Fact]
    public async Task MissingPackIntentFailsClosedWhenTheEngineOwnsFiles()
    {
        var bytes = "pack-value"u8.ToArray();
        var sha = Convert.ToHexStringLower(SHA256.HashData(bytes));
        Store(bytes);
        await SeedAsync(
            new PlannedPackOverride(
                "defaultconfigs/example.cfg",
                "defaultconfigs/example.cfg",
                "sha256:" + sha,
                bytes.Length,
                PackOverrideCustody.PublisherOwned,
                ReplaceExisting: false));
        await _deployment.ApplyAsync(await ConfirmedAsync());
        await _store.DeleteAsync<MinecraftPackDesiredState>(
            new EntityRef(MinecraftPackDesiredState.ComponentId, "main"));

        var act = () => _deployment.ApplyAsync(new ContentDeploymentRequest(
            "main",
            Confirmed: true,
            Method: ContentDeploymentMethods.Copy,
            ExpectedPlanHash: new string('a', 64)));

        await act.Should().ThrowAsync<ContentCapabilityException>()
            .Where(exception => exception.Code == ContentDeploymentErrorCodes.LockfileInvalid);
        File.Exists(Target("defaultconfigs/example.cfg")).Should().BeTrue();
    }

    private void Store(byte[] bytes)
    {
        var sha = Convert.ToHexStringLower(SHA256.HashData(bytes));
        var content = new ContentStore(_workspace.StoreRoots);
        var path = content.PathOf(new BlobId("sha256", sha));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, bytes);
    }

    private async Task SeedAsync(params PlannedPackOverride[] overrides)
    {
        var storage = $"eco.minecraft/instance/main";
        Directory.CreateDirectory(Path.Combine(_workspace.World, storage));
        await _store.SetAsync(
            new EntityRef(MinecraftInstance.ComponentId, "main"),
            new MinecraftInstance
            {
                Id = "main",
                DisplayName = "Main",
                GameVersion = "1.21.1",
                StorageRoot = storage,
            });
        var recipe = new PackGenerationRecipe("g1", [], [], overrides);
        await _store.SetAsync(
            new EntityRef(MinecraftPackDesiredState.ComponentId, "main"),
            new MinecraftPackDesiredState
            {
                Revision = 1,
                ActiveGeneration = "g1",
                Generations =
                [
                    new PackGenerationEntry(
                        "g1",
                        new PackProvenance("mrpack", "project", "1.0", "digest"),
                        recipe),
                ],
            });
    }

    private string Target(string relative) =>
        Path.Combine(_workspace.World, "eco.minecraft/instance/main", relative);

    public void Dispose()
    {
        if (Directory.Exists(_root))
            Directory.Delete(_root, recursive: true);
    }
}

internal sealed class MemoryStore : IStore
{
    private readonly Dictionary<EntityRef, object> _values = [];

    public Task<T?> GetAsync<T>(EntityRef entity, CancellationToken ct = default) where T : class
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult(_values.TryGetValue(entity, out var value) ? value as T : null);
    }

    public Task SetAsync<T>(EntityRef entity, T value, CancellationToken ct = default) where T : class
    {
        ct.ThrowIfCancellationRequested();
        _values[entity] = value;
        return Task.CompletedTask;
    }

    public Task<bool> DeleteAsync<T>(EntityRef entity, CancellationToken ct = default) where T : class
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult(_values.Remove(entity));
    }

    public async IAsyncEnumerable<(EntityRef Entity, T Value)> QueryAsync<T>(
        [EnumeratorCancellation] CancellationToken ct = default) where T : class
    {
        foreach (var (entity, value) in _values.ToArray())
        {
            ct.ThrowIfCancellationRequested();
            if (value is T typed)
                yield return (entity, typed);
            await Task.CompletedTask;
        }
    }
}
