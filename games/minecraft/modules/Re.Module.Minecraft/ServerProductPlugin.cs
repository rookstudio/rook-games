using Re.Abi;
using Re.Eco.Minecraft.Instances;
using Re.Eco.Minecraft.Servers;
using Re.GameKit;
using Re.Kernel;
using Re.Module.Sdk;
using Re.Vocab.Core;

namespace Re.Module.Minecraft;

internal sealed class ServerProductPlugin(
    KernelWorkspace? workspace) : IPlugin
{
    internal static readonly PluginId Id = new("re.product.servers");
    private IStore? _store;

    public void Configure(IPluginBuilder builder)
    {
        builder.Export<IServerOperations>(_ => new ServerOperationsAdapter(Store(), workspace));
        builder.AddCommandsFromAssembly(
            typeof(ServerProductPlugin).Assembly, typeof(IServerOperations));
    }

    public Task ActivateAsync(IActivationContext context, CancellationToken ct)
    {
        _store = context.Store;
        return Task.CompletedTask;
    }

    public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;

    private IStore Store() => _store ?? throw new InvalidOperationException(
        "The Minecraft server-list store is not active.");
}

internal sealed class ServerOperationsAdapter(
    IStore store,
    KernelWorkspace? workspace) : IServerOperations
{
    private readonly MinecraftInstanceRegistry _instances = new(store);

    public async Task<ProductCommandResult> ExecuteAsync(
        string operation,
        object input,
        IExecutionContext context,
        CancellationToken ct)
    {
        try
        {
            return (operation, input) switch
            {
                ("server.list", ServerListInput value) => await ListAsync(value, ct),
                ("server.add", ServerAddInput value) => await AddAsync(value, ct),
                ("server.remove", ServerRemoveInput value) => await RemoveAsync(value, ct),
                _ => ProductCommandResult.Failure(
                    $"Server operation '{operation}' is not available in this build."),
            };
        }
        catch (MinecraftServerException exception)
        {
            return ProductCommandResult.Refusal(exception.Code, exception.Message);
        }
        catch (MinecraftInstanceNotFoundException exception)
        {
            return ProductCommandResult.Refusal(
                MinecraftServers.InstanceErrorCode, exception.Message);
        }
        catch (ServerNbtException exception)
        {
            return ProductCommandResult.Refusal(
                MinecraftServers.FileErrorCode, exception.Message);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return ProductCommandResult.Failure(exception.Message);
        }
    }

    private async Task<ProductCommandResult> ListAsync(
        ServerListInput input,
        CancellationToken ct)
    {
        var (instance, root) = await ResolveAsync(input.Instance, ct);
        var servers = MinecraftServers.List(root);
        if (servers.Count == 0)
        {
            return ProductCommandResult.Success($"Servers of {instance.Id}", "none")
                with
                {
                    Payload = new MinecraftServerListView(
                        instance.Id, DocumentName, []),
                };
        }

        var fields = servers.Select(server => new ResultField(
            server.Name,
            $"{server.Address}"
            + (server.Hidden ? "; hidden" : string.Empty)
            + (server.AcceptTextures ? "; textures accepted" : string.Empty)
            + (server.HasIcon ? "; icon" : string.Empty))).ToArray();
        var view = ProductPresentation.Table(
            $"Servers of {instance.Id}",
            ["Name", "Address", "Hidden", "Textures", "Icon"],
            servers.Select(server => new[]
            {
                ProductPresentation.Cell(server.Name),
                ProductPresentation.Cell(server.Address),
                Flag(server.Hidden),
                Flag(server.AcceptTextures),
                server.HasIcon
                    ? ProductPresentation.Cell("yes")
                    : ProductPresentation.Cell("—", Emphasis.Muted),
            }));
        return new RichProductResult(
            true,
            fields,
            view,
            new MinecraftServerListView(
                instance.Id,
                DocumentName,
                servers.Select(server => new MinecraftServerView(
                    server.Name,
                    server.Address,
                    server.Host,
                    server.Port,
                    server.Hidden,
                    server.AcceptTextures,
                    server.HasIcon)).ToArray()));
    }

    private async Task<ProductCommandResult> AddAsync(
        ServerAddInput input,
        CancellationToken ct)
    {
        var (instance, root) = await ResolveAsync(input.Instance, ct);
        var change = MinecraftServers.Add(
            root,
            input.Name,
            input.Address,
            input.Port,
            input.Hidden,
            input.AcceptTextures);
        var fields = new[]
        {
            new ResultField("Instance", instance.Id),
            new ResultField("Name", change.Server.Name),
            new ResultField("Address", change.Server.Address),
            new ResultField("Hidden", change.Server.Hidden ? "yes" : "no"),
            new ResultField("Textures", change.Server.AcceptTextures ? "accepted" : "prompt"),
            new ResultField("Servers", change.Count.ToString()),
        };
        return new RichProductResult(
            true,
            fields,
            ProductPresentation.Panel("Server added", fields),
            new MinecraftServerChangeView(
                instance.Id,
                DocumentName,
                change.Server.Name,
                change.Server.Address,
                change.Server.Hidden,
                change.Server.AcceptTextures,
                change.Count));
    }

    private async Task<ProductCommandResult> RemoveAsync(
        ServerRemoveInput input,
        CancellationToken ct)
    {
        var (instance, root) = await ResolveAsync(input.Instance, ct);
        var found = MinecraftServers.Find(root, input.Target);
        if (!input.Confirmed)
        {
            return ProductCommandResult.Refusal(
                MinecraftServers.ConfirmationErrorCode,
                $"Removing server '{found.Name}' ({found.Address}) is permanent; "
                + "re-run with --yes to proceed.");
        }

        var change = MinecraftServers.Remove(root, input.Target);
        var fields = new[]
        {
            new ResultField("Instance", instance.Id),
            new ResultField("Name", change.Server.Name),
            new ResultField("Address", change.Server.Address),
            new ResultField("Servers", change.Count.ToString()),
        };
        return new RichProductResult(
            true,
            fields,
            ProductPresentation.Panel("Server removed", fields),
            new MinecraftServerChangeView(
                instance.Id,
                DocumentName,
                change.Server.Name,
                change.Server.Address,
                change.Server.Hidden,
                change.Server.AcceptTextures,
                change.Count));
    }

    private async Task<(MinecraftInstance Instance, string Root)> ResolveAsync(
        string? requested,
        CancellationToken ct)
    {
        if (workspace is null)
        {
            throw new MinecraftServerException(
                MinecraftServers.InstanceErrorCode,
                "Server-list editing needs a kernel workspace.");
        }
        var instance = requested is null
            ? await _instances.SelectedAsync(ct).ConfigureAwait(false)
            : await _instances.GetAsync(requested, ct).ConfigureAwait(false);
        if (instance is null)
        {
            throw new MinecraftServerException(
                MinecraftServers.InstanceErrorCode,
                requested is null
                    ? "No Minecraft instance is selected. Use --instance INSTANCE or run instance use INSTANCE."
                    : $"Minecraft instance '{requested}' does not exist.");
        }
        return (instance, PathSafety.CombineWithin(workspace.World, instance.StorageRoot));
    }

    private const string DocumentName = MinecraftServers.FileName;

    private static PresentedValue Flag(bool value) => value
        ? ProductPresentation.Cell("yes", Emphasis.Positive)
        : ProductPresentation.Cell("no", Emphasis.Muted);
}
