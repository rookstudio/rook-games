using Re.Contracts.Commands;

namespace Re.Cli.Commands.Product;

/// <summary>Completes the <c>java select</c> runtime argument. It offers the two policy words a
/// person would otherwise have to know — <c>automatic</c> and <c>managed</c> — each with a
/// description, so the choice is discoverable by Tab rather than by reading the docs. An absolute
/// path is still accepted and simply not suggested; a filesystem walk on a keypress would be the
/// kind of work a completion must never do.</summary>
public sealed class JavaRuntimeCompleter : ICompletionSource
{
    private static readonly CompletionCandidate[] Policies =
    [
        new("automatic", "detect an installed runtime compatible with the instance"),
        new("managed", "fetch and manage a runtime for the instance"),
    ];

    /// <inheritdoc />
    public Task<IReadOnlyList<CompletionCandidate>> CompleteAsync(
        CompletionRequest request, CancellationToken ct)
    {
        IReadOnlyList<CompletionCandidate> matches =
        [
            .. Policies.Where(policy => policy.Value.StartsWith(
                request.Prefix, StringComparison.OrdinalIgnoreCase)),
        ];
        return Task.FromResult(matches);
    }
}
