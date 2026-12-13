using System.Reflection;
using UAssetAPI;
using UAssetAPI.ExportTypes;
using UAssetAPI.Kismet.Bytecode;
using UAssetAPI.Kismet.Bytecode.Expressions;

namespace Re.Module.DrgMint;

/// <summary>UE4 Kismet bytecode offset repair. UAssetAPI rewrites an expression tree in place, but
/// the cooked bytecode stores jump targets and ubergraph entry points as numeric offsets. When a
/// patch changes an expression's serialized size, those numbers must be translated from the old
/// statement layout to the new one or the game reads a valid-looking asset and crashes.</summary>
internal static class DrgBytecodeOffsets
{
    /// <summary>Captures the top-level statement starts before a patch mutates bytecode so jump
    /// targets and ubergraph entry points can be rewritten to their new offsets. UAssetAPI does not
    /// do this automatically when an expression changes serialized size.</summary>
    internal sealed class Snapshot
    {
        public Dictionary<StructExport, List<(int Offset, KismetExpression Expression)>> Functions { get; } = new();

        public static Snapshot Capture(UAsset asset)
        {
            var snapshot = new Snapshot();
            foreach (var function in asset.Exports.OfType<StructExport>())
            {
                if (function.ScriptBytecode is null)
                    continue;
                var statements = new List<(int, KismetExpression)>(function.ScriptBytecode.Length);
                var offset = 0;
                foreach (var expression in function.ScriptBytecode)
                {
                    statements.Add((offset, expression));
                    offset += Size(expression, asset);
                }
                snapshot.Functions.Add(function, statements);
            }
            return snapshot;
        }
    }

    /// <summary>Captures the current statement layout before applying a size-changing patch.</summary>
    public static Snapshot Capture(UAsset asset) => Snapshot.Capture(asset);

    /// <summary>Rewrites jump targets and ubergraph entry points after expression sizes changed.</summary>
    public static void Remap(UAsset asset, Snapshot snapshot)
    {
        var current = new Dictionary<StructExport, List<(int Offset, KismetExpression Expression)>>();
        foreach (var (function, _) in snapshot.Functions)
        {
            if (function.ScriptBytecode is null)
                continue;
            var statements = new List<(int, KismetExpression)>(function.ScriptBytecode.Length);
            var offset = 0;
            foreach (var expression in function.ScriptBytecode)
            {
                statements.Add((offset, expression));
                offset += Size(expression, asset);
            }
            current.Add(function, statements);
        }

        var maps = new Dictionary<StructExport, Dictionary<uint, uint>>();
        foreach (var (function, oldStatements) in snapshot.Functions)
        {
            var map = new Dictionary<uint, uint>();
            var oldByExpression = new Dictionary<KismetExpression, int>(ReferenceEqualityComparer.Instance);
            foreach (var (offset, expression) in oldStatements)
                oldByExpression[expression] = offset;
            foreach (var (offset, expression) in current[function])
            {
                if (oldByExpression.TryGetValue(expression, out var oldOffset))
                    map[(uint)oldOffset] = (uint)offset;
            }
            if (current[function].Count == oldStatements.Count)
            {
                for (var index = 0; index < oldStatements.Count; index++)
                    map.TryAdd((uint)oldStatements[index].Offset, (uint)current[function][index].Offset);
            }
            maps.Add(function, map);
        }

        var ubergraph = asset.Exports.OfType<StructExport>().FirstOrDefault(export =>
            export.ObjectName.Value.Value.StartsWith("ExecuteUbergraph", StringComparison.Ordinal));
        var ubergraphIndex = ubergraph is null ? -1 : asset.Exports.IndexOf(ubergraph);
        var ubergraphMap = ubergraph is null ? null : maps[ubergraph];

        foreach (var (function, oldStatements) in snapshot.Functions)
        {
            var map = maps[function];
            var oldByExpression = new Dictionary<KismetExpression, int>(ReferenceEqualityComparer.Instance);
            foreach (var (offset, expression) in oldStatements)
                oldByExpression[expression] = offset;
            foreach (var (offset, expression) in current[function])
            {
                var delta = oldByExpression.TryGetValue(expression, out var oldOffset)
                    ? offset - oldOffset
                    : 0;
                RemapExpression(expression, map, ubergraphMap, ubergraphIndex, delta, true);
            }
        }
    }

