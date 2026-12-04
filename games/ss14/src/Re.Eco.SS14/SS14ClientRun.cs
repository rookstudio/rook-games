namespace Re.Eco.SS14;

/// <summary>The exact inputs of one engine process. The module prepares them once; an external
/// <c>SS14.Loader</c> receives the same paths on its command line, and the built-in host consumes
/// them directly.</summary>
public sealed record SS14ClientRun(
    string EnginePath,
    string Signature,
    string PublicKeyPem,
    string ContentDatabase,
    long ContentVersion,
    string? OverlayZip,
    IReadOnlyList<string> EngineArguments,
    string NativeDirectory)
{
    /// <summary>The content version as the loader environment spells it.</summary>
    public string ContentVersionText =>
        ContentVersion.ToString(System.Globalization.CultureInfo.InvariantCulture);
}

/// <summary>The result of the built-in loader: the process exit code is always 0 when the game
/// returned normally, because the entry point does not report a code.</summary>
public sealed record SS14ClientResult(int ExitCode, string? Error);
