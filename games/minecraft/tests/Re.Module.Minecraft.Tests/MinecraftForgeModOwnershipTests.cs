using System.Security.Cryptography;
using FluentAssertions;
using Re.Abi;
using Re.Eco.Minecraft.Instances;
using Re.Eco.Minecraft.Mods;
using Re.Eco.Minecraft.Packs;
using Re.Kernel;
using Re.Product;

namespace Re.Module.Minecraft.Tests;

/// <summary>Proves that a Forge-family instance's <c>mods/</c> converges through the deployment
/// engine: the effective generation is placed, a superseded generation's jars are removed, an empty
/// generation removes everything it tracked, and an untracked user jar is never touched.</summary>
public sealed class MinecraftForgeModOwnershipTests : IDisposable
{
    private const string Storage = "eco.minecraft/instance/main";

    private readonly string _root = Path.Combine(
        Path.GetTempPath(), "rook-mc-forge-mods-" + Guid.NewGuid().ToString("N"));
    private readonly MemoryStore _store = new();
    private readonly KernelWorkspace _workspace;
    private readonly MinecraftContentDeployment _deployment;
    private long _revision;

    public MinecraftForgeModOwnershipTests()
    {
        _workspace = new KernelWorkspace(_root);
        Directory.CreateDirectory(_workspace.World);
        _deployment = new MinecraftContentDeployment(
            () => _store, _workspace, Path.Combine(_root, "deployment"));
    }

    [Fact]
    public async Task ForgeModsConvergeAndLeaveUntrackedUserJarsAlone()
    {
        await SeedInstanceAsync(MinecraftLoader.Forge("47.2.0"));

        await SetGenerationAsync("g1", ("a.jar", "a"u8.ToArray()));
        await ApplyAsync();
        File.ReadAllText(Mod("a.jar")).Should().Be("a");

        File.WriteAllText(Mod("user.jar"), "user");
        await SetGenerationAsync("g2", ("b.jar", "b"u8.ToArray()));
        await ApplyAsync();
        File.Exists(Mod("a.jar")).Should().BeFalse();
        File.ReadAllText(Mod("b.jar")).Should().Be("b");
        File.ReadAllText(Mod("user.jar")).Should().Be("user");

        await SetGenerationAsync("empty");
        await ApplyAsync();
        File.Exists(Mod("b.jar")).Should().BeFalse();
        File.ReadAllText(Mod("user.jar")).Should().Be("user");
        (await _deployment.InspectAsync("main")).Files
            .Should().OnlyContain(file => file.EntryId == null);
    }

    [Fact]
    public async Task PackJarsAlreadyFetchedUnderModsAreTrackedAndRemovedWhenDropped()
    {
        await SeedInstanceAsync(MinecraftLoader.Forge("47.2.0"));
        var bytes = "pack-jar"u8.ToArray();
        var sha = Convert.ToHexStringLower(SHA256.HashData(bytes));
        Directory.CreateDirectory(ModsDirectory);
        await File.WriteAllBytesAsync(Mod("p.jar"), bytes);
        await SetPackAsync("p1", new PlannedPackDownload(
            "mods/p.jar",
            [new Uri("https://example.invalid/p.jar")],
            "sha256:" + sha,
            bytes.Length));
        File.WriteAllText(Mod("user.jar"), "user");

        await ApplyAsync();
        File.ReadAllText(Mod("p.jar")).Should().Be("pack-jar");

        await SetPackAsync("p2");
        await ApplyAsync();
        File.Exists(Mod("p.jar")).Should().BeFalse();
        File.ReadAllText(Mod("user.jar")).Should().Be("user");
    }

    [Fact]
    public async Task FabricModsDirectoryStaysUserOwned()
    {
        await SeedInstanceAsync(MinecraftLoader.Fabric("0.16.0"));
        await SetGenerationAsync("g1", ("a.jar", "a"u8.ToArray()));
        Directory.CreateDirectory(Path.GetDirectoryName(Mod("user.jar"))!);
        File.WriteAllText(Mod("user.jar"), "user");

        await ApplyAsync();

        File.Exists(Mod("a.jar")).Should().BeFalse();
        File.ReadAllText(Mod("user.jar")).Should().Be("user");
    }

