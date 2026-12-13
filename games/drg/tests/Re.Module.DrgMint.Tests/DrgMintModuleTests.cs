using FluentAssertions;
using Re.Eco.Drg;
using Re.Module.Testing;

namespace Re.Module.DrgMint.Tests;

public sealed class DrgMintModuleTests
{
    [Fact]
    public async Task ModuleRegistersTheIntegrationProvider()
    {
        await using var host = await ModuleTestHost.StartAsync(new DrgMintModule());

        var provider = host.Services.Find<IDrgIntegrationProvider>();

        provider.Should().NotBeNull();
        provider!.Edits.Should().NotBeEmpty();
        provider.Files.Should().NotBeEmpty();
        provider.RuntimeFile.Should().NotBeNullOrEmpty();
        provider.RuntimeFileName.Should().Be("x3daudio1_7.dll");
    }
}
