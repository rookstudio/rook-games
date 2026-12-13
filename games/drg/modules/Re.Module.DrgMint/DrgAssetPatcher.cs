using System.Reflection;
using UAssetAPI;
using UAssetAPI.ExportTypes;
using UAssetAPI.FieldTypes;
using UAssetAPI.Kismet.Bytecode;
using UAssetAPI.Kismet.Bytecode.Expressions;
using UAssetAPI.UnrealTypes;

namespace Re.Module.DrgMint;

/// <summary>The exact cooked-asset edits the external integration needs: spawn the mod initializer
/// from the base player controller, hide the game's modded-server checks, and redirect the modding
/// menu/server-list widgets at the integration assets. Each method rewrites the <c>.uasset</c> and
/// <c>.uexp</c> pair at the supplied path.</summary>
internal static class DrgAssetPatcher
{
    private sealed record ImportSpec(string ClassPackage, string ClassName, string ObjectName);

    /// <summary>Injects the <c>MI_SpawnMods</c> actor spawn into <c>BP_PlayerControllerBase</c>'s
    /// <c>ReceiveBeginPlay</c>.</summary>
    public static void PatchPlayerControllerBase(string path)
    {
        var asset = Load(path);
        var snapshot = DrgBytecodeOffsets.Capture(asset);
        var transform = GetImport(asset,
            new ImportSpec("/Script/CoreUObject", "Package", "/Script/CoreUObject"),
            new ImportSpec("/Script/CoreUObject", "ScriptStruct", "Transform"));
        var actor = GetImport(asset,
            new ImportSpec("/Script/CoreUObject", "Package", "/Script/Engine"),
            new ImportSpec("/Script/CoreUObject", "Class", "Actor"));
        var loadClass = GetImport(asset,
            new ImportSpec("/Script/CoreUObject", "Package", "/Script/Engine"),
            new ImportSpec("/Script/CoreUObject", "Class", "KismetSystemLibrary"),
            new ImportSpec("/Script/CoreUObject", "Function", "LoadClassAsset_Blocking"));
        var makeTransform = GetImport(asset,
            new ImportSpec("/Script/CoreUObject", "Package", "/Script/Engine"),
            new ImportSpec("/Script/CoreUObject", "Class", "KismetMathLibrary"),
            new ImportSpec("/Script/CoreUObject", "Function", "MakeTransform"));
        var beginSpawn = GetImport(asset,
            new ImportSpec("/Script/CoreUObject", "Package", "/Script/Engine"),
            new ImportSpec("/Script/CoreUObject", "Class", "GameplayStatics"),
            new ImportSpec("/Script/CoreUObject", "Function", "BeginDeferredActorSpawnFromClass"));
        var finishSpawn = GetImport(asset,
            new ImportSpec("/Script/CoreUObject", "Package", "/Script/Engine"),
            new ImportSpec("/Script/CoreUObject", "Class", "GameplayStatics"),
            new ImportSpec("/Script/CoreUObject", "Function", "FinishSpawningActor"));

        var functionIndex = asset.Exports.FindIndex(export =>
            export is FunctionExport function
            && function.ObjectName.Value.Value == "ReceiveBeginPlay");
        if (functionIndex < 0)
            throw new InvalidDataException("BP_PlayerControllerBase has no ReceiveBeginPlay.");
        var function = (FunctionExport)asset.Exports[functionIndex];
        var owner = FPackageIndex.FromExport(functionIndex);
        var propClassName = Name(asset, "begin_spawn");
        var propTransformName = Name(asset, "transform");
        var propBeginSpawnName = Name(asset, "begin_spawn");
        var propClass = ObjectProperty(asset, "begin_spawn", actor, "ObjectProperty");
        var propTransform = StructProperty(asset, "transform", transform);
        var propBeginSpawn = ObjectProperty(asset, "begin_spawn", actor, "ObjectProperty");
        function.LoadedProperties =
        [
            .. function.LoadedProperties,
            propClass,
            propTransform,
            propBeginSpawn,
        ];

        KismetPropertyPointer Pointer(FName name) => new(new FFieldPath([name], owner));
        EX_LocalVariable Local(FName name) => new() { Variable = Pointer(name) };

        var transformExpression = new EX_CallMath
        {
            StackNode = makeTransform,
            Parameters =
            [
                new EX_VectorConst { Value = new FVector(0f, 0f, 0f) },
                // Mint writes this parameter as a vector constant; the VM only reads 12 bytes.
                new EX_VectorConst { Value = new FVector(0f, 0f, 0f) },
                new EX_VectorConst { Value = new FVector(1f, 1f, 1f) },
            ],
        };
        var loadExpression = new EX_LetObj
        {
            VariableExpression = Local(propClassName),
            AssignmentExpression = new EX_CallMath
            {
                StackNode = loadClass,
                Parameters =
                [
                    new EX_SoftObjectConst
                    {
                        Value = new EX_StringConst
                        {
                            Value = "/Game/_AssemblyStorm/ModIntegration/MI_SpawnMods.MI_SpawnMods_C",
                        },
                    },
                ],
            },
        };
        var transformAssignment = new EX_Let
        {
            Value = Pointer(propTransformName),
            Variable = Local(propTransformName),
            Expression = transformExpression,
        };
        var beginExpression = new EX_LetObj
        {
            VariableExpression = Local(propBeginSpawnName),
            AssignmentExpression = new EX_CallMath
            {
                StackNode = beginSpawn,
                Parameters =
                [
                    new EX_Self(),
                    Local(propClassName),
                    Local(propTransformName),
                    new EX_ByteConst { Value = 1 },
                    new EX_Self(),
                ],
            },
        };
        var finishExpression = new EX_CallMath
        {
            StackNode = finishSpawn,
            Parameters = [Local(propBeginSpawnName), Local(propTransformName)],
        };
        function.ScriptBytecode =
        [
            loadExpression,
            transformAssignment,
            beginExpression,
            finishExpression,
            .. function.ScriptBytecode,
        ];
        DrgBytecodeOffsets.Remap(asset, snapshot);
        Save(asset, path);
    }

