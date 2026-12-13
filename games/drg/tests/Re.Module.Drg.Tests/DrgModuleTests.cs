using System.Reflection;
using FluentAssertions;
using Re.Abi;
using Re.Contracts.Commands;

namespace Re.Module.Drg.Tests;

public sealed class DrgModuleTests
{
    [Fact]
    public void ModuleDeclaresTheDrgCommandRoot()
    {
        var module = new DrgModule();
        module.Id.Should().Be("drg");
        module.Groups.Should().ContainSingle(group => group.Name == "drg");
    }

    [Fact]
    public void EveryCommandUsesTheDrgProductNamespace()
    {
        var commands = typeof(DrgModule).Assembly.GetTypes()
            .Select(type => type.GetCustomAttribute<CommandAttribute>())
            .Where(attribute => attribute is not null)
            .Select(attribute => attribute!.Id)
            .ToArray();
        commands.Should().NotBeEmpty();
        commands.Should().OnlyHaveUniqueItems();
        commands.Should().OnlyContain(id => id.StartsWith("re.product/drg.", StringComparison.Ordinal));
    }
}
