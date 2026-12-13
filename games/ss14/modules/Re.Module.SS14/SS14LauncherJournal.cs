using System.Text.RegularExpressions;

namespace Re.Module.SS14;

/// <summary>A bounded, redacted record of launcher-side failures. A play refusal can happen before
/// any engine session log exists; this journal keeps the stable code and the human message so
/// <see cref="SS14DiagnosticGame"/> can explain an auth, download or connection failure. It is
/// best-effort: a failure to write must never fail the command that produced it.</summary>
internal sealed partial class SS14LauncherJournal(string root)
{
    /// <summary>The journal file under the module log directory.</summary>
    public const string FileName = "launcher.log";

    /// <summary>Rotate once the journal would grow past this size, so it stays bounded.</summary>
    internal const long MaximumBytes = 256 * 1024;

    private const int MaximumMessageCharacters = 600;

    /// <summary>The absolute journal path.</summary>
    public string Path { get; } = System.IO.Path.Combine(
        System.IO.Path.GetFullPath(root), "logs", FileName);

    /// <summary>Appends one failure line. Newlines are flattened and token-shaped values are
    /// redacted before anything reaches disk.</summary>
    public void Append(string code, string message, string? next = null)
    {
        try
        {
            var directory = System.IO.Path.GetDirectoryName(Path);
            if (!string.IsNullOrEmpty(directory))
                Directory.CreateDirectory(directory);
            Rotate();
            var line =
                $"{DateTimeOffset.UtcNow:O} code={Clean(code)}"
                + $" next={Clean(next ?? "-")} message={Clean(message)}";
            using var stream = new FileStream(
                Path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
            using var writer = new StreamWriter(stream);
            writer.WriteLine(line);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // The command's result already carries the failure; the journal is evidence, not state.
        }
    }

    private void Rotate()
    {
        var info = new FileInfo(Path);
        if (!info.Exists || info.Length < MaximumBytes)
            return;
        try
        {
            File.Move(Path, Path + ".1", overwrite: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Another process may hold the file; keep appending rather than losing the failure.
        }
    }

    private static string Clean(string value)
    {
        var text = value.Replace('\r', ' ').Replace('\n', ' ').Trim();
        text = SensitiveValue().Replace(text, "$1=[redacted]");
        return text.Length <= MaximumMessageCharacters
            ? text
            : text[..MaximumMessageCharacters] + "...";
    }

    [GeneratedRegex(
        @"(?i)\b(access[-_]?token|auth[-_]?token|refresh[-_]?token|authorization|bearer)"
        + @"\b\s*[:=]\s*[^\s,;""]+",
        RegexOptions.CultureInvariant)]
    private static partial Regex SensitiveValue();
}
