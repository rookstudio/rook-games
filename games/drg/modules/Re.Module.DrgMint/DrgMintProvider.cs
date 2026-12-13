using Re.Eco.Drg;

namespace Re.Module.DrgMint;

/// <summary>The separate provider that supplies the external DRG integration plan.</summary>
public sealed class DrgMintProvider : IDrgIntegrationProvider
{
    /// <inheritdoc />
    public string Id => "drg-mint";

    /// <inheritdoc />
    public string Version => "0.1.0-pre";

    /// <inheritdoc />
    public IReadOnlyList<DrgAssetEdit> Edits => DrgMintPatches.All;

    /// <inheritdoc />
    public IReadOnlyDictionary<string, byte[]> Files => DrgMintAssets.ReadAll();

    /// <inheritdoc />
    public IReadOnlyList<string> LaunchArguments => ["-disablemodding"];

    /// <inheritdoc />
    public byte[]? RuntimeFile => DrgMintHook.ReadAll();

    /// <inheritdoc />
    public string RuntimeFileName => "x3daudio1_7.dll";

    /// <inheritdoc />
    public bool IsCurrentRuntimeFile(string path) => DrgMintHook.IsBundled(path);
}
