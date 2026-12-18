using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using Microsoft.Data.Sqlite;
using Re.Eco.SS14;
using Re.Product;

namespace Re.Module.SS14.Tests;

/// <summary>Capability-level tests over the real module host: diagnostics, install verification
/// and the redial consent/identity rules.</summary>
public sealed class SS14ModuleCapabilityTests
{
    [Fact]
    public async Task TheOneGameContributionCarriesDiagnosticsAndVerify()
    {
        await using var fixture = await SS14ModuleFixture.StartAsync();
        var game = fixture.Host.Games.Should().ContainSingle().Subject;
        game.Should().BeAssignableTo<IDiagnostics>();
        game.Should().BeAssignableTo<IGameVerify>();
        game.Should().BeAssignableTo<IGameStatus>();
    }

    [Fact]
    public async Task ConfiguredBuildSourceNeverFallsBackToTheOfficialCdn()
    {
        await using var fixture = await SS14ModuleFixture.StartAsync(options => options with
        {
            BuildsUrl = "https://fork.test/manifest.json",
            Rid = "linux-x64",
        });
        fixture.Http.Map(
            "https://robust-builds.cdn.spacestation14.com/manifest.json",
            JsonSerializer.Serialize(new Dictionary<string, object>
            {
                ["298.0.0"] = new
                {
                    insecure = false,
                    platforms = new Dictionary<string, object>
                    {
                        ["linux-x64"] = new { url = "https://robust-builds.test/engine.zip" },
                    },
                },
            }),
            contentType: "application/json");

        var run = await fixture.Host.RunAsync(
            "--json", "ss14", "engine", "install", "298.0.0", "--allow-download");

        run.Succeeded.Should().BeFalse();
        SS14ModuleFixture.Error(run.StandardOutput).GetProperty("code").GetString()
            .Should().Be("ss14.manifest-unreachable");
        fixture.Http.Requests.Should().OnlyContain(request =>
            request.RequestUri!.Host == "fork.test",
            "a configured fork is the only build source");
    }

    [Fact]
    public async Task ConfiguredModuleSourceNeverFallsBackToTheOfficialCdn()
    {
        await using var fixture = await SS14ModuleFixture.StartAsync(options => options with
        {
            ModulesUrl = "https://fork.test/modules.json",
            Rid = "linux-x64",
        });
        SeedEngine(fixture, "298.0.0", "cached engine"u8.ToArray());
        fixture.Http.Map(
            "https://robust-builds.cdn.spacestation14.com/modules.json",
            JsonSerializer.Serialize(new
            {
                modules = new Dictionary<string, object>
                {
                    ["Robust.Client.WebView"] = new
                    {
                        versions = new Dictionary<string, object>
                        {
                            ["1.0.0"] = new
                            {
                                insecure = false,
                                platforms = new Dictionary<string, object>
                                {
                                    ["linux-x64"] = new { url = "https://official.test/module.zip" },
                                },
                            },
                        },
                    },
                },
            }),
            contentType: "application/json");

        var run = await fixture.Host.RunAsync(
            "--json", "ss14", "engine", "install", "298.0.0",
            "--module", "Robust.Client.WebView", "--allow-download");

        run.Succeeded.Should().BeFalse();
        SS14ModuleFixture.Error(run.StandardOutput).GetProperty("code").GetString()
            .Should().Be("ss14.manifest-unreachable");
        fixture.Http.Requests.Should().OnlyContain(request =>
            request.RequestUri!.Host == "fork.test",
            "a configured module source is the only module source");
    }