    /// <summary>Replaces every <c>FSDIsModdedServer</c> and <c>FSDIsModdedSandboxServer</c> call
    /// with a literal false in the supplied asset.</summary>
    public static void ReplaceModdedChecks(string path)
    {
        var asset = Load(path);
        var snapshot = DrgBytecodeOffsets.Capture(asset);
        var isModded = FindFunction(asset, "FSDIsModdedServer");
        var isSandbox = FindFunction(asset, "FSDIsModdedSandboxServer");
        foreach (var export in asset.Exports.OfType<StructExport>())
        {
            if (export.ScriptBytecode is null)
                continue;
            for (var index = 0; index < export.ScriptBytecode.Length; index++)
            {
                export.ScriptBytecode[index] = Walk(
                    export.ScriptBytecode[index],
                    expression => expression is EX_CallMath call
                        && (call.StackNode.Index == isModded?.Index
                            || call.StackNode.Index == isSandbox?.Index)
                            ? new EX_False()
                            : null);
            }
        }
        DrgBytecodeOffsets.Remap(asset, snapshot);
        Save(asset, path);
    }

    /// <summary>Removes the modding tab button from the escape menu's tab array.</summary>
    public static void HideModdingTabButton(string path)
    {
        var asset = Load(path);
        var snapshot = DrgBytecodeOffsets.Capture(asset);
        foreach (var export in asset.Exports.OfType<StructExport>())
        {
            if (export.ScriptBytecode is null)
                continue;
            for (var index = 0; index < export.ScriptBytecode.Length; index++)
            {
                export.ScriptBytecode[index] = Walk(export.ScriptBytecode[index], expression =>
                {
                    if (expression is EX_SetArray array && array.Elements.Length == 2)
                    {
                        array.Elements = array.Elements.Where(element =>
                            !(element is EX_InstanceVariable variable
                                && variable.Variable.New?.Path.LastOrDefault()?.Value.Value
                                    == "BTN_Modding")).ToArray();
                    }
                    return null;
                });
            }
        }
        DrgBytecodeOffsets.Remap(asset, snapshot);
        Save(asset, path);
    }

