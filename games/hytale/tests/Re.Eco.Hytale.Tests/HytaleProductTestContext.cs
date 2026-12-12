using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Re.Abi;
using Re.Module.Testing;
using Re.Testing;

namespace Re.Eco.Hytale.Tests;

/// <summary>A deterministic execution context for a product operation that never prompts.</summary>
internal sealed class HytaleProductTestContext : IExecutionContext
{
    public PluginId Caller { get; } = new("re.eco.hytale.tests");

    public ILogger Log { get; } = NullLogger.Instance;

    public IJobs Jobs { get; } = new InMemoryJobs();

    public IPrompt Prompt { get; } = new TestPrompt();

    public IServiceProvider Services { get; } = new EmptyServices();

    private sealed class EmptyServices : IServiceProvider
    {
        public object? GetService(Type serviceType) => null;
    }
}