    [Fact]
    public async Task DiagnosticsReadTheClientLogTheLauncherJournalAndTheContentDatabase()
    {
        await using var fixture = await SS14ModuleFixture.StartAsync();
        var logs = Path.Combine(fixture.Root, "logs");
        Directory.CreateDirectory(logs);
        await File.WriteAllTextAsync(
            Path.Combine(logs, "client-20261213-120000-1.log"),
            string.Join('\n',
                "[rook] redial-reason=following a friend",
                "[rook] native-load-failed name=libe_sqlite3.so reason=load access_token=secret-token",
                "[rook] session-failed error=example"));
        var journal = new SS14LauncherJournal(fixture.Root);
        journal.Append("ss14.auth-required", "The server requires an account.", "rl ss14 account add --username NAME");
        journal.Append("ss14.download-failed", "The engine archive download failed.");
        journal.Append("ss14.server-unreachable", "The server could not be reached.");
        await AddBrokenContentVersionAsync(fixture);

        var diagnostics = fixture.Host.Games.Should().ContainSingle().Subject
            .Should().BeAssignableTo<IDiagnostics>().Subject;
        var sources = await diagnostics.ListSourcesAsync(ContentInstanceIds.Single);
        sources.Select(source => source.Id)
            .Should().BeEquivalentTo("session-log", "launcher-log", "content-db");

        var report = await diagnostics.DiagnoseAsync(new DiagnosticRequest(ContentInstanceIds.Single));

        var codes = report.Findings.Select(finding => finding.Code).ToArray();
        codes.Should().Contain([
            SS14DiagnosticGame.NativeLoaderFailed,
            SS14DiagnosticGame.AuthTokenMissing,
            SS14DiagnosticGame.DownloadFailed,
            SS14DiagnosticGame.ServerConnectionFailed,
            SS14DiagnosticGame.ContentIntegrityFailed,
        ]);
        report.Findings.Should().OnlyContain(finding => !string.IsNullOrWhiteSpace(finding.Next));
        var evidence = report.Findings
            .SelectMany(finding => finding.Evidence)
            .Select(item => item.Excerpt)
            .ToArray();
        evidence.Should().Contain(excerpt => excerpt.Contains("[redacted]", StringComparison.Ordinal));
        evidence.Should().NotContain(excerpt => excerpt.Contains("secret-token", StringComparison.Ordinal));

        var onlyLog = await diagnostics.DiagnoseAsync(
            new DiagnosticRequest(ContentInstanceIds.Single, SourceId: "session-log"));
        onlyLog.Findings.Select(finding => finding.Code)
            .Should().ContainSingle().Which.Should().Be(SS14DiagnosticGame.NativeLoaderFailed);
    }

    [Fact]
    public async Task DiagnosticsRefuseAnUnknownInstance()
    {
        await using var fixture = await SS14ModuleFixture.StartAsync();
        var diagnostics = fixture.Host.Games.Should().ContainSingle().Subject
            .Should().BeAssignableTo<IDiagnostics>().Subject;

        var action = () => diagnostics.ListSourcesAsync("missing");

        (await action.Should().ThrowAsync<DiagnosticException>())
            .Which.Code.Should().Be(DiagnosticErrorCodes.NoInstance);
    }

    [Fact]
    public async Task VerifyFindsADamagedEngineAndRepairRestoresTheSameVersion()
    {
        await using var fixture = await SS14ModuleFixture.StartAsync(options => options with
        {
            BuildsUrl = "https://builds.test/manifest.json",
            Rid = "linux-x64",
        });
        SeedEngine(fixture, "298.0.0", "bad engine"u8.ToArray(), sha256: Hash("good engine"u8.ToArray()));
        MapEngine(fixture, "298.0.0", "good engine"u8.ToArray());
        var verify = fixture.Host.Games.Should().ContainSingle().Subject
            .Should().BeAssignableTo<IGameVerify>().Subject;

        var found = await verify.VerifyAsync(ContentInstanceIds.Single);
        found.Complete.Should().BeFalse();
        found.ChecksKind.Should().Be(SS14VerifyGame.CheckedKind);
        found.Findings.Should().ContainSingle(finding =>
            finding.Kind == "mismatch"
            && finding.Path == Path.Combine(fixture.Root, "engines", "298.0.0.zip"));

        var repaired = await verify.RepairAsync(new GameRepairRequest(
            InstanceId: ContentInstanceIds.Single, Confirmed: true, AllowDownload: true));

        repaired.Complete.Should().BeTrue(string.Join("; ", repaired.Warnings));
        repaired.Repaired.Should().Be(1);
        repaired.Findings.Should().ContainSingle(finding => finding.Repaired);
        fixture.Http.Requests.Should().Contain(request =>
            request.RequestUri!.AbsolutePath == "/engine.zip");
        var install = ReadEngine(fixture, "298.0.0");
        install.Sha256.Should().Be(Hash("good engine"u8.ToArray()));
        (await verify.VerifyAsync(ContentInstanceIds.Single)).Complete.Should().BeTrue();
    }

