using System.Diagnostics;
using System.Text.Json;
using Re.GameKit;

namespace Re.Eco.SS14;

/// <summary>How the module starts the engine: an explicit upstream loader when configured, or the
/// built-in host inside a fresh <c>rl ss14 client</c> process. The second path is the default and
/// uses the launcher's own self-contained runtime.</summary>
public sealed record SS14ClientOptions
{
    /// <summary>The module data root.</summary>
    public required string Root { get; init; }
    /// <summary>An explicit <c>SS14.Loader</c> executable, when one is installed.</summary>
    public string? LoaderPath { get; init; }
    /// <summary>A runtime identifier override for native extraction.</summary>
    public string? Rid { get; init; }
    /// <summary>The Ed25519 public key the engine archive must match.</summary>
    public string PublicKeyPem { get; init; } = SS14Signatures.OfficialPublicKeyPem;
}

/// <summary>Prepares the loader invocation and the process environment shared by the external
/// loader and the built-in host. The environment carries non-secret paths and engine arguments;
/// the auth token is added later as a one-operation secret placeholder.</summary>
public sealed class SS14ClientHost
{
    /// <summary>The environment variable naming the launcher handoff script.</summary>
    public const string LauncherPathVariable = "SS14_LAUNCHER_PATH";
    /// <summary>The engine-arguments JSON variable used by the built-in host.</summary>
    public const string EngineArgumentsVariable = "SS14_CLIENT_ENGINE_ARGS";
    /// <summary>The engine archive variable used by the built-in host.</summary>
    public const string EnginePathVariable = "SS14_CLIENT_ENGINE";
    /// <summary>The engine signature variable used by the built-in host.</summary>
    public const string SignatureVariable = "SS14_CLIENT_SIGNATURE";
    /// <summary>The public-key path variable.</summary>
    public const string PublicKeyPathVariable = "SS14_CLIENT_PUBLIC_KEY";
    /// <summary>The native extraction directory variable.</summary>
    public const string NativeDirectoryVariable = "SS14_CLIENT_NATIVE_DIR";
    /// <summary>The identity the next redial must preserve: <c>1</c> when this session is
    /// anonymous.</summary>
    public const string AnonymousVariable = "SS14_LAUNCHER_ANONYMOUS";
    /// <summary>The account id the next redial must preserve, when this session used one.</summary>
    public const string AccountVariable = "SS14_LAUNCHER_ACCOUNT";
    /// <summary>The engine-supplied redial reason the successor records in its session log.</summary>
    public const string RedialReasonVariable = "SS14_LAUNCHER_REDIAL_REASON";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly SS14ClientOptions _options;

