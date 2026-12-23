using System.Text.Json;
using System.Text.Json.Serialization;
using Re.Sandbox.Guest;

namespace Re.Games.Tests.Support;

/// <summary>One host call recorded by <see cref="FakeGuestHostTransport"/>.</summary>
internal sealed record HostCall(string Operation, string? ResourceId, string Arguments);

/// <summary>In-memory guest host transport shared by game guest-runtime tests. Per-game tests
/// derive from it to keep their default handlers and extra inspection helpers.</summary>
internal class FakeGuestHostTransport : IGuestHostTransport
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        MaxDepth = 64,
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly object _gate = new();
    private readonly List<HostCall> _calls = [];
    private readonly Dictionary<string, Func<string, string>> _handlers =
        new(StringComparer.Ordinal);

    public IReadOnlyList<HostCall> Calls
    {
        get
        {
            lock (_gate)
                return [.. _calls];
        }
    }

    public FakeGuestHostTransport On(string operation, Func<string, string> handler)
    {
        lock (_gate)
            _handlers[operation] = handler;
        return this;
    }

    public IReadOnlyList<T> Decode<T>(string operation)
    {
        var results = new List<T>();
        foreach (var call in Calls.Where(call => call.Operation == operation))
        {
            var value = JsonSerializer.Deserialize<T>(call.Arguments, Json);
            if (value is not null)
                results.Add(value);
        }
        return results;
    }

    public ValueTask<string> CallAsync(
        string operation,
        string? resourceId,
        string arguments,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        Func<string, string>? handler;
        lock (_gate)
        {
            _calls.Add(new HostCall(operation, resourceId, arguments));
            _handlers.TryGetValue(operation, out handler);
        }
        if (handler is null)
            throw new InvalidOperationException($"Unexpected host call '{operation}'.");
        return ValueTask.FromResult(handler(arguments));
    }
}

/// <summary>Base temp root that owns the unique directory and removes it on dispose.</summary>
internal abstract class GuestRuntimeTempRoot : IDisposable
{
    protected GuestRuntimeTempRoot(string suite)
    {
        Root = Path.Combine(
            Path.GetTempPath(),
            suite,
            Guid.NewGuid().ToString("n"));
        Directory.CreateDirectory(Root);
    }

    public string Root { get; }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(Root))
                Directory.Delete(Root, recursive: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // A leftover temp tree is not a test failure.
        }
    }
}
