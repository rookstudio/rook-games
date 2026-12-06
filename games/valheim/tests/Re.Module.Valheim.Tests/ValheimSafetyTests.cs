using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using Re.Eco.Valheim;
using Re.Product.Sharing;

namespace Re.Module.Valheim.Tests;

/// <summary>Share-adapter consent, archive containment and refusal paths exercised through the real
/// host registration, command dispatcher and adapter instances.</summary>
public sealed class ValheimSafetyTests
{
    [Fact]
    public async Task ShareCapturePreviewAndFingerprintRoundTripTheActiveProfile()
    {
        await using var fixture = await ModuleFixture.StartAsync();
        var list = await fixture.Host.RunAsync("valheim", "profiles", "list");
        list.Succeeded.Should().BeTrue(list.StandardOutput + list.StandardError);
        var share = Share(fixture);

        var target = (await share.ListTargetsAsync()).Should().ContainSingle().Subject;
        target.Id.Should().Be(ValheimProfileNames.DefaultName);
        target.GameId.Should().Be("eco:valheim");
        target.ContentCount.Should().Be(0);

        var capture = await share.CaptureAsync(
            new ShareCaptureRequest(target, "Shared", null, null, IncludeUserFiles: false));
        capture.Payload.Kind.Should().Be(ValheimShareGame.PayloadKind);
        capture.Attachments.Should().BeEmpty();
        using (var payload = JsonDocument.Parse(capture.Payload.Json))
        {
            payload.RootElement.GetProperty("profileName").GetString()
                .Should().Be(ValheimProfileNames.DefaultName);
            payload.RootElement.GetProperty("packages").GetArrayLength().Should().Be(0);
        }

        (await share.FingerprintAsync(ValheimProfileNames.DefaultName)).Should().NotBeNull();
        (await share.FingerprintAsync("missing")).Should().BeNull();

        var preview = await share.PreviewAsync(
            new SharePreviewRequest(Document(capture.Payload, []), null, Replace: false));
        preview.CanApply.Should().BeTrue(string.Join("; ", preview.Conflicts));
        preview.Conflicts.Should().BeEmpty();
        preview.Steps.Should().Contain(step => step.Contains("Create profile", StringComparison.Ordinal));
        preview.Steps.Should().Contain(step => step.Contains("Activate profile", StringComparison.Ordinal));
        fixture.Handler.Requests.Should().Be(0);

        Func<Task> wrongKind = () => share.PreviewAsync(new SharePreviewRequest(
            Document(new ShareGamePayload("other.game", "{}"), []), null, Replace: false));
        var refusal = await wrongKind.Should().ThrowAsync<ShareException>();
        refusal.Which.Code.Should().Be(ShareCodes.InvalidProfile);
    }

