using System.Diagnostics;
using Re.Eco.Hytale;

namespace Re.Module.HytaleOffline;

/// <summary>The native certificate store a platform uses for the loopback CA.</summary>
internal enum HytaleOfflineTrustHost
{
    Linux,
    Windows,
    MacOs,
    Other,
}

/// <summary>The exit code and combined output of one trust command.</summary>
internal sealed record HytaleOfflineTrustProcess(int ExitCode, string Output);

/// <summary>Whether the local CA is in the native store and which store it is.</summary>
internal sealed record HytaleOfflineTrustState(
    HytaleOfflineTrustHost Host,
    bool Supported,
    bool Installed,
    string Detail);

/// <summary>Installs and removes the local CA in the current user's native store. Linux launches
/// already set <c>SSL_CERT_FILE</c>, so it needs no global store mutation. Windows and macOS use
/// their user-only tools and never require elevation.</summary>
internal sealed class HytaleOfflineNativeTrust
{
    private const string CommonName = "Hytale Offline Local CA";

    private readonly HytaleOfflineCertificates _certificates;
    private readonly HytaleOfflineTrustHost _host;
    private readonly Func<string, IReadOnlyList<string>, CancellationToken,
        Task<HytaleOfflineTrustProcess>> _run;
    private readonly string _keychain;

    public HytaleOfflineNativeTrust(
        HytaleOfflineCertificates certificates,
        HytaleOfflineTrustHost? host = null,
        Func<string, IReadOnlyList<string>, CancellationToken,
            Task<HytaleOfflineTrustProcess>>? run = null,
        string? home = null)
    {
        _certificates = certificates ?? throw new ArgumentNullException(nameof(certificates));
        _host = host ?? Detect();
        _run = run ?? RunProcessAsync;
        var profile = home ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        _keychain = Path.Combine(profile, "Library", "Keychains", "login.keychain-db");
    }

    public HytaleOfflineTrustHost Host => _host;

    public async Task<HytaleOfflineTrustState> StatusAsync(CancellationToken ct = default)
    {
        if (_host is HytaleOfflineTrustHost.Linux)
        {
            return new HytaleOfflineTrustState(
                _host, false, false,
                "Linux launch sets SSL_CERT_FILE; no OS root store is changed.");
        }
        if (_host is not (HytaleOfflineTrustHost.Windows or HytaleOfflineTrustHost.MacOs))
        {
            return new HytaleOfflineTrustState(
                _host, false, false, "Native trust is not implemented for this platform.");
        }

        try
        {
            var result = _host == HytaleOfflineTrustHost.Windows
                ? await _run(
                    "certutil",
                    ["-user", "-store", "Root", _certificates.CaThumbprint],
                    ct).ConfigureAwait(false)
                : await _run(
                    "security",
                    ["find-certificate", "-Z", "-c", CommonName, _keychain],
                    ct).ConfigureAwait(false);
            var installed = result.ExitCode == 0
                && (_host == HytaleOfflineTrustHost.Windows
                    || result.Output.Contains(
                        _certificates.CaThumbprint,
                        StringComparison.OrdinalIgnoreCase)
                    || result.Output.Contains(CommonName, StringComparison.Ordinal));
            return new HytaleOfflineTrustState(
                _host,
                true,
                installed,
                installed
                    ? _host == HytaleOfflineTrustHost.Windows
                        ? "Installed in the current user's Root store."
                        : "Installed in the login keychain."
                    : "Not installed in the native store.");
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return new HytaleOfflineTrustState(
                _host, true, false, $"Could not read the native store: {exception.Message}");
        }
    }

    public async Task<HytaleOfflineTrustState> InstallAsync(CancellationToken ct = default)
    {
        if (_host is HytaleOfflineTrustHost.Linux)
        {
            return new HytaleOfflineTrustState(
                _host, false, false,
                "Linux launch sets SSL_CERT_FILE; no OS root store change is needed.");
        }
        if (_host is HytaleOfflineTrustHost.Windows)
        {
            var result = await _run(
                "certutil",
                ["-user", "-addstore", "Root", _certificates.CaDerPath],
                ct).ConfigureAwait(false);
            Fail("certutil", result);
            return new HytaleOfflineTrustState(
                _host, true, true, "Installed in the current user's Root store.");
        }
        if (_host is HytaleOfflineTrustHost.MacOs)
        {
            var result = await _run(
                "security",
                ["add-trusted-cert", "-r", "trustRoot", "-k", _keychain,
                    _certificates.CaPemPath],
                ct).ConfigureAwait(false);
            Fail("security", result);
            return new HytaleOfflineTrustState(
                _host, true, true, "Installed in the login keychain.");
        }

        throw new HytaleException("Native trust is not implemented for this platform.");
    }

    public async Task<HytaleOfflineTrustState> RemoveAsync(CancellationToken ct = default)
    {
        if (_host is HytaleOfflineTrustHost.Linux)
        {
            return new HytaleOfflineTrustState(
                _host, false, false,
                "Linux launch sets SSL_CERT_FILE; there is no OS root store entry to remove.");
        }
        if (_host is HytaleOfflineTrustHost.Windows)
        {
            var result = await _run(
                "certutil",
                ["-user", "-delstore", "Root", _certificates.CaThumbprint],
                ct).ConfigureAwait(false);
            Fail("certutil", result);
            return new HytaleOfflineTrustState(
                _host, true, false, "Removed from the current user's Root store.");
        }
        if (_host is HytaleOfflineTrustHost.MacOs)
        {
            var result = await _run(
                "security",
                ["delete-certificate", "-Z", _certificates.CaThumbprint, _keychain],
                ct).ConfigureAwait(false);
            Fail("security", result);
            return new HytaleOfflineTrustState(
                _host, true, false, "Removed from the login keychain.");
        }

        throw new HytaleException("Native trust is not implemented for this platform.");
    }

    private static void Fail(string tool, HytaleOfflineTrustProcess result)
    {
        if (result.ExitCode == 0)
            return;
        var output = result.Output.Trim();
        if (output.Length > 400)
            output = output[..400] + "...";
        throw new HytaleException(
            $"{tool} exited {result.ExitCode} while changing native trust."
            + (output.Length == 0 ? string.Empty : $" {output}"));
    }

    private static HytaleOfflineTrustHost Detect()
    {
        if (OperatingSystem.IsWindows())
            return HytaleOfflineTrustHost.Windows;
        if (OperatingSystem.IsMacOS())
            return HytaleOfflineTrustHost.MacOs;
        if (OperatingSystem.IsLinux())
            return HytaleOfflineTrustHost.Linux;
        return HytaleOfflineTrustHost.Other;
    }

    private static async Task<HytaleOfflineTrustProcess> RunProcessAsync(
        string file,
        IReadOnlyList<string> arguments,
        CancellationToken ct)
    {
        var start = new ProcessStartInfo(file)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var argument in arguments)
            start.ArgumentList.Add(argument);
        using var process = new Process { StartInfo = start };
        if (!process.Start())
            throw new HytaleException($"Could not start '{file}' for native trust.");
        var stdout = process.StandardOutput.ReadToEndAsync(ct);
        var stderr = process.StandardError.ReadToEndAsync(ct);
        await process.WaitForExitAsync(ct).ConfigureAwait(false);
        var output = (await stdout.ConfigureAwait(false)) + "\n"
            + (await stderr.ConfigureAwait(false));
        return new HytaleOfflineTrustProcess(process.ExitCode, output.Trim());
    }
}
