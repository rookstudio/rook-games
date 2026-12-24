using Avalonia.Controls;
using Avalonia.VisualTree;
using Re.Product;
using Rook.Desktop.Sdk;

namespace Re.Module.Minecraft.Desktop;

/// <summary>Presentation of the game's own instance mount. Older daemons retain the data form.</summary>
public sealed class MinecraftDesktop : IDesktopGameTab, IDesktopTargetCatalog
{
    private string? _target;
    private int _page;
    private WeakReference<InstanceEditor>? _active;

    /// <inheritdoc />
    public string SurfaceId => "minecraft.game";

    /// <inheritdoc />
    public string GameId => "eco:minecraft";

    /// <inheritdoc />
    public DesktopTargetCatalog OpenCatalog(Func<SurfaceExchangeRequest, CancellationToken, Task<SurfaceExchangeResult>> exchange)
    {
        async Task<string?> Send(string action, string? input, CancellationToken ct) =>
            (await exchange(new(SurfaceId, action, Input: input), ct)).Output;

        async Task<string[]> Choices(IReadOnlyDictionary<string, string> values, bool game, CancellationToken ct)
        {
            var pins = new EditorPins(values.GetValueOrDefault("version") ?? "",
                game ? "vanilla" : values.GetValueOrDefault("loaderUid") ?? "vanilla", "");
            var result = await exchange(new(SurfaceId, EditorWire.Catalog, Input: EditorWire.Encode(pins),
                Options: new Dictionary<string, string> { ["versions"] = game ? "true" : "false" }), ct);
            var choices = EditorWire.Decode<EditorChoices>(result.Output);
            return game ? choices.Versions : choices.Loaders;
        }

        return new DesktopTargetCatalog(
            async ct => EditorWire.Decode<PackSource[]>(await Send(EditorWire.PackSources, null, ct))
                .Select(s => new ContentCatalog(s.Id, s.Title, s.UnavailableReason)).ToArray(),
            async (source, query, version, ct) => EditorWire.Decode<PackHit[]>(await Send(EditorWire.PackSearch,
                    EditorWire.Encode(new PackQuery(source, query, version)), ct))
                .Select(p => new DesktopTargetHit(p.Id, p.Title, p.Summary, p.Downloads)).ToArray(),
            async (request, ct) => await Send(EditorWire.PackAdd, EditorWire.Encode(new PackCreate(
                request.Source, request.Project, request.Name, request.GameVersion, request.Release)), ct)
                ?? throw new InvalidOperationException("No instance was returned."))
        {
            Choices = new Dictionary<string, Func<IReadOnlyDictionary<string, string>, CancellationToken, Task<string[]>>>
            {
                ["version"] = (values, ct) => Choices(values, true, ct),
                ["loaderVersion"] = (values, ct) => Choices(values, false, ct),
            },
        };
    }

    /// <inheritdoc />
    public bool CanRender(ModuleSurface surface) => surface.Id == SurfaceId
        && (surface.Mounts is [] && surface.Sections is [{ Id: "minecraft.settings", Items.Count: 0 }]
            || surface.Mounts?.Any(m => m.Id == EditorWire.Tab && m.Slot == SurfaceSlots.GameTab) == true);

    /// <inheritdoc />
    public Control? CreateGameTab(DesktopSurfaceContext context, SurfaceMount mount, string gameId, string targetId)
    {
        if (mount.Id != EditorWire.Tab || context.ExchangeAsync is null) return null;
        var item = context.Surface.Sections.FirstOrDefault(s => s.Id == mount.SectionId)?.Items
            .FirstOrDefault(i => i.GameId == gameId && i.TargetId == targetId);
        if (item is null) return null;
        // Shell refresh replaces mount descriptors. Keep a live draft (or the just-saved
        // snapshot) on screen instead of detaching it and flashing a second loading state.
        if (_target == targetId && _active?.TryGetTarget(out var current) == true &&
            current.IsAttachedToVisualTree() && current.RetainOnRefresh(item.Id))
            return current;
        if (_target != targetId) _page = 0;
        _target = targetId;
        var editor = new InstanceEditor(context, item.Id, _page, page => _page = page);
        _active = new(editor);
        return editor;
    }

    /// <inheritdoc />
    public Control CreateView(DesktopSurfaceContext context)
    {
        var list = new StackPanel { Spacing = 8 };
        foreach (var item in context.Surface.Sections.SelectMany(s => s.Items))
        {
            var button = new Button { Content = item.Subtitle ?? item.Title };
            button.Click += (_, _) => context.RequestForm?.Invoke(item.Id);
            list.Children.Add(button);
        }
        return new ScrollViewer { Content = list };
    }
}
