using Re.Accounts;
using Re.Eco.Minecraft;

namespace Re.Module.Minecraft;

/// <summary>How Minecraft projects a launcher account into a launch identity. An offline identity
/// prefers the UUID stored for this consumer in <see cref="Account.Profiles"/>; a legacy account
/// that predates that storage falls back to the name-derived UUID the game has always used, so an
/// existing world keeps its player profile.</summary>
internal static class MinecraftOfflineIdentity
{
    /// <summary>The consumer whose profile UUID and account selection Minecraft owns.</summary>
    internal const string ConsumerId = "minecraft";

    /// <summary>The UUID stored for this consumer, or null when the account has none.</summary>
    internal static string? StoredUuid(Account account) =>
        account.Profiles is { } profiles
        && profiles.TryGetValue(ConsumerId, out var uuid)
        && !string.IsNullOrWhiteSpace(uuid)
            ? uuid
            : null;

    /// <summary>The launch identity string: <c>offline|name|uuid</c> when a UUID is stored, or the
    /// bare name that makes the launcher derive the legacy name-based UUID.</summary>
    internal static string LaunchIdentity(Account account) =>
        MinecraftLaunch.OfflineIdentity(account.Username, StoredUuid(account));
}