    /// <summary>Creates the host over the module root.</summary>
    public SS14ClientHost(SS14ClientOptions options)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        Root = Path.GetFullPath(options.Root);
        Directory.CreateDirectory(Path.Combine(Root, "loader"));
        Directory.CreateDirectory(Path.Combine(Root, "natives"));
    }

    /// <summary>The module root that owns loader files and native extracts.</summary>
    public string Root { get; }
    /// <summary>The public key file written for the external loader.</summary>
    public string PublicKeyPath => Path.Combine(Root, "loader", "robust-public.pem");
    /// <summary>The configured Ed25519 public key the engine archive must match.</summary>
    public string PublicKeyPem => _options.PublicKeyPem;

    /// <summary>The directory holding per-session client logs.</summary>
    public string LogsDirectory => Path.Combine(Root, "logs");

    /// <summary>The shell handoff script the engine calls on redial.</summary>
    public string LauncherScriptPath => Path.Combine(
        Root, "loader", OperatingSystem.IsWindows() ? "ss14-launcher.cmd" : "ss14-launcher");

    /// <summary>Writes the public key and the redial handoff script, returning the key path.</summary>
    public void PrepareStaticFiles(string rlExecutable)
    {
        var key = _options.PublicKeyPem;
        if (!File.Exists(PublicKeyPath)
            || !string.Equals(File.ReadAllText(PublicKeyPath), key, StringComparison.Ordinal))
        {
            AtomicFile.Write(
                PublicKeyPath,
                System.Text.Encoding.UTF8.GetBytes(key),
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead
                    | UnixFileMode.OtherRead);
        }
        PrepareLauncherScript(rlExecutable);
    }

    /// <summary>Describes the executable and argv for one engine run.</summary>
    public SS14Invocation Describe(SS14ClientRun run, string rlExecutable)
    {
        ArgumentNullException.ThrowIfNull(run);
        ArgumentException.ThrowIfNullOrWhiteSpace(rlExecutable);
        PrepareStaticFiles(rlExecutable);
        if (!string.IsNullOrWhiteSpace(_options.LoaderPath) && File.Exists(_options.LoaderPath))
        {
            return new SS14Invocation(
                _options.LoaderPath!,
                [
                    run.EnginePath,
                    run.Signature,
                    PublicKeyPath,
                    .. run.EngineArguments,
                ],
                BuildEnvironment(run, external: true));
        }

        return new SS14Invocation(
            rlExecutable,
            ["ss14", "client"],
            BuildEnvironment(run, external: false));
    }

    /// <summary>Runs the built-in engine host from the variables the launch environment carries.
    /// This is the implementation behind <c>rl ss14 client</c>.</summary>
    public async Task<SS14ClientResult> RunFromEnvironmentAsync(CancellationToken ct = default)
    {
        var engine = Required(EnginePathVariable);
        var signature = Required(SignatureVariable);
        var publicKey = Required(PublicKeyPathVariable);
        var contentDb = Required("SS14_LOADER_CONTENT_DB");
        var versionText = Required("SS14_LOADER_CONTENT_VERSION");
        if (!long.TryParse(versionText, out var version))
            return new SS14ClientResult(1, "The content version is invalid.");
        var argsJson = Environment.GetEnvironmentVariable(EngineArgumentsVariable) ?? "[]";
        var arguments = JsonSerializer.Deserialize<string[]>(argsJson, Json)
            ?? throw new SS14Exception("ss14.client-args", "The engine arguments are invalid.");
        var run = new SS14ClientRun(
            engine,
            signature,
            File.ReadAllText(publicKey),
            contentDb,
            version,
            Environment.GetEnvironmentVariable("SS14_LOADER_OVERLAY_ZIP"),
            arguments,
            Environment.GetEnvironmentVariable(NativeDirectoryVariable)
                ?? Path.Combine(Root, "natives", "default"));
        var rl = Environment.ProcessPath ?? "rl";
        Directory.CreateDirectory(LogsDirectory);
        var logPath = Path.Combine(
            LogsDirectory,
            $"client-{DateTimeOffset.UtcNow:yyyyMMdd-HHmmss}-{Environment.ProcessId}.log");
        var originalOut = Console.Out;
        var originalError = Console.Error;
        // The engine's console may echo its environment; the session log keeps a redacted copy so a
        // ROBUST_AUTH_* value never reaches disk, while the terminal still shows what the engine wrote.
        var secrets = Environment.GetEnvironmentVariables()
            .Cast<System.Collections.DictionaryEntry>()
            .Where(entry => entry.Key is string name
                && name.StartsWith("ROBUST_AUTH_", StringComparison.Ordinal))
            .Select(entry => entry.Value as string)
            .OfType<string>()
            .Where(value => value.Length > 0)
            .Distinct(StringComparer.Ordinal)
            .OrderByDescending(value => value.Length)
            .ToArray();
        using var log = new StreamWriter(
            new FileStream(logPath, FileMode.Create, FileAccess.Write, FileShare.Read),
            System.Text.Encoding.UTF8)
        {
            AutoFlush = true,
        };
        WriteSessionPreamble(
            log,
            Environment.GetEnvironmentVariable(RedialReasonVariable),
            secrets);
        var redactedOut = new RedactingTextWriter(log, secrets);
        var redactedError = new RedactingTextWriter(log, secrets);
        Console.SetOut(new TeeTextWriter(originalOut, redactedOut));
        Console.SetError(new TeeTextWriter(originalError, redactedError));
        try
        {
            var result = await SS14InProcessLoader.RunAsync(
                run,
                (uri, text) => SS14Redial.SpawnPlay(rl, uri, text),
                ct).ConfigureAwait(false);
            if (result.Error is { Length: > 0 } error)
            {
                log.WriteLine("[rook] session-failed error="
                    + RedactingTextWriter.Redact(
                        error.Replace('\n', ' ').Replace('\r', ' '), secrets));
            }
            return result with { Error = RedactingTextWriter.Redact(result.Error, secrets) };
        }
        finally
        {
            Console.SetOut(originalOut);
            Console.SetError(originalError);
            redactedOut.Flush();
            redactedError.Flush();
        }
    }

    /// <summary>Writes the one-line session preamble: the redial reason the previous session
    /// supplied, already redacted. A blank reason writes nothing.</summary>
    internal static void WriteSessionPreamble(
        TextWriter log,
        string? reason,
        IReadOnlyList<string> secrets)
    {
        if (string.IsNullOrWhiteSpace(reason))
            return;
        var text = RedactingTextWriter.Redact(
            reason.Replace('\n', ' ').Replace('\r', ' ').Trim(), secrets);
        log.WriteLine("[rook] redial-reason=" + text);
    }

    private IReadOnlyDictionary<string, string> BuildEnvironment(SS14ClientRun run, bool external)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [LauncherPathVariable] = LauncherScriptPath,
            ["SS14_LOADER_CONTENT_DB"] = run.ContentDatabase,
            ["SS14_LOADER_CONTENT_VERSION"] = run.ContentVersionText,
            ["SS14_CLIENT_ENGINE_ARGS"] = JsonSerializer.Serialize(run.EngineArguments, Json),
            ["SS14_CLIENT_ENGINE"] = run.EnginePath,
            ["SS14_CLIENT_SIGNATURE"] = run.Signature,
            ["SS14_CLIENT_PUBLIC_KEY"] = PublicKeyPath,
            ["SS14_CLIENT_NATIVE_DIR"] = run.NativeDirectory,
            ["ROBUST_MODULE_DIRECTORY"] = Path.Combine(Root, "modules"),
            // Upstream launcher performance settings; safe for a supervised client.
            ["DOTNET_TieredPGO"] = "1",
            ["DOTNET_ReadyToRun"] = "0",
            ["DOTNET_MULTILEVEL_LOOKUP"] = "0",
        };
        if (!string.IsNullOrWhiteSpace(run.OverlayZip))
            values["SS14_LOADER_OVERLAY_ZIP"] = run.OverlayZip!;
        if (OperatingSystem.IsLinux())
            values["XMODIFIERS"] = "@im=none";
        if (external)
        {
            values["SS14_LOADER_PUBLIC_KEY"] = run.PublicKeyPem;
        }
        return values;
    }

    private void PrepareLauncherScript(string rlExecutable)
    {
        if (OperatingSystem.IsWindows())
        {
            var script = "@echo off\r\n\"" + rlExecutable + "\" ss14 redial -- %*\r\n";
            if (!File.Exists(LauncherScriptPath)
                || !string.Equals(File.ReadAllText(LauncherScriptPath), script, StringComparison.Ordinal))
            {
                AtomicFile.Write(LauncherScriptPath, System.Text.Encoding.UTF8.GetBytes(script));
            }
            return;
        }
        var escaped = rlExecutable.Replace("'", "'\"'\"'", StringComparison.Ordinal);
        var unix = "#!/bin/sh\nexec '" + escaped + "' ss14 redial -- \"$@\"\n";
        if (!File.Exists(LauncherScriptPath)
            || !string.Equals(File.ReadAllText(LauncherScriptPath), unix, StringComparison.Ordinal))
        {
            AtomicFile.Write(
                LauncherScriptPath,
                System.Text.Encoding.UTF8.GetBytes(unix),
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
                    | UnixFileMode.GroupRead | UnixFileMode.GroupExecute);
        }
    }

    private static string Required(string name) =>
        Environment.GetEnvironmentVariable(name)
        ?? throw new SS14Exception(
            "ss14.client-environment",
            $"The engine host requires '{name}'.");
}