    [Fact]
    public async Task ShareApplyHonoursWriteNetworkAndUserDataConsent()
    {
        await using var fixture = await ModuleFixture.StartAsync();
        await fixture.Host.RunAsync("valheim", "profiles", "list");
        var share = Share(fixture);
        var target = (await share.ListTargetsAsync()).Single();
        var capture = await share.CaptureAsync(
            new ShareCaptureRequest(target, "Shared", null, null, IncludeUserFiles: false));
        var bytes = Encoding.UTF8.GetBytes("[General]\nkey = value\n");
        var attachment = Attachment("BepInEx/config/Test.cfg", bytes);
        var document = Document(capture.Payload, [attachment]);

        var noWrite = await share.ApplyAsync(new ShareApplyRequest(
            document, LocalTargetId: null, AllowNetwork: false, AllowWrite: false,
            AllowUserData: false, Replace: false, Force: false, LocalTargetName: null));
        noWrite.Succeeded.Should().BeFalse();
        noWrite.Detail.Should().Contain("not allowed");

        var noNetwork = await share.ApplyAsync(new ShareApplyRequest(
            Document(Packages(("Jotunn", "Jotunn", "2.30.3")), []),
            LocalTargetId: "netless", AllowNetwork: false, AllowWrite: true,
            AllowUserData: false, Replace: false, Force: false, LocalTargetName: null));
        noNetwork.Succeeded.Should().BeFalse();
        noNetwork.Detail.Should().Contain("network consent");
        Directory.Exists(fixture.ProfilePath("netless")).Should().BeFalse();

        var skipped = await share.ApplyAsync(new ShareApplyRequest(
            document, LocalTargetId: "kept", AllowNetwork: false, AllowWrite: true,
            AllowUserData: false, Replace: false, Force: false, LocalTargetName: null));
        skipped.Succeeded.Should().BeTrue(skipped.Detail);
        File.Exists(Path.Combine(
                fixture.ProfilePath("kept"), "BepInEx", "config", "Test.cfg"))
            .Should().BeFalse();
        skipped.Warnings.Should().Contain(warning =>
            warning.Contains("user data", StringComparison.Ordinal));

        var written = await share.ApplyAsync(new ShareApplyRequest(
            document, LocalTargetId: "withuser", AllowNetwork: false, AllowWrite: true,
            AllowUserData: true, Replace: false, Force: false, LocalTargetName: null));
        written.Succeeded.Should().BeTrue(written.Detail);
        var config = Path.Combine(
            fixture.ProfilePath("withuser"), "BepInEx", "config", "Test.cfg");
        File.Exists(config).Should().BeTrue();
        File.ReadAllBytes(config).Should().Equal(bytes);
    }

    [Fact]
    public async Task ShareApplySurfacesAThunderstoreFailureAsAResult()
    {
        await using var fixture = await ModuleFixture.StartAsync();
        await fixture.Host.RunAsync("valheim", "profiles", "list");
        var share = Share(fixture);

        var result = await share.ApplyAsync(new ShareApplyRequest(
            Document(Packages(("Nope", "Nope", "1.0.0")), []),
            LocalTargetId: null, AllowNetwork: true, AllowWrite: true,
            AllowUserData: false, Replace: false, Force: false, LocalTargetName: null));

        result.Succeeded.Should().BeFalse();
        result.Detail.Should().Contain("Thunderstore");
        fixture.Handler.Requests.Should().BeGreaterThan(0);
    }

    [Fact]
    public async Task ShareAdaptersHonourCancellation()
    {
        await using var fixture = await ModuleFixture.StartAsync();
        await fixture.Host.RunAsync("valheim", "profiles", "list");
        var share = Share(fixture);
        var target = (await share.ListTargetsAsync()).Single();
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();

        Func<Task> capture = () => share.CaptureAsync(
            new ShareCaptureRequest(target, "Shared", null, null, false), cancelled.Token);
        await capture.Should().ThrowAsync<OperationCanceledException>();

        Func<Task> apply = () => share.ApplyAsync(
            new ShareApplyRequest(
                Document(Packages(), []), LocalTargetId: null, AllowNetwork: false,
                AllowWrite: true, AllowUserData: false, Replace: false, Force: false,
                LocalTargetName: null),
            cancelled.Token);
        await apply.Should().ThrowAsync<OperationCanceledException>();
        Directory.Exists(fixture.ProfilePath("share-shared-r1")).Should().BeFalse();
    }

