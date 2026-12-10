using FluentAssertions;
using Re.Eco.Honkai;
using Re.Product;
using Re.Testing;

namespace Re.Eco.Honkai.Tests;

public sealed class HonkaiVerifyTests
{
    [Fact]
    public async Task VerifyAcceptsTheDocumentedStructureWithoutWriting()
    {
        using var tree = new TempTree();
        var root = tree.Install(version: "9.1.0");
        var before = Snapshot(root);
        var (verify, _, _) = VerifyFor(root, tree);

        var result = await verify.VerifyAsync(null);

        result.Complete.Should().BeTrue();
        result.Checked.Should().Be(6);
        result.Missing.Should().Be(0);
        result.Findings.Should().BeEmpty();
        result.Warnings.Should().Contain(warning =>
            warning.Contains("user-data", StringComparison.Ordinal));
        Snapshot(root).Should().Equal(before, "verification is read-only");
    }

    [Fact]
    public async Task VerifyReportsMissingExecutableDataAndVendorDocument()
    {
        using var tree = new TempTree();
        var root = tree.Install();
        File.Delete(Path.Combine(root, "BH3.exe"));
        Directory.Delete(Path.Combine(root, "BH3_Data"), recursive: true);
        var (verify, _, _) = VerifyFor(root, tree);

        var result = await verify.VerifyAsync(null);

        result.Complete.Should().BeFalse();
        result.Findings.Should().Contain(finding =>
            finding.Kind == "missing"
            && finding.Message.Contains("BH3.exe", StringComparison.Ordinal));
        result.Findings.Should().Contain(finding =>
            finding.Kind == "missing"
            && finding.Message.Contains("BH3_Data", StringComparison.Ordinal));
        result.Findings.Should().Contain(finding =>
            finding.Kind == "missing"
            && finding.Message.Contains("app.info", StringComparison.Ordinal));
    }

    [Fact]
    public async Task VerifyReportsAnUndersizedExecutableAsAMismatch()
    {
        using var tree = new TempTree();
        var root = tree.Install(executableBytes: 1024);
        var (verify, _, _) = VerifyFor(root, tree);

        var result = await verify.VerifyAsync(null);

        result.Findings.Should().Contain(finding =>
            finding.Kind == "mismatch"
            && finding.Message.Contains("BH3.exe", StringComparison.Ordinal));
    }

    [Fact]
    public async Task VerifyReportsAMissingVersionKey()
    {
        using var tree = new TempTree();
        var root = tree.Install(config: "[General]\nchannel = 1\n");
        var (verify, _, _) = VerifyFor(root, tree);

        var result = await verify.VerifyAsync(null);

        result.Findings.Should().Contain(finding =>
            finding.Kind == "missing"
            && finding.Message.Contains("game_version", StringComparison.Ordinal));
    }

    [Fact]
    public async Task VerifyReportsAnAppInfoShapeMismatch()
    {
        using var tree = new TempTree();
        var root = tree.Install(appInfo: "miHoYo\n");
        var (verify, _, _) = VerifyFor(root, tree);

        var result = await verify.VerifyAsync(null);

        result.Findings.Should().Contain(finding =>
            finding.Kind == "mismatch"
            && finding.Message.Contains("app.info", StringComparison.Ordinal));
    }

    [Fact]
    public async Task VerifyTreatsAPresentUserDataDirectoryAsNoWarning()
    {
        using var tree = new TempTree();
        var root = tree.Install();
        var local = Path.Combine(tree.Root, "local");
        Directory.CreateDirectory(HonkaiIdentity.UserDataRoot(local));
        var (verify, _, _) = VerifyFor(root, tree, local);

        var result = await verify.VerifyAsync(null);

        result.Warnings.Should().NotContain(warning =>
            warning.Contains("does not exist yet", StringComparison.Ordinal));
    }

    [Fact]
    public async Task VerifyReportsASteamInstallWithoutAPath()
    {
        var platform = new TestHonkaiPlatform { IsWindows = true }
            .SetRegistry(HonkaiIdentity.SteamRegistryKey, null);
        var discovery = new HonkaiDiscovery(
            platform, new HonkaiSettingsStore(new InMemoryStore()));
        var verify = new HonkaiClientVerify(discovery, platform);

        var result = await verify.VerifyAsync(null);

        result.Complete.Should().BeFalse();
        result.Findings.Should().Contain(finding => finding.Kind == "missing");
    }

    private static (HonkaiClientVerify Verify, HonkaiDiscovery Discovery,
        TestHonkaiPlatform Platform) VerifyFor(
        string root,
        TempTree tree,
        string? localAppData = null)
    {
        var store = new InMemoryStore();
        var settings = new HonkaiSettingsStore(store);
        settings.SetGameDirectoryAsync(root).GetAwaiter().GetResult();
        var platform = new TestHonkaiPlatform
        {
            IsWindows = false,
            LocalAppData = localAppData ?? Path.Combine(tree.Root, "local-without-user-data"),
        };
        var discovery = new HonkaiDiscovery(platform, settings);
        return (new HonkaiClientVerify(discovery, platform), discovery, platform);
    }

    private static List<string> Snapshot(string root) =>
        Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
            .OrderBy(path => path, StringComparer.Ordinal)
            .Select(path =>
            {
                var info = new FileInfo(path);
                return $"{path}|{info.Length}|{info.LastWriteTimeUtc.Ticks}";
            })
            .ToList();
}
