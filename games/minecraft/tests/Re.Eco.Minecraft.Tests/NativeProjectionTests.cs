using FluentAssertions;
using ReLib.Engine.Abstractions.Install;

namespace Re.Eco.Minecraft.Tests;

/// <summary>The native projection consumes ReLib's platform-selected native sources. The
/// classification itself is ReLib's (both legacy per-OS maps and modern standalone classifier
/// libraries); this side owns only the kernel archive-projection recipe built from them.</summary>
public sealed class NativeProjectionTests
{
    private const string Subject = "eco.minecraft/instance/mc";

    [Fact]
    public void SelectedNativeSourcesBecomeOneProjectionStep()
    {
        var natives = new[]
        {
            Native("libraries/org/lwjgl/lwjgl/3.3.3/lwjgl-3.3.3-natives-linux.jar", 'a'),
            Native("libraries/org/lwjgl/lwjgl-glfw/3.3.3/lwjgl-glfw-3.3.3-natives-linux.jar", 'b'),
        };

        var plan = NativeProjection.Build(Subject, natives);

        plan.Target.Should().StartWith($"{Subject}/natives/");
        plan.Step.Step.Effects.Where(effect => !effect.Write).Select(effect => effect.Target)
            .Should().Equal(
                Layout.Target(Subject, natives[0].RelativePath),
                Layout.Target(Subject, natives[1].RelativePath));
        plan.Step.Expected.Single().Value.Should().StartWith("archive-projection-v1:");
    }

    [Fact]
    public void NoNativeSourcesStillProduceAnEmptyProjection()
    {
        var plan = NativeProjection.Build(Subject, []);

        plan.Step.Step.Effects.Where(effect => !effect.Write).Should().BeEmpty();
        plan.Step.Step.Effects.Should().ContainSingle(effect => effect.Write);
    }

    [Fact]
    public void RefusesASourceWithoutADigest()
    {
        var natives = new[]
        {
            new NativeLibrarySource
            {
                RelativePath = "libraries/example/native.jar",
                Digest = null,
                DigestAlgorithm = FileHashAlgorithm.Sha1,
                ExtractExcludes = [],
            },
        };

        var act = () => NativeProjection.Build(Subject, natives);

        act.Should().Throw<InvalidOperationException>().WithMessage("*no digest*");
    }

    [Fact]
    public void MergesDuplicateRelativeTargets()
    {
        var native = Native("libraries/example/native.jar", 'c');

        var plan = NativeProjection.Build(Subject, [native, native]);

        plan.Step.Step.Effects.Where(effect => !effect.Write).Should().ContainSingle();
    }

    [Fact]
    public void ExtractsMacOsLegacyJnilibNatives()
    {
        var plan = NativeProjection.Build(Subject, [Native("libraries/example/native.jar", 'd')]);

        var promise = plan.Step.Expected.Single().Value;
        var encoded = promise["archive-projection-v1:".Length..]
            .Replace('-', '+').Replace('_', '/');
        encoded = encoded.PadRight((encoded.Length + 3) / 4 * 4, '=');
        using var document = System.Text.Json.JsonDocument.Parse(
            Convert.FromBase64String(encoded));
        document.RootElement.GetProperty("suffixes").EnumerateArray()
            .Select(item => item.GetString())
            .Should().Contain(".jnilib");
    }

    private static NativeLibrarySource Native(string relativePath, char digest) => new()
    {
        RelativePath = relativePath,
        Digest = new string(digest, 40),
        DigestAlgorithm = FileHashAlgorithm.Sha1,
        ExtractExcludes = ["META-INF/"],
    };
}
