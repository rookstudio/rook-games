using System.Globalization;
using System.Reflection;
using Re.Abi;
using Re.Contracts.Commands;
using Re.Eco.Minecraft.Instances;
using Re.Eco.Minecraft.Mods;
using Re.Accounts;
using Re.Module.Sdk;
using Re.Vocab.Core;
using ReLib.Meta.Abstractions;

namespace Re.Module.Minecraft;

/// <summary>The <c>status</c> overview command: no input, and its result is the whole overview.</summary>
[Payload(typeof(StatusView))]
[Command("re.product/minecraft.status", Summary = "Show an at-a-glance overview of your setup",
    Description =
        "Reads only local durable state: the selected account, the selected instance, how many "
        + "instances exist and whether the selected one is installed. It also names the next "
        + "command that moves the setup forward. Nothing here reaches the network.",
    Examples = new[] { "rl minecraft status" })]
internal sealed class StatusCommand(IStatusSource source)
    : ICommand<StatusInput, ProductCommandResult>
{
    /// <inheritdoc />
    public async Task<ProductCommandResult> HandleAsync(
        StatusInput input,
        IExecutionContext context,
        CancellationToken ct)
    {
        var view = await source.GatherAsync(ct).ConfigureAwait(false);
        return new FetchProductResult(true, Fields(view), view.Fetch(), view);
    }

    private static IReadOnlyList<ResultField> Fields(StatusView view)
    {
        var fields = new List<ResultField>
        {
            new("Launcher", view.Version),
            new("Account", view.Account ?? "none"),
            new("Instances", view.InstanceCount.ToString(CultureInfo.InvariantCulture)),
            new("Accounts", view.AccountCount.ToString(CultureInfo.InvariantCulture)),
            new("Data", view.DataDir),
        };
        if (view.Instance is { } instance)
        {
            fields.Add(new ResultField("Instance", instance.Name));
            fields.Add(new ResultField("Minecraft", instance.MinecraftVersion));
            if (instance.Loader is { } loader)
                fields.Add(new ResultField("Loader", loader));
            fields.Add(new ResultField("Java", instance.Java));
            fields.Add(new ResultField(
                "Mods",
                instance.Mods == 0
                    ? "none"
                    : instance.Mods.ToString(CultureInfo.InvariantCulture)));
        }
        fields.Add(new ResultField("Installed", view.Installed ? "yes" : "no"));
        fields.Add(new ResultField("Notice", view.Notice));
        fields.Add(new ResultField("Next", view.Next));
        return fields;
    }
}

/// <summary>Input for the status overview: it takes none.</summary>
public sealed record StatusInput();

/// <summary>The at-a-glance overview command, in the spirit of a system fetch tool: the launcher and
/// library on top, the selected instance a launch would run below, and the next command at the
/// bottom. The page's layout lives in the core's fetch renderer; this plugin only names facts and
/// the meaning each carries, so Minecraft's status reads like every other game's. Every field is
/// read from local durable state; nothing here reaches the network.</summary>
internal sealed class StatusProductPlugin(
    IAccountDirectory accounts,
    IAccountSessionBroker accountSessions,
    string dataDir) : IPlugin
{
    internal static readonly PluginId Id = new("re.product.status");
    private IStore? _store;

    public void Configure(IPluginBuilder builder)
    {
        builder.Export<IStatusSource>(_ =>
        {
            var store = _store ?? throw new InvalidOperationException(
                "The product status store is not active.");
            return new MinecraftStatusSource(
                accounts, accountSessions, new MinecraftInstanceRegistry(store), store, dataDir);
        });
        builder.AddCommandsFromAssembly(
            typeof(StatusProductPlugin).Assembly, typeof(IStatusSource));
    }

    public Task ActivateAsync(IActivationContext context, CancellationToken ct)
    {
        _store = context.Store;
        return Task.CompletedTask;
    }

    public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;
}

/// <summary>Gathers the status overview from local durable state.</summary>
internal interface IStatusSource
{
    Task<StatusView> GatherAsync(CancellationToken ct);
}

/// <summary>The selected instance a launch would run, as person-facing strings.</summary>
public sealed record StatusInstance(
    string Name,
    string MinecraftVersion,
    string? Loader,
    string Java,
    int Mods);

