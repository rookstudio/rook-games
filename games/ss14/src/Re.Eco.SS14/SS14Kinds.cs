namespace Re.Eco.SS14;

/// <summary>Stable ecosystem and subject identities shared by the plugin, the router and the
/// command surface.</summary>
public static class SS14Kinds
{
    /// <summary>The ecosystem plugin id.</summary>
    public static readonly Re.Abi.PluginId PluginId = new("eco.ss14");

    /// <summary>The server-session subject kind.</summary>
    public const string Server = "eco:ss14/server";

    /// <summary>The content-bundle subject kind.</summary>
    public const string Bundle = "eco:ss14/bundle";

    /// <summary>The prefix a bundle subject id carries before its absolute path.</summary>
    public const string BundlePrefix = "bundle:";
}
