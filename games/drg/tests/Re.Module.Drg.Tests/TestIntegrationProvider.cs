using Re.Eco.Drg;

namespace Re.Module.Drg.Tests;

/// <summary>A provider with no cooked edits and a small runtime file. Module tests exercise the
/// official host path; the real asset plan lives in the separate provider package.</summary>
internal sealed class TestIntegrationProvider : IDrgIntegrationProvider
{
    public static readonly byte[] Runtime = [0x4D, 0x5A, 0x00, 0x01, 0x02, 0x03];

    public IReadOnlyList<DrgAssetEdit> Edits => [];

    public IReadOnlyDictionary<string, byte[]> Files => new Dictionary<string, byte[]>();

    public IReadOnlyList<string> LaunchArguments => [];

    public byte[]? RuntimeFile => Runtime;

    public string RuntimeFileName => "x3daudio1_7.dll";

    public bool IsCurrentRuntimeFile(string path)
    {
        if (!File.Exists(path))
            return false;
        try
        {
            return File.ReadAllBytes(path).SequenceEqual(Runtime);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