/// <summary>The overview as data, so the same facts serialize under <c>--json</c> and render as a
/// fetch page otherwise. A null means "none yet"; <see cref="Installed"/> is true only when the
/// selected instance carries an active install seal, and <see cref="Next"/> is always a runnable
/// command. The page itself is described here as facts — the terminal surface owns the layout, so
/// this module carries no renderer.</summary>
public sealed record StatusView(
    string Version,
    string DataDir,
    string? Account,
    StatusInstance? Instance,
    int InstanceCount,
    int AccountCount,
    bool Installed,
    string Next) : IFetchPresentable
{
    /// <summary>The required unofficial notice, carried by both JSON and the fetch page.</summary>
    public string Notice => MinecraftLicense.Notice;

    /// <inheritdoc />
    public FetchView Fetch()
    {
        var heading = Account is { } account && Instance is { } selected
            ? $"{account.Split(' ')[0]} @ {selected.Name}"
            : "Rook";
        var sections = new List<FetchSection>
        {
            new(
                "Rook",
                [
                    ProductPresentation.Fact(FetchIcon.Launcher, "Launcher", Version),
                    ProductPresentation.Fact(
                        FetchIcon.Account,
                        "Account",
                        Account ?? "none",
                        Account is null ? Emphasis.Muted : Emphasis.Neutral),
                    ProductPresentation.Fact(
                        FetchIcon.Instances, "Instances", InstanceCount.ToString()),
                    ProductPresentation.Fact(
                        FetchIcon.Accounts, "Accounts", AccountCount.ToString()),
                    ProductPresentation.Fact(FetchIcon.Data, "Data", DataDir),
                ]),
        };

        var facts = new List<FetchFact>();
        var title = "Instance";
        if (Instance is { } instance)
        {
            title = instance.Name;
            facts.Add(ProductPresentation.Fact(
                FetchIcon.Version, "Minecraft", instance.MinecraftVersion));
            if (instance.Loader is { } loader)
                facts.Add(ProductPresentation.Fact(FetchIcon.Loader, "Loader", loader));
            facts.Add(ProductPresentation.Fact(FetchIcon.Java, "Java", instance.Java));
            facts.Add(ProductPresentation.Fact(
                FetchIcon.Mods,
                "Mods",
                instance.Mods == 0 ? "none" : instance.Mods.ToString(),
                instance.Mods == 0 ? Emphasis.Muted : Emphasis.Neutral));
            facts.Add(ProductPresentation.Fact(
                FetchIcon.Installed,
                "Installed",
                Installed ? "yes" : "no",
                Installed ? Emphasis.Positive : Emphasis.Negative));
        }
        else
        {
            facts.Add(ProductPresentation.Fact(
                FetchIcon.Instance, "Instance", "none", Emphasis.Muted));
            facts.Add(ProductPresentation.Fact(
                FetchIcon.Installed, "Installed", "no", Emphasis.Muted));
        }

        sections.Add(new FetchSection(title, facts));
        sections.Add(new FetchSection(
            "Notice",
            [
                ProductPresentation.Fact(
                    FetchIcon.Warning, "Minecraft",
                    MinecraftLicense.Notice,
                    Emphasis.Warning),
            ]));

        return ProductPresentation.Fetch(
            heading, new FetchEmblem("Minecraft", "minecraft"), sections, Next);
    }
}

/// <summary>Reads the overview from the account repository, the instance registry, and — for the
/// selected instance's mod count — its durable mod desired-state. No network.</summary>
internal sealed class MinecraftStatusSource(
    IAccountDirectory accounts,
    IAccountSessionBroker accountSessions,
    MinecraftInstanceRegistry instances,
    IStore store,
    string dataDir) : IStatusSource
{
    public async Task<StatusView> GatherAsync(CancellationToken ct)
    {
        var setup = await MinecraftSetupReader.ReadAsync(
                accounts, accountSessions, instances, ct)
            .ConfigureAwait(false);
        var allAccounts = await accounts.ListAsync(ct).ConfigureAwait(false);

        return new StatusView(
            Version(),
            dataDir,
            setup.Account is null
                ? null
                : $"{setup.Account.Username} ({setup.Account.Provider})",
            setup.Selected is null
                ? null
                : await InstanceAsync(setup.Selected, ct).ConfigureAwait(false),
            setup.Instances.Count,
            allAccounts.Count,
            setup.Installed,
            setup.Next);
    }

    private async Task<StatusInstance> InstanceAsync(MinecraftInstance instance, CancellationToken ct)
    {
        var mods = await store
            .GetAsync<MinecraftModDesiredState>(
                new EntityRef(MinecraftModDesiredState.ComponentId, instance.Id), ct)
            .ConfigureAwait(false);
        return new StatusInstance(
            instance.DisplayName,
            instance.GameVersion,
            instance.Loader is { } loader ? $"{LoaderName(loader.Uid)} {loader.Version}" : null,
            Java(instance.Java),
            mods?.Requested.Count ?? 0);
    }

    // The human loader name for a pinned loader uid, so the overview names Forge as Forge rather
    // than mislabelling every loader "Fabric"; an unknown pin shows its raw uid honestly.
    private static string LoaderName(string uid) => uid switch
    {
        WellKnownUids.Fabric => "Fabric",
        WellKnownUids.Quilt => "Quilt",
        WellKnownUids.Forge => "Forge",
        WellKnownUids.NeoForge => "NeoForge",
        WellKnownUids.LiteLoader => "LiteLoader",
        _ => uid,
    };

    private static string Java(MinecraftJavaPolicy java) => java.Mode switch
    {
        MinecraftJavaMode.Managed => java.RequiredMajor is { } major
            ? $"Managed (Java {major})"
            : "Managed",
        MinecraftJavaMode.Explicit => "Explicit",
        MinecraftJavaMode.Discovered => "Discovered",
        _ => "Automatic",
    };

    private static string Version()
    {
        var version = typeof(StatusProductPlugin).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
            ?? typeof(StatusProductPlugin).Assembly.GetName().Version?.ToString()
            ?? "preview";
        var plus = version.IndexOf('+', StringComparison.Ordinal);
        return plus > 0 ? version[..plus] : version;
    }
}
