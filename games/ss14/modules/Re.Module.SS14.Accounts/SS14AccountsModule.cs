using System.Net.Http;
using Re.Accounts.SS14;
using Re.Module.Sdk;

[assembly: LauncherModuleContract(ModuleContract.Version)]

namespace Re.Module.Accounts.SS14;

/// <summary>Host-trusted space station 14 account provider component carried by the single
/// SS14 game package. Its absence leaves the shared account directory and other providers
/// intact; it only removes official SS14 sign-in and the SS14 session capability
/// advertisement.</summary>
public sealed class SS14AccountsModule : ILauncherModule
{
    /// <inheritdoc />
    public string Id => "accounts.ss14";

    /// <inheritdoc />
    public IReadOnlyList<ModuleCommandGroup> Groups => [];

    /// <inheritdoc />
    public void Configure(IModuleConfiguration builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        var services = builder.Services;
        var http = services.Require<HttpClient>();
        var options = services.Require<ModuleOptions>();
        var authUrl = options.Setting("RL_SS14_AUTH_URL");
        var auth = new SS14AuthClient(http, new SS14AuthOptions
        {
            Url = authUrl ?? "https://auth.spacestation14.com/",
            FallbackUrl = options.Setting("RL_SS14_AUTH_FALLBACK_URL")
                ?? (authUrl is null ? "https://auth.fallback.spacestation14.com/" : null),
        });
        builder.AddAccountProvider(new SS14AccountProvider(auth));
    }
}