    [Fact]
    public async Task ModsInstallRejectsAnArchiveThatEscapesTheProfile()
    {
        await using var fixture = await ModuleFixture.StartAsync();
        fixture.Handler.Cdn["/jotunn.zip"] = TestZips.Mod(("../escape.dll", "evil"));

        var run = await fixture.Host.RunAsync(
            "valheim", "mods", "install", "Jotunn", "--allow-network", "--allow-write");

        run.Succeeded.Should().BeFalse();
        (run.StandardOutput + run.StandardError).Should().Contain("escapes the destination");
        File.Exists(Path.Combine(fixture.Data, "valheim", "escape.dll")).Should().BeFalse();
        File.Exists(Path.Combine(fixture.Data, "valheim", "profiles", "escape.dll"))
            .Should().BeFalse();
        var document = JsonSerializer.Deserialize<ValheimProfileDocument>(
            File.ReadAllText(Path.Combine(fixture.ProfilePath(), "profile.json")),
            new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
        document.Packages.Should().BeEmpty();
    }

    [Fact]
    public async Task LoaderDownloadFailureLeavesNoPartialInstall()
    {
        await using var fixture = await ModuleFixture.StartAsync();
        fixture.Handler.Failures.Add("/loader.zip");

        var run = await fixture.Host.RunAsync(
            "valheim", "loader", "install", "--allow-network", "--allow-write");

        run.Succeeded.Should().BeFalse();
        (run.StandardOutput + run.StandardError).Should().Contain("Thunderstore");
        File.Exists(Path.Combine(fixture.Data, "valheim", "loader.json")).Should().BeFalse();
        File.Exists(Path.Combine(
                fixture.GameDirectory, "BepInEx", "core", "BepInEx.Preloader.dll"))
            .Should().BeFalse();
    }

    [Fact]
    public async Task ModsOutdatedAndUpdateRefuseWithoutConsentBeforeAnyRequest()
    {
        await using var fixture = await ModuleFixture.StartAsync();

        var outdated = await fixture.Host.RunAsync("valheim", "mods", "outdated");
        outdated.Succeeded.Should().BeFalse();
        (outdated.StandardOutput + outdated.StandardError).Should().Contain("--allow-network");
        fixture.Handler.Requests.Should().Be(0);

        var update = await fixture.Host.RunAsync("valheim", "mods", "update", "all");
        update.Succeeded.Should().BeFalse();
        (update.StandardOutput + update.StandardError).Should().Contain("--allow-network");
        fixture.Handler.Requests.Should().Be(0);
    }

    [Fact]
    public async Task ProfileCommandsRejectTraversalNamesAndMissingConsent()
    {
        await using var fixture = await ModuleFixture.StartAsync();
        var profilesRoot = Path.Combine(fixture.Data, "valheim", "profiles");
        var escaped = Path.GetFullPath(Path.Combine(profilesRoot, "..", "escape"));

        var create = await fixture.Host.RunAsync("valheim", "profiles", "create", "../escape");
        create.Succeeded.Should().BeFalse();
        Directory.Exists(escaped).Should().BeFalse();

        var destination = Path.Combine(fixture.Data, "exported.json");
        var export = await fixture.Host.RunAsync(
            "valheim", "profiles", "export", "default", destination);
        export.Succeeded.Should().BeFalse();
        File.Exists(destination).Should().BeFalse();

        var malformed = Path.Combine(fixture.Data, "malformed.json");
        await File.WriteAllTextAsync(malformed, "{ this is not json");
        var import = await fixture.Host.RunAsync("valheim", "profiles", "import", malformed);
        import.Succeeded.Should().BeFalse();

        var valid = Path.Combine(fixture.Data, "valid.json");
        await File.WriteAllTextAsync(valid, """{"name":"safe","packages":[]}""");
        var traversal = await fixture.Host.RunAsync(
            "valheim", "profiles", "import", valid, "--name", "../escape");
        traversal.Succeeded.Should().BeFalse();
        Directory.Exists(escaped).Should().BeFalse();
    }

    [Fact]
    public async Task MalformedProfileDocumentKeepsStatusReadableAndFailsControlled()
    {
        await using var fixture = await ModuleFixture.StartAsync();
        var list = await fixture.Host.RunAsync("valheim", "profiles", "list");
        list.Succeeded.Should().BeTrue(list.StandardOutput + list.StandardError);
        await File.WriteAllTextAsync(
            Path.Combine(fixture.ProfilePath(), "profile.json"), "{ this is not json");

        var status = await fixture.Host.RunAsync("--json", "valheim", "status");
        status.Succeeded.Should().BeTrue(status.StandardOutput + status.StandardError);
        using (var document = JsonDocument.Parse(status.StandardOutput.Trim()))
        {
            var payload = document.RootElement.GetProperty("data").GetProperty("payload");
            payload.GetProperty("enabledMods").GetInt32().Should().Be(0);
            payload.GetProperty("activeProfile").GetProperty("name").GetString()
                .Should().Be(ValheimProfileNames.DefaultName);
        }

        var mods = await fixture.Host.RunAsync("valheim", "mods", "list", "--all");
        mods.Succeeded.Should().BeFalse();
        (mods.StandardOutput + mods.StandardError).Should().NotContain("Unhandled exception");

        var still = await fixture.Host.RunAsync("valheim", "profiles", "list");
        still.Succeeded.Should().BeTrue(still.StandardOutput + still.StandardError);
        still.StandardOutput.Should().Contain(ValheimProfileNames.DefaultName);
    }

    [Fact]
    public async Task PlayRefusesWhenTheGameIsAbsentOrRunning()
    {
        await using (var absent = await ModuleFixture.StartAsync(withSteam: false))
        {
            var direct = await absent.Host.RunAsync("valheim", "play");
            direct.Succeeded.Should().BeFalse();
            (direct.StandardOutput + direct.StandardError).Should().Contain("not installed");

            var steam = await absent.Host.RunAsync("valheim", "play", "--via-steam");
            steam.Succeeded.Should().BeFalse();
            (steam.StandardOutput + steam.StandardError).Should().Contain("not installed");
        }

        await using var running = await ModuleFixture.StartAsync(withRunningGame: true);
        var before = running.Handler.Requests;

        var install = await running.Host.RunAsync(
            "valheim", "mods", "install", "Jotunn", "--allow-network", "--allow-write");
        install.Succeeded.Should().BeFalse();
        (install.StandardOutput + install.StandardError).Should().Contain("Valheim is running");
        running.Handler.Requests.Should().Be(before);

        var use = await running.Host.RunAsync("valheim", "profiles", "use", "default", "--yes");
        use.Succeeded.Should().BeFalse();
        (use.StandardOutput + use.StandardError).Should().Contain("Valheim is running");

        var play = await running.Host.RunAsync("valheim", "play");
        play.Succeeded.Should().BeFalse();
        (play.StandardOutput + play.StandardError).Should().Contain("already running");

        var steamRunning = await running.Host.RunAsync("valheim", "play", "--via-steam");
        steamRunning.Succeeded.Should().BeFalse();
        (steamRunning.StandardOutput + steamRunning.StandardError)
            .Should().Contain("already running");
        running.Handler.Requests.Should().Be(before);
    }

    private static IShareGame Share(ModuleFixture fixture) =>
        fixture.Host.ShareGames.Find("eco:valheim")
        ?? throw new InvalidOperationException("Valheim share adapter is not registered.");

    private static ShareProfileDocument Document(
        ShareGamePayload payload,
        IReadOnlyList<ShareAttachment> attachments)
    {
        var now = DateTimeOffset.UtcNow;
        return new ShareProfileDocument(
            SchemaVersion: 1,
            ProfileId: "profile-1",
            Name: "Shared",
            Description: null,
            Author: null,
            GameId: "eco:valheim",
            GameName: "Valheim",
            Revision: 1,
            RevisionId: "revision-1",
            CreatedAt: now,
            UpdatedAt: now,
            Payload: payload,
            Attachments: attachments,
            Sources: [],
            ApproximateBytes: 0);
    }

    private static ShareGamePayload Packages(
        params (string Namespace, string Name, string Version)[] packages)
    {
        var payload = new
        {
            profileName = "Shared",
            packages = packages.Select(package => new
            {
                @namespace = package.Namespace,
                name = package.Name,
                version = package.Version,
                enabled = true,
            }).ToArray(),
        };
        return new ShareGamePayload(
            ValheimShareGame.PayloadKind,
            JsonSerializer.Serialize(payload, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
    }

    private static ShareAttachment Attachment(string path, byte[] bytes) =>
        new(
            path,
            Convert.ToHexStringLower(SHA256.HashData(bytes)),
            bytes.LongLength,
            Convert.ToBase64String(bytes));
}
