using System.IO.Compression;
using FluentAssertions;
using Re.Abi;
using Re.Eco.Minecraft;
using Re.Eco.Minecraft.Instances;
using Re.GameKit;
using Re.Kernel;
using Re.Product;

namespace Re.Module.Minecraft.Tests;

/// <summary>An archive install is a reviewed, hash-pinned plan and a consented apply. The plan
/// selects only confined files below the content folders the game scans; the apply hands the
/// extracted bytes to the deployment seam as adopted external files.</summary>
public sealed class MinecraftContentInstallerTests : IDisposable
{
    private const string InstanceId = "main";
    private const string Storage = "eco.minecraft/instance/main";

    private readonly string _root = Path.Combine(
        Path.GetTempPath(), "rook-mc-install-" + Guid.NewGuid().ToString("N"));
    private readonly MemoryStore _store = new();
    private readonly FakeDeployment _deployment = new();
    private readonly MinecraftContentInstaller _installer;

    public MinecraftContentInstallerTests()
    {
        Directory.CreateDirectory(_root);
        _installer = new MinecraftContentInstaller(
            () => _store, _deployment, Path.Combine(_root, "staging"));
    }

    [Fact]
    public async Task PlanSelectsOnlyMappedFilesAndPinsTheArchive()
    {
        await SeedAsync();
        var archive = Archive(
            ("pack/pack.mcmeta", "{}"),
            ("pack/assets/example.txt", "hello"),
            ("notes.txt", "outside the mapping"));

        var plan = await _installer.PlanAsync(
            InstanceId,
            archive,
            [new ContentArchiveMapping("pack", "resourcepacks/Demo")],
            new ContentInstallChoices());

        plan.CanApply.Should().BeTrue();
        plan.ArchiveSha256.Should().MatchRegex("^[0-9a-f]{64}$");
        plan.PlanHash.Should().MatchRegex("^[0-9a-f]{64}$");
        plan.Files.Select(file => file.ArchivePath).Should().Equal(
            "pack/assets/example.txt", "pack/pack.mcmeta");
        plan.Files.Select(file => file.Target.RelativePath).Should().Equal(
            "resourcepacks/Demo/assets/example.txt", "resourcepacks/Demo/pack.mcmeta");
        plan.Files.Should().OnlyContain(file => file.Target.RootId == "instance");
        plan.Conflicts.Should().BeEmpty();
        _deployment.Files.Should().BeEmpty("a plan never applies anything");
    }

    [Fact]
    public async Task ApplyRequiresConsentBeforeItTouchesTheDeployment()
    {
        await SeedAsync();
        var archive = Archive(("pack/pack.mcmeta", "{}"));
        var mappings = new[] { new ContentArchiveMapping("pack", "resourcepacks/Demo") };
        var plan = await _installer.PlanAsync(
            InstanceId, archive, mappings, new ContentInstallChoices());

        var apply = () => _installer.ApplyAsync(new ContentArchiveInstallRequest(
            MinecraftPlugin.EcosystemId,
            InstanceId,
            archive,
            mappings,
            new ContentInstallChoices(),
            Confirmed: false,
            ExpectedPlanHash: plan.PlanHash));

        await apply.Should().ThrowAsync<ContentCapabilityException>()
            .Where(exception => exception.Code == ContentInstallErrorCodes.ConsentRequired);
        _deployment.Files.Should().BeEmpty();
    }

    [Fact]
    public async Task ApplyInstallsTheApprovedFilesAsExternalBytes()
    {
        await SeedAsync();
        var archive = Archive(
            ("shader/shader.fsh", "fragment"),
            ("shader/shader.vsh", "vertex"));
        var mappings = new[] { new ContentArchiveMapping("shader", "shaderpacks/Glow") };
        var plan = await _installer.PlanAsync(
            InstanceId, archive, mappings, new ContentInstallChoices());

        var result = await _installer.ApplyAsync(new ContentArchiveInstallRequest(
            MinecraftPlugin.EcosystemId,
            InstanceId,
            archive,
            mappings,
            new ContentInstallChoices(),
            Confirmed: true,
            ExpectedPlanHash: plan.PlanHash));

        result.PlanHash.Should().Be(plan.PlanHash);
        result.Installed.Should().Be(2);
        result.Deployment.Should().NotBeNull();
        result.Deployment!.Applied.Should().BeTrue();
        _deployment.Files.Select(file => file.Target.RelativePath).Should().Equal(
            "shaderpacks/Glow/shader.fsh", "shaderpacks/Glow/shader.vsh");
        _deployment.Files.Should().OnlyContain(
            file => file.Origin == ContentDeploymentOrigins.External);
        _deployment.Files.Should().OnlyContain(file =>
            file.Sha256.Length == 64 && file.Size > 0);
        Directory.EnumerateDirectories(Path.Combine(_root, "staging"))
            .Should().BeEmpty("the extracted staging tree is removed after the apply");
    }

    [Fact]
    public async Task APlanHashThatNoLongerMatchesRefusesBeforeExtraction()
    {
        await SeedAsync();
        var archive = Archive(("mods/example.jar", "jar"));
        var mappings = new[] { new ContentArchiveMapping("mods", "mods") };
        var plan = await _installer.PlanAsync(
            InstanceId, archive, mappings, new ContentInstallChoices());

        var apply = () => _installer.ApplyAsync(new ContentArchiveInstallRequest(
            MinecraftPlugin.EcosystemId,
            InstanceId,
            archive,
            mappings,
            new ContentInstallChoices(),
            Confirmed: true,
            ExpectedPlanHash: new string('0', plan.PlanHash.Length)));

        await apply.Should().ThrowAsync<ContentCapabilityException>()
            .Where(exception => exception.Code == ContentInstallErrorCodes.PlanMismatch);
        _deployment.Files.Should().BeEmpty();
    }

