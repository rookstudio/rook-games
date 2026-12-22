using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using Re.Abi;
using Re.Eco.Drg;
using Re.Module.Sdk;
using Re.Module.Testing;

namespace Re.Module.DrgMint.Tests;

public sealed class DrgMintModuleTests
{
    private static readonly string[] ExpectedEdits =
    [
        "PatchPlayerControllerBase",
        "ReplaceModdedChecks",
        "ReplaceModdedChecks",
        "ReplaceModdedChecks",
        "ReplaceModdedChecks",
        "ReplaceModdedChecks",
        "ReplaceModdedChecks",
        "HideModdingTabButton",
        "RedirectModdingTabItem",
        "PatchServerListEntry",
    ];

    [Fact]
    public async Task ModuleContributesBoundedDescriptorToTheOwnedContractPoint()
    {
        await using var host = await ModuleTestHost.StartAsync(
            new ILauncherModule[] { new OwnerModule(), new DrgMintModule() });
        var point = host.Host.Resolve(DrgIntegrationPoint.Id);
        point.Status.Should().Be(ExtensionPointStatus.Ready);
        point.Contract.Id.Should().Be("drg/integration-contract@1");
        point.Contract.Version.Should().Be(1);
        point.Operations.Should().Equal("describe", "export", "apply-edit");
        point.TryGetSingle(out var contribution).Should().BeTrue();
        contribution!.Source.Value.Should().Be("re.product.drg-mint");
        var contributed = DrgIntegrationJson.ParseDescriptor(
            Encoding.UTF8.GetBytes(contribution.Descriptor));
        contributed.Id.Should().Be("drg-mint");

        var reply = await host.Host.InvokeAsync(
            DrgIntegrationPoint.Id,
            contribution.ContributionId,
            DrgIntegrationPoint.DescribeOperation,
            "{}"u8.ToArray());

        reply.Ok.Should().BeTrue(reply.ErrorMessage);
        reply.Value.Length.Should().BeLessThanOrEqualTo(16 * 1024);
        var descriptor = DrgIntegrationJson.ParseDescriptor(reply.Value);
        descriptor.Id.Should().Be("drg-mint");
        descriptor.Version.Should().Be("0.1.0-pre");
        descriptor.LaunchArguments.Should().Equal("-disablemodding");
        descriptor.RuntimeFileName.Should().Be("x3daudio1_7.dll");
        var hook = DrgMintHook.ReadAll();
        descriptor.RuntimeSha256.Should().Be(Convert.ToHexStringLower(SHA256.HashData(hook)));
        descriptor.RuntimeSize.Should().Be(hook.Length);
        var assets = DrgMintAssets.ReadAll();
        descriptor.FilesCount.Should().Be(assets.Count);
        descriptor.FilesDigest.Should().Be(DrgIntegrationJson.ComputeFilesDigest(assets));
        descriptor.Edits.Select(edit => edit.Edit).Should().Equal(ExpectedEdits);
        descriptor.Edits.Count(edit => edit.Required).Should().Be(1);
        descriptor.Edits[0].Required.Should().BeTrue();
        descriptor.Edits[0].Path.Should().Contain("BP_PlayerControllerBase");
        descriptor.Edits.Skip(1).Should().OnlyContain(edit => !edit.Required);
    }

    [Fact]
    public async Task ExportWritesTheRuntimeAndEveryCookedFileUnderTheTarget()
    {
        await using var host = await ModuleTestHost.StartAsync(
            new ILauncherModule[] { new OwnerModule(), new DrgMintModule() });
        var contribution = SingleContribution(host);
        using var temp = new TempDirectory();
        var target = Path.Combine(temp.Path, "export");
        Directory.CreateDirectory(target);

        var export = await ExportAsync(host, contribution, target);

        export.RuntimePath.Should().Be(Path.Combine(target, "runtime", "x3daudio1_7.dll"));
        File.Exists(export.RuntimePath).Should().BeTrue();
        File.ReadAllBytes(export.RuntimePath!).Should().Equal(DrgMintHook.ReadAll());
        export.FilesRoot.Should().Be(Path.Combine(target, "files"));
        var exported = Directory.EnumerateFiles(
                export.FilesRoot, "*", SearchOption.AllDirectories)
            .Select(path => (
                Path: Path.GetRelativePath(export.FilesRoot, path).Replace('\\', '/'),
                Bytes: File.ReadAllBytes(path)))
            .ToArray();
        var assets = DrgMintAssets.ReadAll();
        exported.Should().HaveCount(assets.Count);
        exported.Select(file => file.Path).Should().BeEquivalentTo(assets.Keys);
        foreach (var (path, bytes) in exported)
            bytes.Should().Equal(assets[path]);
        DrgIntegrationJson.ComputeFilesDigest(exported)
            .Should().Be(DrgIntegrationJson.ParseDescriptor(
                DrgIntegrationJson.SerializeDescriptor(
                    DrgMintContract.CreateDescriptor())).FilesDigest);
    }

