using Re.Eco.Drg;

using Re.GameKit;

namespace Re.Module.DrgMint;

/// <summary>The Mint proxy hook Rook installs next to the game executable. The hook is the native
/// counterpart of the cooked integration assets: it advertises mods in the server list, applies
/// the Steam checks and provides the runtime functions the assets call. Rook vendors the hook built
/// from the Mint source tree at the recorded commit; it is not Rook code.</summary>
internal static class DrgMintHook
{
    private const string ResourceName = "Re.Module.DrgMint.x3daudio1_7.dll";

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

    /// <summary>Plans the hook write without touching the game directory. An identical copy is a
    /// no-op; a foreign file is replaced only with <paramref name="force"/>.</summary>
    public static MintHookPlan Plan(DrgLayout layout, bool force)
    {
        ArgumentNullException.ThrowIfNull(layout);
        var path = layout.RuntimeFile
            ?? throw new InvalidOperationException("Deep Rock Galactic is not installed.");
        if (File.Exists(path))
        {
            if (IsBundled(path))
                return new MintHookPlan(path, false, false, []);
            if (!force)
            {
                throw new InvalidOperationException(
                    "A different Mint proxy DLL is already installed at "
                    + $"'{path}'. Pass --force to replace it with Rook's hook.");
            }
            return new MintHookPlan(path, true, true, ReadAll());
        }
        return new MintHookPlan(path, true, false, ReadAll());
    }

    /// <summary>Writes the embedded hook to a stable cache source for the deployment engine and
    /// returns its path. The game directory is never touched here.</summary>
    internal static string Materialize(DrgLayout layout)
    {
        ArgumentNullException.ThrowIfNull(layout);
        var directory = Path.Combine(layout.CacheRoot, "hook");
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "x3daudio1_7.dll");
        var expected = AtomicFile.Sha256(ReadAll());
        if (!File.Exists(path)
            || !string.Equals(AtomicFile.Sha256File(path), expected, StringComparison.Ordinal))
        {
            AtomicFile.Write(path, ReadAll());
        }
        return path;
    }

    /// <summary>Installs the bundled hook unless an identical copy is already present. A foreign
    /// file is replaced only with <paramref name="force"/>.</summary>
    public static MintHookInstall Install(DrgLayout layout, bool force)
    {
        var plan = Plan(layout, force);
        if (!plan.Install)
            return new MintHookInstall(false, false);
        AtomicFile.Write(plan.Path, plan.Payload);
        return new MintHookInstall(true, plan.ReplaceForeign);
    }

    /// <summary>Plans hook removal without touching the game directory. A foreign Mint hook is
    /// reported and left alone.</summary>
    public static MintHookRemoval PlanRemove(DrgLayout layout)
    {
        ArgumentNullException.ThrowIfNull(layout);
        var path = layout.RuntimeFile;
        if (path is null || !File.Exists(path))
            return new MintHookRemoval(null, false, false);
        return IsBundled(path)
            ? new MintHookRemoval(path, true, false)
            : new MintHookRemoval(path, false, true);
    }

    /// <summary>Removes the hook only when it is the copy Rook installed; leaves a foreign Mint
    /// hook alone.</summary>
    public static bool Remove(DrgLayout layout, out bool foreign)
    {
        var plan = PlanRemove(layout);
        foreign = plan.Foreign;
        if (!plan.Remove)
            return false;
        File.Delete(plan.Path!);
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

/// <summary>A hook write that has not happened yet.</summary>
internal sealed record MintHookPlan(
    string Path,
    bool Install,
    bool ReplaceForeign,
    byte[] Payload);

/// <summary>A hook removal that has not happened yet.</summary>
internal sealed record MintHookRemoval(string? Path, bool Remove, bool Foreign);
