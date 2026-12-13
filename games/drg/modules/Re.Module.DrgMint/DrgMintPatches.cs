using Re.Eco.Drg;

namespace Re.Module.DrgMint;

/// <summary>The Mint cooked-asset edit plan. The provider applies it only when the user installed
/// this separate module.</summary>
internal static class DrgMintPatches
{
    public static readonly IReadOnlyList<DrgAssetEdit> All =
    [
        new("FSD/Content/Game/BP_PlayerControllerBase",
            DrgAssetPatcher.PatchPlayerControllerBase, Required: true),
        new("FSD/Content/Game/BP_GameInstance", DrgAssetPatcher.ReplaceModdedChecks),
        new("FSD/Content/Game/SpaceRig/BP_PlayerController_SpaceRig",
            DrgAssetPatcher.ReplaceModdedChecks),
        new("FSD/Content/Game/StartMenu/Bp_StartMenu_PlayerController",
            DrgAssetPatcher.ReplaceModdedChecks),
        new("FSD/Content/UI/Menu_DeepDives/ITM_DeepDives_Join",
            DrgAssetPatcher.ReplaceModdedChecks),
        new("FSD/Content/UI/Menu_ServerList/_MENU_ServerList",
            DrgAssetPatcher.ReplaceModdedChecks),
        new("FSD/Content/UI/Menu_ServerList/WND_JoiningModded",
            DrgAssetPatcher.ReplaceModdedChecks),
        new("FSD/Content/UI/Menu_EscapeMenu/MENU_EscapeMenu",
            DrgAssetPatcher.HideModdingTabButton),
        new("FSD/Content/UI/Menu_EscapeMenu/Modding/MENU_Modding",
            DrgAssetPatcher.RedirectModdingTabItem),
        new("FSD/Content/UI/Menu_ServerList/ITM_ServerList_Entry",
            DrgAssetPatcher.PatchServerListEntry),
    ];
}