    [Fact]
    public async Task RepairWithoutDownloadConsentLeavesTheDamagedEngineAlone()
    {
        await using var fixture = await SS14ModuleFixture.StartAsync(options => options with
        {
            BuildsUrl = "https://builds.test/manifest.json",
            Rid = "linux-x64",
        });
        SeedEngine(fixture, "298.0.0", "bad engine"u8.ToArray(), sha256: new string('0', 64));
        var verify = fixture.Host.Games.Should().ContainSingle().Subject
            .Should().BeAssignableTo<IGameVerify>().Subject;

        var repaired = await verify.RepairAsync(new GameRepairRequest(
            InstanceId: ContentInstanceIds.Single, Confirmed: true, AllowDownload: false));

        repaired.Repaired.Should().Be(0);
        repaired.Complete.Should().BeFalse();
        repaired.Warnings.Should().Contain(warning => warning.Contains(
            "--allow-download", StringComparison.Ordinal));
        fixture.Http.Requests.Should().BeEmpty("repair without a download grant never fetches");
        File.Exists(Path.Combine(fixture.Root, "engines", "298.0.0.zip")).Should().BeTrue();
    }

    [Fact]
    public async Task RepairNeverFollowsARedirectToAnotherEngineVersion()
    {
        await using var fixture = await SS14ModuleFixture.StartAsync(options => options with
        {
            BuildsUrl = "https://builds.test/manifest.json",
            Rid = "linux-x64",
        });
        SeedEngine(fixture, "298.0.0", "bad engine"u8.ToArray(), sha256: new string('0', 64));
        var archive = "good engine"u8.ToArray();
        var hash = Hash(archive);
        fixture.Http.Map(
            "https://builds.test/manifest.json",
            JsonSerializer.Serialize(new Dictionary<string, object>
            {
                ["298.0.0"] = new
                {
                    insecure = false,
                    redirect = "299.0.0",
                    platforms = new Dictionary<string, object>(),
                },
                ["299.0.0"] = new
                {
                    insecure = false,
                    platforms = new Dictionary<string, object>
                    {
                        ["linux-x64"] = new { url = "https://builds.test/engine.zip", sha256 = hash },
                    },
                },
            }),
            contentType: "application/json");
        var verify = fixture.Host.Games.Should().ContainSingle().Subject
            .Should().BeAssignableTo<IGameVerify>().Subject;

        var repaired = await verify.RepairAsync(new GameRepairRequest(
            InstanceId: ContentInstanceIds.Single, Confirmed: true, AllowDownload: true));

        repaired.Repaired.Should().Be(0);
        repaired.Warnings.Should().Contain(warning => warning.Contains(
            "move engine 298.0.0", StringComparison.Ordinal));
        File.Exists(Path.Combine(fixture.Root, "engines", "298.0.0.zip")).Should().BeTrue();
        File.Exists(Path.Combine(fixture.Root, "engines", "299.0.0.zip")).Should().BeFalse();
        fixture.Http.Requests.Should().NotContain(request =>
            request.RequestUri!.AbsolutePath == "/engine.zip");
    }

    [Fact]
    public async Task VerifyChecksTheEngineModulesTheSelectedContentPins()
    {
        await using var fixture = await SS14ModuleFixture.StartAsync(options => options with
        {
            BuildsUrl = "https://builds.test/manifest.json",
            ModulesUrl = "https://builds.test/modules.json",
            Rid = "linux-x64",
        });
        await AddContentVersionWithModuleAsync(fixture, "Robust.Client.WebView", "3.0.0");
        var verify = fixture.Host.Games.Should().ContainSingle().Subject
            .Should().BeAssignableTo<IGameVerify>().Subject;

        var missing = await verify.VerifyAsync(ContentInstanceIds.Single);
        var modulePath = Path.Combine(
            fixture.Root, "modules", "Robust.Client.WebView", "3.0.0");
        missing.Findings.Should().Contain(finding =>
            finding.Kind == "missing" && finding.Path == modulePath);

        MapModule(fixture, "Robust.Client.WebView", "3.0.0");
        var repaired = await verify.RepairAsync(new GameRepairRequest(
            InstanceId: ContentInstanceIds.Single, Confirmed: true, AllowDownload: true));
        repaired.Repaired.Should().Be(1);
        Directory.Exists(modulePath).Should().BeTrue();
        File.Exists(Path.Combine(modulePath, ".installed.json")).Should().BeTrue();
    }