    [Fact]
    public async Task ExportRefusesAPathScopeDenialAsATypedFailure()
    {
        await using var host = await ModuleTestHost.StartAsync(
            new ILauncherModule[] { new OwnerModule(), new DrgMintModule() });
        var contribution = SingleContribution(host);
        using var temp = new TempDirectory();
        var target = Path.Combine(temp.Path, "export");
        Directory.CreateDirectory(target);

        ExtensionOperationReply reply;
        using (ExtensionOperationScope.Enter(new DenyScope()))
        {
            reply = await host.Host.InvokeAsync(
                DrgIntegrationPoint.Id,
                contribution.ContributionId,
                DrgIntegrationPoint.ExportOperation,
                DrgIntegrationJson.SerializeExportRequest(target));
        }

        reply.Ok.Should().BeFalse();
        reply.ErrorCode.Should().Be("drg.export-invalid");
        Directory.EnumerateFileSystemEntries(target).Should().BeEmpty();
    }

    [Fact]
    public async Task ExportResolvesEveryPathThroughTheCallerScope()
    {
        await using var host = await ModuleTestHost.StartAsync(
            new ILauncherModule[] { new OwnerModule(), new DrgMintModule() });
        var contribution = SingleContribution(host);
        using var temp = new TempDirectory();
        var target = Path.Combine(temp.Path, "export");
        Directory.CreateDirectory(target);
        var scope = new RecordingScope(temp.Path);

        ExtensionOperationReply reply;
        using (ExtensionOperationScope.Enter(scope))
        {
            reply = await host.Host.InvokeAsync(
                DrgIntegrationPoint.Id,
                contribution.ContributionId,
                DrgIntegrationPoint.ExportOperation,
                DrgIntegrationJson.SerializeExportRequest(target));
        }

        reply.Ok.Should().BeTrue(reply.ErrorMessage);
        var export = DrgIntegrationJson.ParseExportReply(reply.Value);
        File.Exists(export.RuntimePath).Should().BeTrue();
        scope.Directories.Should().Contain(Path.GetFullPath(target));
        scope.Directories.Should().Contain(Path.Combine(target, "runtime"));
        scope.Directories.Should().Contain(Path.Combine(target, "files"));
        scope.Files.Should().Contain(export.RuntimePath);
    }

    [Fact]
    public async Task ApplyEditPatchesACopiedAssetPairAndResolvesScope()
    {
        await using var host = await ModuleTestHost.StartAsync(
            new ILauncherModule[] { new OwnerModule(), new DrgMintModule() });
        var contribution = SingleContribution(host);
        using var temp = new TempDirectory();
        var (assetPath, companion) = CopyAssetPair(temp.Path);
        var scope = new RecordingScope(temp.Path);

        ExtensionOperationReply reply;
        using (ExtensionOperationScope.Enter(scope))
        {
            reply = await host.Host.InvokeAsync(
                DrgIntegrationPoint.Id,
                contribution.ContributionId,
                DrgIntegrationPoint.ApplyEditOperation,
                DrgIntegrationJson.SerializeApplyEditRequest(
                    DrgMintPatches.ReplaceModdedChecks, assetPath));
        }

        reply.Ok.Should().BeTrue(reply.ErrorMessage);
        DrgIntegrationJson.ParseAppliedReply(reply.Value);
        File.Exists(assetPath).Should().BeTrue();
        File.Exists(companion).Should().BeTrue();
        scope.Files.Should().Contain(Path.GetFullPath(assetPath));
        scope.Files.Should().Contain(Path.GetFullPath(companion));
    }

    [Fact]
    public async Task ApplyEditRefusesUnknownEditInvalidAssetAndScopeDenial()
    {
        await using var host = await ModuleTestHost.StartAsync(
            new ILauncherModule[] { new OwnerModule(), new DrgMintModule() });
        var contribution = SingleContribution(host);
        using var temp = new TempDirectory();
        var (assetPath, _) = CopyAssetPair(temp.Path);
        var before = File.ReadAllBytes(assetPath);

        var unknown = await ApplyEditAsync(
            host, contribution, "NoSuchMintEdit", assetPath);
        unknown.Ok.Should().BeFalse();
        unknown.ErrorCode.Should().Be("drg.edit-unknown");

        var invalid = await ApplyEditAsync(
            host, contribution, DrgMintPatches.ReplaceModdedChecks,
            Path.Combine(temp.Path, "not-an-asset.txt"));
        invalid.Ok.Should().BeFalse();
        invalid.ErrorCode.Should().Be("drg.asset-invalid");

        ExtensionOperationReply denied;
        using (ExtensionOperationScope.Enter(new DenyScope()))
        {
            denied = await ApplyEditAsync(
                host, contribution, DrgMintPatches.ReplaceModdedChecks, assetPath);
        }
        denied.Ok.Should().BeFalse();
        denied.ErrorCode.Should().Be("drg.asset-invalid");
        File.ReadAllBytes(assetPath).Should().Equal(before);
    }