/// <summary>One exact loader invocation.</summary>
public sealed record SS14Invocation(
    string Executable,
    IReadOnlyList<string> Arguments,
    IReadOnlyDictionary<string, string> Environment);

/// <summary>Writes engine console output to the terminal and to a session log without changing
/// what the engine sees as standard output.</summary>
internal sealed class TeeTextWriter(TextWriter first, TextWriter second) : TextWriter
{
    public override System.Text.Encoding Encoding => first.Encoding;

    public override void Write(char value)
    {
        first.Write(value);
        second.Write(value);
    }

    public override void Write(string? value)
    {
        first.Write(value);
        second.Write(value);
    }

    public override void WriteLine(string? value)
    {
        first.WriteLine(value);
        second.WriteLine(value);
    }

    public override void Flush()
    {
        first.Flush();
        second.Flush();
    }
}

/// <summary>Writes each completed line to <paramref name="inner"/> after replacing every known
/// secret. Buffering by line catches a token written in pieces and keeps a redaction from splitting
/// across two writes.</summary>
internal sealed class RedactingTextWriter(TextWriter inner, IReadOnlyList<string> secrets) : TextWriter
{
    private readonly System.Text.StringBuilder _buffer = new();

    public override System.Text.Encoding Encoding => inner.Encoding;

