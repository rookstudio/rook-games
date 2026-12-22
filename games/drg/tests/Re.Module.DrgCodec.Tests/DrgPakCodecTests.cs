using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using Re.Abi;
using Re.Eco.Drg;
using Re.Module.Sdk;
using Re.Module.Testing;

namespace Re.Module.DrgCodec.Tests;

public sealed class DrgPakCodecTests
{
    [Fact]
    public async Task RoundTripPacksInspectsAndExtractsNestedFiles()
    {
        await using var host = await StartHostAsync();
        var client = new DrgPakCodecClient(host.Host);
        using var temp = new TempDirectory();
        var input = Path.Combine(temp.Path, "input");
        Directory.CreateDirectory(Path.Combine(input, "FSD", "Content", "Nested"));
        var binary = Enumerable.Range(0, 512).Select(index => (byte)(index % 251)).ToArray();
        File.WriteAllBytes(
            Path.Combine(input, "FSD", "Content", "Nested", "data.bin"), binary);
        var text = Encoding.UTF8.GetBytes("hello drg pak");
        File.WriteAllBytes(Path.Combine(input, "FSD", "Content", "readme.txt"), text);
        var pak = Path.Combine(temp.Path, "mod_P.pak");

        var packed = await client.PackAsync(input, pak, "../../../");

        packed.Size.Should().Be(new FileInfo(pak).Length);
        packed.Sha256.Should().Be(Sha256File(pak));
        packed.Sha256.Should().MatchRegex("^[0-9a-f]{64}$");

        var work = Path.Combine(temp.Path, "work");
        Directory.CreateDirectory(work);
        var listing = await client.InspectAsync(pak, work);

        listing.Sha256.Should().Be(packed.Sha256);
        listing.Size.Should().Be(packed.Size);
        listing.PakVersion.Should().Be("V11");
        listing.MountPoint.Should().Be("../../../");
        listing.Files.Should().BeEquivalentTo(
            "FSD/Content/Nested/data.bin",
            "FSD/Content/readme.txt");

        var output = Path.Combine(temp.Path, "extract");
        var entries = new[]
        {
            new DrgPakExtractEntry("FSD/Content/Nested/data.bin", "out/data.bin"),
            new DrgPakExtractEntry("FSD/Content/readme.txt", "readme.txt"),
        };

        await client.ExtractAsync(pak, entries, output, work);

        File.ReadAllBytes(Path.Combine(output, "out", "data.bin")).Should().Equal(binary);
        File.ReadAllBytes(Path.Combine(output, "readme.txt")).Should().Equal(text);
    }

    [Fact]
    public async Task PackRejectsSymlinkInputAndOutputInsideInputDirectory()
    {
        if (!OperatingSystem.IsLinux())
            return;
        await using var host = await StartHostAsync();
        var client = new DrgPakCodecClient(host.Host);
        using var temp = new TempDirectory();
        var input = Path.Combine(temp.Path, "input");
        Directory.CreateDirectory(input);
        File.WriteAllBytes(Path.Combine(input, "file.bin"), [1, 2, 3]);
        var outside = Path.Combine(temp.Path, "outside.bin");
        File.WriteAllBytes(outside, [9, 9, 9]);
        var linked = Path.Combine(input, "linked.bin");
        File.CreateSymbolicLink(linked, outside);
        var pak = Path.Combine(temp.Path, "mod.pak");

        var symlinkPack = () => client.PackAsync(input, pak, "../../../");

        await symlinkPack.Should().ThrowAsync<DrgPakCodecException>()
            .Where(exception => exception.Code == "drg.pack-invalid");
        File.Exists(pak).Should().BeFalse();

        File.Delete(linked);
        var nestedOutput = Path.Combine(input, "nested.pak");
        var insidePack = () => client.PackAsync(input, nestedOutput, "../../../");

        await insidePack.Should().ThrowAsync<DrgPakCodecException>()
            .Where(exception => exception.Code == "drg.pack-invalid");
        File.Exists(nestedOutput).Should().BeFalse();
    }

