namespace Re.Eco.SS14;

/// <summary>A stable SS14 refusal. Commands map <see cref="Code"/> to a typed product error; the
/// message is actionable and never contains a token.</summary>
public sealed class SS14Exception(string code, string message, Exception? inner = null)
    : Exception(message, inner)
{
    /// <summary>The stable machine code.</summary>
    public string Code { get; } = code;

    /// <summary>The command that resolves the refusal, when one exists.</summary>
    public string? Next { get; init; }
}
