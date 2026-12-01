namespace Re.Eco.Terraria.Tests;

/// <summary>Creates the wrapper executable a real Steam root has, without contacting Steam.</summary>
internal static class SteamTestRoot
{
    public static void WriteWrapper(string root)
    {
        Directory.CreateDirectory(root);
        var name = OperatingSystem.IsWindows() ? "steam.exe" : "steam.sh";
        var path = Path.Combine(root, name);
        File.WriteAllText(path, OperatingSystem.IsWindows() ? string.Empty : "#!/bin/sh\nexit 0\n");
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(
                path,
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
                | UnixFileMode.GroupRead | UnixFileMode.GroupExecute
                | UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
        }
    }
}
