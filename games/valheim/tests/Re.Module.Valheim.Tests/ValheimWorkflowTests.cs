using FluentAssertions;
using Re.Application.Reconciliation;
using Re.Eco.Valheim;
using Re.Host;
using Re.Kernel;
using Re.Testing;

namespace Re.Module.Valheim.Tests;

public sealed class ValheimWorkflowTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(), "re-valheim-workflow-tests", Guid.NewGuid().ToString("n"));

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_root))
                Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    [Fact]
    public async Task ProfileChangeIsAppliedThroughTheReconciliationWorkflow()
    {
        var layout = ValheimLayout.Create(
            Path.Combine(_root, "data"),
            gameDirectory: null,
            home: Path.Combine(_root, "home"),
            xdgConfigHome: Path.Combine(_root, "config"));
        var workspace = new KernelWorkspace(Path.Combine(_root, "kernel"));
        var plan = new ValheimPlan(layout);
        var loader = new BepInExLoader(layout);
        var bootstrap = new ValheimKernelProfileWriter(layout, workspace);
        var profiles = new ValheimProfiles(layout, loader, bootstrap);
        var game = new ValheimGame(layout, null, null, loader, profiles);

        var host = new PluginHost(
            new InMemoryStore(),
            new InMemoryEvents(),
            new InMemoryJobs(),
            new InMemorySecretVault());
        host.AddPlugin(
            Re.Cli.PlatformVocabularyPlugin.PluginId,
            new Re.Cli.PlatformVocabularyPlugin(),
            Re.Abi.TrustLevel.Trusted);
        host.AddPlugin(
            ValheimPlugin.Id,
            new ValheimPlugin(layout, game, plan: plan),
            Re.Abi.TrustLevel.Signed);
        await host.BuildAsync();
        var workflow = new ReconciliationWorkflow(host, workspace);
        var writer = new ValheimKernelProfileWriter(layout, workspace, plan, workflow);

        var profile = layout.ProfileRoot(ValheimProfileNames.DefaultName);
        var plugins = Path.Combine(profile, "BepInEx", "plugins", "Author-Thing");
        Directory.CreateDirectory(plugins);
        var obsolete = Path.Combine(plugins, "Old.dll");
        File.WriteAllText(obsolete, "obsolete");

        await writer.ApplyAsync(
            new ValheimProfileChange(
                ValheimProfileNames.DefaultName,
                [new ValheimFileWrite(
                    "profiles/default/BepInEx/plugins/Author-Thing/Thing.dll",
                    "dll"u8.ToArray())],
                ["profiles/default/BepInEx/plugins/Author-Thing/Old.dll"]),
            default);

        File.ReadAllText(Path.Combine(plugins, "Thing.dll")).Should().Be("dll");
        File.Exists(obsolete).Should().BeFalse();
    }

    [Fact]
    public async Task WorkflowRefusesAChangeOutsideTheProfile()
    {
        var layout = ValheimLayout.Create(
            Path.Combine(_root, "data"),
            gameDirectory: null,
            home: Path.Combine(_root, "home"),
            xdgConfigHome: Path.Combine(_root, "config"));
        var workspace = new KernelWorkspace(Path.Combine(_root, "kernel"));
        var writer = new ValheimKernelProfileWriter(layout, workspace);
        var plan = new ValheimPlan(layout);
        var loader = new BepInExLoader(layout);
        var profiles = new ValheimProfiles(layout, loader, writer);
        var game = new ValheimGame(layout, null, null, loader, profiles);

        var host = new PluginHost(
            new InMemoryStore(),
            new InMemoryEvents(),
            new InMemoryJobs(),
            new InMemorySecretVault());
        host.AddPlugin(
            Re.Cli.PlatformVocabularyPlugin.PluginId,
            new Re.Cli.PlatformVocabularyPlugin(),
            Re.Abi.TrustLevel.Trusted);
        host.AddPlugin(
            ValheimPlugin.Id,
            new ValheimPlugin(layout, game, plan: plan),
            Re.Abi.TrustLevel.Signed);
        await host.BuildAsync();
        var workflow = new ReconciliationWorkflow(host, workspace);
        writer = new ValheimKernelProfileWriter(layout, workspace, plan, workflow);

        var apply = () => writer.ApplyAsync(
            new ValheimProfileChange(
                ValheimProfileNames.DefaultName,
                [new ValheimFileWrite("../escape.dll", [])],
                []),
            default);

        await apply.Should().ThrowAsync<InvalidOperationException>();
    }
}