    [Fact]
    public async Task VerifyAndRepairRemoveADamagedContentVersionForSameVersionRedownload()
    {
        await using var fixture = await SS14ModuleFixture.StartAsync();
        await AddBrokenContentVersionAsync(fixture);
        var verify = fixture.Host.Games.Should().ContainSingle().Subject
            .Should().BeAssignableTo<IGameVerify>().Subject;

        var found = await verify.VerifyAsync(ContentInstanceIds.Single);
        found.Findings.Should().Contain(finding =>
            finding.Kind == "missing" && finding.Path == Path.Combine(fixture.Root, "content.db"));

        var repaired = await verify.RepairAsync(new GameRepairRequest(
            InstanceId: ContentInstanceIds.Single, Confirmed: true, AllowDownload: false));

        repaired.Complete.Should().BeTrue();
        repaired.Warnings.Should().Contain(warning => warning.Contains(
            "same server version", StringComparison.Ordinal));
        repaired.Findings.Should().Contain(finding => finding.Message.Contains(
            "removed for re-download", StringComparison.Ordinal));
        (await verify.VerifyAsync(ContentInstanceIds.Single)).Findings.Should().BeEmpty();
    }

    [Fact]
    public async Task RedialRefusesAChangedPrivacyPolicyWithANamedNext()
    {
        await using var fixture = await SS14ModuleFixture.StartAsync(
            options => options with { NoDefaultHubs = true });
        fixture.MapPolicyServer("ss14://policy.example:1212", "privacy", "2.0");
        var token = "C" + Convert.ToHexString(
            Encoding.UTF8.GetBytes("ss14://policy.example:1212"));

        var run = await fixture.Host.RunAsync("--json", "ss14", "redial", "--", ":RedialWait", token);

        run.Succeeded.Should().BeFalse();
        var error = SS14ModuleFixture.Error(run.StandardOutput);
        error.GetProperty("code").GetString().Should().Be("ss14.privacy-policy");
        error.GetProperty("message").GetString().Should().NotContain("--accept-policy");
        SS14ModuleFixture.Payload(run.StandardOutput).GetProperty("next").GetString()
            .Should().Contain("--accept-policy");
        File.Exists(Path.Combine(fixture.Root, "logs", SS14LauncherJournal.FileName))
            .Should().BeTrue();
    }

    private static async Task AddBrokenContentVersionAsync(SS14ModuleFixture fixture)
    {
        var store = new SS14ContentStore(
            fixture.Http.CreateClient(), new SS14ContentOptions { Root = fixture.Root });
        await store.InitializeAsync();
        await using var connection = new SqliteConnection($"Data Source={store.DatabasePath}");
        await connection.OpenAsync();
        using var version = connection.CreateCommand();
        version.CommandText = """
            INSERT INTO ContentVersion (Hash, ForkId, ForkVersion, LastUsed)
            VALUES (@Hash, 'fork', '1.0.0', @Now);
            SELECT last_insert_rowid();
            """;
        version.Parameters.AddWithValue("@Hash", new byte[32]);
        version.Parameters.AddWithValue("@Now", DateTimeOffset.UtcNow.ToString("O"));
        var id = (long)(await version.ExecuteScalarAsync())!;
        using var manifest = connection.CreateCommand();
        manifest.CommandText = """
            INSERT INTO ContentManifest (VersionId, Path, ContentId)
            VALUES (@Id, 'Resources/missing.txt', 999999)
            """;
        manifest.Parameters.AddWithValue("@Id", id);
        await manifest.ExecuteNonQueryAsync();
    }

