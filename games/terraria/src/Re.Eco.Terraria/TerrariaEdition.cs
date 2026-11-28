namespace Re.Eco.Terraria;

/// <summary>The two Steam apps this game understands. Both are required for the full modded
/// experience: tModLoader is a separate app that reads the vanilla Terraria installation.</summary>
public enum TerrariaEdition
{
    /// <summary>The unmodded game, Steam app 105600.</summary>
    Vanilla,

    /// <summary>tModLoader, Steam app 1281930, including the Workshop content it consumes.</summary>
    TModLoader,
}

/// <summary>Stable Steam identities. They are data, not a launch path: every launch goes through
/// the Steam client, which is the only supported distribution.</summary>
public static class TerrariaSteam
{
    /// <summary>The vanilla Terraria app id.</summary>
    public const uint VanillaAppId = 105600;

    /// <summary>The tModLoader app id, whose Workshop content lives under the same number.</summary>
    public const uint TModLoaderAppId = 1281930;

    /// <summary>The app id for an edition.</summary>
    public static uint AppId(TerrariaEdition edition) =>
        edition == TerrariaEdition.Vanilla ? VanillaAppId : TModLoaderAppId;

    /// <summary>The display name for an edition.</summary>
    public static string DisplayName(TerrariaEdition edition) =>
        edition == TerrariaEdition.Vanilla ? "Terraria" : "tModLoader";
}
