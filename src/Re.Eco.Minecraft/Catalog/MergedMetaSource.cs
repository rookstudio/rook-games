using ReLib.Meta.Abstractions.Components;
using ReLib.Meta.Abstractions.Sourcing;

namespace Re.Eco.Minecraft.Catalog;

/// <summary>Combines metadata sources without making source priority observable to callers.
/// The first source that knows a component wins; indexes retain the first copy of each key.</summary>
internal sealed class MergedMetaSource : IMetaSource
{
    private readonly IReadOnlyList<IMetaSource> _sources;

    public MergedMetaSource(IEnumerable<IMetaSource> sources)
    {
        ArgumentNullException.ThrowIfNull(sources);
        _sources = sources.ToArray();

        if (_sources.Count == 0)
            throw new ArgumentException("At least one metadata source is required.", nameof(sources));

        if (_sources.Any(source => source is null))
            throw new ArgumentException("Metadata sources cannot contain null.", nameof(sources));
    }

    public async Task<IReadOnlyList<MetaComponentRef>> GetIndexAsync(
        CancellationToken ct = default)
    {
        var result = new List<MetaComponentRef>();
        var seen = new HashSet<(string Uid, string Version)>();
        MetaSourceException? lastFailure = null;

        foreach (var source in _sources)
        {
            try
            {
                var index = await source.GetIndexAsync(ct).ConfigureAwait(false);

                foreach (var component in index)
                {
                    if (seen.Add((component.Uid, component.Version)))
                        result.Add(component);
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (MetaSourceException failure)
            {
                lastFailure = failure;
            }
        }

        if (result.Count == 0 && lastFailure is not null)
            throw lastFailure;

        return result.AsReadOnly();
    }

    public async Task<MetaComponent?> GetComponentAsync(
        string uid,
        string version,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(uid);
        ArgumentException.ThrowIfNullOrWhiteSpace(version);

        MetaSourceException? lastFailure = null;
        var succeeded = false;

        foreach (var source in _sources)
        {
            try
            {
                var component = await source
                    .GetComponentAsync(uid, version, ct)
                    .ConfigureAwait(false);
                succeeded = true;

                if (component is not null)
                    return component;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (MetaSourceException failure)
            {
                lastFailure = failure;
            }
        }

        if (!succeeded && lastFailure is not null)
            throw lastFailure;

        return null;
    }
}
