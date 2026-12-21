using FluentAssertions;
using Re.Contracts.Commands;

namespace Re.Module.Sunrise.Tests;

/// <summary>The preparation commands declare their Java home as a directory so surfaces can offer
/// a folder picker without parsing the option string.</summary>
public sealed class SunriseCommandDeclarationTests
{
    [Fact]
    public async Task PrepareAndSetupDeclareJavaHomeAsADirectoryControl()
    {
        await using var fixture = await SunriseModuleFixture.StartAsync();

        foreach (var route in new[] { "re.product/sunrise.prepare", "re.product/sunrise.setup" })
        {
            var javaHome = fixture.Host.Commands
                .Single(command => command.Route == route)
                .Declaration.Params
                .Should().ContainSingle(parameter => parameter.Name == "java-home").Subject;
            javaHome.Control.Should().Be(ParamControl.Directory);
        }
    }
}
