using Re.Product;

namespace Re.Module.Minecraft;

/// <summary>Java Edition window icon (icons/icon_32x32.png), sampled on the shared fetch canvas.</summary>
internal static class MinecraftLogo
{
    public static FetchArt Art { get; } = FetchArt.FromPixels(
    [
        "#5faa40", "#437f2a", "#91e267", "#76c553", "#96e66b", "#9cea70",
        "#a3ec77", "#88dd5e", "#a9ee7e", "#266115", "#1a450d", "#6f4931",
        "#593f2b", "#29150b", "#997358", "#80563a", "#2d180c", "#8e6143",
        "#341b0e", "#282115", "#3a1f10", "#0f0906",
    ],
    [
        "...............AA...............",
        ".............BCCCCB.............",
        "............DEECCFED............",
        "..........DECFGCCECHED..........",
        "........AIFCHFIGFFGIGFIA........",
        "......BEIICHHHFFFFGIECIIEB......",
        ".....DCFFECEIGFCCFGIECEFFCD.....",
        "...DGCHHCFFGIGECCIIIECEGIFCGD...",
        "..DIIFHHHCEGIGFFGIGFCCEGIGFICB..",
        "..DHDFCHHCIIIFCECHHFIIFECCCAJK..",
        "..BDAAHCEGIIFCCECHHFIIFEHAJJJK..",
        "..BALADHFGIIFGIGGIGFIIGDJJJKJJ..",
        "..MBLLADHHIIFGIHHIGFIEBJJJKNJK..",
        "..MLOPAADDDDFCHHHHCEAJJJJJKQKK..",
        "..LPOOBBBAAAAHCGGCAJJJKJJKQQKN..",
        "..PRROLMBAAAADDEHBJJJKKJKNQSNN..",
        "..LRPPPLLAADAAAAJJKKJKTJKNSUNN..",
        "..LPLPROPAAPBLAAJKNKTNNKQQSNNN..",
        "..RRLLPOOPALLLADJKTTNNUNNUQNNN..",
        "..ROLLLPOLLLLPAAKTTTSUUNSUSSQN..",
        "..LOPLLPRPLPRRAANTTSUUUQSSSUSQ..",
        "..LPRPLLPPRORRLBQSQSQSUTTQSSUQ..",
        "..MPRPLLLORORPLLUSNNNQQTTUSQUS..",
        "..MLPPLRPOORPLLLSQNNNNNTUUSNUS..",
        "...MPROROOOPRPLLQQNNNQUUUUQNQ...",
        ".....POOORRORRPLSUQNNUUSSUN.....",
        "......MRPPRORRPPUUSQNUSQQV......",
        "........MPPRRPRPUSUSTSQN........",
        "..........LRPLRRQSSTTN..........",
        "............LLRONNQT............",
        ".............URONNV.............",
        "...............LV...............",
    ]);
}
