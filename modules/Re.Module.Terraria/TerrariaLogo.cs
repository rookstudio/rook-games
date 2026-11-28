using Re.Product;

namespace Re.Module.Terraria;

/// <summary>Terraria desktop icon (Terraria.png), sampled on the shared fetch canvas.</summary>
internal static class TerrariaLogo
{
    public static FetchArt Art { get; } = FetchArt.FromPixels(
    [
        "#0b4c1d", "#073213", "#0f6228", "#137432", "#18823b", "#1d9b4a",
        "#1a8f42", "#041d0b", "#1ea04c", "#1c9c49", "#383b24", "#6b4d37",
        "#5e4330", "#986e51", "#251b13", "#866045", "#a4795c",
    ],
    [
        "..............ABC...............",
        "..........BCAACDEDAB............",
        ".........BCDEEEFGGGE............",
        ".........HDEEGGFIJGGA...........",
        ".........BCEGGIIIIIGGA..........",
        "........HADDGJIIIIIFFGA.........",
        "........ACDDGIIIIIIIGDA.........",
        ".........ADEGFIIIIFJGDB.........",
        "........ACDDEFGIGJFFDEB.........",
        "........ACCDEEGEGFEEDEB.........",
        "........BACCEDEEGGEGEA..........",
        ".........BAACEEGDEDGCB..........",
        "..........HACCAAKABA............",
        "...........B.AKKL...............",
        "..............MLN...............",
        ".............OMPQ...............",
        "..........B..KMPQ...............",
        "........ACDA.OMPQ...............",
        "........DIIH..MPQ...............",
        ".......BEIEM..MPQ...............",
        "........ADAMPMPPQ...H...........",
        "........HB..KPPPQ..BCDC.........",
        ".............OMNQ..HGIG.........",
        "..............LPQ..KDIGA........",
        "..............MQQMPMADA.........",
        "..............MPQNK..BH.........",
        "..............LPQO..............",
        "..............LNN...............",
        ".............MLNQM..............",
        "............OLLNQQO.............",
        "...........KMPLNQNQLK...........",
        "..........OOMKOKLOMKK...........",
    ]);
}