    /// <summary>Redirects the modding tab item at the integration UI class.</summary>
    public static void RedirectModdingTabItem(string path)
    {
        var asset = Load(path);
        var snapshot = DrgBytecodeOffsets.Capture(asset);
        var tab = GetImport(asset,
            new ImportSpec("/Script/CoreUObject", "Package",
                "/Game/UI/Menu_EscapeMenu/Modding/ITM_Tab_Modding"),
            new ImportSpec("/Script/UMG", "WidgetBlueprintGeneratedClass", "ITM_Tab_Modding_C"));
        var defaultObject = GetImport(asset,
            new ImportSpec("/Script/CoreUObject", "Package",
                "/Game/UI/Menu_EscapeMenu/Modding/ITM_Tab_Modding"),
            new ImportSpec("/Game/UI/Menu_EscapeMenu/Modding/ITM_Tab_Modding",
                "ITM_Tab_Modding_C", "Default__ITM_Tab_Modding_C"));
        var newClass = Name(asset, "MI_UI_C");
        var newDefault = Name(asset, "Default__MI_UI_C");
        var newPackage = Name(asset, "/Game/_AssemblyStorm/ModIntegration/MI_UI");
        var defaultImport = asset.Imports[-defaultObject.Index - 1];
        defaultImport.ObjectName = newDefault;
        defaultImport.ClassPackage = newPackage;
        defaultImport.ClassName = newClass;
        var tabImport = asset.Imports[-tab.Index - 1];
        var packageIndex = tabImport.OuterIndex;
        tabImport.ObjectName = newClass;
        asset.Imports[-packageIndex.Index - 1].ObjectName = newPackage;
        DrgBytecodeOffsets.Remap(asset, snapshot);
        Save(asset, path);
    }

    /// <summary>Patches the server-list entry's modded check/target-platform calls and redirects its
    /// mod tooltip at the rebuilt integration widget.</summary>
    public static void PatchServerListEntry(string path)
    {
        var asset = Load(path);
        var snapshot = DrgBytecodeOffsets.Capture(asset);
        var modsIndex = asset.Imports.FindIndex(import =>
            import.ClassPackage.Value.Value == "/Script/CoreUObject"
            && import.ClassName.Value.Value == "Function"
            && import.ObjectName.Value.Value == "FSDGetModsInstalled");
        var platformIndex = asset.Imports.FindIndex(import =>
            import.ClassPackage.Value.Value == "/Script/CoreUObject"
            && import.ClassName.Value.Value == "Function"
            && import.ObjectName.Value.Value == "FSDTargetPlatform");
        var modsFunction = modsIndex < 0 ? (int?)null : -modsIndex - 1;
        var platformFunction = platformIndex < 0 ? (int?)null : -platformIndex - 1;
        foreach (var export in asset.Exports.OfType<StructExport>())
        {
            if (export.ScriptBytecode is null)
                continue;
            var name = export.ObjectName.Value.Value;
            var swapPlatform = name is "GetMissionToolTip" or "SetSession";
            for (var index = 0; index < export.ScriptBytecode.Length; index++)
            {
                export.ScriptBytecode[index] = Walk(export.ScriptBytecode[index], expression =>
                {
                    if (expression is not EX_CallMath call)
                        return null;
                    if (call.StackNode.Index == modsFunction && call.Parameters.Length == 2)
                        call.Parameters[1] = new EX_False();
                    if (swapPlatform && call.StackNode.Index == platformFunction)
                        return new EX_ByteConst { Value = 0 };
                    return null;
                });
            }
        }
        var tooltip = GetImport(asset,
            new ImportSpec("/Script/CoreUObject", "Package",
                "/Game/UI/Menu_ServerList/TOOLTIP_ServerEntry_Mods"),
            new ImportSpec("/Script/UMG", "WidgetBlueprintGeneratedClass",
                "TOOLTIP_ServerEntry_Mods_C"));
        var tooltipDefault = GetImport(asset,
            new ImportSpec("/Script/CoreUObject", "Package",
                "/Game/UI/Menu_ServerList/TOOLTIP_ServerEntry_Mods"),
            new ImportSpec("/Game/UI/Menu_ServerList/TOOLTIP_ServerEntry_Mods",
                "TOOLTIP_ServerEntry_Mods_C", "Default__TOOLTIP_ServerEntry_Mods_C"));
        var newPackage = Name(
            asset, "/Game/_AssemblyStorm/ModIntegration/RebuiltAssets/TOOLTIP_ServerEntry_Mods");
        asset.Imports[-tooltipDefault.Index - 1].ClassPackage = newPackage;
        var package = asset.Imports[-tooltip.Index - 1].OuterIndex;
        asset.Imports[-package.Index - 1].ObjectName = newPackage;
        DrgBytecodeOffsets.Remap(asset, snapshot);
        Save(asset, path);
    }

