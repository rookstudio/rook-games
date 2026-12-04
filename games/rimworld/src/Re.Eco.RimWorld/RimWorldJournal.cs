using Re.Kernel.Contracts;
using Re.Vocab.Core;

namespace Re.Eco.RimWorld;

/// <summary>The platform boundary a RimWorld command plans against. A workspace states the files a
/// command wants written or removed as steps; whoever binds the workspace supplies the journal and
/// the declared roots, so this ecosystem never opens a session itself. A native launch does not go
/// through this seam: the shared launch workflow owns the process boundary.</summary>
public interface IRimWorldJournal
{
    /// <summary>Applies the planned steps in order, or refuses the whole plan before any byte moves.
    /// Each step names the absolute root it is relative to, so one apply can span the game's config
    /// directory and the launcher's own data root.</summary>
    /// <param name="steps">Steps a command planned; an empty list is a successful no-op.</param>
    void Apply(IReadOnlyList<PlannedStep> steps);
}

/// <summary>Builds the file shapes RimWorld asks the journal for: an opaque write or delete under a
/// declared absolute root.</summary>
internal static class RimWorldSteps
{
    /// <summary>Schema id of a step that carries the bytes to place.</summary>
    internal const string FileSchema = "eco.rimworld/file@1";

    /// <summary>One write, addressed relative to <paramref name="root"/>, promised by its own
    /// bytes so an apply verifies and a re-plan can skip what is already there.</summary>
    internal static PlannedStep Write(
        string root,
        string target,
        ReadOnlyMemory<byte> bytes) =>
        new(
            new StepEnvelope(
                new StepId(target),
                [new Effect(EffectKinds.FileSystem, target, Write: true)],
                Reversibility.Compensable,
                Interruptible: true,
                new Payload(FileSchema, bytes))
            {
                Root = root,
            },
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                [target] = Promise.Of(bytes.Span),
            });

    /// <summary>One removal, addressed relative to <paramref name="root"/>. A delete promises no
    /// fingerprint: absence is its post-check, and removing an absent target is a successful no-op.</summary>
    internal static PlannedStep Delete(string root, string target) =>
        new(
            new StepEnvelope(
                new StepId(target),
                [new Effect(EffectKinds.FileDelete, target, Write: true)],
                Reversibility.Irreversible,
                Interruptible: true,
                new Payload(FileSchema, default))
            {
                Root = root,
            },
            new Dictionary<string, string>(StringComparer.Ordinal));
}
