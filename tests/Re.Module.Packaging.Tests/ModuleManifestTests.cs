using System.Reflection;
using System.Text.Json;
using FluentAssertions;
using Re.Abi;
using Re.Application.Launching;
using Re.Application.Reconciliation;
using Re.Host;
using Re.Kernel;
using Re.Module.Sdk;
using Re.Module.Testing;
using Re.Platform;
using Re.Platform.Local;
using Re.Testing;

namespace Re.Module.Packaging.Tests;

/// <summary>Checks the package-facing metadata every official game module ships. The roster is
/// discovered from <c>games/*/modules/*/module.json</c>, so adding a game never requires editing
/// this test. Each discovered module is loaded, its manifest id/kind/distribution/version/entry and
/// host-contract stamp are checked, its child registry entry is compared, and registration runs
/// through <see cref="ModuleConformance"/> as a game module. No game is started.</summary>
public sealed class ModuleManifestTests
{
    [Fact]
    public void EveryGameManifestMatchesItsAssemblyRegistryEntryAndConformance()
    {
        var root = RepositoryRoot();
        var modules = DiscoverModules(root);
        modules.Should().NotBeEmpty("at least one game module must be packaged");
        modules.Select(module => module.Game).Should().OnlyHaveUniqueItems(
            "each game owns exactly one module manifest");
        modules.Select(module => module.Game).Should().Contain("hytale")
            .And.Contain("ss14", "both late additions must stay covered by the shared packager");

        var ids = new HashSet<string>(StringComparer.Ordinal);
        var temp = Path.Combine(
            Path.GetTempPath(), "re-module-packaging", Guid.NewGuid().ToString("n"));
        try
        {
            foreach (var module in modules)
            {
                var game = module.Game;
                using var manifest = JsonDocument.Parse(File.ReadAllText(module.ManifestPath));
                var value = manifest.RootElement;

                var id = value.GetProperty("id").GetString();
                id.Should().Be(game, "the manifest id names the game directory");
                ids.Add(id!).Should().BeTrue($"module id '{id}' must be unique");
                value.GetProperty("kind").GetString().Should().Be("game");
                value.GetProperty("distribution").GetString().Should().Be("registry");
                value.GetProperty("minHostApi").GetInt32().Should().Be(ModuleContract.Version);
                value.TryGetProperty("version", out var version).Should().BeTrue();
                var versionText = version.GetString();
                versionText.Should().NotBeNullOrWhiteSpace();

                var entry = value.GetProperty("entry").GetString();
                entry.Should().NotBeNullOrWhiteSpace();
                var assemblyFile = value.GetProperty("assembly").GetString()
                    ?? throw new InvalidOperationException($"{game} manifest has no assembly");
                var assembly = LoadModuleAssembly(module.Directory, assemblyFile);
                var type = assembly.GetType(entry!, throwOnError: false);
                type.Should().NotBeNull($"manifest entry '{entry}' must exist in {assemblyFile}");
                typeof(ILauncherModule).IsAssignableFrom(type).Should().BeTrue();
                var contract = assembly.GetCustomAttribute<LauncherModuleContractAttribute>();
                contract.Should().NotBeNull($"{game} must stamp the host contract");
                contract!.Version.Should().Be(ModuleContract.Version);

                var registryEntry = Path.Combine(
                    root, "games", game, "registries", game, "modules", $"{game}.json");
                File.Exists(registryEntry).Should().BeTrue($"{game} needs a child registry entry");
                using var registry = JsonDocument.Parse(File.ReadAllText(registryEntry));
                var registryValue = registry.RootElement;
                registryValue.GetProperty("id").GetString().Should().Be(id!);
                registryValue.GetProperty("kind").GetString().Should().Be("game");
                registryValue.GetProperty("minHostApi").GetInt32()
                    .Should().Be(ModuleContract.Version);
                registryValue.GetProperty("version").GetString().Should().Be(versionText!);
                var dependencies = registryValue.TryGetProperty("dependencies", out var dependenciesElement)
                    ? dependenciesElement.EnumerateArray()
                        .Select(item => item.GetProperty("id").GetString())
                        .Where(dependency => dependency is not null)
                        .ToArray()
                    : [];
                var after = value.TryGetProperty("after", out var afterElement)
                    ? afterElement.EnumerateArray()
                        .Select(item => item.GetString())
                        .Where(dependency => dependency is not null)
                        .ToArray()
                    : [];
                foreach (var dependency in after.OfType<string>())
                {
                    dependencies.Should().Contain(dependency,
                        $"the manifest's hard 'after' edge for {game} must be visible to the registry");
                }

                var settings = value.TryGetProperty("settings", out var settingsElement)
                    ? settingsElement.EnumerateArray()
                        .Select(item => item.GetString())
                        .OfType<string>()
                        .ToArray()
                    : [];
                var moduleRoot = Path.Combine(temp, game);
                Directory.CreateDirectory(moduleRoot);
                var services = Services(moduleRoot, settings);
                var instance = Activator.CreateInstance(type!);
                instance.Should().BeAssignableTo<ILauncherModule>();
                var launcherModule = (ILauncherModule)instance!;
                launcherModule.Id.Should().Be(id!);

                var report = ModuleConformance.Inspect(launcherModule, services, ModuleKind.Game);
                report.IsValid.Should().BeTrue(
                    $"{game}: " + string.Join("; ", report.Issues.Select(issue => issue.Message)));
                report.ModuleId.Should().Be(id!);
                report.Commands.Should().NotBeEmpty($"{game} must declare its product commands");
            }
        }
        finally
        {
            if (Directory.Exists(temp))
                Directory.Delete(temp, recursive: true);
        }
    }

