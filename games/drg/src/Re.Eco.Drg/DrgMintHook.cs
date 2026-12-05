using Re.GameKit;

namespace Re.Eco.Drg;

/// <summary>The Mint proxy hook Rook installs next to the game executable. The hook is the native
/// counterpart of the cooked integration assets: it advertises mods in the server list, applies
/// the Steam checks and provides the runtime functions the assets call. Rook vendors the hook built
/// from the Mint source tree at the recorded commit; it is not Rook code.</summary>
internal static class DrgMintHook
{
    private const string ResourceName = "Re.Eco.Drg.x3daudio1_7.dll";

    private static readonly Lazy<byte[]> Payload = new(Load);

    /// <summary>The bundled hook bytes.</summary>
    public static byte[] ReadAll() => Payload.Value;

    /// <summary>True when the file is byte-identical to the hook Rook ships.</summary>
    public static bool IsBundled(string path)
    {
        if (!File.Exists(path))
            return false;
        try
        {
            return string.Equals(
                AtomicFile.Sha256File(path),
                AtomicFile.Sha256(ReadAll()),
                StringComparison.Ordinal);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>Installs the bundled hook unless an identical copy is already present. A foreign
    /// file is replaced only with <paramref name="force"/>.</summary>
    public static MintHookInstall Install(DrgLayout layout, bool force)
    {
        ArgumentNullException.ThrowIfNull(layout);
        var path = layout.MintHook
            ?? throw new InvalidOperationException("Deep Rock Galactic is not installed.");
        if (File.Exists(path))
        {
            if (IsBundled(path))
                return new MintHookInstall(false, false);
            if (!force)
            {
                throw new InvalidOperationException(
                    "A different Mint proxy DLL is already installed at "
                    + $"'{path}'. Pass --force to replace it with Rook's hook.");
            }
            AtomicFile.Write(path, ReadAll());
            return new MintHookInstall(true, true);
        }
        AtomicFile.Write(path, ReadAll());
        return new MintHookInstall(true, false);
    }

    /// <summary>Removes the hook only when it is the copy Rook installed; leaves a foreign Mint
    /// hook alone.</summary>
    public static bool Remove(DrgLayout layout, out bool foreign)
    {
        ArgumentNullException.ThrowIfNull(layout);
        foreign = false;
        var path = layout.MintHook;
        if (path is null || !File.Exists(path))
            return false;
        if (!IsBundled(path))
        {
            foreign = true;
            return false;
        }
        File.Delete(path);
        return true;
    }

    private static byte[] Load()
    {
        using var resource = typeof(DrgMintHook).Assembly.GetManifestResourceStream(ResourceName)
            ?? throw new InvalidOperationException(
                $"The embedded Mint hook '{ResourceName}' is missing.");
        using var memory = new MemoryStream();
        resource.CopyTo(memory);
        var bytes = memory.ToArray();
        if (bytes.Length < 2 || bytes[0] != (byte)'M' || bytes[1] != (byte)'Z')
        {
            throw new InvalidOperationException(
                $"The embedded Mint hook '{ResourceName}' is not a Windows PE file.");
        }
        return bytes;
    }
}

/// <summary>What the hook install did.</summary>
internal sealed record MintHookInstall(bool Installed, bool ReplacedForeign);