    private static UAsset Load(string path) =>
        new(path, EngineVersion.VER_UE4_27);

    private static void Save(UAsset asset, string path) => asset.Write(path);

    private static FName Name(UAsset asset, string value) => new(asset, value);

    private static FObjectProperty ObjectProperty(
        UAsset asset,
        string name,
        FPackageIndex className,
        string serializedType) => new()
    {
        SerializedType = Name(asset, serializedType),
        Name = Name(asset, name),
        Flags = EObjectFlags.RF_Public,
        ArrayDim = EArrayDim.TArray,
        ElementSize = 8,
        PropertyFlags = EPropertyFlags.CPF_None,
        RepIndex = 0,
        RepNotifyFunc = Name(asset, "None"),
        BlueprintReplicationCondition = ELifetimeCondition.COND_None,
        PropertyClass = className,
    };

    private static FStructProperty StructProperty(
        UAsset asset,
        string name,
        FPackageIndex structName) => new()
    {
        SerializedType = Name(asset, "StructProperty"),
        Name = Name(asset, name),
        Flags = EObjectFlags.RF_Public,
        ArrayDim = EArrayDim.TArray,
        ElementSize = 48,
        PropertyFlags = EPropertyFlags.CPF_None,
        RepIndex = 0,
        RepNotifyFunc = Name(asset, "None"),
        BlueprintReplicationCondition = ELifetimeCondition.COND_None,
        Struct = structName,
    };

    private static FPackageIndex GetImport(UAsset asset, params ImportSpec[] chain)
    {
        var packageIndex = new FPackageIndex(0);
        foreach (var spec in chain)
        {
            var index = asset.Imports.FindIndex(import =>
                import.ClassPackage.Value.Value == spec.ClassPackage
                && import.ClassName.Value.Value == spec.ClassName
                && import.ObjectName.Value.Value == spec.ObjectName
                && import.OuterIndex.Index == packageIndex.Index);
            packageIndex = index >= 0
                ? FPackageIndex.FromImport(index)
                : asset.AddImport(new Import(
                    spec.ClassPackage,
                    spec.ClassName,
                    packageIndex,
                    spec.ObjectName,
                    false,
                    asset));
        }
        return packageIndex;
    }

    private static FPackageIndex? FindFunction(UAsset asset, string name)
    {
        var index = asset.Imports.FindIndex(import =>
            import.ClassPackage.Value.Value == "/Script/CoreUObject"
            && import.ClassName.Value.Value == "Function"
            && import.ObjectName.Value.Value == name);
        return index < 0 ? null : FPackageIndex.FromImport(index);
    }

    /// <summary>Visits every nested expression field and replaces a matched node.</summary>
    private static KismetExpression Walk(
        KismetExpression expression,
        Func<KismetExpression, KismetExpression?> replace)
    {
        var replacement = replace(expression);
        if (replacement is not null)
            return replacement;
        foreach (var field in expression.GetType()
                     .GetFields(BindingFlags.Public | BindingFlags.Instance))
        {
            if (field.FieldType == typeof(KismetExpression))
            {
                if (field.GetValue(expression) is KismetExpression child)
                    field.SetValue(expression, Walk(child, replace));
            }
            else if (field.FieldType == typeof(KismetExpression[]))
            {
                if (field.GetValue(expression) is KismetExpression[] children)
                {
                    for (var index = 0; index < children.Length; index++)
                        children[index] = Walk(children[index], replace);
                }
            }
            else if (field.FieldType == typeof(List<KismetExpression>))
            {
                if (field.GetValue(expression) is List<KismetExpression> children)
                {
                    for (var index = 0; index < children.Count; index++)
                        children[index] = Walk(children[index], replace);
                }
            }
            else if (field.FieldType == typeof(FKismetSwitchCase[]))
            {
                if (field.GetValue(expression) is FKismetSwitchCase[] branches)
                {
                    for (var index = 0; index < branches.Length; index++)
                    {
                        var branch = branches[index];
                        branch.CaseIndexValueTerm = Walk(branch.CaseIndexValueTerm, replace);
                        branch.CaseTerm = Walk(branch.CaseTerm, replace);
                        branches[index] = branch;
                    }
                }
            }
        }
        if (expression is EX_StructConst literal)
        {
            for (var index = 0; index < literal.Value.Length; index++)
                literal.Value[index] = Walk(literal.Value[index], replace);
        }
        return expression;
    }
}