    [Fact]
    public async Task ALaterPackApplyLeavesTheInstalledFileInPlace()
    {
        await SeedAsync();
        var workspace = new KernelWorkspace(_root);
        var deployment = new MinecraftContentDeployment(
            () => _store, workspace, Path.Combine(_root, "deployment"));
        var installer = new MinecraftContentInstaller(
            () => _store, deployment, Path.Combine(_root, "staging-real"));
        var archive = Archive(("mods/example.jar", "jar"));
        var mappings = new[] { new ContentArchiveMapping("mods", "mods") };
        var plan = await installer.PlanAsync(
            InstanceId, archive, mappings, new ContentInstallChoices());

        await installer.ApplyAsync(new ContentArchiveInstallRequest(
            MinecraftPlugin.EcosystemId,
            InstanceId,
            archive,
            mappings,
            new ContentInstallChoices(),
            Confirmed: true,
            ExpectedPlanHash: plan.PlanHash));

        var installed = Path.Combine(_root, "world", Storage, "mods", "example.jar");
        File.ReadAllText(installed).Should().Be("jar");

        // The pack/mod desired set does not name the installed file. It persists because the
        // installer recorded it as adopted external bytes rather than content it owns.
        var deploymentPlan = await deployment.PlanAsync(
            InstanceId, ContentDeploymentMethods.Copy);
        await deployment.ApplyAsync(new ContentDeploymentRequest(
            InstanceId,
            Confirmed: true,
            Method: ContentDeploymentMethods.Copy,
            ExpectedPlanHash: deploymentPlan.PlanHash));

        File.ReadAllText(installed).Should().Be("jar");
    }

    [Fact]
    public async Task MappingsOutsideTheContentFoldersAreRefused()
    {
        await SeedAsync();
        var archive = Archive(("pack/pack.mcmeta", "{}"));

        var outside = await _installer.PlanAsync(
            InstanceId,
            archive,
            [new ContentArchiveMapping("pack", "saves/Demo")],
            new ContentInstallChoices());
        outside.CanApply.Should().BeFalse();
        outside.Conflicts.Should().ContainSingle()
            .Which.Kind.Should().Be(ContentInstallErrorCodes.PathEscape);

        var foreignRoot = await _installer.PlanAsync(
            InstanceId,
            archive,
            [new ContentArchiveMapping("pack", "mods", RootId: "otherwise")],
            new ContentInstallChoices());
        foreignRoot.CanApply.Should().BeFalse();
        foreignRoot.Conflicts.Should().ContainSingle()
            .Which.Kind.Should().Be(ContentInstallErrorCodes.PathEscape);
    }

    [Fact]
    public async Task AnArchiveEntryThatEscapesTheDestinationIsRefused()
    {
        await SeedAsync();
        var archive = Archive(("../escape.txt", "nope"));

        var plan = () => _installer.PlanAsync(
            InstanceId,
            archive,
            [new ContentArchiveMapping("", "mods")],
            new ContentInstallChoices());

        await plan.Should().ThrowAsync<PathSafetyException>();
    }

    [Fact]
    public async Task AnArchiveThatIsNotZipIsRefused()
    {
        await SeedAsync();
        var archive = Path.Combine(_root, "example.jar");
        File.WriteAllText(archive, "not a zip");

        var plan = () => _installer.PlanAsync(
            InstanceId,
            archive,
            [new ContentArchiveMapping("", "mods")],
            new ContentInstallChoices());

        await plan.Should().ThrowAsync<ContentCapabilityException>()
            .Where(exception => exception.Code == ContentInstallErrorCodes.UnsupportedFormat);
    }

    private async Task SeedAsync()
    {
        Directory.CreateDirectory(Path.Combine(_root, "world", Storage));
        await _store.SetAsync(
            new EntityRef(MinecraftInstance.ComponentId, InstanceId),
            new MinecraftInstance
            {
                Id = InstanceId,
                DisplayName = "Main",
                GameVersion = "1.21.1",
                StorageRoot = Storage,
            });
    }

    private string Archive(params (string Name, string Text)[] entries)
    {
        var path = Path.Combine(_root, Guid.NewGuid().ToString("N") + ".zip");
        using var stream = File.Create(path);
        using var zip = new ZipArchive(stream, ZipArchiveMode.Create);
        foreach (var (name, text) in entries)
        {
            var entry = zip.CreateEntry(name);
            using var writer = new StreamWriter(entry.Open());
            writer.Write(text);
        }
        return path;
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
            Directory.Delete(_root, recursive: true);
    }

    private sealed class FakeDeployment : IMinecraftArchiveDeployment
    {
        public List<ContentDeploymentFile> Files { get; } = [];

        public Task<ContentDeploymentResult> ApplyArchiveAsync(
            string instanceId,
            IReadOnlyList<ContentDeploymentFile> files,
            IProgress<ContentApplyProgress>? progress,
            CancellationToken ct)
        {
            instanceId.Should().Be(InstanceId);
            Files.AddRange(files);
            return Task.FromResult(new ContentDeploymentResult(
                true, "test-operation", "revision-1", files.Count, 0, 0, []));
        }
    }
}
