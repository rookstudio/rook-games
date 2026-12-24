using System.Text.Json;
using FluentAssertions;
using Re.Product;

namespace Re.Module.Minecraft.Tests;

public sealed class MinecraftEditorExchangeTests
{
    [Fact]
    public async Task An_editor_save_targets_the_inspected_instance_and_rejects_stale_or_foreign_drafts()
    {
        await using var fixture = await MinecraftModuleFixture.StartAsync();
        await fixture.CreateInstanceAsync("First");
        await fixture.CreateInstanceAsync("Second");
        var provider = fixture.Host.Services.Find<IModuleSurfaceRegistry>()!.Snapshot()
            .Select(registration => registration.Provider).OfType<MinecraftSurfaceProvider>().Single();
        var read = new SurfaceExchangeRequest("minecraft.game", EditorWire.Read, "minecraft.instance-settings:first");
        var second = read with { ItemId = "minecraft.instance-settings:second" };
        var other = await provider.ExchangeAsync(second);
        var original = await provider.ExchangeAsync(read);
        var settings = EditorWire.Decode<EditorSnapshot>(original.Output).Settings with
        {
            Notes = "friends only", Arguments = "-Dprivate=1", MaxMemory = 6144, Group = "Weekend",
        };
        var save = read with { Action = EditorWire.Save, Input = EditorWire.Encode(settings), Revision = original.Revision };
        Func<Task> wrong = () => provider.ExchangeAsync(save with { ItemId = second.ItemId });
        await wrong.Should().ThrowAsync<SurfaceEditException>();
        var result = await provider.ExchangeAsync(save);
        result.Revision.Should().NotBe(original.Revision);
        Func<Task> stale = () => provider.ExchangeAsync(save with { Input = EditorWire.Encode(settings with { Group = "Old" }) });
        await stale.Should().ThrowAsync<SurfaceEditException>();
        var current = await provider.ExchangeAsync(read);
        EditorWire.Decode<EditorSnapshot>(current.Output).Settings.Should().Be(settings);
        (await provider.ExchangeAsync(second)).Should().Be(other);
        var overview = JsonSerializer.Serialize(await provider.ReadAsync(CancellationToken.None));
        overview.Should().NotContain("friends only").And.NotContain("-Dprivate").And.Contain("Weekend");
    }
}