    /// <summary>Builds the shared service bag a module resolves during registration. The superset is
    /// harmless: a module only reads the services it requires. Settings are scoped to the manifest
    /// declaration, so an undeclared read fails exactly as it would in production. Every path is
    /// under <paramref name="root"/>, including the SS14 root its registration creates.</summary>
    private static ModuleServices Services(string root, IReadOnlyList<string> settings)
    {
        var paths = new ProductPaths(
            Path.Combine(root, "data"),
            Path.Combine(root, "config"),
            Path.Combine(root, "cache"),
            Path.Combine(root, "run"));
        var store = new InMemoryStore();
        var events = new InMemoryEvents();
        var jobs = new InMemoryJobs();
        var secrets = new InMemorySecretVault();
        var services = new ModuleServices();
        services.Provide<IStore>(store);
        services.Provide<IEvents>(events);
        services.Provide<IJobs>(jobs);
        services.Provide<ISecretVault>(secrets);
        services.Provide(paths);
        services.Provide(new HttpClient(new TestHttpHandler()));
        services.Provide(new ModuleOptions(
            false,
            null,
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["RELIB_STEAM_ROOT"] = Path.Combine(root, "absent-steam-root"),
                ["RL_STEAM_ROOT"] = Path.Combine(root, "absent-steam-root"),
                ["RL_HYTALE_ROOT"] = Path.Combine(root, "hytale"),
                ["RL_HYTALE_GAME_DIR"] = Path.Combine(root, "absent-hytale-game"),
                ["RL_HYTALE_USER_DATA"] = Path.Combine(root, "hytale-user-data"),
                ["RL_HYTALE_JAVA"] = Path.Combine(root, "absent-java"),
                ["RL_RIMWORLD_DIR"] = Path.Combine(root, "absent-rimworld"),
                ["RL_RIMWORLD_CONFIG"] = Path.Combine(root, "absent-rimworld-config"),
                ["RL_SS14_ROOT"] = Path.Combine(root, "ss14"),
                ["RL_SS14_NO_DEFAULT_HUBS"] = "1",
            })
            .WithSettings(settings));
        services.Provide<IPlatformEnvironment>(new TestPlatformEnvironment());
        services.Provide<IJavaRuntimeProbe>(new TestJavaRuntimeProbe());
        var workspace = new KernelWorkspace(paths.KernelWorkspace);
        services.Provide(workspace);
        var host = new PluginHost(store, events, jobs, secrets);
        var reconciliation = new ReconciliationWorkflow(host, workspace);
        services.Provide(reconciliation);
        services.Provide<IReconciliationWorkflow>(reconciliation);
        var launch = new LaunchWorkflow(host, workspace, reconciliation);
        services.Provide(launch);
        services.Provide<ILaunchWorkflow>(launch);
        var accounts = new TestAccounts();
        accounts.ProvideTo(services);
        services.Provide<IAccountLaunchWorkflow>(
            new AccountLaunchWorkflow(accounts.Repository, accounts.Service, launch));
        return services;
    }

    private static Assembly LoadModuleAssembly(string moduleDirectory, string assemblyFile)
    {
        try
        {
            return Assembly.Load(Path.GetFileNameWithoutExtension(assemblyFile)!);
        }
        catch (FileNotFoundException)
        {
            foreach (var candidate in new[]
                     {
                         Path.Combine(moduleDirectory, assemblyFile),
                         Path.Combine(AppContext.BaseDirectory, assemblyFile),
                     })
            {
                if (File.Exists(candidate))
                    return Assembly.LoadFrom(candidate);
            }

            throw new InvalidOperationException(
                $"Could not load module assembly '{assemblyFile}' for {moduleDirectory}.");
        }
    }

    private static DiscoveredModule[] DiscoverModules(string root)
    {
        var gamesRoot = Path.Combine(root, "games");
        var discovered = new List<DiscoveredModule>();
        foreach (var gameDirectory in Directory.EnumerateDirectories(gamesRoot)
                     .OrderBy(path => path, StringComparer.Ordinal))
        {
            var modulesDirectory = Path.Combine(gameDirectory, "modules");
            if (!Directory.Exists(modulesDirectory))
                continue;
            foreach (var moduleDirectory in Directory.EnumerateDirectories(modulesDirectory)
                         .OrderBy(path => path, StringComparer.Ordinal))
            {
                var manifestPath = Path.Combine(moduleDirectory, "module.json");
                if (File.Exists(manifestPath))
                {
                    using var manifest = JsonDocument.Parse(File.ReadAllText(manifestPath));
                    if (!string.Equals(
                            manifest.RootElement.TryGetProperty("kind", out var kind)
                                ? kind.GetString()
                                : null,
                            "game",
                            StringComparison.Ordinal))
                    {
                        continue;
                    }
                    discovered.Add(new DiscoveredModule(
                        Path.GetFileName(gameDirectory)!, moduleDirectory, manifestPath));
                }
                else if (Directory.EnumerateFiles(moduleDirectory, "*.csproj").Any()
                    && !IsDeclaredComponentProject(gameDirectory, moduleDirectory))
                {
                    throw new InvalidOperationException(
                        $"{moduleDirectory} has a module project but no module.json; it would "
                        + "never be packaged or discovered by the gate unless a sibling package "
                        + "declares it in components.json.");
                }
            }
        }

        return [.. discovered];
    }

    /// <summary>A component project has no module.json of its own: it is an assembly carried by a
    /// sibling package's components.json. It is accepted here only when that declaration names the
    /// project's assembly; an orphan module project is still refused.</summary>
    private static bool IsDeclaredComponentProject(string gameDirectory, string moduleDirectory)
    {
        var project = Directory.EnumerateFiles(moduleDirectory, "*.csproj").Single();
        var assemblyName = System.Xml.Linq.XDocument.Load(project)
            .Descendants()
            .FirstOrDefault(element => element.Name.LocalName == "AssemblyName")?.Value
            ?? Path.GetFileNameWithoutExtension(project);
        var assemblyFile = assemblyName + ".dll";
        foreach (var declaration in Directory.EnumerateFiles(
                     Path.Combine(gameDirectory, "modules"),
                     "components.json",
                     SearchOption.AllDirectories))
        {
            using var document = JsonDocument.Parse(File.ReadAllText(declaration));
            if (!document.RootElement.TryGetProperty("components", out var components)
                || components.ValueKind != JsonValueKind.Array)
            {
                continue;
            }
            foreach (var component in components.EnumerateArray())
            {
                if (component.TryGetProperty("assembly", out var assembly)
                    && string.Equals(assembly.GetString(), assemblyFile, StringComparison.Ordinal))
                {
                    return true;
                }
            }
        }
        return false;
    }

    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "rook-games.slnx")))
                return directory.FullName;
            directory = directory.Parent;
        }
        throw new InvalidOperationException("Could not find rook-games.slnx above the test output.");
    }

    private sealed record DiscoveredModule(string Game, string Directory, string ManifestPath);
}