    [Fact]
    public async Task PackRejectsSpecialFiles()
    {
        if (!OperatingSystem.IsLinux())
            return;
        await using var host = await StartHostAsync();
        var client = new DrgPakCodecClient(host.Host);
        using var temp = new TempDirectory();
        var input = Path.Combine(temp.Path, "input");
        Directory.CreateDirectory(input);
        File.WriteAllBytes(Path.Combine(input, "file.bin"), [1]);
        var fifo = Path.Combine(input, "pipe");
        if (Mkfifo(fifo, 0x1B6) != 0)
            return;
        var pak = Path.Combine(temp.Path, "mod.pak");

        var pack = () => client.PackAsync(input, pak, "../../../");

        await pack.Should().ThrowAsync<DrgPakCodecException>()
            .Where(exception => exception.Code == "drg.pack-invalid");
        File.Exists(pak).Should().BeFalse();
    }

    [Fact]
    public async Task OperationScopeAllowsContainedPathsAndDenialIsTyped()
    {
        await using var host = await StartHostAsync();
        var client = new DrgPakCodecClient(host.Host);
        using var temp = new TempDirectory();
        var input = Path.Combine(temp.Path, "input");
        Directory.CreateDirectory(input);
        File.WriteAllBytes(Path.Combine(input, "file.bin"), [4, 5, 6]);
        var pak = Path.Combine(temp.Path, "scoped.pak");
        var work = Path.Combine(temp.Path, "work");
        Directory.CreateDirectory(work);
        var scope = new RecordingScope(temp.Path);

        using (ExtensionOperationScope.Enter(scope))
        {
            var packed = await client.PackAsync(input, pak, "../../../");
            packed.Size.Should().Be(new FileInfo(pak).Length);
            var listing = await client.InspectAsync(pak, work);
            listing.Files.Should().Contain("file.bin");
            var output = Path.Combine(temp.Path, "output");
            await client.ExtractAsync(
                pak,
                [new DrgPakExtractEntry("file.bin", "nested/file.bin")],
                output,
                work);
            File.ReadAllBytes(Path.Combine(output, "nested", "file.bin"))
                .Should().Equal(4, 5, 6);
        }

        scope.ReadableDirectories.Should().Contain(Path.GetFullPath(input));
        scope.ReadableFiles.Should().Contain(Path.GetFullPath(pak));
        scope.WritableFiles.Should().Contain(Path.GetFullPath(pak));

        using (ExtensionOperationScope.Enter(new DenyScope()))
        {
            var deniedInspect = () => client.InspectAsync(pak, work);
            await deniedInspect.Should().ThrowAsync<DrgPakCodecException>()
                .Where(exception => exception.Code == "drg.inspect-invalid");
        }
    }

    [Fact]
    public async Task ExtractRefusesATargetThatEscapesThroughASymbolicLink()
    {
        if (!OperatingSystem.IsLinux())
            return;
        await using var host = await StartHostAsync();
        var client = new DrgPakCodecClient(host.Host);
        using var temp = new TempDirectory();
        var input = Path.Combine(temp.Path, "input");
        Directory.CreateDirectory(input);
        File.WriteAllBytes(Path.Combine(input, "file.bin"), [7, 8, 9]);
        var pak = Path.Combine(temp.Path, "mod.pak");
        await client.PackAsync(input, pak, "../../../");
        var work = Path.Combine(temp.Path, "work");
        Directory.CreateDirectory(work);
        var output = Path.Combine(temp.Path, "output");
        var outside = Path.Combine(temp.Path, "outside");
        Directory.CreateDirectory(output);
        Directory.CreateDirectory(outside);
        Directory.CreateSymbolicLink(Path.Combine(output, "link"), outside);

        var extract = () => client.ExtractAsync(
            pak,
            [new DrgPakExtractEntry("file.bin", "link/escaped.bin")],
            output,
            work);

        await extract.Should().ThrowAsync<DrgPakCodecException>()
            .Where(exception => exception.Code == "drg.extract-invalid");
        File.Exists(Path.Combine(outside, "escaped.bin")).Should().BeFalse();
    }