    private async Task SeedInstanceAsync(MinecraftLoader loader)
    {
        Directory.CreateDirectory(InstanceRoot);
        await _store.SetAsync(
            new EntityRef(MinecraftInstance.ComponentId, "main"),
            new MinecraftInstance
            {
                Id = "main",
                DisplayName = "Main",
                GameVersion = "1.20.1",
                Loader = loader,
                StorageRoot = Storage,
            });
    }

    [Fact]
    public async Task FabricPackJarsAreTrackedAndRemovedWhenDropped()
    {
        // A knot loader's managed mods live outside mods/; the pack's downloaded jars still land
        // there, so the deployment must own those exact files without touching a user's jar.
        await SeedInstanceAsync(MinecraftLoader.Fabric("0.16.0"));
        var bytes = "fabric-pack"u8.ToArray();
        var sha = Convert.ToHexStringLower(SHA256.HashData(bytes));
        Directory.CreateDirectory(ModsDirectory);
        await File.WriteAllBytesAsync(Mod("p.jar"), bytes);
        await SetPackAsync("p1", new PlannedPackDownload(
            "mods/p.jar",
            [new Uri("https://example.invalid/p.jar")],
            "sha256:" + sha,
            bytes.Length));
        File.WriteAllText(Mod("user.jar"), "user");

        await ApplyAsync();
        File.ReadAllText(Mod("p.jar")).Should().Be("fabric-pack");

        await SetPackAsync("p2");
        await ApplyAsync();
        File.Exists(Mod("p.jar")).Should().BeFalse();
        File.ReadAllText(Mod("user.jar")).Should().Be("user");
    }

    private async Task SetGenerationAsync(
        string generation,
        params (string Name, byte[] Bytes)[] jars)
    {
        var items = new List<ModGenerationItem>(jars.Length);
        foreach (var (name, bytes) in jars)
        {
            var target = $"{ModGeneration.Directory(generation)}/{name}";
            var source = Path.Combine(InstanceRoot, target);
            Directory.CreateDirectory(Path.GetDirectoryName(source)!);
            await File.WriteAllBytesAsync(source, bytes);
            items.Add(new ModGenerationItem(
                target,
                new Uri("https://example.invalid/" + name),
                new Uri("https://example.invalid/project"),
                "sha256:" + Convert.ToHexStringLower(SHA256.HashData(bytes)),
                bytes.Length,
                "modrinth",
                "project",
                name));
        }

        var recipe = new ModGenerationRecipe(generation, items);
        _revision++;
        await _store.SetAsync(
            new EntityRef(MinecraftModDesiredState.ComponentId, "main"),
            new MinecraftModDesiredState
            {
                Revision = _revision,
                Requested = [new RequestedModRoot("modrinth", "project")],
                Active = new ResolvedModLock(_revision, [], recipe),
            });
    }

    private async Task SetPackAsync(string generation, params PlannedPackDownload[] downloads)
    {
        var recipe = new PackGenerationRecipe(generation, [], downloads, []);
        await _store.SetAsync(
            new EntityRef(MinecraftPackDesiredState.ComponentId, "main"),
            new MinecraftPackDesiredState
            {
                Revision = ++_revision,
                ActiveGeneration = generation,
                Generations =
                [
                    new PackGenerationEntry(
                        generation,
                        new PackProvenance("mrpack", "project", "1.0", "digest"),
                        recipe),
                ],
            });
    }

    private async Task<ContentDeploymentResult> ApplyAsync()
    {
        var plan = await _deployment.PlanAsync("main", ContentDeploymentMethods.Copy);
        return await _deployment.ApplyAsync(new ContentDeploymentRequest(
            "main",
            Confirmed: true,
            Method: ContentDeploymentMethods.Copy,
            ExpectedPlanHash: plan.PlanHash));
    }

    private string InstanceRoot => Path.Combine(_workspace.World, Storage);

    private string ModsDirectory => Path.Combine(InstanceRoot, "mods");

    private string Mod(string name) => Path.Combine(ModsDirectory, name);

    public void Dispose()
    {
        if (!Directory.Exists(_root))
            return;
        foreach (var file in Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories))
        {
            try
            {
                File.SetAttributes(file, FileAttributes.Normal);
            }
            catch (Exception exception) when (
                exception is IOException or UnauthorizedAccessException)
            {
            }
        }
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException)
        {
        }
    }
}
