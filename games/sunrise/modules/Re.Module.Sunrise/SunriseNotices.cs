using Re.Eco.Sunrise;

namespace Re.Module.Sunrise;

/// <summary>The notices the Sunrise module carries. Sunrise's licence forbids using its logo and
/// requires an unofficial mark for a third-party launcher, so every user-facing summary says what
/// this integration is and is not.</summary>
internal static class SunriseNotices
{
    /// <summary>The unofficial mark shown beside every Sunrise status and README.</summary>
    internal const string Unofficial =
        "UNOFFICIAL: Rook is not affiliated with or endorsed by the Sunrise project. "
        + "Sunrise is a separate product and is not bundled with Rook.";

    /// <summary>The account step that proves a Minecraft: Java Edition licence for Sunrise.</summary>
    internal const string LicenseCommand = SunrisePlugin.LicenseCommand;
}
