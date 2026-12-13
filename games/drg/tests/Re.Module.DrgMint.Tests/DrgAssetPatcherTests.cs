using System.Reflection;
using FluentAssertions;
using UAssetAPI;
using UAssetAPI.ExportTypes;
using UAssetAPI.Kismet.Bytecode.Expressions;
using UAssetAPI.UnrealTypes;

namespace Re.Module.DrgMint.Tests;

public sealed class DrgAssetPatcherTests
{
    [Fact]
    public void RemapMovesJumpsAndUbergraphEntryPoints()
    {
        var asset = new UAsset(EngineVersion.VER_UE4_27);
        typeof(UAsset).GetField("nameMapIndexList", BindingFlags.NonPublic | BindingFlags.Instance)!
            .SetValue(asset, new List<FString>());
        asset.Exports = [];
        var ubergraph = new FunctionExport(asset, [])
        {
            ObjectName = new FName(asset, "ExecuteUbergraph_Test"),
            ScriptBytecode =
            [
                new EX_Nothing(),
                new EX_Return { ReturnExpression = new EX_Nothing() },
            ],
        };
        var jump = new EX_Jump { CodeOffset = 6 };
        var jumpFunction = new FunctionExport(asset, [])
        {
            ObjectName = new FName(asset, "JumpFunction"),
            ScriptBytecode =
            [
                jump,
                new EX_Nothing(),
                new EX_Return { ReturnExpression = new EX_Nothing() },
            ],
        };
        var target = new EX_IntConst { Value = 1 };
        var callFunction = new FunctionExport(asset, [])
        {
            ObjectName = new FName(asset, "CallFunction"),
            ScriptBytecode =
            [
                new EX_LocalFinalFunction
                {
                    StackNode = FPackageIndex.FromExport(0),
                    Parameters = [target],
                },
                new EX_Return { ReturnExpression = new EX_Nothing() },
            ],
        };
        asset.Exports.Add(ubergraph);
        asset.Exports.Add(jumpFunction);
        asset.Exports.Add(callFunction);

        var snapshot = DrgBytecodeOffsets.Snapshot.Capture(asset);

        // Insert one byte before every target. The jump target moves from 1 to 2; the ubergraph
        // entry point moves from 1 to 2 as well.
        ubergraph.ScriptBytecode = [new EX_Nothing(), .. ubergraph.ScriptBytecode!];
        jumpFunction.ScriptBytecode = [new EX_Nothing(), .. jumpFunction.ScriptBytecode!];

        DrgBytecodeOffsets.Remap(asset, snapshot);

        jump.CodeOffset.Should().Be(7);
        target.Value.Should().Be(2);
    }

    [Fact]
    public void RemapMovesTopLevelLatentActionOffsets()
    {
        var asset = new UAsset(EngineVersion.VER_UE4_27);
        typeof(UAsset).GetField("nameMapIndexList", BindingFlags.NonPublic | BindingFlags.Instance)!
            .SetValue(asset, new List<FString>());
        asset.Exports = [];
        var target = new EX_SkipOffsetConst { Value = 1 };
        var call = new EX_CallMath
        {
            StackNode = new FPackageIndex(0),
            Parameters =
            [
                new EX_StructConst
                {
                    Struct = new FPackageIndex(0),
                    StructSize = 32,
                    Value =
                    [
                        target,
                        new EX_IntConst { Value = 0 },
                        new EX_NameConst { Value = new FName(asset, "ExecuteUbergraph_Test") },
                        new EX_Self(),
                    ],
                },
            ],
        };
        var ubergraph = new FunctionExport(asset, [])
        {
            ObjectName = new FName(asset, "ExecuteUbergraph_Test"),
            ScriptBytecode =
            [
                new EX_Nothing(),
                new EX_Return { ReturnExpression = new EX_Nothing() },
            ],
        };
        var caller = new FunctionExport(asset, [])
        {
            ObjectName = new FName(asset, "CallFunction"),
            ScriptBytecode =
            [
                call,
                new EX_Return { ReturnExpression = new EX_Nothing() },
            ],
        };
        asset.Exports.Add(ubergraph);
        asset.Exports.Add(caller);

        var snapshot = DrgBytecodeOffsets.Snapshot.Capture(asset);
        ubergraph.ScriptBytecode = [new EX_Nothing(), .. ubergraph.ScriptBytecode!];

        DrgBytecodeOffsets.Remap(asset, snapshot);

        target.Value.Should().Be(2);
    }


}
