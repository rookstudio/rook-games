using Re.Abi;
using Re.Application.Launching;
using Re.Application.Operations;
using Re.Eco.Hytale;
using Re.Module.Sdk;
using Re.Platform;
using Re.Platform.Local;
using Re.Product;

[assembly: LauncherModuleContract(ModuleContract.Version)]

namespace Re.Module.HytaleOffline;

/// <summary>The unofficial Hytale local-test module. It is deliberately separate from the
/// official Hytale module: it exists to exercise the client without an account, patches the
/// client's authentication hosts, and is not part of the official registry.</summary>
public sealed class HytaleOfflineModule : ILauncherModule
{
    public string Id => "hytale-offline";

    public IReadOnlyList<ModuleCommandGroup> Groups =>
    [
        new(
            "hytale-offline",
            "Unofficial local-auth Hytale launch for client testing",
            40),
    ];

    public void Register(IModuleBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        var services = builder.Services;
        var paths = services.Require<ProductPaths>();
        var options = services.Require<ModuleOptions>();
        var store = services.Require<IStore>();
        var javaProbe = services.Require<IJavaRuntimeProbe>();
        var processes = services.Find<IProcessQuery>();
        var workflow = services.Find<LaunchWorkflow>();

        var discovery = new HytaleDiscovery(new HytaleDiscoveryOptions(
            Root: options.Setting("RL_HYTALE_ROOT"),
            GameDirectory: options.Setting("RL_HYTALE_GAME_DIR"),
            UserDataDirectory: options.Setting("RL_HYTALE_USER_DATA"),
            JavaExecutable: options.Setting("RL_HYTALE_JAVA")));
        var state = new HytaleState(store, Path.Combine(paths.Data, "hytale"));
        var game = new HytaleGame(state, discovery, javaProbe, processes: processes);
        var data = options.Setting("RL_HYTALE_OFFLINE_DATA")
            ?? Path.Combine(paths.Data, "hytale-offline");
        var portSetting = options.Setting("RL_HYTALE_OFFLINE_PORT");
        var port = HytaleClientPatch.DefaultPort;
        if (!string.IsNullOrWhiteSpace(portSetting))
        {
            if (!int.TryParse(
                    portSetting,
                    System.Globalization.NumberStyles.Integer,
                    System.Globalization.CultureInfo.InvariantCulture,
                    out port)
                || port is < 1024 or > 65535)
            {
                throw new HytaleOfflineException(
                    $"RL_HYTALE_OFFLINE_PORT must be an integer from 1024 through 65535; "
                    + $"'{portSetting}' is not.");
            }
        }
        var certificates = new HytaleOfflineCertificates(data);
        var trust = new HytaleOfflineNativeTrust(certificates);
        var tokens = new HytaleOfflineTokens(port, Path.Combine(data, "token-key.json"));
        var node = new HytaleOfflineNode(tokens, certificates, data);
        var launch = new HytaleOfflineLaunch(
            game,
            tokens,
            certificates,
            agentPath: options.Setting("RL_HYTALE_OFFLINE_AGENT"),
            node: node);
        builder.AddPlugin(
            HytaleOfflinePlugin.Id,
            new HytaleOfflinePlugin(
                game,
                launch,
                workflow,
                certificates,
                node,
                services.Find<DaemonGateway>(),
                trust));
    }
}
