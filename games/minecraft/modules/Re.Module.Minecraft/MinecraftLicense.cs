using Re.Accounts;
using Re.Eco.Minecraft.Instances;
using Re.Product;
using Re.Vocab.Core;

namespace Re.Module.Minecraft;

/// <summary>The one ownership policy Minecraft surfaces share. A Microsoft account stored by the
/// Microsoft provider is proof that Microsoft issued a Minecraft: Java Edition profile for it: the
/// provider only stores an account after the Minecraft Services profile request succeeds. An
/// offline account and an Ely.by account are identities, not proof of a Minecraft licence.</summary>
internal static class MinecraftLicense
{
    /// <summary>The notice Mojang's usage guidelines require an unofficial tool to carry.</summary>
    internal const string Notice =
        "NOT AN OFFICIAL MINECRAFT PRODUCT. NOT APPROVED BY OR ASSOCIATED WITH MOJANG OR MICROSOFT.";

    /// <summary>The account step that proves ownership.</summary>
    internal const string LoginCommand = "rl account login microsoft";

    /// <summary>The explicit account-free path: the official client in demo mode.</summary>
    internal const string DemoCommand = "rl minecraft play --demo";

    /// <summary>Whether this account proves a Minecraft: Java Edition licence. The Microsoft
    /// provider only creates an account after Microsoft returned the player's Minecraft profile,
    /// so a profile id (or the profile map it publishes) is the durable proof.</summary>
    internal static bool Owns(Account? account) =>
        account is { IsOffline: false }
        && string.Equals(account.Provider, AccountProviders.Microsoft, StringComparison.Ordinal)
        && (!string.IsNullOrWhiteSpace(account.ProfileId)
            || (account.Profiles?.ContainsKey("minecraft:java") ?? false));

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

    /// <summary>The refusal every download path returns when no licensed Microsoft account is
    /// selected. It names the login command and, when the path has a demo form, the demo command.</summary>
    internal static ProductCommandResult Refusal(bool allowDemo)
    {
        var error = new ProductError(
            "minecraft.license-required",
            "Minecraft game files can only be downloaded for a Microsoft account that owns "
            + "Minecraft: Java Edition. An offline account or an Ely.by login does not prove "
            + "ownership. Sign in with Microsoft and select that account for Minecraft.",
            LoginCommand);
        var fields = new List<ResultField>
        {
            new("Error code", error.Code),
            new("Refusal", error.Message),
            new("Next", LoginCommand),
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
            + "Edition signed in. Sign in with Microsoft and select that account, then launch "
            + "with --offline.",
            LoginCommand);
        return new ProductCommandResult(false,
        [
            new ResultField("Error code", error.Code),
            new ResultField("Refusal", error.Message),
            new ResultField("Next", LoginCommand),
        ])
        {
            Error = error,
        };
    }
}
