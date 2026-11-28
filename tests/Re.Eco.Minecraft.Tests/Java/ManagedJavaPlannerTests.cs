using System.Text;
using System.Text.Json;
using FluentAssertions;
using Re.Eco.Minecraft.Java;
using ReLib.Engine.Abstractions.Install;
using ReLib.Engine.Abstractions.Java;
using ReLib.Meta.Abstractions.Profiles;

namespace Re.Eco.Minecraft.Tests.Java;

public sealed class ManagedJavaPlannerTests
{
    [Fact]
    public async Task DescriptionBecomesBoundedNeutralFetchesWithoutResolvingOrInstalling()
    {
        var runtime = new FakeRuntimeService(Plan());
        var planner = new ManagedJavaPlanner(runtime);

        var result = await planner.PlanAsync(
            "eco:minecraft/instance/demo",
            new JavaRequirement { MajorVersions = [17] });

        runtime.DescribeCalls.Should().Be(1);
        runtime.OtherCalls.Should().Be(0);
        result.Artifacts.Should().ContainSingle();
        result.Steps.Should().HaveCount(2);
        var fetch = result.Steps[0];
        fetch.Step.Effects.Should().HaveCount(2);
        fetch.Step.Effects.Should().ContainSingle(
            effect => effect.Kind == "net" && !effect.Write && effect.ExactBytes == 1234);
        fetch.Expected.Single().Value.Should().Be("sha256:" + Hex(64));
        var projection = result.Steps[1];
        projection.Step.Body.SchemaId.Should().Be(ManagedJavaProjection.SchemaId);
        projection.Step.Body.Bytes.IsEmpty.Should().BeTrue();
        projection.Step.Effects.Should().Equal(
            new Re.Kernel.Contracts.Effect("fs", result.Artifacts[0].Target, false, 1234),
            new Re.Kernel.Contracts.Effect("fs", result.GenerationTarget, true));
        projection.Expected.Should().ContainSingle().Which.Key.Should().Be(result.GenerationTarget);
        projection.Expected.Single().Value.Should().StartWith(ManagedJavaProjection.PromisePrefix);
        result.Artifacts[0].Target.Should().StartWith("eco:minecraft/instance/demo/runtime-sources/");
        result.Artifacts[0].Target.Should().NotStartWith(result.GenerationTarget + "/");
        result.Sources.Should().ContainSingle().Which.Prefix.Should().Be("https://java.example/");
        result.ExecutableTarget.Should().EndWith("/bin/java");
        result.ExecutableMode.Should().Be(0x1ED);
    }

    [Fact]
    public async Task EquivalentDescriptionsHaveOneDeterministicGeneration()
    {
        var first = await new ManagedJavaPlanner(new FakeRuntimeService(Plan()))
            .PlanAsync("instance", new JavaRequirement { MajorVersions = [17] });
        var second = await new ManagedJavaPlanner(new FakeRuntimeService(Plan()))
            .PlanAsync("instance", new JavaRequirement { MajorVersions = [17] });

        first.Generation.Should().Be(second.Generation);
        first.GenerationTarget.Should().Be(second.GenerationTarget);
        first.Steps.Select(step => step.Expected.Single().Value)
            .Should().Equal(second.Steps.Select(step => step.Expected.Single().Value));
    }

    [Theory]
    [InlineData(JavaRuntimeTreeRecipeKind.Files, "Files")]
    [InlineData(JavaRuntimeTreeRecipeKind.Zip, "Zip")]
    [InlineData(JavaRuntimeTreeRecipeKind.TarGzip, "TarGzip")]
    public void ProjectionPromiseUsesCanonicalKernelSchema(
        JavaRuntimeTreeRecipeKind kind, string encodedKind)
    {
        var plan = Plan() with
        {
            Recipe = new JavaRuntimeTreeRecipe { Kind = kind },
            ExecutablePath = kind == JavaRuntimeTreeRecipeKind.Files ? "bin/java" : "bin/java",
            Artifacts =
            [
                Plan().Artifacts[0] with
                {
                    RelativePath = kind == JavaRuntimeTreeRecipeKind.Files
                        ? "bin/java" : "archives/runtime.bin",
                    Executable = kind == JavaRuntimeTreeRecipeKind.Files,
                },
            ],
        };

        var translated = ManagedJavaPlanner.Translate(
            "instance", new JavaRequirement { MajorVersions = [17] }, plan);
        var promise = translated.Steps[^1].Expected.Single().Value;
        var json = DecodePromise(promise);

        json.Should().Be(
            $"{{\"kind\":\"{encodedKind}\",\"sources\":[{{\"target\":\"{translated.Artifacts[0].Target}\","
            + $"\"promise\":\"sha256:{Hex(64)}\",\"exactBytes\":1234,"
            + (kind == JavaRuntimeTreeRecipeKind.Files
                ? "\"outputPath\":\"bin/java\",\"unixMode\":493"
                : "\"outputPath\":null,\"unixMode\":null")
            + "}],\"stripLeadingComponents\":0,\"requiredExecutablePath\":\"bin/java\","
            + "\"executableUnixMode\":493}");
    }

