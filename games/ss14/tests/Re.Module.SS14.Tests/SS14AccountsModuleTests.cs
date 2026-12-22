using System.Text.Json;
using FluentAssertions;
using Re.Accounts;
using Re.Accounts.SS14;
using Re.Module.Accounts.SS14;
using Re.Module.SS14;
using Re.Module.Testing;

namespace Re.Module.SS14.Tests;

public sealed class SS14AccountsModuleTests
{
    [Fact]
    public async Task RegistersTheOfficialSS14Provider()
    {
        await using var host = await ModuleTestHost.StartAsync(
            new SS14AccountsModule(),
            new ModuleTestHostOptions
            {
                Settings = ["RL_SS14_AUTH_URL", "RL_SS14_AUTH_FALLBACK_URL"],
            });

        var provider = host.AccountProviders.Find(SS14AccountProvider.ProviderId);
        provider.Should().NotBeNull();
        provider!.DisplayName.Should().Be("Space Station 14");
        provider.Capabilities.Should().Contain(SS14AccountProvider.GameSessionCapability);
        provider.Should().BeAssignableTo<IAccountSessionProvider>();
    }

    [Fact]
    public void ComponentDeclarationDeclaresOnlyTheHostTrustedProvider()
    {
        var directory = Path.GetDirectoryName(typeof(Re.Module.SS14.SS14Module).Assembly.Location)!;
        File.Exists(Path.Combine(directory, "module.json")).Should().BeTrue();
        File.Exists(Path.Combine(directory, "components.json")).Should().BeTrue();
        File.Exists(Path.Combine(directory, "Re.Module.Accounts.SS14.dll")).Should().BeTrue();
        using var document = JsonDocument.Parse(
            File.ReadAllText(Path.Combine(directory, "components.json")));
        var root = document.RootElement;
        root.GetProperty("schemaVersion").GetInt32().Should().Be(1);
        var component = root.GetProperty("components").EnumerateArray()
            .Should().ContainSingle().Subject;
        component.GetProperty("id").GetString().Should().Be("accounts.ss14");
        component.GetProperty("assembly").GetString().Should().Be("Re.Module.Accounts.SS14.dll");
        component.GetProperty("entry").GetString()
            .Should().Be("Re.Module.Accounts.SS14.SS14AccountsModule");
        component.GetProperty("placement").GetString().Should().Be("host-trusted");
    }
}