    private static async Task AddContentVersionWithModuleAsync(
        SS14ModuleFixture fixture,
        string name,
        string version)
    {
        var store = new SS14ContentStore(
            fixture.Http.CreateClient(), new SS14ContentOptions { Root = fixture.Root });
        await store.InitializeAsync();
        await using var connection = new SqliteConnection($"Data Source={store.DatabasePath}");
        await connection.OpenAsync();
        using var create = connection.CreateCommand();
        create.CommandText = """
            INSERT INTO ContentVersion (Hash, ForkId, ForkVersion, LastUsed)
            VALUES (@Hash, 'fork', '1.0.0', @Now);
            SELECT last_insert_rowid();
            """;
        create.Parameters.AddWithValue("@Hash", new byte[32]);
        create.Parameters.AddWithValue("@Now", DateTimeOffset.UtcNow.ToString("O"));
        var id = (long)(await create.ExecuteScalarAsync())!;
        using var dependency = connection.CreateCommand();
        dependency.CommandText = """
            INSERT INTO ContentEngineDependency (VersionId, ModuleName, ModuleVersion)
            VALUES (@Id, 'Robust', '298.0.0'), (@Id, @Name, @Version)
            """;
        dependency.Parameters.AddWithValue("@Id", id);
        dependency.Parameters.AddWithValue("@Name", name);
        dependency.Parameters.AddWithValue("@Version", version);
        await dependency.ExecuteNonQueryAsync();
    }

    private static void MapEngine(
        SS14ModuleFixture fixture,
        string version,
        byte[] archive)
    {
        var hash = Hash(archive);
        fixture.Http.Map(
            "https://builds.test/manifest.json",
            JsonSerializer.Serialize(new Dictionary<string, object>
            {
                [version] = new
                {
                    insecure = false,
                    platforms = new Dictionary<string, object>
                    {
                        ["linux-x64"] = new
                        {
                            url = "https://builds.test/engine.zip",
                            sha256 = hash,
                        },
                    },
                },
            }),
            contentType: "application/json");
        fixture.Http.Map(
            request => request.RequestUri == new Uri("https://builds.test/engine.zip"),
            _ => new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(archive),
            });
    }

    private static void MapModule(
        SS14ModuleFixture fixture,
        string name,
        string version)
    {
        byte[] archive;
        using (var buffer = new MemoryStream())
        {
            using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
            {
                using var writer = new StreamWriter(zip.CreateEntry(name + ".dll").Open());
                writer.Write("module");
            }
            archive = buffer.ToArray();
        }
        var hash = Hash(archive);
        fixture.Http.Map(
            "https://builds.test/modules.json",
            JsonSerializer.Serialize(new
            {
                modules = new Dictionary<string, object>
                {
                    [name] = new
                    {
                        versions = new Dictionary<string, object>
                        {
                            [version] = new
                            {
                                insecure = false,
                                platforms = new Dictionary<string, object>
                                {
                                    ["linux-x64"] = new
                                    {
                                        url = "https://builds.test/module.zip",
                                        sha256 = hash,
                                    },
                                },
                            },
                        },
                    },
                },
            }),
            contentType: "application/json");
        fixture.Http.Map(
            request => request.RequestUri == new Uri("https://builds.test/module.zip"),
            _ => new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(archive),
            });
    }

    private static void SeedEngine(
        SS14ModuleFixture fixture,
        string version,
        byte[] archive,
        string? sha256 = null)
    {
        var engines = Path.Combine(fixture.Root, "engines");
        Directory.CreateDirectory(engines);
        var path = Path.Combine(engines, version + ".zip");
        File.WriteAllBytes(path, archive);
        var install = new SS14EngineInstall(
            version,
            path,
            sha256 ?? Hash(archive),
            string.Empty,
            DateTimeOffset.UtcNow)
        {
            Present = true,
            Bytes = archive.Length,
        };
        File.WriteAllText(
            Path.Combine(engines, version + ".json"),
            JsonSerializer.Serialize(install, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
    }

    private static SS14EngineInstall ReadEngine(SS14ModuleFixture fixture, string version) =>
        JsonSerializer.Deserialize<SS14EngineInstall>(
            File.ReadAllText(Path.Combine(fixture.Root, "engines", version + ".json")),
            new JsonSerializerOptions(JsonSerializerDefaults.Web))!;

    private static string Hash(byte[] data) =>
        Convert.ToHexString(SHA256.HashData(data));
}
