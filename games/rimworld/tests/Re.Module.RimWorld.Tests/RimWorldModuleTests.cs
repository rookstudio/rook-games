using System.Text.Json;
using FluentAssertions;
using Re.Eco.RimWorld;
using Re.Module.Sdk;
using Re.Module.Testing;
using Re.Platform.Local;
using Re.Product;

namespace Re.Module.RimWorld.Tests;

/// <summary>The RimWorld module must conform as a game, declare the exact command surface, and run
/// every command through the real host, parser and dispatcher with typed payloads.</summary>
public sealed class RimWorldModuleTests
{
    private static readonly string[] ExpectedRoutes =
    [
        "re.product/rimworld.status",
        "re.product/rimworld.setup",
        "re.product/rimworld.play",
        "re.product/rimworld.mods.list",
        "re.product/rimworld.mods.search",
        "re.product/rimworld.mods.enable",
        "re.product/rimworld.mods.disable",
        "re.product/rimworld.mods.sort",
        "re.product/rimworld.mods.validate",
        "re.product/rimworld.mods.import",
        "re.product/rimworld.profiles.list",
        "re.product/rimworld.profiles.save",
        "re.product/rimworld.profiles.apply",
        "re.product/rimworld.profiles.delete",
        "re.product/rimworld.profiles.export",
        "re.product/rimworld.profiles.import",
    ];

    [Fact]
    public void PassesGameConformance()
    {
        using var fixture = new RimWorldFixture();

        var report = ModuleConformance.Inspect(
            fixture.Module, fixture.Services, ModuleKind.Game);

        report.IsValid.Should().BeTrue(
            string.Join("; ", report.Issues.Select(issue => issue.Message)));
        report.ModuleId.Should().Be("rimworld");
        report.Commands.Should().HaveCount(ExpectedRoutes.Length);
    }