    private static ExtensionContractContributionView SingleContribution(ModuleTestHost host)
    {
        var point = host.Host.Resolve(DrgIntegrationPoint.Id);
        point.Status.Should().Be(ExtensionPointStatus.Ready);
        point.TryGetSingle(out var contribution).Should().BeTrue();
        return contribution!;
    }

    private static async Task<DrgIntegrationExport> ExportAsync(
        ModuleTestHost host,
        ExtensionContractContributionView contribution,
        string target)
    {
        var reply = await host.Host.InvokeAsync(
            DrgIntegrationPoint.Id,
            contribution.ContributionId,
            DrgIntegrationPoint.ExportOperation,
            DrgIntegrationJson.SerializeExportRequest(target));
        reply.Ok.Should().BeTrue(reply.ErrorMessage);
        return DrgIntegrationJson.ParseExportReply(reply.Value);
    }

    private static ValueTask<ExtensionOperationReply> ApplyEditAsync(
        ModuleTestHost host,
        ExtensionContractContributionView contribution,
        string edit,
        string assetPath) =>
        host.Host.InvokeAsync(
            DrgIntegrationPoint.Id,
            contribution.ContributionId,
            DrgIntegrationPoint.ApplyEditOperation,
            DrgIntegrationJson.SerializeApplyEditRequest(edit, assetPath));

    private static (string AssetPath, string Companion) CopyAssetPair(string directory)
    {
        var assets = DrgMintAssets.ReadAll();
        var asset = assets.Keys.First(path =>
            path.EndsWith(".uasset", StringComparison.OrdinalIgnoreCase)
            && assets.ContainsKey(path[..^".uasset".Length] + ".uexp"));
        var assetPath = Path.Combine(directory, "copied.uasset");
        var companion = Path.Combine(directory, "copied.uexp");
        File.WriteAllBytes(assetPath, assets[asset]);
        File.WriteAllBytes(
            companion,
            assets[asset[..^".uasset".Length] + ".uexp"]);
        return (assetPath, companion);
    }

    private sealed class OwnerModule : ILauncherModule
    {
        public string Id => "test-drg-point-owner";

        public IReadOnlyList<ModuleCommandGroup> Groups => [];

        public void Configure(IModuleConfiguration builder) =>
            builder.AddPlugin(new PluginId("re.test.drg-point-owner"), new OwnerPlugin());
    }

    private sealed class OwnerPlugin : IPlugin
    {
        public void Configure(IPluginBuilder builder) =>
            builder.DefineExtensionPoint(
                new ExtensionPointContractDeclaration(
                    DrgIntegrationPoint.Contract,
                    DrgIntegrationPoint.Operations),
                DrgIntegrationPoint.Policy);

        public Task ActivateAsync(IActivationContext context, CancellationToken ct) =>
            Task.CompletedTask;

        public Task DeactivateAsync(CancellationToken ct) =>
            Task.CompletedTask;
    }

    private sealed class DenyScope : IExtensionOperationScope
    {
        public string ResolveReadableFile(string path) => throw Denied();

        public string ResolveReadableDirectory(string path) => throw Denied();

        public string ResolveWritableFile(string path) => throw Denied();

        public string ResolveWritableDirectory(string path) => throw Denied();

        private static UnauthorizedAccessException Denied() =>
            new("The test scope denies every path.");
    }

    private sealed class RecordingScope(string root) : IExtensionOperationScope
    {
        private readonly string _root = Path.GetFullPath(root);

        public List<string> Directories { get; } = [];

        public List<string> Files { get; } = [];

        public string ResolveReadableFile(string path) => Contained(Path.GetFullPath(path));

        public string ResolveReadableDirectory(string path) => Contained(Path.GetFullPath(path));

        public string ResolveWritableDirectory(string path)
        {
            var full = Contained(Path.GetFullPath(path));
            Directories.Add(full);
            return full;
        }

        public string ResolveWritableFile(string path)
        {
            var full = Contained(Path.GetFullPath(path));
            Files.Add(full);
            return full;
        }

        private string Contained(string full)
        {
            var relative = Path.GetRelativePath(_root, full);
            if (relative == ".."
                || relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal)
                || relative.StartsWith(".." + Path.AltDirectorySeparatorChar, StringComparison.Ordinal)
                || Path.IsPathRooted(relative))
            {
                throw new UnauthorizedAccessException($"'{full}' is outside the test root.");
            }
            return full;
        }
    }
}