    [Fact]
    public void FilesProjectionCarriesPostStripPathsAndDefaultModes()
    {
        var plan = Plan() with
        {
            Recipe = new JavaRuntimeTreeRecipe
            {
                Kind = JavaRuntimeTreeRecipeKind.Files,
                StripLeadingPathComponents = 1,
            },
            Artifacts =
            [
                Plan().Artifacts[0] with
                {
                    RelativePath = "root/bin/java", Executable = true, UnixMode = null,
                },
                Plan().Artifacts[0] with
                {
                    RelativePath = "root/conf/settings", Digest = new string('b', 64),
                    Size = 4321, Executable = false, UnixMode = null,
                },
            ],
        };

        var translated = ManagedJavaPlanner.Translate(
            "instance", new JavaRequirement { MajorVersions = [17] }, plan);
        using var document = JsonDocument.Parse(DecodePromise(translated.Steps[^1].Expected.Single().Value));
        var sources = document.RootElement.GetProperty("sources");

        sources.GetArrayLength().Should().Be(2);
        sources[0].GetProperty("outputPath").GetString().Should().Be("root/bin/java");
        sources[0].GetProperty("unixMode").GetInt32().Should().Be(0x1ED);
        sources[1].GetProperty("outputPath").GetString().Should().Be("root/conf/settings");
        sources[1].GetProperty("unixMode").GetInt32().Should().Be(0x1A4);
    }

    [Theory]
    [InlineData("../bin/java")]
    [InlineData("/bin/java")]
    [InlineData("bin//java")]
    [InlineData("bin/./java")]
    public void TraversingArtifactPathsAreRefused(string relativePath)
    {
        var plan = Plan() with
        {
            Artifacts = [Plan().Artifacts[0] with { RelativePath = relativePath }],
        };

        var act = () => ManagedJavaPlanner.Translate(
            "instance", new JavaRequirement { MajorVersions = [17] }, plan);

        act.Should().Throw<InvalidOperationException>()
            .WithMessage("*confined*");
    }

    [Fact]
    public void IncompatibleMajorIsRefused()
    {
        var act = () => ManagedJavaPlanner.Translate(
            "instance", new JavaRequirement { MajorVersions = [21] }, Plan());

        act.Should().Throw<InvalidOperationException>()
            .WithMessage("*does not satisfy*");
    }

    [Theory]
    [InlineData("http://java.example/runtime.tar.gz")]
    [InlineData("https://user:secret@java.example/runtime.tar.gz")]
    public void UnsafeArtifactSourcesAreRefused(string url)
    {
        var plan = Plan() with
        {
            Artifacts = [Plan().Artifacts[0] with { Url = url }],
        };

        var act = () => ManagedJavaPlanner.Translate(
            "instance", new JavaRequirement { MajorVersions = [17] }, plan);

        act.Should().Throw<InvalidOperationException>()
            .WithMessage("*HTTPS*");
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(0x200)]
    public void UnixModesOutsideLow0777AreRefused(int mode)
    {
        var plan = Plan() with { ExecutableMode = mode };
        var act = () => ManagedJavaPlanner.Translate(
            "instance", new JavaRequirement { MajorVersions = [17] }, plan);
        act.Should().Throw<InvalidOperationException>().WithMessage("*0777*");

        plan = Plan() with
        {
            Artifacts = [Plan().Artifacts[0] with { UnixMode = mode }],
        };
        act = () => ManagedJavaPlanner.Translate(
            "instance", new JavaRequirement { MajorVersions = [17] }, plan);
        act.Should().Throw<InvalidOperationException>().WithMessage("*0777*");
    }

