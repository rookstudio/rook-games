using System.Diagnostics;
using Re.Abi;
using Re.Accounts;
using Re.Application.Launching;
using Re.Eco.SS14;
using Re.GameKit;
using Re.Module.Sdk;
using Re.Platform;
using Re.Platform.Local;
using Re.Product;
using Re.Product.Sharing;

[assembly: LauncherModuleContract(ModuleContract.Version)]

namespace Re.Module.SS14;

/// <summary>Space Station 14's product module: hub and direct server play, native SS14 auth,
/// Robust engine/content resolution, redial and content bundles. The launcher core never names the
/// game; this module is discovered from the modules directory.</summary>
public sealed class SS14Module : ILauncherModule
{
    public string Id => "ss14";

    public IReadOnlyList<ModuleCommandGroup> Groups =>
    [
        new("ss14", "Servers, accounts, engines, content, redial and bundles", 22),
    ];

    public void Register(IModuleBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        var services = builder.Services;
        var paths = services.Require<ProductPaths>();
        var options = services.Require<ModuleOptions>();
        var http = services.Require<HttpClient>();
        var launch = services.Find<LaunchWorkflow>();
        var time = services.Find<TimeProvider>() ?? TimeProvider.System;
        var processes = services.Find<IProcessQuery>();

        var root = options.Setting("RL_SS14_ROOT") is { } configured
            ? Path.GetFullPath(configured)
            : Path.Combine(paths.Data, "ss14");
        Directory.CreateDirectory(root);
        var cache = Path.Combine(root, "cache");
        Directory.CreateDirectory(cache);

        var publicKey = SS14Signatures.ReadPublicKey(options.Setting("RL_SS14_PUBLIC_KEY"));
        var authUrl = options.Setting("RL_SS14_AUTH_URL");
        var auth = new SS14AuthClient(http, new SS14AuthOptions
        {
            Url = authUrl ?? "https://auth.spacestation14.com/",
            FallbackUrl = options.Setting("RL_SS14_AUTH_FALLBACK_URL")
                ?? (authUrl is null ? "https://auth.fallback.spacestation14.com/" : null),
        });
        var hubOptions = new SS14HubOptions
        {
            ExtraHubUrls = options.Setting("RL_SS14_HUB"),
            DisableOfficialHub = IsTrue(options.Setting("RL_SS14_NO_DEFAULT_HUBS")),
            CacheDirectory = cache,
        };
        var hubs = new SS14HubClient(http, hubOptions, time);
        var resolver = new SS14ServerResolver(http, hubs);
        // A configured fork or mirror is the only source: an unreachable configured URL must
        // refuse, never fall through to the official CDN's manifest or its mirror.
        var buildsUrl = options.Setting("RL_SS14_BUILDS_URL");
        var modulesUrl = options.Setting("RL_SS14_MODULES_URL");
        var engines = new SS14EngineCatalog(http, new SS14EngineOptions
        {
            Root = root,
            PublicKey = publicKey,
            Rid = options.Setting("RL_SS14_RID"),
            ManifestUrl = buildsUrl ?? SS14EngineOptions.OfficialManifestUrl,
            ManifestFallbackUrl = buildsUrl is null
                ? SS14EngineOptions.OfficialManifestFallbackUrl
                : null,
            ModulesUrl = modulesUrl ?? SS14EngineOptions.OfficialModulesUrl,
            ModulesFallbackUrl = modulesUrl is null
                ? SS14EngineOptions.OfficialModulesFallbackUrl
                : null,
        }, time);
        var content = new SS14ContentStore(http, new SS14ContentOptions
        {
            Root = root,
            RunningProbe = IsProcessAlive,
        });
        var client = new SS14ClientHost(new SS14ClientOptions
        {
            Root = root,
            LoaderPath = options.Setting("RL_SS14_LOADER"),
            Rid = options.Setting("RL_SS14_RID"),
            PublicKeyPem = publicKey,
        });
        var accountProvider = new SS14AccountProvider(auth);
        var accounts = new SS14Accounts(
            services.Find<IAccountDirectory>(),
            services.Find<IAccountSessionBroker>(),
            auth,
            services.Find<IAccountRegistrar>(),
            accountProvider);
        var state = new SS14State(services.Require<IStore>(), root);
        var netplay = services.Find<NetplayGameRegistry>();
        if (netplay is not null)
        {
            var registered = netplay.Find(SS14NetplayGame.Id);
            if (registered is null)
            {
                var netplayRegistration = netplay.RegisterWithOwner(new SS14NetplayGame(
                    connect => SS14Redial.SpawnPlay(
                        Environment.ProcessPath ?? "rl", connect, "netplay")));
                builder.Attach(SS14ProductPlugin.Id, netplayRegistration);
            }
            else if (!string.Equals(
                         registered.GetType().FullName,
                         typeof(SS14NetplayGame).FullName,
                         StringComparison.Ordinal))
            {
                // Conformance re-runs Register against the live services; a staged module also
                // observes the installed adapter as a same-named type from its own load context.
                throw new InvalidOperationException(
                    $"A different netplay adapter already claims game '{SS14NetplayGame.Id}'.");
            }
        }

        var game = new SS14Game(
            root,
            state,
            hubs,
            resolver,
            engines,
            content,
            accounts.Available ? accounts : null,
            auth,
            client,
            () => processes is not null
                && ProcessProbe.IsRunning(processes, ["Robust.Client"]));

        builder.AddGame(new SS14GameStatus(game), SS14ProductPlugin.Id);
        builder.AddPlugin(SS14Kinds.PluginId, new SS14Plugin(game));
        builder.AddPlugin(
            SS14ProductPlugin.Id,
            new SS14ProductPlugin(
                game,
                launch,
                options.MachineReadable,
                options.GameProgress,
                services.Find<IGameLaunchGate>()));
        builder.AddAccountProvider(accountProvider);
        builder.AddShareGame(new SS14ShareGame(state));
        if (services.Find<ServerBrowserRegistry>() is { } browsers)
        {
            var browser = browsers.AddWithOwner(new SS14ServerBrowser(game));
            builder.Attach(SS14ProductPlugin.Id, browser);
        }
        builder.AddDoctorProbe(new SS14DoctorProbe(game));
        builder.AddDaemonHandler(
            "ss14.install",
            (request, ct) => SS14Daemon.InstallAsync(game, request, ct));
    }

    private static bool IsTrue(string? value) =>
        value is not null
        && (value.Equals("1", StringComparison.Ordinal)
            || value.Equals("true", StringComparison.OrdinalIgnoreCase)
            || value.Equals("yes", StringComparison.OrdinalIgnoreCase));

    private static bool IsProcessAlive(int pid, string? mainModule)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            if (process.HasExited)
                return false;
            if (string.IsNullOrWhiteSpace(mainModule))
                return true;
            try
            {
                return string.Equals(
                    process.MainModule?.FileName,
                    mainModule,
                    StringComparison.Ordinal);
            }
            catch (Exception exception) when (
                exception is InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                return true;
            }
        }
        catch (Exception exception) when (
            exception is ArgumentException or InvalidOperationException
            or System.ComponentModel.Win32Exception)
        {
            return false;
        }
    }
}