    [Fact]
    public async Task MissingContributionFailsWithTypedUnavailableCode()
    {
        await using var host = await ModuleTestHost.StartAsync(
            new ILauncherModule[] { new OwnerModule() });
        var client = new DrgPakCodecClient(host.Host);
        using var temp = new TempDirectory();
        var pak = Path.Combine(temp.Path, "mod.pak");
        File.WriteAllBytes(pak, [1]);
        var work = Path.Combine(temp.Path, "work");
        Directory.CreateDirectory(work);

        var inspect = () => client.InspectAsync(pak, work);

        await inspect.Should().ThrowAsync<DrgPakCodecException>()
            .Where(exception => exception.Code == "drg.codec-unavailable");
    }

    [Fact]
    public async Task ClientMapsRefusalStatusAndRejectsUndeclaredPoint()
    {
        var conflicted = new DrgPakCodecClient(
            new StaticRuntime(ExtensionPointStatus.Conflicted));
        using var temp = new TempDirectory();
        var work = Path.Combine(temp.Path, "work");
        Directory.CreateDirectory(work);
        var pak = Path.Combine(temp.Path, "mod.pak");
        File.WriteAllBytes(pak, [1]);

        var conflict = () => conflicted.InspectAsync(pak, work);

        await conflict.Should().ThrowAsync<DrgPakCodecException>()
            .Where(exception => exception.Code == "drg.codec-conflict");

        var undeclared = new DrgPakCodecClient(new ThrowingRuntime());
        var missing = () => undeclared.InspectAsync(pak, work);

        await missing.Should().ThrowAsync<DrgPakCodecException>()
            .Where(exception => exception.Code == "drg.codec-unavailable");
    }

    [Fact]
    public async Task ProviderRejectsMalformedRequestsAndUnknownOperations()
    {
        await using var host = await StartHostAsync();
        var contribution = SingleContribution(host);

        var unknown = await host.Host.InvokeAsync(
            DrgPakCodecContract.Id,
            contribution.ContributionId,
            "no-such-operation",
            "{}"u8.ToArray());
        unknown.Ok.Should().BeFalse();
        unknown.ErrorCode.Should().Be("extension.operation-unknown");

        var extraField = await host.Host.InvokeAsync(
            DrgPakCodecContract.Id,
            contribution.ContributionId,
            DrgPakCodecContract.InspectOperation,
            """{"pakPath":"/tmp/a","workDir":"/tmp/b","extra":1}"""u8.ToArray());
        extraField.Ok.Should().BeFalse();
        extraField.ErrorCode.Should().Be("drg.request-invalid");

        var wrongType = await host.Host.InvokeAsync(
            DrgPakCodecContract.Id,
            contribution.ContributionId,
            DrgPakCodecContract.InspectOperation,
            """{"pakPath":1,"workDir":"/tmp/b"}"""u8.ToArray());
        wrongType.Ok.Should().BeFalse();
        wrongType.ErrorCode.Should().Be("drg.request-invalid");

        var relative = await host.Host.InvokeAsync(
            DrgPakCodecContract.Id,
            contribution.ContributionId,
            DrgPakCodecContract.InspectOperation,
            """{"pakPath":"relative.pak","workDir":"relative"}"""u8.ToArray());
        relative.Ok.Should().BeFalse();
        relative.ErrorCode.Should().Be("drg.inspect-invalid");
    }

