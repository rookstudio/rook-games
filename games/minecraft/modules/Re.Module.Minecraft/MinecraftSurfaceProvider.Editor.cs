using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Re.Eco.Minecraft.Instances;

namespace Re.Module.Minecraft;

internal sealed partial class MinecraftSurfaceProvider
{
    private readonly SemaphoreSlim _editorWrite = new(1, 1);
    private readonly SemaphoreSlim _packWrite = new(1, 1);

    public IReadOnlyDictionary<string, IReadOnlyList<string>> Exchanges { get; } =
        new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal)
        {
            [EditorWire.Read] = [],
            [EditorWire.Files] = [],
            [EditorWire.Catalog] = [SurfaceFormEffects.Network],
            [EditorWire.Save] = [SurfaceFormEffects.Write],
            [EditorWire.Change] = [SurfaceFormEffects.Write],
            [EditorWire.Copy] = [SurfaceFormEffects.Write],
            [EditorWire.Import] = [SurfaceFormEffects.Write],
            [EditorWire.PackSources] = [],
            [EditorWire.PackSearch] = [SurfaceFormEffects.Network],
            [EditorWire.PackAdd] = [SurfaceFormEffects.Write, SurfaceFormEffects.Network],
            ["launch.prepare"] = [SurfaceFormEffects.Write, SurfaceFormEffects.Network],
        };

    public async Task<SurfaceExchangeResult> ExchangeAsync(SurfaceExchangeRequest request, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        if (request.SurfaceId != SurfaceId
            || !Exchanges.TryGetValue(request.Action, out var effects))
            throw Refusal("This editor action is unavailable.");

        if (request.Action is EditorWire.PackSources or EditorWire.PackSearch or EditorWire.PackAdd)
        {
            if (request.ItemId is not null)
                throw Refusal("This action applies to the whole editor, not one instance.");
            return await ExchangePacksAsync(request, effects, ct).ConfigureAwait(false);
        }

        if (request.Action == EditorWire.Catalog && request.ItemId is null)
            return await CatalogAsync(request, ct).ConfigureAwait(false);

        if (!TryInstanceId(request.ItemId, out var id))
            throw Refusal("Choose an instance to edit.");

        var registry = new MinecraftInstanceRegistry(plugin.ActiveStore);
        async Task<MinecraftInstance> LoadAsync()
        {
            var current = await registry.GetAsync(id, ct).ConfigureAwait(false);
            return current?.Id == id ? current : throw Refusal("This instance no longer exists.");
        }

        var writing = effects.Contains(SurfaceFormEffects.Write);
        if (writing) await _editorWrite.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var instance = await LoadAsync().ConfigureAwait(false);
            switch (request.Action)
            {
                case "launch.prepare":
                    if (instance.Install.ActiveSeal is null || instance.Install.PendingSeal is not null)
                    {
                        var result = await product.InstallForLaunchAsync(id,
                            request.Options?.GetValueOrDefault("offline") == "true", ct).ConfigureAwait(false);
                        if (!result.Succeeded) throw Refusal(result.Error?.Message ?? "The client could not be installed.");
                    }
                    return new SurfaceExchangeResult();
                case EditorWire.Read:
                    return Snapshot(instance);
                case EditorWire.Files:
                    return new(EditorWire.Encode(files.Read(instance)));
                case EditorWire.Catalog:
                    return await CatalogAsync(request, ct).ConfigureAwait(false);
            }

            if (request.Revision != Snapshot(instance).Revision)
                throw Refusal("This instance changed elsewhere. Reload it before saving.");
            switch (request.Action)
            {
                case EditorWire.Save:
                    await InstanceLaunchEditor.SaveAsync(registry, instance,
                        EditorWire.Decode<EditorSettings>(request.Input), ct).ConfigureAwait(false);
                    break;
                case EditorWire.Change:
                    var pins = EditorWire.Decode<EditorPins>(request.Input);
                    await InstanceVersionEditor.SaveAsync(registry, instance, pins.Version, pins.Loader,
                        pins.LoaderVersion, ct).ConfigureAwait(false);
                    break;
                case EditorWire.Copy:
                case EditorWire.Import:
                    var name = request.Options?.GetValueOrDefault("name") ?? "";
                    if (string.IsNullOrWhiteSpace(request.Input) ||
                        (request.Action == EditorWire.Copy && string.IsNullOrWhiteSpace(name)))
                        throw Refusal("Choose a world and a new folder name.");
                    if (request.Action == EditorWire.Copy)
                        await files.CopyAsync(instance, request.Input, name, ct).ConfigureAwait(false);
                    else
                        await files.ImportAsync(instance, request.Input, name, ct).ConfigureAwait(false);
                    return new();
                default:
                    throw Refusal("This editor action is unavailable.");
            }
            return Snapshot(await LoadAsync().ConfigureAwait(false));
        }
        catch (JsonException)
        {
            throw Refusal("The editor could not read these settings. Reload the instance and try again.");
        }
        finally
        {
            if (writing) _editorWrite.Release();
        }
    }

    private async Task<SurfaceExchangeResult> CatalogAsync(
        SurfaceExchangeRequest request, CancellationToken ct)
    {
        try
        {
            var query = EditorWire.Decode<EditorPins>(request.Input);
            var choices = await InstanceVersionEditor.ChoicesAsync(plugin.CreateVersionCatalog(),
                query.Version, query.Loader, request.Options?.GetValueOrDefault("versions") == "true", ct)
                .ConfigureAwait(false);
            return new(EditorWire.Encode(choices));
        }
        catch (JsonException)
        {
            throw Refusal("The editor could not read these version choices. Reload and try again.");
        }
    }

    private async Task<SurfaceExchangeResult> ExchangePacksAsync(
        SurfaceExchangeRequest request, IReadOnlyList<string> effects, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var exchange = packs ?? throw Refusal("Modpack sources are not available in this build.");
        var writing = effects.Contains(SurfaceFormEffects.Write);
        if (writing) await _packWrite.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            switch (request.Action)
            {
                case EditorWire.PackSources:
                    return new(EditorWire.Encode(exchange.Sources()));
                case EditorWire.PackSearch:
                    PackQuery query;
                    try
                    {
                        query = EditorWire.Decode<PackQuery>(request.Input);
                    }
                    catch (JsonException)
                    {
                        throw Refusal("The editor could not read this modpack search.");
                    }
                    return new(EditorWire.Encode(
                        await exchange.SearchAsync(query, ct).ConfigureAwait(false)));
                case EditorWire.PackAdd:
                    PackCreate create;
                    try
                    {
                        create = EditorWire.Decode<PackCreate>(request.Input);
                    }
                    catch (JsonException)
                    {
                        throw Refusal("The editor could not read this modpack request.");
                    }
                    var instanceId = await exchange.AddAsync(create, ct).ConfigureAwait(false);
                    return new(instanceId);
                default:
                    throw Refusal("This editor action is unavailable.");
            }
        }
        finally
        {
            if (writing) _packWrite.Release();
        }
    }

    private static SurfaceExchangeResult Snapshot(MinecraftInstance instance)
    {
        var data = EditorWire.Encode(new EditorSnapshot(InstanceLaunchEditor.Read(instance), InstanceVersionEditor.Read(instance)));
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(instance.Id + "\n" + data));
        return new(data, Revision: "v1:" + Convert.ToHexStringLower(hash));
    }
}
