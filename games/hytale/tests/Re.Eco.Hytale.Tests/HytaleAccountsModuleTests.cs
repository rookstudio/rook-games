using System.Text.Json;
using FluentAssertions;
using Re.Accounts.Hytale;
using Re.Module.Accounts.Hytale;
using Re.Module.Hytale;
using Re.Module.Testing;

namespace Re.Eco.Hytale.Tests;

public sealed class HytaleAccountsModuleTests
{
    [Fact]
    public async Task RegistersTheOfficialHytaleProvider()
    {
        await using var host = await ModuleTestHost.StartAsync(
            new HytaleAccountsModule(),
            new ModuleTestHostOptions());

        var provider = host.AccountProviders.Find(HytaleAccountProvider.ProviderId);
        provider.Should().NotBeNull();
        provider!.DisplayName.Should().Be("Hytale");
        provider.Capabilities.Should().Contain(HytaleAccountProvider.GameSessionCapability);
    }

    [Fact]
    public void ComponentDeclarationDeclaresOnlyTheHostTrustedProvider()
    {
        var directory = Path.GetDirectoryName(typeof(HytaleModule).Assembly.Location)!;
        File.Exists(Path.Combine(directory, "module.json")).Should().BeTrue();
        File.Exists(Path.Combine(directory, "components.json")).Should().BeTrue();
        File.Exists(Path.Combine(directory, "Re.Module.Accounts.Hytale.dll")).Should().BeTrue();
        using var document = JsonDocument.Parse(
            File.ReadAllText(Path.Combine(directory, "components.json")));
        var root = document.RootElement;
        root.GetProperty("schemaVersion").GetInt32().Should().Be(1);
        var component = root.GetProperty("components").EnumerateArray()
            .Should().ContainSingle().Subject;
        component.GetProperty("id").GetString().Should().Be("accounts.hytale");
        component.GetProperty("assembly").GetString().Should().Be("Re.Module.Accounts.Hytale.dll");
        component.GetProperty("entry").GetString()
            .Should().Be("Re.Module.Accounts.Hytale.HytaleAccountsModule");
        component.GetProperty("placement").GetString().Should().Be("host-trusted");
    }
}
