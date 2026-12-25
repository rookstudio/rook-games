using Re.Accounts;
using Re.Eco.Minecraft;
using Re.Eco.Minecraft.Instances;
using Re.Product;
using Re.Vocab.Core;

namespace Re.Module.Minecraft;

/// <summary>The one ownership policy Minecraft surfaces share. Ownership is a capability the selected
/// provider advertises, not a provider id: a provider that issues the official Minecraft: Java
/// Edition session capability proves the account holds a licence. An offline account and a
/// session-only provider are identities, not proof of a Minecraft licence.</summary>
internal static class MinecraftLicense
{
    /// <summary>The notice Mojang's usage guidelines require an unofficial tool to carry.</summary>
    internal const string Notice =
        "NOT AN OFFICIAL MINECRAFT PRODUCT. NOT APPROVED BY OR ASSOCIATED WITH MOJANG OR MICROSOFT.";

    internal const string MissingAccount = "No online Minecraft account is selected.";
    internal const string CapabilityLoginCommand = "rl account login-capability " + DownloadCapability;
    private const string OwnershipLoginCommand =
        "rl account login-capability " + MinecraftLaunch.JavaSessionCapability;

    /// <summary>The explicit account-free path: the official client in demo mode.</summary>
    internal const string DemoCommand = "rl minecraft play --demo";

    /// <summary>Whether this account proves a Minecraft: Java Edition licence. The check is
    /// provider-neutral: the selected provider must advertise the official Java session capability
    /// and the account must not be an offline identity.</summary>
    internal static bool Owns(IAccountSessionBroker? accountSessions, Account? account) =>
        account is { IsOffline: false }
        && accountSessions is not null
        && accountSessions.Supports(account, MinecraftLaunch.JavaSessionCapability);

    internal const string DownloadCapability = "minecraft:client-download";

    // Client distribution is independent of Java ownership and offline play.
    internal static bool CanDownload(IAccountSessionBroker? sessions, Account? account) =>
        Owns(sessions, account) || account is { IsOffline: false } && sessions is not null
            && sessions.Supports(account, MinecraftLaunch.SessionCapability)
            && sessions.Supports(account, DownloadCapability);

    /// <summary>The account an instance install or launch would use: its own binding first, then
    /// the Minecraft consumer selection, then the launcher-wide selection.</summary>
    internal static async Task<Account?> AccountForAsync(
        IAccountDirectory accounts,
        MinecraftInstance? instance,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(accounts);
        if (instance?.SelectedAccountId is { } boundId
            && await accounts.GetAsync(boundId, ct).ConfigureAwait(false) is { } bound)
        {
            return bound;
        }
        return await accounts.GetSelectedAsync("minecraft", ct).ConfigureAwait(false)
            ?? await accounts.GetSelectedAsync("default", ct).ConfigureAwait(false);
    }

    /// <summary>A session by itself does not authorize an install.</summary>
    internal static ProductCommandResult Refusal(bool allowDemo)
    {
        var error = new ProductError(
            "minecraft.license-required",
            "To download Minecraft game files, select an online account with client download "
            + "support or proof of Java Edition ownership.",
            CapabilityLoginCommand);
        var fields = new List<ResultField>
        {
            new("Error code", error.Code),
            new("Refusal", error.Message),
            new("Next", CapabilityLoginCommand),
        };
        if (allowDemo)
            fields.Add(new ResultField("Or", DemoCommand));
        return new ProductCommandResult(false, fields) { Error = error };
    }

    /// <summary>The refusal an offline launch returns unless the resolved account proves a
    /// Microsoft licence; an offline account is not a substitute for that proof.</summary>
    internal static ProductCommandResult OfflineRefusal()
    {
        var error = new ProductError(
            "minecraft.license-required",
            "Offline play is available only after a Microsoft account that owns Minecraft: Java "
            + "Edition signed in. Sign in with an account that proves that ownership and select "
            + "it, then launch with --offline.",
            OwnershipLoginCommand);
        return new ProductCommandResult(false,
        [
            new ResultField("Error code", error.Code),
            new ResultField("Refusal", error.Message),
            new ResultField("Next", OwnershipLoginCommand),
        ])
        {
            Error = error,
        };
    }
}