    [Fact]
    public async Task DeclaresEveryCommandWithItsPayloadType()
    {
        using var fixture = new RimWorldFixture();
        await using var host = await fixture.StartAsync();

        host.Commands.Select(command => command.Route)
            .Should().BeEquivalentTo(ExpectedRoutes);
        var payloads = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["re.product/rimworld.status"] = "RimWorldStatus",
            ["re.product/rimworld.setup"] = "RimWorldSetupView",
            ["re.product/rimworld.play"] = "RimWorldPlayView",
            ["re.product/rimworld.mods.list"] = "RimWorldModsView",
            ["re.product/rimworld.mods.search"] = "RimWorldModsView",
            ["re.product/rimworld.mods.enable"] = "RimWorldModsView",
            ["re.product/rimworld.mods.disable"] = "RimWorldModsView",
            ["re.product/rimworld.mods.sort"] = "RimWorldSortView",
            ["re.product/rimworld.mods.validate"] = "RimWorldValidationView",
            ["re.product/rimworld.mods.import"] = "RimWorldImportView",
            ["re.product/rimworld.profiles.list"] = "RimWorldProfilesView",
            ["re.product/rimworld.profiles.save"] = "RimWorldProfileView",
            ["re.product/rimworld.profiles.apply"] = "RimWorldProfileView",
            ["re.product/rimworld.profiles.delete"] = "RimWorldProfileView",
            ["re.product/rimworld.profiles.export"] = "RimWorldProfileView",
            ["re.product/rimworld.profiles.import"] = "RimWorldProfileView",
        };
        foreach (var (route, payloadType) in payloads)
        {
            host.Commands.Single(command => command.Route == route)
                .Declaration.PayloadType.Should().Be(payloadType, route);
        }
    }

    [Fact]
    public async Task StatusSucceedsWithNoGameNoSteamAndNoNetwork()
    {
        using var fixture = new RimWorldFixture();
        var services = new ModuleServices();
        services.Provide(fixture.Paths);
        services.Provide(new Re.Kernel.KernelWorkspace(Path.Combine(fixture.Root, "kernel")));
        services.Provide(new ModuleOptions(
            false,
            null,
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["RL_RIMWORLD_DIR"] = Path.Combine(fixture.Root, "missing-game"),
                ["RL_RIMWORLD_CONFIG"] = Path.Combine(fixture.Root, "missing-config"),
                ["RELIB_STEAM_ROOT"] = fixture.NoSteam,
            }).WithSettings(
            [
                "RL_RIMWORLD_DIR",
                "RL_RIMWORLD_CONFIG",
                "RELIB_STEAM_ROOT",
                "RL_STEAM_ROOT",
            ]));
        await using var host = await ModuleTestHost.StartAsync(fixture.Module, new ModuleTestHostOptions
        {
            Services = services,
        });

        var run = await host.RunAsync("--json", "rimworld", "status");
        run.Succeeded.Should().BeTrue(run.StandardError);
        var payload = Payload(run.StandardOutput);
        payload.GetProperty("found").GetBoolean().Should().BeFalse();
        payload.GetProperty("next").GetString().Should().Contain("setup");
        payload.GetProperty("steamFound").GetBoolean().Should().BeFalse();
    }

    [Fact]
    public async Task StatusListSortApplyValidateAndToggleRunThroughTheCli()
    {
        using var fixture = new RimWorldFixture();
        fixture.CreateMod("Alpha", "author.alpha", name: "Alpha");
        fixture.CreateMod(
            "Beta",
            "author.beta",
            name: "Beta",
            dependencies: ["author.alpha"]);
        fixture.WriteConfig(["author.beta", "author.alpha"]);
        await using var host = await fixture.StartAsync();

        var status = await host.RunAsync("--json", "rimworld", "status");
        status.Succeeded.Should().BeTrue(status.StandardError);
        var statusPayload = Payload(status.StandardOutput);
        statusPayload.GetProperty("found").GetBoolean().Should().BeTrue();
        statusPayload.GetProperty("modCount").GetInt32().Should().Be(3);
        statusPayload.GetProperty("activeCount").GetInt32().Should().Be(2);
        statusPayload.GetProperty("gameDir").GetString().Should().Be(Path.GetFullPath(fixture.Game));
        statusPayload.GetProperty("loadOrderClean").GetBoolean().Should().BeFalse();
        statusPayload.GetProperty("next").GetString().Should().Contain("mods sort --apply");

        var list = await host.RunAsync("--json", "rimworld", "mods", "list", "--all");
        list.Succeeded.Should().BeTrue(list.StandardError);
        Payload(list.StandardOutput).GetProperty("mods").GetArrayLength().Should().Be(3);

        var sort = await host.RunAsync("--json", "rimworld", "mods", "sort");
        sort.Succeeded.Should().BeTrue(sort.StandardError);
        var sortPayload = Payload(sort.StandardOutput);
        sortPayload.GetProperty("preview").GetBoolean().Should().BeTrue();
        sortPayload.GetProperty("applied").GetBoolean().Should().BeFalse();
        sortPayload.GetProperty("order").EnumerateArray()
            .Select(item => item.GetString()).Should().Equal("author.alpha", "author.beta");

        var sortText = await host.RunAsync("rimworld", "mods", "sort");
        sortText.Succeeded.Should().BeTrue(sortText.StandardError);
        sortText.StandardOutput.Should().Contain("Package ID")
            .And.Contain("author.alpha").And.Contain("author.beta");

        var apply = await host.RunAsync("--json", "rimworld", "mods", "sort", "--apply");
        apply.Succeeded.Should().BeTrue(apply.StandardError);
        var applyPayload = Payload(apply.StandardOutput);
        applyPayload.GetProperty("applied").GetBoolean().Should().BeTrue();
        ReadActive(fixture.ModsConfigPath).Should().Equal("author.alpha", "author.beta");

        var validate = await host.RunAsync("--json", "rimworld", "mods", "validate");
        validate.Succeeded.Should().BeTrue(validate.StandardError);
        var validatePayload = Payload(validate.StandardOutput);
        validatePayload.GetProperty("valid").GetBoolean().Should().BeTrue();
        validatePayload.GetProperty("cycleCount").GetInt32().Should().Be(0);

        var disabled = await host.RunAsync(
            "--json", "rimworld", "mods", "disable", "author.beta");
        disabled.Succeeded.Should().BeTrue(disabled.StandardError);
        ReadActive(fixture.ModsConfigPath).Should().Equal("author.alpha");
        var enabled = await host.RunAsync(
            "--json", "rimworld", "mods", "enable", "author.beta");
        enabled.Succeeded.Should().BeTrue(enabled.StandardError);
        ReadActive(fixture.ModsConfigPath).Should().Contain("author.beta");
    }

    [Fact]
    public async Task SetupAndProfilesRunThroughTheCliWithTypedPayloads()
    {
        using var fixture = new RimWorldFixture();
        fixture.CreateMod("Alpha", "author.alpha");
        fixture.WriteConfig(["ludeon.rimworld", "author.alpha"]);
        await using var host = await fixture.StartAsync();

        var setup = await host.RunAsync(
            "--json", "rimworld", "setup", "--game-dir", fixture.Game);
        setup.Succeeded.Should().BeTrue(setup.StandardError);
        Payload(setup.StandardOutput).GetProperty("gameDir").GetString()
            .Should().Be(Path.GetFullPath(fixture.Game));

        var save = await host.RunAsync("--json", "rimworld", "profiles", "save", "demo");
        save.Succeeded.Should().BeTrue(save.StandardError);
        var saved = Payload(save.StandardOutput).GetProperty("profile");
        saved.GetProperty("name").GetString().Should().Be("demo");
        saved.GetProperty("activeMods").GetArrayLength().Should().Be(2);

        var list = await host.RunAsync("--json", "rimworld", "profiles", "list");
        list.Succeeded.Should().BeTrue(list.StandardError);
        Payload(list.StandardOutput).GetProperty("profiles").GetArrayLength().Should().Be(1);

        var apply = await host.RunAsync(
            "--json", "rimworld", "profiles", "apply", "demo", "--yes");
        apply.Succeeded.Should().BeTrue(apply.StandardError);
        Payload(apply.StandardOutput).GetProperty("action").GetString().Should().Be("apply");

        var exported = Path.Combine(fixture.Root, "demo.json");
        var export = await host.RunAsync(
            "--json", "rimworld", "profiles", "export", "demo", exported, "--yes");
        export.Succeeded.Should().BeTrue(export.StandardError);
        File.Exists(exported).Should().BeTrue();

        var import = await host.RunAsync(
            "--json", "rimworld", "profiles", "import", exported, "--name", "copy");
        import.Succeeded.Should().BeTrue(import.StandardError);
        Payload(import.StandardOutput).GetProperty("profile").GetProperty("name")
            .GetString().Should().Be("copy");

        var deleted = await host.RunAsync(
            "rimworld", "profiles", "delete", "copy", "--yes");
        deleted.Succeeded.Should().BeTrue(deleted.StandardError);

        var cleared = await host.RunAsync("--json", "rimworld", "setup", "--clear");
        cleared.Succeeded.Should().BeTrue(cleared.StandardError);
        Payload(cleared.StandardOutput).GetProperty("cleared").GetBoolean().Should().BeTrue();
    }

    [Fact]
    public async Task MutatingCommandsRefuseWithoutTheirConsentFlag()
    {
        using var fixture = new RimWorldFixture();
        fixture.WriteConfig(["ludeon.rimworld"]);
        await using var host = await fixture.StartAsync();

        var apply = await host.RunAsync("rimworld", "profiles", "apply", "missing");
        apply.Succeeded.Should().BeFalse();
        (apply.StandardOutput + apply.StandardError).Should().Contain("--yes");

        var delete = await host.RunAsync("rimworld", "profiles", "delete", "missing");
        delete.Succeeded.Should().BeFalse();
        (delete.StandardOutput + delete.StandardError).Should().Contain("--yes");

        var export = await host.RunAsync(
            "rimworld", "profiles", "export", "missing", Path.Combine(fixture.Root, "x.json"));
        export.Succeeded.Should().BeFalse();
        (export.StandardOutput + export.StandardError).Should().Contain("--yes");

        var import = await host.RunAsync(
            "rimworld", "mods", "import", Path.Combine(fixture.Root, "missing.zip"));
        import.Succeeded.Should().BeFalse();
        (import.StandardOutput + import.StandardError).Should().Contain("--yes");
    }

    [Fact]
    public async Task GameStatusReportsTheInstallAndItsCapabilities()
    {
        using var fixture = new RimWorldFixture();
        var workspace = new RimWorldWorkspace(
            fixture.Paths.Data,
            environmentGameDir: fixture.Game,
            environmentConfigDir: fixture.GameConfig,
            isGameRunning: () => false,
            platform: RimWorldPlatform.Linux,
            home: Path.Combine(fixture.Root, "home"));

        var status = await new RimWorldGameStatus(workspace).InspectAsync();

        status.Id.Should().Be("eco:rimworld");
        status.DisplayName.Should().Be("RimWorld");
        status.Ready.Should().BeTrue();
        status.Capabilities.HasMods.Should().BeTrue();
        status.Capabilities.ManagesInstall.Should().BeTrue();
        status.Capabilities.ManagesLaunch.Should().BeTrue();
        status.Capabilities.ContributesInstances.Should().BeFalse();
        status.Capabilities.UsesAccounts.Should().BeFalse();
        status.InstallState.Should().Be(LauncherGameInstallState.Installed);
        status.Steps.Should().Contain(step => step.Label == "Game directory found" && step.Done);
    }

    private static JsonElement Payload(string output)
    {
        using var document = JsonDocument.Parse(output.Trim());
        return document.RootElement.GetProperty("data").GetProperty("payload").Clone();
    }

    private static IReadOnlyList<string> ReadActive(string path)
    {
        var document = System.Xml.Linq.XDocument.Load(path);
        return document.Root!
            .Element("activeMods")!
            .Elements("li")
            .Select(element => element.Value)
            .ToArray();
    }
}