    public override void Write(char value)
    {
        if (value == '\n')
        {
            FlushLine();
            return;
        }
        _buffer.Append(value);
    }

    public override void Write(string? value)
    {
        if (string.IsNullOrEmpty(value))
            return;
        foreach (var character in value)
            Write(character);
    }

    public override void WriteLine(string? value)
    {
        Write(value);
        Write('\n');
    }

    public override void Flush()
    {
        if (_buffer.Length > 0)
            FlushLine();
        inner.Flush();
    }

    private void FlushLine()
    {
        var text = _buffer.ToString().TrimEnd('\r');
        _buffer.Clear();
        inner.WriteLine(Redact(text, secrets) ?? string.Empty);
    }

    /// <summary>Replaces every known secret in one text; null stays null.</summary>
    internal static string? Redact(string? value, IReadOnlyList<string> secrets)
    {
        if (string.IsNullOrEmpty(value) || secrets.Count == 0)
            return value;
        foreach (var secret in secrets)
            value = value.Replace(secret, "[redacted]", StringComparison.Ordinal);
        return value;
    }
}

/// <summary>Redial decoding and the detached handoff that follows one engine session with the
/// next server. This is the modern launcher command queue; no named pipe or Windows message loop
/// is assumed.</summary>
public static class SS14Redial
{
    private static readonly string[] EnvironmentToClear =
    [
        "ROBUST_AUTH_TOKEN",
        "ROBUST_AUTH_USERID",
        "ROBUST_AUTH_PUBKEY",
        "ROBUST_AUTH_SERVER",
        "SS14_LOADER_CONTENT_DB",
        "SS14_LOADER_CONTENT_VERSION",
        "SS14_LOADER_OVERLAY_ZIP",
        "SS14_DISABLE_SIGNING",
        "SS14_LAUNCHER_PATH",
        "SS14_LOG_CLIENT",
        "SS14_CLIENT_ENGINE_ARGS",
        "SS14_CLIENT_ENGINE",
        "SS14_CLIENT_SIGNATURE",
        "SS14_CLIENT_PUBLIC_KEY",
        "SS14_CLIENT_NATIVE_DIR",
        "SS14_LAUNCHER_ANONYMOUS",
        "SS14_LAUNCHER_ACCOUNT",
        "SS14_LAUNCHER_REDIAL_REASON",
        "DOTNET_MULTILEVEL_LOOKUP",
        "DOTNET_TieredPGO",
        "DOTNET_TC_QuickJitForLoops",
        "DOTNET_ReadyToRun",
        "DOTNET_gcServer",
    ];

