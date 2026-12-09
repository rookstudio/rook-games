using Re.Abi;
using Re.Contracts.Commands;
using Re.Product;

namespace Re.Module.Hytale;

/// <summary>Installs a launcher-owned Java 25 runtime for Hytale.</summary>
[Command("re.product/hytale.java.install", Summary = "Install Hytale's Java 25 runtime",
    PayloadType = "HytaleRuntimeView",
    Execution = CommandExecution.LongRunning,
    Description =
        "Downloads Eclipse Temurin 25 for this platform from Adoptium, verifies its SHA-256, "
        + "extracts it into the launcher-owned Hytale runtime folder and records the launcher on "
        + "the selected or named instance. An existing compatible runtime is reused. The download "
        + "needs --allow-download.",
    Examples = new[]
    {
        "rl hytale java install --allow-download",
        "rl hytale java install --instance play --allow-download",
    })]
public sealed class HytaleJavaInstallCommand(IHytaleRuntimeOperations service)
    : ProductCommand<IHytaleRuntimeOperations, HytaleJavaInstallInput>(
        service, "hytale.java.install");

/// <summary>Input for the managed Java runtime install.</summary>
public sealed record HytaleJavaInstallInput(
    [property: Option("--instance", help:
        "The instance id or name that receives the runtime; defaults to the selected instance."),
        Completer(typeof(HytaleInstanceCompleter))]
    string? Instance = null,
    [property: Flag("--allow-download", help:
        "Allow downloading Eclipse Temurin 25 from Adoptium.",
        Effect = ParamEffect.Network)]
    bool AllowDownload = false);

/// <summary>Exports one instance or its mods as a portable package.</summary>
[Command("re.product/hytale.instance.export", Summary = "Export a Hytale instance package",
    PayloadType = "HytalePackageExportView",
    Execution = CommandExecution.LongRunning,
    Description =
        "Writes a package outside the instance's game and user-data folders. A build holds the "
        + "game tree, saves, mods and a mod list; game holds the game tree; modpack holds only "
        + "mods. A JSON export writes the manifest template without file bytes and is valid for "
        + "build or game only. The export needs --allow-write.",
    Examples = new[]
    {
        "rl hytale instance export play --to ~/backups/hytale --mode build --format zip "
            + "--allow-write",
        "rl hytale instance export play --to ~/hytale-build.json --mode game --format json "
            + "--allow-write",
    })]
public sealed class HytaleInstanceExportCommand(IHytaleRuntimeOperations service)
    : ProductCommand<IHytaleRuntimeOperations, HytaleInstanceExportInput>(
        service, "hytale.instance.export");

/// <summary>Input for exporting one instance package.</summary>
public sealed record HytaleInstanceExportInput(
    [property: Argument("instance", help: "The instance id or name."),
        Completer(typeof(HytaleInstanceCompleter))]
    string Instance,
    [property: Option("--to", required: true, help:
        "The destination file, or a folder that receives a named package.",
        Control = ParamControl.File)]
    string To,
    [property: Option("--mode", help: "build (game, saves, mods), game (game only) or modpack.")]
    string Mode = "build",
    [property: Option("--format", help: "zip for a full package or json for a template.")]
    string Format = "zip",
    [property: Flag("--allow-write", help: "Allow writing the package file.",
        Effect = ParamEffect.Write)]
    bool AllowWrite = false);

/// <summary>Imports a package into a launcher-owned instance or an existing instance's mods.</summary>
[Command("re.product/hytale.instance.import", Summary = "Import a Hytale instance package",
    PayloadType = "HytalePackageImportView",
    Execution = CommandExecution.LongRunning,
    Description =
        "Imports a ZIP package, a JSON template or a .pwr client package. A build or game package "
        + "creates a launcher-owned instance; a modpack adds its mods to the instance named with "
        + "--instance. Existing instances and mod files are never overwritten. The import needs "
        + "--allow-write.",
    Examples = new[]
    {
        "rl hytale instance import ~/backups/hytale.zip --allow-write",
        "rl hytale instance import ~/hytale-modpack.zip --instance play --allow-write",
        "rl hytale instance import ~/hytale-build.json --name Restored --allow-write",
    })]
public sealed class HytaleInstanceImportCommand(IHytaleRuntimeOperations service)
    : ProductCommand<IHytaleRuntimeOperations, HytaleInstanceImportInput>(
        service, "hytale.instance.import");

/// <summary>Input for importing one package.</summary>
public sealed record HytaleInstanceImportInput(
    [property: Argument("path", help: "The .zip, .pwr or .json package file.",
        Control = ParamControl.File)]
    string Path,
    [property: Option("--name", help:
        "The new instance name; defaults to the package manifest's name.")]
    string? Name = null,
    [property: Option("--instance", help:
        "The existing instance that receives a modpack; absent for build and game packages."),
        Completer(typeof(HytaleInstanceCompleter))]
    string? Instance = null,
    [property: Flag("--allow-write", help: "Allow writing the imported instance files.",
        Effect = ParamEffect.Write)]
    bool AllowWrite = false,
    [property: Flag("--allow-download", help:
        "Allow any network access a package format needs.",
        Effect = ParamEffect.Network)]
    bool AllowDownload = false);

/// <summary>Adds the runtime and package commands to a plugin.</summary>
public static class HytaleRuntimeCommandRegistration
{
    /// <summary>Registers the managed-runtime and instance-package surface.</summary>
    public static void AddHytaleRuntimeCommands(this IPluginBuilder builder)
    {
        builder.AddCommand<HytaleJavaInstallCommand, HytaleJavaInstallInput,
            ProductCommandResult>();
        builder.AddCommand<HytaleInstanceExportCommand, HytaleInstanceExportInput,
            ProductCommandResult>();
        builder.AddCommand<HytaleInstanceImportCommand, HytaleInstanceImportInput,
            ProductCommandResult>();
    }
}
