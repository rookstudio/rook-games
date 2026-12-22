using Re.Eco.Drg;

namespace Re.Module.DrgMint;

/// <summary>The Mint cooked-asset edit plan. The provider applies it only when the user installed
/// this separate module.</summary>
internal static class DrgMintPatches
{
    /// <summary>The stable edit id for spawning the mod initializer from the player controller.</summary>
    public const string PatchPlayerControllerBase = "PatchPlayerControllerBase";

    /// <summary>The stable edit id replacing modded-server checks with a constant false.</summary>
    public const string ReplaceModdedChecks = "ReplaceModdedChecks";

    /// <summary>The stable edit id removing the modding tab button.</summary>
    public const string HideModdingTabButton = "HideModdingTabButton";

    /// <summary>The stable edit id redirecting the modding tab item.</summary>
    public const string RedirectModdingTabItem = "RedirectModdingTabItem";

    /// <summary>The stable edit id patching the server-list entry.</summary>
    public const string PatchServerListEntry = "PatchServerListEntry";

    public static readonly IReadOnlyList<DrgAssetEdit> All =
    [
        new("FSD/Content/Game/BP_PlayerControllerBase",
            PatchPlayerControllerBase, Required: true),
        new("FSD/Content/Game/BP_GameInstance",
            ReplaceModdedChecks),
        new("FSD/Content/Game/SpaceRig/BP_PlayerController_SpaceRig",
            ReplaceModdedChecks),
        new("FSD/Content/Game/StartMenu/Bp_StartMenu_PlayerController",
            ReplaceModdedChecks),
        new("FSD/Content/UI/Menu_DeepDives/ITM_DeepDives_Join",
            ReplaceModdedChecks),
        new("FSD/Content/UI/Menu_ServerList/_MENU_ServerList",
            ReplaceModdedChecks),
        new("FSD/Content/UI/Menu_ServerList/WND_JoiningModded",
            ReplaceModdedChecks),
        new("FSD/Content/UI/Menu_EscapeMenu/MENU_EscapeMenu",
            HideModdingTabButton),
        new("FSD/Content/UI/Menu_EscapeMenu/Modding/MENU_Modding",
            RedirectModdingTabItem),
        new("FSD/Content/UI/Menu_ServerList/ITM_ServerList_Entry",
            PatchServerListEntry),
    ];
}
