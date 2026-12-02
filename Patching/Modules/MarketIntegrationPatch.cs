using System;
using System.Linq;
using Mono.Cecil;
using Mono.Cecil.Cil;
using Mono.Cecil.Rocks;

namespace BongoCatPatcher;

public sealed class MarketIntegrationPatch : IPatchModule
{
    public string Name => "MarketIntegration";

    public bool IsEnabled(PatchOptions options) => options.MarketIntegration;

    public void Apply(PatchContext ctx, Action<string>? log)
    {
        var module = ctx.Module;
        var steamItemRuntimeType = ctx.FindType("BongoCat.SteamItemRuntime");
        var steamIdRefType = ctx.FindType("BongoCat.SteamItemIdReference");
        var catInventoryType = ctx.FindType("BongoCat.CatInventory");
        var itemExchangeType = ctx.FindType("BongoCat.ItemExchange");
        var itemTooltipType = ctx.FindType("UI.Tooltips.ItemTooltip");
        var newItemPopupType = ctx.FindType("NewItemPopup");
        var qualityCatType = ctx.FindType("BongoCat.SteamJsonParser.QualityCategory");

        if (steamItemRuntimeType == null || steamIdRefType == null || catInventoryType == null ||
            itemExchangeType == null || itemTooltipType == null || newItemPopupType == null || qualityCatType == null)
        {
            log?.Invoke("  [-] Не найдены целевые классы для MarketIntegration.");
            return;
        }

        var applicationType = ctx.CoreModule.MainModule.Types.First(t => t.FullName == "UnityEngine.Application");
        var pathType = ctx.Mscorlib.MainModule.Types.First(t => t.FullName == "System.IO.Path");
        var fileType = ctx.Mscorlib.MainModule.Types.First(t => t.FullName == "System.IO.File");
        var streamWriterType = ctx.Mscorlib.MainModule.Types.First(t => t.FullName == "System.IO.StreamWriter");
        var textWriterType = ctx.Mscorlib.MainModule.Types.First(t => t.FullName == "System.IO.TextWriter");
        var stringBuilderType = ctx.Mscorlib.MainModule.Types.First(t => t.FullName == "System.Text.StringBuilder");
        var dateTimeType = ctx.Mscorlib.MainModule.Types.First(t => t.FullName == "System.DateTime");
        var stringType = ctx.Mscorlib.MainModule.Types.First(t => t.FullName == "System.String");
        var itemDataType = ctx.Heathen.MainModule.Types.First(t => t.FullName == "Heathen.SteamworksIntegration.ItemData");

        var persistentDataPathRef = module.ImportReference(
            applicationType.Methods.First(m => m.Name == "get_persistentDataPath" && m.Parameters.Count == 0));
        var pathCombineRef = module.ImportReference(
            pathType.Methods.First(m => m.Name == "Combine" && m.Parameters.Count == 2 && m.Parameters[0].ParameterType.FullName == "System.String"));
        var fileExistsRef = module.ImportReference(
            fileType.Methods.First(m => m.Name == "Exists" && m.Parameters.Count == 1));
        var getLastWriteRef = module.ImportReference(
            fileType.Methods.First(m => m.Name == "GetLastWriteTime" && m.Parameters.Count == 1));
        var readAllTextRef = module.ImportReference(
            fileType.Methods.First(m => m.Name == "ReadAllText" && m.Parameters.Count == 1));
        var writeAllTextRef = module.ImportReference(
            fileType.Methods.First(m => m.Name == "WriteAllText" && m.Parameters.Count == 2 && m.Parameters[1].ParameterType.FullName == "System.String"));

        // O(1) StreamWriter append references
        var streamWriterRef = module.ImportReference(streamWriterType);
        var streamWriterAppendCtorRef = module.ImportReference(
            streamWriterType.Methods.First(m => m.Name == ".ctor" && m.Parameters.Count == 2 &&
                                                m.Parameters[0].ParameterType.FullName == "System.String" &&
                                                m.Parameters[1].ParameterType.FullName == "System.Boolean"));
        var textWriterWriteLineStrRef = module.ImportReference(
            textWriterType.Methods.First(m => m.Name == "WriteLine" && m.Parameters.Count == 1 &&
                                              m.Parameters[0].ParameterType.FullName == "System.String"));
        var textWriterDisposeRef = module.ImportReference(
            textWriterType.Methods.First(m => m.Name == "Dispose" && m.Parameters.Count == 0));

        // O(N) StringBuilder references (zero intermediate string allocations)
        var sbRef = module.ImportReference(stringBuilderType);
        var sbCtorCapRef = module.ImportReference(
            stringBuilderType.Methods.First(m => m.Name == ".ctor" && m.Parameters.Count == 1 &&
                                                 m.Parameters[0].ParameterType.FullName == "System.Int32"));
        var sbAppendStrRef = module.ImportReference(
            stringBuilderType.Methods.First(m => m.Name == "Append" && m.Parameters.Count == 1 &&
                                                 m.Parameters[0].ParameterType.FullName == "System.String"));
        var sbAppendCharRef = module.ImportReference(
            stringBuilderType.Methods.First(m => m.Name == "Append" && m.Parameters.Count == 1 &&
                                                 m.Parameters[0].ParameterType.FullName == "System.Char"));
        var sbAppendInt32Ref = module.ImportReference(
            stringBuilderType.Methods.First(m => m.Name == "Append" && m.Parameters.Count == 1 &&
                                                 m.Parameters[0].ParameterType.FullName == "System.Int32"));
        var sbAppendInt64Ref = module.ImportReference(
            stringBuilderType.Methods.First(m => m.Name == "Append" && m.Parameters.Count == 1 &&
                                                 m.Parameters[0].ParameterType.FullName == "System.Int64"));
        var sbAppendObjRef = module.ImportReference(
            stringBuilderType.Methods.First(m => m.Name == "Append" && m.Parameters.Count == 1 &&
                                                 m.Parameters[0].ParameterType.FullName == "System.Object"));
        var sbToStringRef = module.ImportReference(
            stringBuilderType.Methods.First(m => m.Name == "ToString" && m.Parameters.Count == 0));

        var dateTimeRef = module.ImportReference(dateTimeType);
        var dtNowRef = module.ImportReference(dateTimeType.Methods.First(m => m.Name == "get_Now" && m.Parameters.Count == 0));
        var dtEqualsRef = module.ImportReference(dateTimeType.Methods.First(m => m.Name == "op_Equality" && m.Parameters.Count == 2));

        var strIsNullOrEmptyRef = module.ImportReference(stringType.Methods.First(m => m.Name == "IsNullOrEmpty" && m.Parameters.Count == 1));
        var strOpEqRef = module.ImportReference(stringType.Methods.First(m => m.Name == "op_Equality" && m.Parameters.Count == 2));
        var strConcat2Ref = module.ImportReference(
            stringType.Methods.First(m => m.Name == "Concat" && m.Parameters.Count == 2 && m.Parameters[0].ParameterType.FullName == "System.String"));
        var strSplitOptRef = module.ImportReference(
            stringType.Methods.First(m => m.Name == "Split" && m.Parameters.Count == 2 && m.Parameters[0].ParameterType.FullName == "System.Char"));

        var getTotalQuantityRef = module.ImportReference(itemDataType.Methods.First(m => m.Name == "GetTotalQuantity" && m.Parameters.Count == 0));

        var openDict = ctx.OpenDictType;
        var openList = ctx.OpenListType;

        // Dictionary<string, string>
        var dictStrStrType = new GenericInstanceType(module.ImportReference(openDict));
        dictStrStrType.GenericArguments.Add(module.TypeSystem.String);
        dictStrStrType.GenericArguments.Add(module.TypeSystem.String);
        var dictStrStrCtor = ctx.MakeHostInstanceGeneric(openDict.Methods.First(m => m.Name == ".ctor" && m.Parameters.Count == 0), module.TypeSystem.String, module.TypeSystem.String);
        var dictStrStrSet = ctx.MakeHostInstanceGeneric(openDict.Methods.First(m => m.Name == "set_Item" && m.Parameters.Count == 2), module.TypeSystem.String, module.TypeSystem.String);
        var dictStrStrTryGet = ctx.MakeHostInstanceGeneric(openDict.Methods.First(m => m.Name == "TryGetValue" && m.Parameters.Count == 2), module.TypeSystem.String, module.TypeSystem.String);

        // Dictionary<string, bool>
        var dictStrBoolType = new GenericInstanceType(module.ImportReference(openDict));
        dictStrBoolType.GenericArguments.Add(module.TypeSystem.String);
        dictStrBoolType.GenericArguments.Add(module.TypeSystem.Boolean);
        var dictStrBoolCtor = ctx.MakeHostInstanceGeneric(openDict.Methods.First(m => m.Name == ".ctor" && m.Parameters.Count == 0), module.TypeSystem.String, module.TypeSystem.Boolean);
        var dictStrBoolSet = ctx.MakeHostInstanceGeneric(openDict.Methods.First(m => m.Name == "set_Item" && m.Parameters.Count == 2), module.TypeSystem.String, module.TypeSystem.Boolean);
        var dictStrBoolTryGet = ctx.MakeHostInstanceGeneric(openDict.Methods.First(m => m.Name == "TryGetValue" && m.Parameters.Count == 2), module.TypeSystem.String, module.TypeSystem.Boolean);

        // List<SteamItemRuntime>
        var listRuntimeCountRef = ctx.MakeHostInstanceGeneric(openList.Methods.First(m => m.Name == "get_Count"), steamItemRuntimeType);
        var listRuntimeGetRef = ctx.MakeHostInstanceGeneric(openList.Methods.First(m => m.Name == "get_Item"), steamItemRuntimeType);

        var idRefInstField = steamIdRefType.Fields.First(f => f.Name == "Inst" && f.IsStatic);
        var tryGetItemMethod = steamIdRefType.Methods.First(m => m.Name == "TryGetItem" && m.Parameters.Count == 2);
        var getIdMethod = steamItemRuntimeType.Methods.First(m => m.Name == "get_Id");
        var getItemNameMethod = steamItemRuntimeType.Methods.First(m => m.Name == "get_ItemName");
        var getIsFavMethod = steamItemRuntimeType.Methods.First(m => m.Name == "get_IsFavorite");
        var runtimeDataField = steamItemRuntimeType.Fields.First(f => f.Name == "RuntimeData");
        var qualityField = steamItemRuntimeType.Fields.First(f => f.Name == "QualityCategory");
        var itemSlotField = steamItemRuntimeType.Fields.First(f => f.Name == "ItemSlot");
        var marketableField = steamItemRuntimeType.Fields.First(f => f.Name == "Marketable");
        var catInvItemsField = catInventoryType.Fields.First(f => f.Name == "Items");

        PatchContext.EnsurePublic(steamItemRuntimeType);
        PatchContext.EnsurePublic(steamIdRefType);
        PatchContext.EnsurePublic(catInventoryType);
        PatchContext.EnsurePublic(qualityCatType);
        PatchContext.EnsurePublic(idRefInstField);
        PatchContext.EnsurePublic(tryGetItemMethod);
        PatchContext.EnsurePublic(getIdMethod);
        PatchContext.EnsurePublic(getItemNameMethod);
        PatchContext.EnsurePublic(getIsFavMethod);
        PatchContext.EnsurePublic(runtimeDataField);
        PatchContext.EnsurePublic(qualityField);
        PatchContext.EnsurePublic(itemSlotField);
        PatchContext.EnsurePublic(marketableField);
        PatchContext.EnsurePublic(catInvItemsField);

        var helperType = ctx.FindType("BongoCat.BongoMarketHelper");
        if (helperType == null)
        {
            helperType = new TypeDefinition(
                "BongoCat",
                "BongoMarketHelper",
                TypeAttributes.Public | TypeAttributes.Abstract | TypeAttributes.Sealed | TypeAttributes.BeforeFieldInit,
                module.TypeSystem.Object);

            var fPrices = new FieldDefinition("Prices", FieldAttributes.Public | FieldAttributes.Static, dictStrStrType);
            var fProtected = new FieldDefinition("ProtectedItems", FieldAttributes.Public | FieldAttributes.Static, dictStrBoolType);
            var fLastCfgTime = new FieldDefinition("LastConfigTime", FieldAttributes.Public | FieldAttributes.Static, dateTimeRef);
            var fLastCheckTime = new FieldDefinition("LastCheckTime", FieldAttributes.Public | FieldAttributes.Static, module.TypeSystem.Single);

            helperType.Fields.Add(fPrices);
            helperType.Fields.Add(fProtected);
            helperType.Fields.Add(fLastCfgTime);
            helperType.Fields.Add(fLastCheckTime);

            // 1. ReloadConfigIfNeeded() — троттлинг строго по реальному времени (не чаще 1 раза в 5.0 секунд)
            var mReload = new MethodDefinition(
                "ReloadConfigIfNeeded",
                MethodAttributes.Public | MethodAttributes.Static | MethodAttributes.HideBySig,
                module.TypeSystem.Void);
            mReload.Body.InitLocals = true;
            {
                var vNow = new VariableDefinition(module.TypeSystem.Single);
                var vPath = new VariableDefinition(module.TypeSystem.String);
                var vFileDt = new VariableDefinition(dateTimeRef);
                var vNewPrices = new VariableDefinition(dictStrStrType);
                var vNewProt = new VariableDefinition(dictStrBoolType);
                var vLines = new VariableDefinition(new ArrayType(module.TypeSystem.String));
                var vI = new VariableDefinition(module.TypeSystem.Int32);
                var vParts = new VariableDefinition(new ArrayType(module.TypeSystem.String));

                mReload.Body.Variables.Add(vNow);
                mReload.Body.Variables.Add(vPath);
                mReload.Body.Variables.Add(vFileDt);
                mReload.Body.Variables.Add(vNewPrices);
                mReload.Body.Variables.Add(vNewProt);
                mReload.Body.Variables.Add(vLines);
                mReload.Body.Variables.Add(vI);
                mReload.Body.Variables.Add(vParts);

                var il = mReload.Body.GetILProcessor();
                var retEnd = il.Create(OpCodes.Ret);
                var popAndCheck = il.Create(OpCodes.Pop);
                var doCheck = il.Create(OpCodes.Ldloc, vNow);

                il.Emit(OpCodes.Call, ctx.RealtimeSinceStartupRef);
                il.Emit(OpCodes.Stloc, vNow);

                il.Emit(OpCodes.Ldsfld, fPrices);
                il.Emit(OpCodes.Brfalse, doCheck);

                il.Emit(OpCodes.Ldloc, vNow);
                il.Emit(OpCodes.Ldsfld, fLastCheckTime);
                il.Emit(OpCodes.Sub);
                il.Emit(OpCodes.Dup);
                il.Emit(OpCodes.Ldc_R4, 0.0f);
                il.Emit(OpCodes.Blt_Un, popAndCheck);
                il.Emit(OpCodes.Ldc_R4, 5.0f);
                il.Emit(OpCodes.Blt, retEnd);
                il.Emit(OpCodes.Br, doCheck);

                il.Append(popAndCheck);
                il.Append(doCheck);
                il.Emit(OpCodes.Stsfld, fLastCheckTime);

                var tryStart = il.Create(OpCodes.Call, persistentDataPathRef);
                var leaveEnd = il.Create(OpCodes.Leave, retEnd);
                var parseStart = il.Create(OpCodes.Ldloc, vFileDt);
                var loopBody = il.Create(OpCodes.Ldloc, vLines);
                var loopNext = il.Create(OpCodes.Ldloc, vI);
                var loopCond = il.Create(OpCodes.Ldloc, vI);

                il.Append(tryStart);
                il.Emit(OpCodes.Ldstr, "market_config.tsv");
                il.Emit(OpCodes.Call, pathCombineRef);
                il.Emit(OpCodes.Stloc, vPath);

                il.Emit(OpCodes.Ldloc, vPath);
                il.Emit(OpCodes.Call, fileExistsRef);
                il.Emit(OpCodes.Brfalse, leaveEnd);

                il.Emit(OpCodes.Ldloc, vPath);
                il.Emit(OpCodes.Call, getLastWriteRef);
                il.Emit(OpCodes.Stloc, vFileDt);

                il.Emit(OpCodes.Ldloc, vFileDt);
                il.Emit(OpCodes.Ldsfld, fLastCfgTime);
                il.Emit(OpCodes.Call, dtEqualsRef);
                il.Emit(OpCodes.Brfalse, parseStart);
                il.Emit(OpCodes.Ldsfld, fPrices);
                il.Emit(OpCodes.Brtrue, leaveEnd);

                il.Append(parseStart);
                il.Emit(OpCodes.Stsfld, fLastCfgTime);

                il.Emit(OpCodes.Newobj, dictStrStrCtor);
                il.Emit(OpCodes.Stloc, vNewPrices);
                il.Emit(OpCodes.Newobj, dictStrBoolCtor);
                il.Emit(OpCodes.Stloc, vNewProt);

                il.Emit(OpCodes.Ldloc, vPath);
                il.Emit(OpCodes.Call, readAllTextRef);
                il.Emit(OpCodes.Ldc_I4_S, (sbyte)10); // '\n'
                il.Emit(OpCodes.Ldc_I4_0);
                il.Emit(OpCodes.Callvirt, strSplitOptRef);
                il.Emit(OpCodes.Stloc, vLines);
                il.Emit(OpCodes.Ldloc, vLines);
                il.Emit(OpCodes.Brfalse, leaveEnd);

                il.Emit(OpCodes.Ldc_I4_0);
                il.Emit(OpCodes.Stloc, vI);
                il.Emit(OpCodes.Br, loopCond);

                il.Append(loopBody);
                il.Emit(OpCodes.Ldloc, vI);
                il.Emit(OpCodes.Ldelem_Ref);
                il.Emit(OpCodes.Dup);
                var popSkip = il.Create(OpCodes.Pop);
                var doSplit = il.Create(OpCodes.Ldc_I4_S, (sbyte)9); // '\t'
                il.Emit(OpCodes.Brtrue, doSplit);
                il.Append(popSkip);
                il.Emit(OpCodes.Br, loopNext);

                il.Append(doSplit);
                il.Emit(OpCodes.Ldc_I4_0);
                il.Emit(OpCodes.Callvirt, strSplitOptRef);
                il.Emit(OpCodes.Stloc, vParts);

                il.Emit(OpCodes.Ldloc, vParts);
                il.Emit(OpCodes.Brfalse, loopNext);
                il.Emit(OpCodes.Ldloc, vParts);
                il.Emit(OpCodes.Ldlen);
                il.Emit(OpCodes.Conv_I4);
                il.Emit(OpCodes.Ldc_I4_4);
                il.Emit(OpCodes.Blt, loopNext);

                il.Emit(OpCodes.Ldloc, vParts);
                il.Emit(OpCodes.Ldc_I4_0);
                il.Emit(OpCodes.Ldelem_Ref);
                il.Emit(OpCodes.Ldstr, "ITEM");
                il.Emit(OpCodes.Call, strOpEqRef);
                il.Emit(OpCodes.Brfalse, loopNext);

                il.Emit(OpCodes.Ldloc, vNewPrices);
                il.Emit(OpCodes.Ldloc, vParts);
                il.Emit(OpCodes.Ldc_I4_1);
                il.Emit(OpCodes.Ldelem_Ref);
                il.Emit(OpCodes.Ldloc, vParts);
                il.Emit(OpCodes.Ldc_I4_2);
                il.Emit(OpCodes.Ldelem_Ref);
                il.Emit(OpCodes.Callvirt, dictStrStrSet);

                il.Emit(OpCodes.Ldloc, vNewProt);
                il.Emit(OpCodes.Ldloc, vParts);
                il.Emit(OpCodes.Ldc_I4_1);
                il.Emit(OpCodes.Ldelem_Ref);
                il.Emit(OpCodes.Ldloc, vParts);
                il.Emit(OpCodes.Ldc_I4_3);
                il.Emit(OpCodes.Ldelem_Ref);
                il.Emit(OpCodes.Ldstr, "1");
                il.Emit(OpCodes.Call, strOpEqRef);
                il.Emit(OpCodes.Callvirt, dictStrBoolSet);

                il.Append(loopNext);
                il.Emit(OpCodes.Ldc_I4_1);
                il.Emit(OpCodes.Add);
                il.Emit(OpCodes.Stloc, vI);

                il.Append(loopCond);
                il.Emit(OpCodes.Ldloc, vLines);
                il.Emit(OpCodes.Ldlen);
                il.Emit(OpCodes.Conv_I4);
                il.Emit(OpCodes.Blt, loopBody);

                il.Emit(OpCodes.Ldloc, vNewPrices);
                il.Emit(OpCodes.Stsfld, fPrices);
                il.Emit(OpCodes.Ldloc, vNewProt);
                il.Emit(OpCodes.Stsfld, fProtected);

                il.Append(leaveEnd);
                var catchStart = il.Create(OpCodes.Pop);
                il.Append(catchStart);
                il.Emit(OpCodes.Leave, retEnd);
                il.Append(retEnd);

                mReload.Body.ExceptionHandlers.Add(new ExceptionHandler(ExceptionHandlerType.Catch)
                {
                    CatchType = ctx.ExceptionRef,
                    TryStart = tryStart,
                    TryEnd = catchStart,
                    HandlerStart = catchStart,
                    HandlerEnd = retEnd
                });
                mReload.Body.OptimizeMacros();
                helperType.Methods.Add(mReload);
            }

            // 2. IsProtectedFromCraft(SteamItemRuntime item) -> bool
            var mIsProtected = new MethodDefinition(
                "IsProtectedFromCraft",
                MethodAttributes.Public | MethodAttributes.Static | MethodAttributes.HideBySig,
                module.TypeSystem.Boolean);
            mIsProtected.Parameters.Add(new ParameterDefinition("item", ParameterAttributes.None, steamItemRuntimeType));
            mIsProtected.Body.InitLocals = true;
            {
                var vName = new VariableDefinition(module.TypeSystem.String);
                var vFlag = new VariableDefinition(module.TypeSystem.Boolean);
                mIsProtected.Body.Variables.Add(vName);
                mIsProtected.Body.Variables.Add(vFlag);

                var il = mIsProtected.Body.GetILProcessor();
                var retFalse = il.Create(OpCodes.Ldc_I4_0);

                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Brfalse, retFalse);

                il.Emit(OpCodes.Call, mReload);

                il.Emit(OpCodes.Ldsfld, fProtected);
                il.Emit(OpCodes.Brfalse, retFalse);

                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Callvirt, getItemNameMethod);
                il.Emit(OpCodes.Stloc, vName);
                il.Emit(OpCodes.Ldloc, vName);
                il.Emit(OpCodes.Call, strIsNullOrEmptyRef);
                il.Emit(OpCodes.Brtrue, retFalse);

                il.Emit(OpCodes.Ldsfld, fProtected);
                il.Emit(OpCodes.Ldloc, vName);
                il.Emit(OpCodes.Ldloca, vFlag);
                il.Emit(OpCodes.Callvirt, dictStrBoolTryGet);
                il.Emit(OpCodes.Brfalse, retFalse);

                il.Emit(OpCodes.Ldloc, vFlag);
                il.Emit(OpCodes.Ret);

                il.Append(retFalse);
                il.Emit(OpCodes.Ret);
                mIsProtected.Body.OptimizeMacros();
                helperType.Methods.Add(mIsProtected);
            }