    /// <summary>Decodes the launcher command queue: <c>:RedialWait</c>, an optional reason
    /// (<c>R</c> + base16) and a connect address (<c>C</c> + base16).</summary>
    public static bool TryDecode(
        IEnumerable<string> arguments,
        out Uri? connect,
        out string reason)
    {
        connect = null;
        reason = string.Empty;
        var tokens = arguments
            .SelectMany(value => value.Split(
                [' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
            .ToArray();
        foreach (var token in tokens)
        {
            if (token.StartsWith('R') && token.Length > 1)
            {
                try
                {
                    reason = System.Text.Encoding.UTF8.GetString(
                        Convert.FromHexString(token[1..]));
                }
                catch (FormatException)
                {
                    reason = string.Empty;
                }
            }
            else if (token.StartsWith('C') && token.Length > 1)
            {
                try
                {
                    var text = System.Text.Encoding.UTF8.GetString(
                        Convert.FromHexString(token[1..]));
                    if (SS14Uris.TryParse(text, out var address))
                        connect = address.Uri;
                }
                catch (FormatException)
                {
                }
            }
        }
        return connect is not null;
    }

    /// <summary>Starts a detached <c>rl ss14 play</c> for the redial target. The caller is the
    /// old engine process (or a redial command); it never waits for the successor. The identity
    /// this session declared is forwarded, so a redial never silently switches account or turns an
    /// anonymous session into an authenticated one.</summary>
    public static bool SpawnPlay(string rlExecutable, Uri connect, string reason)
    {
        if (!SS14Uris.TryParse(connect.ToString(), out var address))
            return false;
        var start = new ProcessStartInfo
        {
            FileName = rlExecutable,
            UseShellExecute = false,
            WorkingDirectory = Path.GetDirectoryName(rlExecutable) ?? Environment.CurrentDirectory,
        };
        foreach (var argument in PlayArguments(
                     address.Value,
                     reason,
                     anonymous: string.Equals(
                         Environment.GetEnvironmentVariable(SS14ClientHost.AnonymousVariable),
                         "1",
                         StringComparison.Ordinal),
                     accountId: Environment.GetEnvironmentVariable(
                         SS14ClientHost.AccountVariable)))
        {
            start.ArgumentList.Add(argument);
        }
        foreach (var variable in EnvironmentToClear)
            start.Environment.Remove(variable);
        try
        {
            Process.Start(start);
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
            or System.ComponentModel.Win32Exception)
        {
            return false;
        }
    }

    /// <summary>The exact successor command line: connect, consent, the preserved identity and the
    /// engine-supplied reason. Anonymous wins over an account id because the two cannot both hold.</summary>
    internal static IReadOnlyList<string> PlayArguments(
        string address,
        string reason,
        bool anonymous,
        string? accountId)
    {
        var arguments = new List<string>
        {
            "ss14",
            "play",
            address,
            "--allow-launch",
            "--allow-download",
        };
        if (anonymous)
        {
            arguments.Add("--anonymous");
        }
        else if (!string.IsNullOrWhiteSpace(accountId))
        {
            arguments.Add("--account");
            arguments.Add(accountId);
        }
        if (!string.IsNullOrWhiteSpace(reason))
        {
            arguments.Add("--redial-reason");
            arguments.Add(reason);
        }
        return arguments;
    }
}
