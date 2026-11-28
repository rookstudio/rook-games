using ReLib.Meta.Abstractions.Components;
using ReLib.Meta.Abstractions.Sourcing;

namespace Re.Eco.Minecraft.Tests.Catalog;

internal sealed class CatalogTestSource : IMetaSource
{
    private readonly IReadOnlyList<MetaComponentRef> _index;
    private readonly IReadOnlyDictionary<(string Uid, string Version), MetaComponent> _components;
    private readonly Exception? _failure;

    public CatalogTestSource(
        IReadOnlyList<MetaComponentRef>? index = null,
        IReadOnlyList<MetaComponent>? components = null,
        Exception? failure = null)
    {
        _index = index ?? [];
        _components = (components ?? [])
            .ToDictionary(component => (component.Uid, component.Version));
        _failure = failure;
    }

    public int IndexReads { get; private set; }

    public int ComponentReads { get; private set; }

    public Task<IReadOnlyList<MetaComponentRef>> GetIndexAsync(CancellationToken ct = default)
    {
        IndexReads++;
        ct.ThrowIfCancellationRequested();
        return _failure is null
            ? Task.FromResult(_index)
            : Task.FromException<IReadOnlyList<MetaComponentRef>>(_failure);
    }

    public Task<MetaComponent?> GetComponentAsync(
        string uid,
        string version,
        CancellationToken ct = default)
    {
        ComponentReads++;
        ct.ThrowIfCancellationRequested();
        if (_failure is not null)
            return Task.FromException<MetaComponent?>(_failure);

        _components.TryGetValue((uid, version), out var component);
        return Task.FromResult(component);
    }

    public static MetaComponent Component(string uid, string version, string name) => new()
    {
        Uid = uid,
        Version = version,
        Kind = ComponentKind.Loader,
        Name = name,
    };
}
