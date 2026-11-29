using Re.Kernel.Contracts;
using Re.Vocab.Core;

namespace Re.Eco.RimWorld;

/// <summary>The platform boundary a RimWorld command plans against. A workspace states the files a
/// command wants written or removed as steps, and one launch as a process request; whoever binds the
/// workspace supplies the journal, the declared roots and the process boundary, so this ecosystem
/// never opens a session itself.</summary>
public interface IRimWorldJournal
{
    /// <summary>Applies the planned steps in order, or refuses the whole plan before any byte moves.
    /// Each step names the absolute root it is relative to, so one apply can span the game's config
    /// directory and the launcher's own data root.</summary>
    /// <param name="steps">Steps a command planned; an empty list is a successful no-op.</param>
    void Apply(IReadOnlyList<PlannedStep> steps);

    /// <summary>Starts exactly the process the launch described, under the platform's journal,
    /// grants and supervision. The returned outcome says whether a child was created.</summary>
    /// <param name="spec">The tokenized invocation the launchable assembled.</param>
    /// <param name="ct">Cancellation.</param>
    Task<ProcessOutcome> StartAsync(ProcessSpec spec, CancellationToken ct);
}

/// <summary>Builds the two shapes RimWorld ever asks the kernel for: an opaque file step under a
/// declared absolute root, and one process step whose declaration is exactly the areas the launch
/// hands the child.</summary>
internal static class RimWorldSteps
{
    /// <summary>Schema id of a step that carries the bytes to place.</summary>
    internal const string FileSchema = "eco.rimworld/file@1";

    /// <summary>Schema id of a step that carries no payload, only a process declaration.</summary>
    internal const string ProcessSchema = "eco.rimworld/process@1";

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

    /// <summary>One process step. Its filesystem reads are exactly the working directory and the
    /// argument areas the supervisor demands, and nothing about the invocation is a shell string.</summary>
    internal static PlannedStep Process(ProcessSpec spec)
    {
        ArgumentNullException.ThrowIfNull(spec);
        var areas = spec.Areas.Values
            .Append(spec.WorkingArea)
            .Distinct(StringComparer.Ordinal)
            .Select(area => new Effect(EffectKinds.FileSystem, area, Write: false))
            .ToArray();
        return new PlannedStep(
            new StepEnvelope(
                new StepId("launch-" + Guid.NewGuid().ToString("N")),
                [new Effect("proc", spec.Executable, Write: true), .. areas],
                Reversibility.Irreversible,
                Interruptible: false,
                new Payload(ProcessSchema, default)),
            new Dictionary<string, string>(StringComparer.Ordinal));
    }
}