            // 3. FormatTooltipTitle(SteamItemRuntime item) -> string
            var mFormatTooltip = new MethodDefinition(
                "FormatTooltipTitle",
                MethodAttributes.Public | MethodAttributes.Static | MethodAttributes.HideBySig,
                module.TypeSystem.String);
            mFormatTooltip.Parameters.Add(new ParameterDefinition("item", ParameterAttributes.None, steamItemRuntimeType));
            mFormatTooltip.Body.InitLocals = true;
            {
                var vName = new VariableDefinition(module.TypeSystem.String);
                var vPrice = new VariableDefinition(module.TypeSystem.String);
                var vPrefix = new VariableDefinition(module.TypeSystem.String);
                mFormatTooltip.Body.Variables.Add(vName);
                mFormatTooltip.Body.Variables.Add(vPrice);
                mFormatTooltip.Body.Variables.Add(vPrefix);

                var il = mFormatTooltip.Body.GetILProcessor();
                var retName = il.Create(OpCodes.Ldloc, vName);
                var notProt = il.Create(OpCodes.Ldloc, vPrefix);
                var checkName = il.Create(OpCodes.Ldarg_0);

                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Brtrue, checkName);
                il.Emit(OpCodes.Ldstr, "");
                il.Emit(OpCodes.Ret);

