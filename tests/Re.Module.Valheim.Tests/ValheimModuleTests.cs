using System.Reflection;
using System.Text.Json;
using FluentAssertions;
using Re.Eco.Valheim;
using Re.Module.Sdk;
using Re.Module.Testing;
using Re.Platform.Local;
using Re.Product;

namespace Re.Module.Valheim.Tests;

public sealed class ValheimModuleTests
{
    [Fact]
    public void ConformancePassesAndEveryRequiredCommandIsDeclared()
    {
        var services = new ModuleServices();
        var root = Path.Combine(
            Path.GetTempPath(), "re-valheim-conformance", Guid.NewGuid().ToString("n"));
        try
        {
            services.Provide(new ProductPaths(
                Path.Combine(root, "data"),
                Path.Combine(root, "config"),
                Path.Combine(root, "cache")));
            services.Provide(new HttpClient(new FakeHttpHandler(allowNetwork: false)));
            services.Provide(new ModuleOptions(
                false,
                null,
                new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["RL_STEAM_ROOT"] = Path.Combine(root, "absent-steam-root"),
                })
                .WithSettings(["RL_STEAM_ROOT", "RELIB_STEAM_ROOT"]));

            var report = ModuleConformance.Inspect(
                new ValheimModule(), services, ModuleKind.Game);

            report.IsValid.Should().BeTrue(
                string.Join("; ", report.Issues.Select(issue => issue.Message)));
            var routes = report.Commands
                .Select(type => type.GetCustomAttributes(typeof(Re.Abi.CommandAttribute), false)
                    .Cast<Re.Abi.CommandAttribute>()
                    .Single().Id)
                .ToArray();
            routes.Should().BeEquivalentTo(
            [
                "re.product/valheim.status",
                "re.product/valheim.play",
                "re.product/valheim.loader.install",
                "re.product/valheim.loader.remove",
                "re.product/valheim.mods.search",
                "re.product/valheim.mods.install",
                "re.product/valheim.mods.list",
                "re.product/valheim.mods.enable",
                "re.product/valheim.mods.disable",
                "re.product/valheim.mods.remove",
                "re.product/valheim.mods.outdated",
                "re.product/valheim.mods.update",
                "re.product/valheim.profiles.list",
                "re.product/valheim.profiles.create",
                "re.product/valheim.profiles.use",
                "re.product/valheim.profiles.delete",
                "re.product/valheim.profiles.export",
                "re.product/valheim.profiles.import",
            ]);
            new ValheimModule().Groups.Should().ContainSingle()
                .Which.Rank.Should().Be(26);
        }
        finally
        {
            if (Directory.Exists(root))
                Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task StatusIsACompactPageWithATypedPayload()
    {
        await using var fixture = await ModuleFixture.StartAsync(withSteam: false);
        var run = await fixture.Host.RunAsync("--json", "valheim", "status");

        run.Succeeded.Should().BeTrue(run.StandardOutput + run.StandardError);
        var payload = Payload(run.StandardOutput);
        payload.GetProperty("steamFound").GetBoolean().Should().BeFalse();
        payload.GetProperty("app").GetProperty("installed").GetBoolean().Should().BeFalse();
        payload.GetProperty("loader").GetProperty("installed").GetBoolean().Should().BeFalse();
        payload.GetProperty("activeProfile").GetProperty("name").GetString()
            .Should().Be(ValheimProfileNames.DefaultName);
        payload.GetProperty("next").GetString().Should().StartWith("Install Valheim in Steam");
        var text = await fixture.Host.RunAsync("valheim", "status");
        text.Succeeded.Should().BeTrue(text.StandardOutput + text.StandardError);
        text.StandardOutput.Should().Contain("Valheim");
    }

    [Fact]
    public async Task StatusWorksWithNoSteamAndNoNetwork()
    {
        await using var fixture = await ModuleFixture.StartAsync(
            withSteam: false,
            allowNetwork: false);
        var run = await fixture.Host.RunAsync("valheim", "status");

        run.Succeeded.Should().BeTrue(run.StandardOutput + run.StandardError);
        fixture.Handler.Requests.Should().Be(0);
        var readiness = fixture.Host.Readiness.Should().ContainSingle().Subject;
        var report = await readiness.InspectAsync();
        report.EcosystemId.Should().Be("eco:valheim");
        report.DisplayName.Should().Be("Valheim");
        report.Capabilities.HasMods.Should().BeTrue();
        report.Capabilities.ManagesInstall.Should().BeFalse();
        report.Capabilities.ManagesLaunch.Should().BeTrue();
        report.Capabilities.ContributesInstances.Should().BeFalse();
        report.Capabilities.UsesAccounts.Should().BeFalse();
    }

    [Fact]
    public async Task ModsInstallWithoutConsentFailsBeforeAnyNetworkCall()
    {
        await using var fixture = await ModuleFixture.StartAsync();
        var run = await fixture.Host.RunAsync("valheim", "mods", "install", "Jotunn");

        run.Succeeded.Should().BeFalse();
        (run.StandardOutput + run.StandardError).Should().Contain("--allow-network");
        fixture.Handler.Requests.Should().Be(0);
    }

    [Fact]
    public async Task OneInstallCommandBootstrapsTheLoaderAndTheMod()
    {
        await using var fixture = await ModuleFixture.StartAsync();

        var install = await fixture.Host.RunAsync(
            "valheim", "mods", "install", "Jotunn", "--allow-network", "--allow-write");

        install.Succeeded.Should().BeTrue(install.StandardOutput + install.StandardError);
        install.StandardOutput.Should().Contain("Loader");
        File.Exists(Path.Combine(
                fixture.GameDirectory, "BepInEx", "core", "BepInEx.Preloader.dll"))
            .Should().BeTrue();
        var document = JsonSerializer.Deserialize<ValheimProfileDocument>(
            File.ReadAllText(Path.Combine(fixture.ProfilePath(), "profile.json")),
            new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
        document.Packages.Should().ContainSingle()
            .Which.Key.Should().Be("Jotunn/Jotunn");

        var list = await fixture.Host.RunAsync("valheim", "mods", "list");
        list.Succeeded.Should().BeTrue(list.StandardOutput + list.StandardError);
        list.StandardOutput.Should().Contain("Jotunn");

        var second = await fixture.Host.RunAsync(
            "valheim", "loader", "install", "--allow-network", "--allow-write");
        second.Succeeded.Should().BeTrue(second.StandardOutput + second.StandardError);
        second.StandardOutput.Should().Contain("already installed");
    }

    [Fact]
    public async Task LoaderInstallThenModInstallWorksInEitherOrder()
    {
        await using var fixture = await ModuleFixture.StartAsync();

        var loader = await fixture.Host.RunAsync(
            "valheim", "loader", "install", "--allow-network", "--allow-write");
        loader.Succeeded.Should().BeTrue(loader.StandardOutput + loader.StandardError);
        File.Exists(Path.Combine(
                fixture.GameDirectory, "BepInEx", "core", "BepInEx.Preloader.dll"))
            .Should().BeTrue();

        var mod = await fixture.Host.RunAsync(
            "valheim", "mods", "install", "Jotunn", "--allow-network", "--allow-write");
        mod.Succeeded.Should().BeTrue(mod.StandardOutput + mod.StandardError);
        mod.StandardOutput.Should().Contain("already installed");
        var list = await fixture.Host.RunAsync("valheim", "mods", "list");
        list.StandardOutput.Should().Contain("Jotunn");
    }

    [Fact]
    public async Task ModsDisableAndEnableRoundTrip()
    {
        await using var fixture = await ModuleFixture.StartAsync();
        var install = await fixture.Host.RunAsync(
            "valheim", "mods", "install", "Jotunn", "--allow-network", "--allow-write");
        install.Succeeded.Should().BeTrue(install.StandardOutput + install.StandardError);

        var disable = await fixture.Host.RunAsync("valheim", "mods", "disable", "Jotunn");
        disable.Succeeded.Should().BeTrue(disable.StandardOutput + disable.StandardError);
        var enabledOnly = await fixture.Host.RunAsync("valheim", "mods", "list");
        enabledOnly.StandardOutput.Should().NotContain("Jotunn");
        var all = await fixture.Host.RunAsync("valheim", "mods", "list", "--all");
        all.StandardOutput.Should().Contain("Jotunn");

        var enable = await fixture.Host.RunAsync("valheim", "mods", "enable", "Jotunn");
        enable.Succeeded.Should().BeTrue(enable.StandardOutput + enable.StandardError);
        var after = await fixture.Host.RunAsync("valheim", "mods", "list");
        after.StandardOutput.Should().Contain("Jotunn");
    }

    [Fact]
    public async Task ProfileSwitchRepointsLinksWithoutReinstalling()
    {
        await using var fixture = await ModuleFixture.StartAsync();
        var install = await fixture.Host.RunAsync(
            "valheim", "mods", "install", "Jotunn", "--allow-network", "--allow-write");
        install.Succeeded.Should().BeTrue(install.StandardOutput + install.StandardError);
        var pluginFile = Path.Combine(
            fixture.ProfilePath(), "BepInEx", "plugins", "Jotunn-Jotunn", "Jotunn.dll");
        File.Exists(pluginFile).Should().BeTrue();

        var created = await fixture.Host.RunAsync("valheim", "profiles", "create", "testing");
        created.Succeeded.Should().BeTrue(created.StandardOutput + created.StandardError);
        var use = await fixture.Host.RunAsync(
            "valheim", "profiles", "use", "testing", "--yes");
        use.Succeeded.Should().BeTrue(use.StandardOutput + use.StandardError);
        var link = Path.Combine(fixture.GameDirectory, "BepInEx", "plugins");
        Path.GetFullPath(new DirectoryInfo(link).LinkTarget!)
            .Should().Be(Path.GetFullPath(
                Path.Combine(fixture.ProfilePath("testing"), "BepInEx", "plugins")));
        File.Exists(pluginFile).Should().BeTrue("the default profile keeps its files");

        var active = await fixture.Host.RunAsync("--json", "valheim", "profiles", "list");
        active.Succeeded.Should().BeTrue(active.StandardOutput + active.StandardError);
        var profiles = Payload(active.StandardOutput).GetProperty("profiles");
        profiles.EnumerateArray().Should().Contain(profile =>
            profile.GetProperty("name").GetString() == "testing"
            && profile.GetProperty("active").GetBoolean());
        var refuseDelete = await fixture.Host.RunAsync(
            "valheim", "profiles", "delete", "testing", "--yes");
        refuseDelete.Succeeded.Should().BeFalse();
        (refuseDelete.StandardOutput + refuseDelete.StandardError).Should().Contain("active");
        var back = await fixture.Host.RunAsync("valheim", "profiles", "use", "default", "--yes");
        back.Succeeded.Should().BeTrue(back.StandardOutput + back.StandardError);
        var delete = await fixture.Host.RunAsync("valheim", "profiles", "delete", "testing", "--yes");
        delete.Succeeded.Should().BeTrue(delete.StandardOutput + delete.StandardError);
    }

    [Fact]
    public async Task PlayPreviewsBothDirectAndSteamWithoutStarting()
    {
        await using var fixture = await ModuleFixture.StartAsync();
        var install = await fixture.Host.RunAsync(
            "valheim", "mods", "install", "Jotunn", "--allow-network", "--allow-write");
        install.Succeeded.Should().BeTrue(install.StandardOutput + install.StandardError);

        var direct = await fixture.Host.RunAsync("valheim", "play");
        direct.Succeeded.Should().BeTrue(direct.StandardOutput + direct.StandardError);
        direct.StandardOutput.Should().Contain("direct-bepinex");

        var steam = await fixture.Host.RunAsync("valheim", "play", "--via-steam");
        steam.Succeeded.Should().BeTrue(steam.StandardOutput + steam.StandardError);
        steam.StandardOutput.Should().Contain("steam");
    }

    [Fact]
    public async Task SearchAndOutdatedAreOneCommand()
    {
        await using var fixture = await ModuleFixture.StartAsync();
        var search = await fixture.Host.RunAsync("valheim", "mods", "search", "Jotunn");
        search.Succeeded.Should().BeTrue(search.StandardOutput + search.StandardError);
        search.StandardOutput.Should().Contain("Jotunn-Jotunn");

        var install = await fixture.Host.RunAsync(
            "valheim", "mods", "install", "Jotunn", "--allow-network", "--allow-write");
        install.Succeeded.Should().BeTrue(install.StandardOutput + install.StandardError);
        var outdated = await fixture.Host.RunAsync(
            "--json", "valheim", "mods", "outdated", "--allow-network");
        outdated.Succeeded.Should().BeTrue(outdated.StandardOutput + outdated.StandardError);
        var payload = Payload(outdated.StandardOutput);
        payload.GetProperty("packages").GetArrayLength().Should().Be(0);
    }

    [Fact]
    public async Task ProfileExportAndImportRoundTrip()
    {
        await using var fixture = await ModuleFixture.StartAsync();
        var file = Path.Combine(fixture.Data, "exported-profile.json");
        var export = await fixture.Host.RunAsync(
            "valheim", "profiles", "export", "default", file, "--yes");
        export.Succeeded.Should().BeTrue(export.StandardOutput + export.StandardError);
        File.Exists(file).Should().BeTrue();

        var import = await fixture.Host.RunAsync(
            "valheim", "profiles", "import", file, "--name", "copy");
        import.Succeeded.Should().BeTrue(import.StandardOutput + import.StandardError);
        var list = await fixture.Host.RunAsync("valheim", "profiles", "list");
        list.StandardOutput.Should().Contain("copy");
    }

    [Fact]
    public void LogoFillsTheFetchCanvasWithoutExceedingIt()
    {
        ValheimLogo.Art.Lines.Should().HaveCountLessThanOrEqualTo(20);
        ValheimLogo.Art.Lines.Should().OnlyContain(line =>
            line.Runs.Sum(run => run.Text.Length) <= 32);
    }

    private static JsonElement Payload(string output)
    {
        using var document = JsonDocument.Parse(output.Trim());
        return document.RootElement.GetProperty("data").GetProperty("payload").Clone();
    }
}