    private static void RemapExpression(
        KismetExpression expression,
        IReadOnlyDictionary<uint, uint> map,
        IReadOnlyDictionary<uint, uint>? ubergraphMap,
        int ubergraphIndex,
        int delta,
        bool topLevel)
    {
        switch (expression)
        {
            case EX_Jump jump when topLevel:
                jump.CodeOffset = MapOffset(map, jump.CodeOffset);
                break;
            case EX_JumpIfNot jump when topLevel:
                jump.CodeOffset = MapOffset(map, jump.CodeOffset);
                break;
            case EX_PushExecutionFlow push when topLevel:
                push.PushingAddress = MapOffset(map, push.PushingAddress);
                break;
            case EX_SwitchValue value:
                value.EndGotoOffset = unchecked((uint)(value.EndGotoOffset + delta));
                for (var index = 0; index < value.Cases.Length; index++)
                {
                    var branch = value.Cases[index];
                    branch.NextOffset = unchecked((uint)(branch.NextOffset + delta));
                    value.Cases[index] = branch;
                }
                break;
            case EX_LocalFinalFunction call when topLevel && ubergraphMap is not null
                && call.StackNode.Index == ubergraphIndex + 1:
                if (call.Parameters.Length > 0 && call.Parameters[0] is EX_IntConst target)
                    target.Value = checked((int)MapOffset(ubergraphMap, checked((uint)target.Value)));
                break;
            case EX_CallMath call when topLevel && ubergraphMap is not null:
                RemapLatentAction(call, ubergraphMap);
                break;
        }

        foreach (var field in expression.GetType()
                     .GetFields(BindingFlags.Public | BindingFlags.Instance))
        {
            if (field.FieldType == typeof(KismetExpression))
            {
                if (field.GetValue(expression) is KismetExpression child)
                    RemapExpression(child, map, ubergraphMap, ubergraphIndex, delta, false);
            }
            else if (field.FieldType == typeof(KismetExpression[]))
            {
                if (field.GetValue(expression) is KismetExpression[] children)
                {
                    foreach (var child in children)
                        RemapExpression(child, map, ubergraphMap, ubergraphIndex, delta, false);
                }
            }
            else if (field.FieldType == typeof(List<KismetExpression>))
            {
                if (field.GetValue(expression) is List<KismetExpression> children)
                {
                    foreach (var child in children)
                        RemapExpression(child, map, ubergraphMap, ubergraphIndex, delta, false);
                }
            }
            else if (field.FieldType == typeof(FKismetSwitchCase[]))
            {
                if (field.GetValue(expression) is FKismetSwitchCase[] branches)
                {
                    for (var index = 0; index < branches.Length; index++)
                    {
                        var branch = branches[index];
                        RemapExpression(branch.CaseIndexValueTerm, map, ubergraphMap, ubergraphIndex, delta, false);
                        RemapExpression(branch.CaseTerm, map, ubergraphMap, ubergraphIndex, delta, false);
                        branches[index] = branch;
                    }
                }
            }
        }

        if (expression is EX_StructConst literal)
        {
            foreach (var child in literal.Value)
                RemapExpression(child, map, ubergraphMap, ubergraphIndex, delta, false);
        }
    }

    private static void RemapLatentAction(
        EX_CallMath call,
        IReadOnlyDictionary<uint, uint> ubergraphMap)
    {
        foreach (var parameter in call.Parameters)
        {
            if (parameter is not EX_StructConst literal
                || literal.Value.Length < 3
                || literal.Value[0] is not EX_SkipOffsetConst skip
                || literal.Value[2] is not EX_NameConst name
                || !name.Value.Value.Value.StartsWith("ExecuteUbergraph", StringComparison.Ordinal))
                continue;
            skip.Value = MapOffset(ubergraphMap, skip.Value);
        }
    }

    private static uint MapOffset(IReadOnlyDictionary<uint, uint> map, uint offset)
    {
        if (map.TryGetValue(offset, out var mapped))
            return mapped;
        throw new InvalidDataException($"Bytecode offset {offset} does not name a statement start.");
    }

    private static int Size(KismetExpression expression, UAsset asset)
    {
        using var stream = new MemoryStream();
        using var writer = new AssetBinaryWriter(stream, asset);
        return ExpressionSerializer.WriteExpression(expression, writer);
    }

}
