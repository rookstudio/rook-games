using Re.Eco.Drg;

namespace Re.Eco.Drg.Tests;

/// <summary>A provider with no cooked edits and a small runtime file, so library tests exercise the
/// official build path without depending on the separate provider asset plan.</summary>
internal sealed class TestIntegrationProvider(bool withRuntime = true) : IDrgIntegrationProvider
{
    public static readonly byte[] Runtime = [0x4D, 0x5A, 0x00, 0x01, 0x02, 0x03];

    public IReadOnlyList<DrgAssetEdit> Edits => [];

    public IReadOnlyDictionary<string, byte[]> Files => new Dictionary<string, byte[]>();

    public IReadOnlyList<string> LaunchArguments => [];

    public byte[]? RuntimeFile => withRuntime ? Runtime : null;

    public string RuntimeFileName => "x3daudio1_7.dll";

    public bool IsCurrentRuntimeFile(string path)
    {
        if (RuntimeFile is not { } bytes || !File.Exists(path))
            return false;
        try
        {
            return File.ReadAllBytes(path).SequenceEqual(bytes);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