    [Fact]
    public void ProjectionSourceBoundsAreRefused()
    {
        const long limit = 2L << 30;
        var oversized = Plan() with
        {
            Artifacts = [Plan().Artifacts[0] with { Size = limit + 1 }],
        };
        var act = () => ManagedJavaPlanner.Translate(
            "instance", new JavaRequirement { MajorVersions = [17] }, oversized);
        act.Should().Throw<InvalidOperationException>().WithMessage("*bounded exact size*");

        var total = Plan() with
        {
            Artifacts =
            [
                Plan().Artifacts[0] with { Size = limit },
                Plan().Artifacts[0] with
                {
                    RelativePath = "archives/second.tar.gz", Digest = new string('b', 64), Size = 1,
                },
            ],
        };
        act = () => ManagedJavaPlanner.Translate(
            "instance", new JavaRequirement { MajorVersions = [17] }, total);
        act.Should().Throw<InvalidOperationException>().WithMessage("*total size bound*");
    }

    [Fact]
    public void SourceCountAndStripBoundsAreRefused()
    {
        var tooMany = Plan() with
        {
            Artifacts = Enumerable.Range(0, 257).Select(index => Plan().Artifacts[0] with
            {
                RelativePath = $"archives/{index:D3}.tar.gz",
            }).ToArray(),
        };
        var act = () => ManagedJavaPlanner.Translate(
            "instance", new JavaRequirement { MajorVersions = [17] }, tooMany);
        act.Should().Throw<InvalidOperationException>().WithMessage("*artifact count*");

        var strip = Plan() with
        {
            Recipe = new JavaRuntimeTreeRecipe
            {
                Kind = JavaRuntimeTreeRecipeKind.TarGzip,
                StripLeadingPathComponents = 257,
            },
        };
        act = () => ManagedJavaPlanner.Translate(
            "instance", new JavaRequirement { MajorVersions = [17] }, strip);
        act.Should().Throw<InvalidOperationException>().WithMessage("*strip count*");
    }

    private static string DecodePromise(string promise)
    {
        var encoded = promise[ManagedJavaProjection.PromisePrefix.Length..]
            .Replace('-', '+').Replace('_', '/');
        encoded += (encoded.Length % 4) switch { 2 => "==", 3 => "=", _ => string.Empty };
        return Encoding.UTF8.GetString(Convert.FromBase64String(encoded));
    }

    private static JavaRuntimePlan Plan() => new()
    {
        Provider = "adoptium",
        RuntimeId = "temurin-17.0.10+7",
        MajorVersion = 17,
        ExecutablePath = "bin/java",
        ExecutableMode = 0x1ED,
        Recipe = new JavaRuntimeTreeRecipe
        {
            Kind = JavaRuntimeTreeRecipeKind.TarGzip,
            StripLeadingPathComponents = 1,
        },
        Artifacts =
        [
            new JavaRuntimeArtifact
            {
                Url = "https://java.example/runtime.tar.gz",
                DigestAlgorithm = JavaRuntimeDigestAlgorithm.Sha256,
                Digest = Hex(64),
                Size = 1234,
                RelativePath = "archives/runtime.tar.gz",
            },
        ],
    };

    private static string Hex(int length) => new('a', length);

    private sealed class FakeRuntimeService(JavaRuntimePlan plan) : IJavaRuntimeService
    {
        public int DescribeCalls { get; private set; }
        public int OtherCalls { get; private set; }

        public Task<JavaRuntimePlan> DescribeAsync(
            JavaRequirement requirement,
            CancellationToken ct = default)
        {
            DescribeCalls++;
            return Task.FromResult(plan);
        }

        public Task<JavaRuntimeResolution> LocateAsync(
            JavaRequirement requirement,
            CancellationToken ct = default)
        {
            OtherCalls++;
            throw new NotSupportedException();
        }

        public Task<JavaRuntimeResolution> InspectAsync(
            string javaPath,
            JavaRequirement requirement,
            CancellationToken ct = default)
        {
            OtherCalls++;
            throw new NotSupportedException();
        }

        public Task<JavaRuntimeResolution> ResolveAsync(
            JavaRequirement requirement,
            PathsConfig paths,
            IProgress<FileProgress>? fileProgress = null,
            IProgress<ByteProgress>? byteProgress = null,
            CancellationToken ct = default)
        {
            OtherCalls++;
            throw new NotSupportedException();
        }
    }
}
