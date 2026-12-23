using System.Text.Json;
using System.Text.Json.Serialization;
using Re.Platform;
using Re.Product;
using Re.Sandbox.Guest;

namespace Re.Module.HoYo.Tests;

internal static class GuestTestJson
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
    };

    public static string Reply(object? value) =>
        GuestHostReplyCodec.Serialize(new GuestHostCallReply(
            true,
            value is null
                ? null
                : JsonSerializer.SerializeToElement(value, value.GetType(), Options)));
}

public sealed record HostCall(string Operation, string? ResourceId, string Arguments);

public sealed class FakeGuestHostTransport : IGuestHostTransport
{
    private readonly object _gate = new();
    private readonly List<HostCall> _calls = [];
    private readonly Dictionary<string, Func<string, string>> _handlers =
        new(StringComparer.Ordinal);

    public FakeGuestHostTransport(HoYoModuleTestProfile profile)
    {
        On("gate.launch", _ => GuestTestJson.Reply(new LaunchGateDecision(true)));
        On("process-session.start", _ => GuestTestJson.Reply(new
        {
            id = "session-1",
            processId = 777,
            hasExited = false,
            exitCode = (int?)null,
        }));
        On("external.handoff", _ =>
            GuestTestJson.Reply(new ExternalHandoffResult(true, ProcessId: 777)));
        On("external-play.begin", _ => GuestTestJson.Reply(new PlaySession(
            "session-1",
            profile.EcosystemId,
            profile.DisplayName,
            "install",
            "install",
            null,
            null,
            null,
            PlaySessionSources.External,
            PlayTrackingModes.External,
            PlaySessionStates.Running,
            DateTimeOffset.UnixEpoch,
            null,
            0,
            null,
            null,
            null,
            null,
            null)));
    }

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
            var value = JsonSerializer.Deserialize<T>(call.Arguments, GuestTestJson.Options);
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

public sealed class TempRoot : IDisposable
{
    public TempRoot(HoYoModuleTestProfile profile)
    {
        Root = Path.Combine(
            Path.GetTempPath(),
            $"re-{profile.ModuleId}-guest-runtime-tests",
            Guid.NewGuid().ToString("n"));
        Directory.CreateDirectory(Root);
        StateParent = Path.Combine(Root, "product-data", "module-state");
        State = Path.Combine(StateParent, profile.ModulePackageId);
        CacheParent = Path.Combine(Root, "product-cache", "module-cache");
        Cache = Path.Combine(CacheParent, profile.ModulePackageId);
        Home = Path.Combine(Root, "home");
        ProgramFiles = Path.Combine(Root, "program-files");
        ProgramFilesX86 = Path.Combine(Root, "program-files-x86");
        LocalAppData = Path.Combine(Root, "local-app-data");
        LauncherRoot = Path.Combine(Root, "hoyoplay");
        GameRoot = Path.Combine(Root, "games", profile.GuestGameFolder);
        DefaultGameRoot = Path.Combine(
            ProgramFiles, "HoYoPlay", "games", profile.GuestGameFolder);
        ProductData = Path.Combine(Root, "product-data");
        ProductConfig = Path.Combine(Root, "product-config");
        ProductCache = Path.Combine(Root, "product-cache");
        ProductRun = Path.Combine(Root, "product-run");
        foreach (var directory in new[]
                 {
                     State, Cache, Home, ProgramFiles, ProgramFilesX86, LocalAppData,
                     LauncherRoot, ProductData, ProductConfig, ProductCache, ProductRun,
                 })
        {
            Directory.CreateDirectory(directory);
        }
    }

    public string Root { get; }
    public string StateParent { get; }
    public string State { get; }
    public string CacheParent { get; }
    public string Cache { get; }
    public string Home { get; }
    public string ProgramFiles { get; }
    public string ProgramFilesX86 { get; }
    public string LocalAppData { get; }
    public string LauncherRoot { get; }
    public string GameRoot { get; }
    public string DefaultGameRoot { get; }
    public string ProductData { get; }
    public string ProductConfig { get; }
    public string ProductCache { get; }
    public string ProductRun { get; }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(Root))
                Directory.Delete(Root, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
