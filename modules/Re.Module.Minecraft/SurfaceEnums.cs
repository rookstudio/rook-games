namespace Re.Cli.Commands.Product;

/// <summary>The mod loader a surface accepts for <c>--loader</c>: a closed, rarely-changing set of
/// loader families. Declaring it as an enum gives the option Tab-completion and a single validation
/// point for free — the token is the member name lowercased (<c>fabric</c>, <c>neoforge</c>), and
/// the binder parses it back case-insensitively. The plugin adapter maps a member to the domain
/// loader; this type carries only the surface vocabulary.</summary>
public enum LoaderKind
{
    /// <summary>The Fabric loader.</summary>
    Fabric,

    /// <summary>The Quilt loader.</summary>
    Quilt,

    /// <summary>The Forge loader.</summary>
    Forge,

    /// <summary>The NeoForge loader.</summary>
    NeoForge,

    /// <summary>The LiteLoader loader.</summary>
    LiteLoader,
}

/// <summary>The archive format <c>pack export</c> writes, for <c>--format</c>: a closed set the
/// Minecraft pack planner understands. As an enum it Tab-completes and validates in one place; the
/// token is the member name lowercased (<c>mrpack</c>, <c>prism</c>, <c>curseforge</c>).</summary>
public enum PackExportFormat
{
    /// <summary>The Modrinth <c>.mrpack</c> format — the default, most portable.</summary>
    Mrpack,

    /// <summary>The Prism Launcher instance-bundle format.</summary>
    Prism,

    /// <summary>The CurseForge modpack format.</summary>
    CurseForge,
}
