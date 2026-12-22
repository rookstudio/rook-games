using System.Net.Http;
using Re.Accounts.Hytale;
using Re.Module.Sdk;

[assembly: LauncherModuleContract(ModuleContract.Version)]

namespace Re.Module.Accounts.Hytale;

/// <summary>Host-trusted Hytale account provider component carried by the single Hytale game
/// package. Its absence leaves local Hytale play and mirrors intact; it only removes official
/// Hytale sign-in and the Hytale game-session capability advertisement.</summary>
public sealed class HytaleAccountsModule : ILauncherModule
{
    /// <inheritdoc />
    public string Id => "accounts.hytale";

    /// <inheritdoc />
    public IReadOnlyList<ModuleCommandGroup> Groups => [];

    /// <inheritdoc />
    public void Configure(IModuleConfiguration builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        var http = builder.Services.Require<HttpClient>();
        builder.AddAccountProvider(new HytaleAccountProvider(http));
    }
}