    [Fact]
    public async Task ClientRejectsListingOutsideWorkDirectoryAndOversizedReplies()
    {
        using var temp = new TempDirectory();
        var work = Path.Combine(temp.Path, "work");
        Directory.CreateDirectory(work);
        var outsideListing = Path.Combine(temp.Path, "outside.json");
        File.WriteAllText(outsideListing, "[]");
        var pak = Path.Combine(temp.Path, "mod.pak");
        File.WriteAllBytes(pak, [1]);
        var listingReply = DrgPakCodecContract.SerializeInspectReply(
            outsideListing,
            "V11",
            "../../../",
            new string('a', 64),
            1,
            0);
        var runtime = new StaticRuntime(
            ExtensionPointStatus.Ready,
            (_, _, _, _) => ValueTask.FromResult(ExtensionOperationReply.Success(listingReply)));
        var client = new DrgPakCodecClient(runtime);

        var escaping = () => client.InspectAsync(pak, work);

        await escaping.Should().ThrowAsync<DrgPakCodecException>()
            .Where(exception => exception.Code == "drg.inspect-invalid");

        var oversized = new StaticRuntime(
            ExtensionPointStatus.Ready,
            (_, _, _, _) => ValueTask.FromResult(ExtensionOperationReply.Success(
                new byte[DrgPakCodecContract.MaxReplyBytes + 1])));
        var oversizedClient = new DrgPakCodecClient(oversized);

        var tooLarge = () => oversizedClient.InspectAsync(pak, work);

        await tooLarge.Should().ThrowAsync<DrgPakCodecException>()
            .Where(exception => exception.Code == "drg.inspect-invalid");
    }

    [Fact]
    public async Task ModuleContributesThePakCodecDescriptorToTheOwnedPoint()
    {
        await using var host = await StartHostAsync();
        var point = host.Host.Resolve(DrgPakCodecContract.Id);

        point.Status.Should().Be(ExtensionPointStatus.Ready);
        point.Contract.Id.Should().Be("drg/pak-codec-contract@1");
        point.Contract.Version.Should().Be(1);
        point.Operations.Should().Equal("inspect", "extract", "pack");
        var contribution = SingleContribution(host);
        contribution.Source.Value.Should().Be("re.product.drg-codec");
        using var descriptor = JsonDocument.Parse(contribution.Descriptor);
        descriptor.RootElement.GetProperty("name").GetString().Should().Be("drg-pak-codec");
        descriptor.RootElement.GetProperty("kind").GetString().Should().Be("unreal-pak");
        descriptor.RootElement.GetProperty("format").GetString().Should().Be("v11-zlib");
        DrgPakCodecContract.Policy.Cardinality.Should().Be(Cardinality.One);
        DrgPakCodecContract.Policy.Conflict.Should().Be(OnConflict.Fail);
        DrgPakCodecContract.Policy.Wire.Should().Be(WireMode.Serializable);
    }

    private static Task<ModuleTestHost> StartHostAsync() =>
        ModuleTestHost.StartAsync(
            new ILauncherModule[] { new OwnerModule(), new DrgCodecModule() });

    private static ExtensionContractContributionView SingleContribution(ModuleTestHost host)
    {
        var point = host.Host.Resolve(DrgPakCodecContract.Id);
        point.Status.Should().Be(ExtensionPointStatus.Ready);
        point.TryGetSingle(out var contribution).Should().BeTrue();
        return contribution!;
    }

    private static string Sha256File(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexStringLower(SHA256.HashData(stream));
    }

    [System.Runtime.InteropServices.DllImport(
        "libc", EntryPoint = "mkfifo", SetLastError = true, ExactSpelling = true)]
    private static extern int Mkfifo(
        [System.Runtime.InteropServices.MarshalAs(
            System.Runtime.InteropServices.UnmanagedType.LPUTF8Str)] string path,
        uint mode);

    private sealed class OwnerModule : ILauncherModule
    {
        public string Id => "test-drg-codec-point-owner";

        public IReadOnlyList<ModuleCommandGroup> Groups => [];

        public void Configure(IModuleConfiguration builder) =>
            builder.AddPlugin(new PluginId("re.test.drg-codec-point-owner"), new OwnerPlugin());
    }

