using System.Collections.Generic;
using Rook.Desktop.Sdk;

namespace Rook.Desktop.App.Composition;

/// <summary>Trusted official game companions supplied by the sibling game repository. This file
/// is compiled into the shell only when the same targets file also adds the companion project.</summary>
public static partial class BundledDesktopSurfaces
{
    static partial void RegisterGames(List<IDesktopSurface> surfaces)
    {
        surfaces.Add(new Re.Module.Minecraft.Desktop.MinecraftDesktop());
    }
}
