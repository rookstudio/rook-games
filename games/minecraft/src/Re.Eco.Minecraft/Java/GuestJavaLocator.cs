using JavaHomes = Re.GameKit.JavaHomes;
using ReLib.Engine.Abstractions.Java;
using ReLib.Meta.Abstractions.Profiles;

namespace Re.Eco.Minecraft.Java;

// A confined worker cannot run java -version. Inspect the distribution's release metadata
// in the signed read-only runtime root. Only the supervised launch starts an executable.
internal sealed class GuestJavaLocator : IJavaRuntimeLocator
{
    private const string Root = "/usr/lib/jvm";

    public Task<JavaRuntimeResult?> InspectAsync(string javaPath, CancellationToken ct = default) =>
        Task.FromResult(Find(null, javaPath, ct));

    public Task<JavaRuntimeResult?> FindAnyAsync(CancellationToken ct = default) =>
        Task.FromResult(Find(null, null, ct));

    public Task<JavaRuntimeResult?> FindAsync(
        JavaRequirement requirement, CancellationToken ct = default) =>
        Task.FromResult(Find(requirement.MajorVersions, null, ct));

    private static JavaRuntimeResult? Find(IReadOnlyList<int>? majors, string? exact, CancellationToken ct)
    {
        if (!Directory.Exists(Root))
            return null;
        JavaRuntimeResult? best = null;
        foreach (var home in Directory.EnumerateDirectories(Root).Order(StringComparer.Ordinal))
        {
            ct.ThrowIfCancellationRequested();
            if (new DirectoryInfo(home).LinkTarget is not null)
                continue;
            var path = JavaHomes.Executable(home);
            if ((exact is not null && path != exact) || !File.Exists(path)
                || JavaHomes.ReadRelease(home) is not { } major
                || (majors is not null && majors.Count > 0 && !majors.Contains(major))
                || (best is not null && best.MajorVersion >= major))
                continue;
            best = new JavaRuntimeResult { JavaPath = path, MajorVersion = major, Version = $"{major}.0.0" };
        }
        return best;
    }
}