    private sealed class OwnerPlugin : IPlugin
    {
        public void Configure(IPluginBuilder builder) =>
            builder.DefineExtensionPoint(DrgPakCodecContract.Declaration, DrgPakCodecContract.Policy);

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

        public List<string> ReadableFiles { get; } = [];

        public List<string> ReadableDirectories { get; } = [];

        public List<string> WritableFiles { get; } = [];

        public List<string> WritableDirectories { get; } = [];

        public string ResolveReadableFile(string path)
        {
            var full = Contained(path);
            ReadableFiles.Add(full);
            return full;
        }

        public string ResolveReadableDirectory(string path)
        {
            var full = Contained(path);
            ReadableDirectories.Add(full);
            return full;
        }

        public string ResolveWritableFile(string path)
        {
            var full = Contained(path);
            WritableFiles.Add(full);
            return full;
        }

        public string ResolveWritableDirectory(string path)
        {
            var full = Contained(path);
            WritableDirectories.Add(full);
            return full;
        }

        private string Contained(string path)
        {
            var full = Path.GetFullPath(path);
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

    private sealed class ThrowingRuntime : IExtensionContractRuntime
    {
        public IExtensionContractPoint Resolve(ExtensionPointId point) =>
            throw new KeyNotFoundException($"Extension point '{point.Value}' is not declared.");

        public bool TryResolve(
            ExtensionPointId point,
            [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out IExtensionContractPoint? resolved)
        {
            resolved = null;
            return false;
        }

        public ValueTask<ExtensionOperationReply> InvokeAsync(
            ExtensionPointId point,
            string contributionId,
            string operation,
            ReadOnlyMemory<byte> request,
            CancellationToken ct = default) =>
            ValueTask.FromResult(ExtensionOperationReply.Failure(
                "extension.point-unknown", "Point is not declared."));
    }

    private sealed class StaticRuntime(
        ExtensionPointStatus status,
        Func<ExtensionPointId, string, string, ReadOnlyMemory<byte>, ValueTask<ExtensionOperationReply>>?
            invoke = null) : IExtensionContractRuntime
    {
        private readonly StaticPoint _point = new(status);

        public IExtensionContractPoint Resolve(ExtensionPointId point) => _point;

        public bool TryResolve(
            ExtensionPointId point,
            [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out IExtensionContractPoint? resolved)
        {
            resolved = _point;
            return true;
        }

        public ValueTask<ExtensionOperationReply> InvokeAsync(
            ExtensionPointId point,
            string contributionId,
            string operation,
            ReadOnlyMemory<byte> request,
            CancellationToken ct = default) =>
            invoke is null
                ? ValueTask.FromResult(ExtensionOperationReply.Failure(
                    "drg.codec-unavailable", "No provider is configured."))
                : invoke(point, contributionId, operation, request);

        private sealed class StaticPoint : IExtensionContractPoint
        {
            private static readonly ExtensionContractContributionView Contribution = new(
                "re.test.provider/pak-codec",
                new PluginId("re.test.provider"),
                new ContributionMeta { Id = "pak-codec" },
                """{"name":"test"}""");

            public StaticPoint(ExtensionPointStatus status)
            {
                Status = status;
                Contributions = status == ExtensionPointStatus.Ready ? [Contribution] : [];
            }

            public ExtensionPointId Id => DrgPakCodecContract.Id;

            public ExtensionPointContract Contract => DrgPakCodecContract.Contract;

            public IReadOnlyList<string> Operations => DrgPakCodecContract.Operations;

            public IReadOnlyList<ExtensionContractContributionView> Contributions { get; }

            public ExtensionPointStatus Status { get; }

            public IReadOnlyList<ContributionStatus> Verdicts => [];

            public bool TryGetSingle(out ExtensionContractContributionView? only)
            {
                if (Contributions.Count == 1)
                {
                    only = Contributions[0];
                    return true;
                }
                only = null;
                return false;
            }
        }
    }
}
