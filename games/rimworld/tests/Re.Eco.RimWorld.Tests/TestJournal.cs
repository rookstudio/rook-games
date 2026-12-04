using Re.Eco.RimWorld;
using Re.Kernel.Contracts;
using Re.Vocab.Core;

namespace Re.Eco.RimWorld.Tests;

/// <summary>A filesystem journal for ecosystem tests: it performs exactly what a planned step
/// declares, against the absolute root the step names, so workspace and store tests observe the
/// same files the kernel would place. The real session, grants and recovery are exercised by the
/// module's own journal tests; this one keeps these tests about RimWorld's bytes and paths.</summary>
internal sealed class TestJournal : IRimWorldJournal
{
    /// <summary>Every application, so a test can assert a refused plan applied nothing.</summary>
    public List<IReadOnlyList<PlannedStep>> Applications { get; } = [];

    public void Apply(IReadOnlyList<PlannedStep> steps)
    {
        ArgumentNullException.ThrowIfNull(steps);
        foreach (var planned in steps)
        {
            var root = planned.Step.Root
                ?? throw new InvalidOperationException(
                    $"step '{planned.Step.Id.Value}' names no root");
            foreach (var effect in planned.Step.Effects.Where(effect => effect.Write))
            {
                var path = Path.Combine(
                    root, effect.Target.Replace('/', Path.DirectorySeparatorChar));
                if (EffectKinds.IsDelete(effect))
                {
                    if (File.Exists(path))
                        File.Delete(path);
                    continue;
                }
                var directory = Path.GetDirectoryName(path);
                if (!string.IsNullOrWhiteSpace(directory))
                    Directory.CreateDirectory(directory);
                File.WriteAllBytes(path, planned.Step.Body.Bytes.ToArray());
            }
        }
        Applications.Add(steps);
    }
}
