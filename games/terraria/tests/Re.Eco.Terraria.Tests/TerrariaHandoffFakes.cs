using Re.Platform;

namespace Re.Eco.Terraria.Tests;

/// <summary>Captures external handoff requests instead of starting Steam or opening a URI. Tests
/// inspect the exact request and may script Workshop side effects through <see cref="OnRequest"/>.</summary>
internal sealed class FakeExternalHandoff : IExternalHandoff
{
    public List<ExternalHandoffRequest> Requests { get; } = [];

    public bool Accept { get; set; } = true;

    public string Error { get; set; } = "Steam did not start.";

    public Action<ExternalHandoffRequest>? OnRequest { get; set; }

    public Task<ExternalHandoffResult> HandoffAsync(
        ExternalHandoffRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        Requests.Add(request);
        OnRequest?.Invoke(request);
        return Task.FromResult(Accept
            ? new ExternalHandoffResult(true, ProcessId: 4321)
            : new ExternalHandoffResult(false, "external.start-failed", Error));
    }
}

internal sealed class StubProcessQuery : IProcessQuery
{
    private readonly Dictionary<string, int[]> _names = new(StringComparer.Ordinal);

    public StubProcessQuery Running(string name, params int[] processIds)
    {
        _names[name] = processIds;
        return this;
    }

    public ProcessQueryResult Find(string processName) =>
        _names.TryGetValue(processName, out var ids)
            ? new ProcessQueryResult(ids.Length > 0, ids)
            : new ProcessQueryResult(false, []);

    public ProcessQueryResult Find(ProcessQuerySpec query)
    {
        ArgumentNullException.ThrowIfNull(query);
        var ids = new SortedSet<int>();
        foreach (var name in query.Names ?? [])
        {
            if (_names.TryGetValue(name, out var named))
            {
                foreach (var id in named)
                    ids.Add(id);
            }
        }
        return ids.Count == 0
            ? new ProcessQueryResult(false, [])
            : new ProcessQueryResult(true, [.. ids]);
    }
}
