using System.Text.Json;
using FluentAssertions;
using Re.Abi;
using Re.Eco.SS14;
using Re.Module.Sdk;
using Re.Module.SS14;
using Re.Module.Testing;
using Re.Platform;
using Re.Platform.Local;
using Re.Product;
using Re.Testing;

namespace Re.Eco.SS14.Tests;

public sealed class SS14ModuleTests
{
    private static readonly string[] Settings =
    [
        "RL_SS14_ROOT",
        "RL_SS14_HUB",
        "RL_SS14_AUTH_URL",
        "RL_SS14_AUTH_FALLBACK_URL",
        "RL_SS14_BUILDS_URL",
        "RL_SS14_MODULES_URL",
        "RL_SS14_PUBLIC_KEY",
        "RL_SS14_LOADER",
        "RL_SS14_RID",
        "RL_SS14_NO_DEFAULT_HUBS",
    ];

    [Fact]
    public void ConformancePassesAndEveryCommandIsDeclared()
    {
        var root = TestRoot.New();
        try
        {
            var report = ModuleConformance.Inspect(
                new SS14Module(), Services(root), ModuleKind.Game);
            report.IsValid.Should().BeTrue(
                string.Join("; ", report.Issues.Select(issue => issue.Message)));
            report.Commands.Select(type => type.GetCustomAttributes(typeof(CommandAttribute), false)
                    .Cast<CommandAttribute>().Single().Id)
                .Should().Contain([
                    "re.product/ss14.status",
                    "re.product/ss14.servers",
                    "re.product/ss14.play",
                    "re.product/ss14.bundle",
                    "re.product/ss14.redial",
                    "re.product/ss14.account.add",
                    "re.product/ss14.content.clean",
                ]);
            report.AccountProviders.Should().ContainSingle().Which.Should().Be("ss14");
            report.ShareGames.Should().ContainSingle().Which.Should().Be("eco:ss14");
            new SS14Module().Groups.Should().ContainSingle().Which.Name.Should().Be("ss14");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task StatusAndOfflineManagementWorkThroughTheRealDispatcher()
    {
        var root = TestRoot.New();
        try
        {
            await using var host = await StartAsync(root);
            var status = await host.RunAsync("--json", "ss14", "status");
            status.Succeeded.Should().BeTrue(status.StandardOutput + status.StandardError);
            var payload = Payload(status.StandardOutput);
            payload.GetProperty("accountsAvailable").GetBoolean().Should().BeFalse();
            payload.GetProperty("engines").GetArrayLength().Should().Be(0);
            payload.GetProperty("next").GetString().Should().Contain("accounts");

            var hub = await host.RunAsync(
                "--json", "ss14", "hub", "add", "Community", "https://hub.example/api/");
            hub.Succeeded.Should().BeTrue(hub.StandardOutput + hub.StandardError);
            Payload(hub.StandardOutput).GetProperty("id").GetString().Should().Be("community");

            var hubs = await host.RunAsync("--json", "ss14", "hub", "list");
            hubs.Succeeded.Should().BeTrue(hubs.StandardOutput + hubs.StandardError);
            Payload(hubs.StandardOutput).GetProperty("hubs").GetArrayLength().Should().Be(2);

            var favorite = await host.RunAsync(
                "--json", "ss14", "favorite", "add", "ss14://play.example:1212", "--name", "Play");
            favorite.Succeeded.Should().BeTrue(favorite.StandardOutput + favorite.StandardError);
            var favorites = await host.RunAsync("--json", "ss14", "servers", "--favorites", "--offline");
            favorites.Succeeded.Should().BeTrue(favorites.StandardOutput + favorites.StandardError);
            Payload(favorites.StandardOutput).GetProperty("servers").GetArrayLength().Should().Be(1);

            var settings = await host.RunAsync(
                "--json", "ss14", "settings", "--extra-args", "--cvar display.compat=false");
            settings.Succeeded.Should().BeTrue(settings.StandardOutput + settings.StandardError);
            Payload(settings.StandardOutput).GetProperty("extraArguments").GetString()
                .Should().Be("--cvar display.compat=false");

            var doctor = await host.RunAsync("--json", "ss14", "doctor");
            doctor.Succeeded.Should().BeTrue(doctor.StandardOutput + doctor.StandardError);
            Payload(doctor.StandardOutput).GetProperty("findings").GetArrayLength()
                .Should().BeGreaterThan(0);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task GameStatusDeclaresAccountsButNotAnInstanceModel()
    {
        var root = TestRoot.New();
        try
        {
            await using var host = await StartAsync(root);
            var game = host.Games.Should().ContainSingle().Subject;
            game.Id.Should().Be("eco:ss14");
            var status = await game.InspectAsync();
            status.Capabilities.UsesAccounts.Should().BeTrue();
            status.Capabilities.ContributesInstances.Should().BeFalse();
            status.Capabilities.ManagesInstall.Should().BeTrue();
            status.Capabilities.ManagesLaunch.Should().BeTrue();
            status.Instances.Should().BeEmpty();
            status.Steps.Should().Contain(step => step.Label.Contains("account", StringComparison.OrdinalIgnoreCase));
            host.ShareGames.Games.Should().ContainSingle().Which.GameId.Should().Be("eco:ss14");
            host.AccountProviders.List().Should().ContainSingle().Which.Id.Should().Be("ss14");
            host.DaemonKinds.Should().Contain("ss14.install");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private static ModuleServices Services(string root)
    {
        var services = new ModuleServices();
        services.Provide<IStore>(new InMemoryStore());
        services.Provide(new HttpClient(new FakeHandler(_ =>
            Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.NotFound)))));
        services.Provide(new ProductPaths(
            Path.Combine(root, "data"),
            Path.Combine(root, "config"),
            Path.Combine(root, "cache"),
            Path.Combine(root, "run")));
        services.Provide(new ModuleOptions(
            false,
            null,
            new Dictionary<string, string>(StringComparer.Ordinal))
            .WithSettings(Settings));
        return services;
    }

    private static Task<ModuleTestHost> StartAsync(string root) =>
        ModuleTestHost.StartAsync(
            new SS14Module(),
            new ModuleTestHostOptions
            {
                Services = Services(root),
                Settings = Settings,
                TrustLevel = TrustLevel.Unsigned,
            });

    private static JsonElement Payload(string output)
    {
        using var document = JsonDocument.Parse(output.Trim());
        return document.RootElement.GetProperty("data")
            .GetProperty("payload")
            .Clone();
    }
}