                il.Append(checkName);
                il.Emit(OpCodes.Callvirt, getItemNameMethod);
                il.Emit(OpCodes.Stloc, vName);

                il.Emit(OpCodes.Call, mReload);

                il.Emit(OpCodes.Ldsfld, fPrices);
                il.Emit(OpCodes.Brfalse, retName);
                il.Emit(OpCodes.Ldloc, vName);
                il.Emit(OpCodes.Call, strIsNullOrEmptyRef);
                il.Emit(OpCodes.Brtrue, retName);

                il.Emit(OpCodes.Ldsfld, fPrices);
                il.Emit(OpCodes.Ldloc, vName);
                il.Emit(OpCodes.Ldloca, vPrice);
                il.Emit(OpCodes.Callvirt, dictStrStrTryGet);
                il.Emit(OpCodes.Brfalse, retName);
                il.Emit(OpCodes.Ldloc, vPrice);
                il.Emit(OpCodes.Call, strIsNullOrEmptyRef);
                il.Emit(OpCodes.Brtrue, retName);

                il.Emit(OpCodes.Ldloc, vName);
                il.Emit(OpCodes.Ldstr, " <color=#34D399>(");
                il.Emit(OpCodes.Call, strConcat2Ref);
                il.Emit(OpCodes.Ldloc, vPrice);
                il.Emit(OpCodes.Call, strConcat2Ref);
                il.Emit(OpCodes.Stloc, vPrefix);

                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Call, mIsProtected);
                il.Emit(OpCodes.Brfalse, notProt);

                il.Emit(OpCodes.Ldloc, vPrefix);
                il.Emit(OpCodes.Ldstr, ")</color> <color=#FBBF24>[Защита]</color>");
                il.Emit(OpCodes.Call, strConcat2Ref);
                il.Emit(OpCodes.Ret);

                il.Append(notProt);
                il.Emit(OpCodes.Ldstr, ")</color>");
                il.Emit(OpCodes.Call, strConcat2Ref);
                il.Emit(OpCodes.Ret);

                il.Append(retName);
                il.Emit(OpCodes.Ret);
                mFormatTooltip.Body.OptimizeMacros();
                helperType.Methods.Add(mFormatTooltip);
            }

            // 4. AppendPopupPrice(string baseTitle, SteamItemRuntime item) -> string
            var mAppendPopup = new MethodDefinition(
                "AppendPopupPrice",
                MethodAttributes.Public | MethodAttributes.Static | MethodAttributes.HideBySig,
                module.TypeSystem.String);
            mAppendPopup.Parameters.Add(new ParameterDefinition("baseTitle", ParameterAttributes.None, module.TypeSystem.String));
            mAppendPopup.Parameters.Add(new ParameterDefinition("item", ParameterAttributes.None, steamItemRuntimeType));
            mAppendPopup.Body.InitLocals = true;
            {
                var vName = new VariableDefinition(module.TypeSystem.String);
                var vPrice = new VariableDefinition(module.TypeSystem.String);
                mAppendPopup.Body.Variables.Add(vName);
                mAppendPopup.Body.Variables.Add(vPrice);

                var il = mAppendPopup.Body.GetILProcessor();
                var retBase = il.Create(OpCodes.Ldarg_0);

                il.Emit(OpCodes.Ldarg_1);
                il.Emit(OpCodes.Brfalse, retBase);

                il.Emit(OpCodes.Call, mReload);
                il.Emit(OpCodes.Ldsfld, fPrices);
                il.Emit(OpCodes.Brfalse, retBase);

                il.Emit(OpCodes.Ldarg_1);
                il.Emit(OpCodes.Callvirt, getItemNameMethod);
                il.Emit(OpCodes.Stloc, vName);
                il.Emit(OpCodes.Ldloc, vName);
                il.Emit(OpCodes.Call, strIsNullOrEmptyRef);
                il.Emit(OpCodes.Brtrue, retBase);

                il.Emit(OpCodes.Ldsfld, fPrices);
                il.Emit(OpCodes.Ldloc, vName);
                il.Emit(OpCodes.Ldloca, vPrice);
                il.Emit(OpCodes.Callvirt, dictStrStrTryGet);
                il.Emit(OpCodes.Brfalse, retBase);
                il.Emit(OpCodes.Ldloc, vPrice);
                il.Emit(OpCodes.Call, strIsNullOrEmptyRef);
                il.Emit(OpCodes.Brtrue, retBase);

                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Ldstr, " • <color=#34D399>");
                il.Emit(OpCodes.Call, strConcat2Ref);
                il.Emit(OpCodes.Ldloc, vPrice);
                il.Emit(OpCodes.Call, strConcat2Ref);
                il.Emit(OpCodes.Ldstr, "</color>");
                il.Emit(OpCodes.Call, strConcat2Ref);
                il.Emit(OpCodes.Ret);

                il.Append(retBase);
                il.Emit(OpCodes.Ret);
                mAppendPopup.Body.OptimizeMacros();
                helperType.Methods.Add(mAppendPopup);
            }

            // 5. LogLootDrop(int itemId) — O(1) дозапись в конец файла через StreamWriter(path, append: true) + StringBuilder(128)
            var mLogDrop = new MethodDefinition(
                "LogLootDrop",
                MethodAttributes.Public | MethodAttributes.Static | MethodAttributes.HideBySig,
                module.TypeSystem.Void);
            mLogDrop.Parameters.Add(new ParameterDefinition("itemId", ParameterAttributes.None, module.TypeSystem.Int32));
            mLogDrop.Body.InitLocals = true;
            {
                var vRt = new VariableDefinition(steamItemRuntimeType);
                var vQty = new VariableDefinition(module.TypeSystem.Int64);
                var vSb = new VariableDefinition(sbRef);
                var vSw = new VariableDefinition(streamWriterRef);
                mLogDrop.Body.Variables.Add(vRt);
                mLogDrop.Body.Variables.Add(vQty);
                mLogDrop.Body.Variables.Add(vSb);
                mLogDrop.Body.Variables.Add(vSw);

                var il = mLogDrop.Body.GetILProcessor();
                var retEnd = il.Create(OpCodes.Ret);
                var outerTryStart = il.Create(OpCodes.Ldsfld, idRefInstField);
                var outerLeaveEnd = il.Create(OpCodes.Leave, retEnd);

                il.Append(outerTryStart);
                il.Emit(OpCodes.Brfalse, outerLeaveEnd);
                il.Emit(OpCodes.Ldsfld, idRefInstField);
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Ldloca, vRt);
                il.Emit(OpCodes.Callvirt, tryGetItemMethod);
                il.Emit(OpCodes.Brfalse, outerLeaveEnd);
                il.Emit(OpCodes.Ldloc, vRt);
                il.Emit(OpCodes.Brfalse, outerLeaveEnd);

                il.Emit(OpCodes.Ldloc, vRt);
                il.Emit(OpCodes.Ldflda, runtimeDataField);
                il.Emit(OpCodes.Call, getTotalQuantityRef);
                il.Emit(OpCodes.Stloc, vQty);

                il.Emit(OpCodes.Ldc_I4, 128);
                il.Emit(OpCodes.Newobj, sbCtorCapRef);
                il.Emit(OpCodes.Call, dtNowRef);
                il.Emit(OpCodes.Box, dateTimeRef);
                il.Emit(OpCodes.Callvirt, sbAppendObjRef);
                il.Emit(OpCodes.Ldc_I4_S, (sbyte)9); // '\t'
                il.Emit(OpCodes.Callvirt, sbAppendCharRef);
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Callvirt, sbAppendInt32Ref);
                il.Emit(OpCodes.Ldc_I4_S, (sbyte)9);
                il.Emit(OpCodes.Callvirt, sbAppendCharRef);
                il.Emit(OpCodes.Ldloc, vRt);
                il.Emit(OpCodes.Callvirt, getItemNameMethod);
                il.Emit(OpCodes.Callvirt, sbAppendStrRef);
                il.Emit(OpCodes.Ldc_I4_S, (sbyte)9);
                il.Emit(OpCodes.Callvirt, sbAppendCharRef);
                il.Emit(OpCodes.Ldloc, vRt);
                il.Emit(OpCodes.Ldfld, qualityField);
                il.Emit(OpCodes.Box, qualityCatType);
                il.Emit(OpCodes.Callvirt, sbAppendObjRef);
                il.Emit(OpCodes.Ldc_I4_S, (sbyte)9);
                il.Emit(OpCodes.Callvirt, sbAppendCharRef);
                il.Emit(OpCodes.Ldloc, vQty);
                il.Emit(OpCodes.Callvirt, sbAppendInt64Ref);
                il.Emit(OpCodes.Stloc, vSb);

                il.Emit(OpCodes.Call, persistentDataPathRef);
                il.Emit(OpCodes.Ldstr, "loot_drops.tsv");
                il.Emit(OpCodes.Call, pathCombineRef);
                il.Emit(OpCodes.Ldc_I4_1); // append = true
                il.Emit(OpCodes.Newobj, streamWriterAppendCtorRef);
                il.Emit(OpCodes.Stloc, vSw);

                var innerTryStart = il.Create(OpCodes.Ldloc, vSw);
                var finallyStart = il.Create(OpCodes.Ldloc, vSw);
                var endFinallyInst = il.Create(OpCodes.Endfinally);

                il.Append(innerTryStart);
                il.Emit(OpCodes.Ldloc, vSb);
                il.Emit(OpCodes.Callvirt, sbToStringRef);
                il.Emit(OpCodes.Callvirt, textWriterWriteLineStrRef);
                il.Emit(OpCodes.Leave, outerLeaveEnd);

                il.Append(finallyStart);
                il.Emit(OpCodes.Brfalse, endFinallyInst);
                il.Emit(OpCodes.Ldloc, vSw);
                il.Emit(OpCodes.Callvirt, textWriterDisposeRef);
                il.Append(endFinallyInst);

                il.Append(outerLeaveEnd);
                var outerCatchStart = il.Create(OpCodes.Pop);
                il.Append(outerCatchStart);
                il.Emit(OpCodes.Leave, retEnd);
                il.Append(retEnd);

                // ECMA-335: inner try/finally MUST precede outer try/catch
                mLogDrop.Body.ExceptionHandlers.Add(new ExceptionHandler(ExceptionHandlerType.Finally)
                {
                    TryStart = innerTryStart,
                    TryEnd = finallyStart,
                    HandlerStart = finallyStart,
                    HandlerEnd = outerLeaveEnd
                });
                mLogDrop.Body.ExceptionHandlers.Add(new ExceptionHandler(ExceptionHandlerType.Catch)
                {
                    CatchType = ctx.ExceptionRef,
                    TryStart = outerTryStart,
                    TryEnd = outerCatchStart,
                    HandlerStart = outerCatchStart,
                    HandlerEnd = retEnd
                });

                mLogDrop.Body.OptimizeMacros();
                helperType.Methods.Add(mLogDrop);
            }

            // 6. ExportInventory(CatInventory inv) — O(N) единый буфер StringBuilder(16384) без мусора в куче Unity
            var mExportInv = new MethodDefinition(
                "ExportInventory",
                MethodAttributes.Public | MethodAttributes.Static | MethodAttributes.HideBySig,
                module.TypeSystem.Void);
            mExportInv.Parameters.Add(new ParameterDefinition("inv", ParameterAttributes.None, catInventoryType));
            mExportInv.Body.InitLocals = true;
            {
                var vSb = new VariableDefinition(sbRef);
                var vIdx = new VariableDefinition(module.TypeSystem.Int32);
                var vCnt = new VariableDefinition(module.TypeSystem.Int32);
                var vRt = new VariableDefinition(steamItemRuntimeType);
                var vQty = new VariableDefinition(module.TypeSystem.Int64);

                mExportInv.Body.Variables.Add(vSb);
                mExportInv.Body.Variables.Add(vIdx);
                mExportInv.Body.Variables.Add(vCnt);
                mExportInv.Body.Variables.Add(vRt);
                mExportInv.Body.Variables.Add(vQty);

                var il = mExportInv.Body.GetILProcessor();
                var retEnd = il.Create(OpCodes.Ret);
                var tryStart = il.Create(OpCodes.Ldarg_0);
                var leaveEnd = il.Create(OpCodes.Leave, retEnd);
                var loopBody = il.Create(OpCodes.Ldarg_0);
                var loopNext = il.Create(OpCodes.Ldloc, vIdx);
                var loopCond = il.Create(OpCodes.Ldloc, vIdx);

                il.Append(tryStart);
                il.Emit(OpCodes.Call, ctx.OpImplicitRef);
                il.Emit(OpCodes.Brfalse, leaveEnd);
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Ldfld, catInvItemsField);
                il.Emit(OpCodes.Brfalse, leaveEnd);

                il.Emit(OpCodes.Ldc_I4, 16384);
                il.Emit(OpCodes.Newobj, sbCtorCapRef);
                il.Emit(OpCodes.Stloc, vSb);

                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Ldfld, catInvItemsField);
                il.Emit(OpCodes.Callvirt, listRuntimeCountRef);
                il.Emit(OpCodes.Stloc, vCnt);
                il.Emit(OpCodes.Ldc_I4_0);
                il.Emit(OpCodes.Stloc, vIdx);
                il.Emit(OpCodes.Br, loopCond);

                il.Append(loopBody);
                il.Emit(OpCodes.Ldfld, catInvItemsField);
                il.Emit(OpCodes.Ldloc, vIdx);
                il.Emit(OpCodes.Callvirt, listRuntimeGetRef);
                il.Emit(OpCodes.Stloc, vRt);
                il.Emit(OpCodes.Ldloc, vRt);
                il.Emit(OpCodes.Brfalse, loopNext);

                il.Emit(OpCodes.Ldloc, vRt);
                il.Emit(OpCodes.Ldflda, runtimeDataField);
                il.Emit(OpCodes.Call, getTotalQuantityRef);
                il.Emit(OpCodes.Stloc, vQty);
                il.Emit(OpCodes.Ldloc, vQty);
                il.Emit(OpCodes.Ldc_I4_0);
                il.Emit(OpCodes.Conv_I8);
                il.Emit(OpCodes.Ble, loopNext);

                // Chained StringBuilder.Append(...) calls per row -> Pop final StringBuilder reference
                il.Emit(OpCodes.Ldloc, vSb);
                il.Emit(OpCodes.Ldloc, vRt);
                il.Emit(OpCodes.Callvirt, getIdMethod);
                il.Emit(OpCodes.Callvirt, sbAppendInt32Ref);
                il.Emit(OpCodes.Ldc_I4_S, (sbyte)9); // '\t'
                il.Emit(OpCodes.Callvirt, sbAppendCharRef);

                il.Emit(OpCodes.Ldloc, vRt);
                il.Emit(OpCodes.Callvirt, getItemNameMethod);
                il.Emit(OpCodes.Callvirt, sbAppendStrRef);
                il.Emit(OpCodes.Ldc_I4_S, (sbyte)9);
                il.Emit(OpCodes.Callvirt, sbAppendCharRef);

                il.Emit(OpCodes.Ldloc, vRt);
                il.Emit(OpCodes.Ldfld, qualityField);
                il.Emit(OpCodes.Box, qualityCatType);
                il.Emit(OpCodes.Callvirt, sbAppendObjRef);
                il.Emit(OpCodes.Ldc_I4_S, (sbyte)9);
                il.Emit(OpCodes.Callvirt, sbAppendCharRef);

                il.Emit(OpCodes.Ldloc, vRt);
                il.Emit(OpCodes.Ldfld, itemSlotField);
                il.Emit(OpCodes.Callvirt, sbAppendStrRef);
                il.Emit(OpCodes.Ldc_I4_S, (sbyte)9);
                il.Emit(OpCodes.Callvirt, sbAppendCharRef);

                var mktZero = il.Create(OpCodes.Ldc_I4_S, (sbyte)48); // '0'
                var mktAppend = il.Create(OpCodes.Callvirt, sbAppendCharRef);
                il.Emit(OpCodes.Ldloc, vRt);
                il.Emit(OpCodes.Ldfld, marketableField);
                il.Emit(OpCodes.Brfalse, mktZero);
                il.Emit(OpCodes.Ldc_I4_S, (sbyte)49); // '1'
                il.Emit(OpCodes.Br, mktAppend);
                il.Append(mktZero);
                il.Append(mktAppend);
                il.Emit(OpCodes.Ldc_I4_S, (sbyte)9);
                il.Emit(OpCodes.Callvirt, sbAppendCharRef);

                var favZero = il.Create(OpCodes.Ldc_I4_S, (sbyte)48); // '0'
                var favAppend = il.Create(OpCodes.Callvirt, sbAppendCharRef);
                il.Emit(OpCodes.Ldloc, vRt);
                il.Emit(OpCodes.Callvirt, getIsFavMethod);
                il.Emit(OpCodes.Brfalse, favZero);
                il.Emit(OpCodes.Ldc_I4_S, (sbyte)49); // '1'
                il.Emit(OpCodes.Br, favAppend);
                il.Append(favZero);
                il.Append(favAppend);
                il.Emit(OpCodes.Ldc_I4_S, (sbyte)9);
                il.Emit(OpCodes.Callvirt, sbAppendCharRef);

                il.Emit(OpCodes.Ldloc, vQty);
                il.Emit(OpCodes.Callvirt, sbAppendInt64Ref);
                il.Emit(OpCodes.Ldc_I4_S, (sbyte)10); // '\n'
                il.Emit(OpCodes.Callvirt, sbAppendCharRef);
                il.Emit(OpCodes.Pop);

                il.Append(loopNext);
                il.Emit(OpCodes.Ldc_I4_1);
                il.Emit(OpCodes.Add);
                il.Emit(OpCodes.Stloc, vIdx);

                il.Append(loopCond);
                il.Emit(OpCodes.Ldloc, vCnt);
                il.Emit(OpCodes.Blt, loopBody);

                il.Emit(OpCodes.Call, persistentDataPathRef);
                il.Emit(OpCodes.Ldstr, "inventory_export.tsv");
                il.Emit(OpCodes.Call, pathCombineRef);
                il.Emit(OpCodes.Ldloc, vSb);
                il.Emit(OpCodes.Callvirt, sbToStringRef);
                il.Emit(OpCodes.Call, writeAllTextRef);

                il.Append(leaveEnd);
                var catchStart = il.Create(OpCodes.Pop);
                il.Append(catchStart);
                il.Emit(OpCodes.Leave, retEnd);
                il.Append(retEnd);

                mExportInv.Body.ExceptionHandlers.Add(new ExceptionHandler(ExceptionHandlerType.Catch)
                {
                    CatchType = ctx.ExceptionRef,
                    TryStart = tryStart,
                    TryEnd = catchStart,
                    HandlerStart = catchStart,
                    HandlerEnd = retEnd
                });
                mExportInv.Body.OptimizeMacros();
                helperType.Methods.Add(mExportInv);
            }

            module.Types.Add(helperType);
        }

        var isProtectedMethod = helperType.Methods.First(m => m.Name == "IsProtectedFromCraft");
        var formatTooltipMethod = helperType.Methods.First(m => m.Name == "FormatTooltipTitle");
        var appendPopupMethod = helperType.Methods.First(m => m.Name == "AppendPopupPrice");
        var logDropMethod = helperType.Methods.First(m => m.Name == "LogLootDrop");
        var exportInvMethod = helperType.Methods.First(m => m.Name == "ExportInventory");

        // Хук A: Защита дорогих скинов в ItemExchange.CanSlotDuplicate
        var canSlotDup = itemExchangeType.Methods.FirstOrDefault(m => m.Name == "CanSlotDuplicate" && m.Parameters.Count == 2);
        if (canSlotDup is { HasBody: true } &&
            !canSlotDup.Body.Instructions.Any(i => i.Operand?.ToString()?.Contains("IsProtectedFromCraft") == true))
        {
            canSlotDup.Body.SimplifyMacros();
            var il = canSlotDup.Body.GetILProcessor();
            var first = canSlotDup.Body.Instructions[0];
            il.InsertBefore(first, il.Create(OpCodes.Ldarg_1));
            il.InsertBefore(first, il.Create(OpCodes.Call, isProtectedMethod));
            il.InsertBefore(first, il.Create(OpCodes.Brfalse, first));
            il.InsertBefore(first, il.Create(OpCodes.Ldc_I4_0));
            il.InsertBefore(first, il.Create(OpCodes.Ret));
            canSlotDup.Body.OptimizeMacros();
        }

        // Хук A2 (v_dec02+): Защита дорогих скинов от случайного удаления в корзине Steam.TrashCan.IsProtected
        var trashCanType = ctx.FindType("Steam.TrashCan");
        var isTrashProt = trashCanType?.Methods.FirstOrDefault(m => m.Name == "IsProtected" && m.IsStatic && m.Parameters.Count == 1);
        if (isTrashProt is { HasBody: true } &&
            !isTrashProt.Body.Instructions.Any(i => i.Operand?.ToString()?.Contains("IsProtectedFromCraft") == true))
        {
            isTrashProt.Body.SimplifyMacros();
            var ilTrash = isTrashProt.Body.GetILProcessor();
            var firstTrash = isTrashProt.Body.Instructions[0];
            ilTrash.InsertBefore(firstTrash, ilTrash.Create(OpCodes.Ldarg_0));
            ilTrash.InsertBefore(firstTrash, ilTrash.Create(OpCodes.Call, isProtectedMethod));
            ilTrash.InsertBefore(firstTrash, ilTrash.Create(OpCodes.Brfalse, firstTrash));
            ilTrash.InsertBefore(firstTrash, ilTrash.Create(OpCodes.Ldc_I4_1));
            ilTrash.InsertBefore(firstTrash, ilTrash.Create(OpCodes.Ret));
            isTrashProt.Body.OptimizeMacros();
        }

        // Хук B: Отображение цены и метки защиты в ItemTooltip.Show
        var showTooltip = itemTooltipType.Methods.FirstOrDefault(m =>
            m.Name == "Show" && m.Parameters.Count == 3 && m.Parameters[2].ParameterType.FullName == "BongoCat.SteamItemRuntime");
        if (showTooltip is { HasBody: true })
        {
            var callItemName = showTooltip.Body.Instructions.FirstOrDefault(i =>
                i.OpCode == OpCodes.Callvirt && i.Operand?.ToString()?.Contains("SteamItemRuntime::get_ItemName") == true);
            if (callItemName != null)
            {
                callItemName.OpCode = OpCodes.Call;
                callItemName.Operand = formatTooltipMethod;
            }
        }

        // Хук C: Отображение цены на всплывающем окне дропа (NewItemPopup.InitVisuals)
        var initVisuals = newItemPopupType.Methods.FirstOrDefault(m => m.Name == "InitVisuals" && m.Parameters.Count == 1);
        if (initVisuals is { HasBody: true } &&
            !initVisuals.Body.Instructions.Any(i => i.Operand?.ToString()?.Contains("AppendPopupPrice") == true))
        {
            var setTextCall = initVisuals.Body.Instructions.FirstOrDefault(i =>
                i.OpCode == OpCodes.Callvirt && i.Operand?.ToString()?.Contains("SetText") == true);
            if (setTextCall != null)
            {
                initVisuals.Body.SimplifyMacros();
                var il = initVisuals.Body.GetILProcessor();
                il.InsertBefore(setTextCall, il.Create(OpCodes.Ldarg_1));
                il.InsertBefore(setTextCall, il.Create(OpCodes.Call, appendPopupMethod));
                initVisuals.Body.OptimizeMacros();
            }
        }

        // Хук D: O(1) логгер каждого выпавшего предмета (NewItemPopup.ShowPopup)
        var showPopup = newItemPopupType.Methods.FirstOrDefault(m => m.Name == "ShowPopup" && m.Parameters.Count == 1);
        if (showPopup is { HasBody: true } &&
            !showPopup.Body.Instructions.Any(i => i.Operand?.ToString()?.Contains("LogLootDrop") == true))
        {
            var afterTryGetRet = showPopup.Body.Instructions.FirstOrDefault(i => i.OpCode == OpCodes.Ret);
            if (afterTryGetRet?.Next != null)
            {
                var target = afterTryGetRet.Next;
                showPopup.Body.SimplifyMacros();
                var il = showPopup.Body.GetILProcessor();
                il.InsertBefore(target, il.Create(OpCodes.Ldarg_1));
                il.InsertBefore(target, il.Create(OpCodes.Call, logDropMethod));
                showPopup.Body.OptimizeMacros();
            }
        }

        // Хук E: O(N) экспорт реального инвентаря в CatInventory.HandleInventoryUpdate (сразу после UpdateVisuals, до ветвления IsPremium)
        var handleInvUpdate = catInventoryType.Methods.FirstOrDefault(m => m.Name == "HandleInventoryUpdate");
        if (handleInvUpdate is { HasBody: true } &&
            !handleInvUpdate.Body.Instructions.Any(i => i.Operand?.ToString()?.Contains("ExportInventory") == true))
        {
            var updateVisCall = handleInvUpdate.Body.Instructions.FirstOrDefault(
                i => (i.OpCode == OpCodes.Call || i.OpCode == OpCodes.Callvirt) &&
                     i.Operand?.ToString()?.Contains("CatInventory::UpdateVisuals") == true);

            if (updateVisCall != null)
            {
                handleInvUpdate.Body.SimplifyMacros();
                var il = handleInvUpdate.Body.GetILProcessor();
                var ldThis = il.Create(OpCodes.Ldarg_0);
                var callExp = il.Create(OpCodes.Call, exportInvMethod);
                il.InsertAfter(updateVisCall, ldThis);
                il.InsertAfter(ldThis, callExp);
                handleInvUpdate.Body.OptimizeMacros();
            }
            else
            {
                var finalRet = handleInvUpdate.Body.Instructions.LastOrDefault(i => i.OpCode == OpCodes.Ret);
                if (finalRet != null)
                {
                    handleInvUpdate.Body.SimplifyMacros();
                    var il = handleInvUpdate.Body.GetILProcessor();
                    il.InsertBefore(finalRet, il.Create(OpCodes.Ldarg_0));
                    il.InsertBefore(finalRet, il.Create(OpCodes.Call, exportInvMethod));
                    handleInvUpdate.Body.OptimizeMacros();
                }
            }
        }

        try
        {
            var existingCache = MarketScanner.LoadCache();
            if (existingCache.Prices.Count > 0)
                MarketScanner.WriteGameConfigTsv(existingCache);
        }
        catch
        {
            // Ignore cache sync errors during offline patching
        }

        log?.Invoke("  [+] BongoMarketHelper -> защита дорогих скинов, цены ТП, O(1) лог лута и O(N) экспорт активны");
    }
}
