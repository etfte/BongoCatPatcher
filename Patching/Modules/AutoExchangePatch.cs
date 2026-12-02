using System;
using System.Linq;
using Mono.Cecil;
using Mono.Cecil.Cil;
using Mono.Cecil.Rocks;

namespace BongoCatPatcher;

public sealed class AutoExchangePatch : IPatchModule
{
    public string Name => "AutoExchangeDuplicates";

    public bool IsEnabled(PatchOptions options) => options.AutoExchangeDuplicates;

    public void Apply(PatchContext ctx, Action<string>? log)
    {
        var module = ctx.Module;
        var dispatcher = ctx.EnsureBackgroundScheduler();
        var itemExchangeType = ctx.FindType("BongoCat.ItemExchange");
        var catInventoryType = ctx.FindType("BongoCat.CatInventory");
        var tabsType = ctx.FindType("Tabs");
        var chestExchangerType = ctx.FindType("Steam.ChestExchanger");

        if (dispatcher == null || itemExchangeType == null || catInventoryType == null ||
            tabsType == null || chestExchangerType == null)
        {
            log?.Invoke("  [-] Классы обмена дубликатов не найдены, пропуск Auto-Exchange.");
            return;
        }

        var catInvInstanceField = catInventoryType.Fields.FirstOrDefault(f => f.Name == "Instance" && f.IsStatic);
        var catInvInitField = catInventoryType.Fields.FirstOrDefault(f => f.Name == "IsInitialized");
        var catInvFetchingField = catInventoryType.Fields.FirstOrDefault(f => f.Name == "FetchingItems");
        var catInvTabsField = catInventoryType.Fields.FirstOrDefault(f => f.Name == "Tabs");
        var enableAllTabsMethod = tabsType.Methods.FirstOrDefault(m => m.Name == "EnableAllTabs" && m.Parameters.Count == 1);
        var chestIsExchangingField = chestExchangerType.Fields.FirstOrDefault(f => f.Name == "IsExchanging" && f.IsStatic);

        var exInstanceField = itemExchangeType.Fields.FirstOrDefault(f => f.Name == "Instance" && f.IsStatic);
        var isVisibleMethod = itemExchangeType.Methods.FirstOrDefault(m => m.Name == "get_IsVisible");
        var isExchangingField = itemExchangeType.Fields.FirstOrDefault(f => f.Name == "_isExchanging");
        var hasItemsSlottedMethod = itemExchangeType.Methods.FirstOrDefault(m => m.Name == "get_HasItemsSlotted");
        var possibleExchangesField = itemExchangeType.Fields.FirstOrDefault(f => f.Name == "_possibleExchanges");
        var tryExchangeMethod = itemExchangeType.Methods.FirstOrDefault(m => m.Name == "TryExchange");
        var unslotAllMethod = itemExchangeType.Methods.FirstOrDefault(m => m.Name == "UnslotAllItems");

        if (catInvInstanceField == null || catInvInitField == null || catInvFetchingField == null ||
            catInvTabsField == null || enableAllTabsMethod == null || chestIsExchangingField == null ||
            exInstanceField == null || isVisibleMethod == null || isExchangingField == null ||
            hasItemsSlottedMethod == null || possibleExchangesField == null ||
            tryExchangeMethod == null || unslotAllMethod == null)
        {
            log?.Invoke("  [-] Не найдены базовые поля/методы ItemExchange для Auto-Exchange.");
            return;
        }

        PatchContext.EnsurePublic(catInvInstanceField);
        PatchContext.EnsurePublic(catInvInitField);
        PatchContext.EnsurePublic(catInvFetchingField);
        PatchContext.EnsurePublic(catInvTabsField);
        PatchContext.EnsurePublic(enableAllTabsMethod);
        PatchContext.EnsurePublic(chestIsExchangingField);
        PatchContext.EnsurePublic(itemExchangeType);
        PatchContext.EnsurePublic(exInstanceField);
        PatchContext.EnsurePublic(isVisibleMethod);
        PatchContext.EnsurePublic(hasItemsSlottedMethod);
        PatchContext.EnsurePublic(tryExchangeMethod);
        PatchContext.EnsurePublic(unslotAllMethod);

        // A. Безопасный хост корутины ExchangeRoutine при скрытом окне инвентаря
        var getExchangeRunner = ctx.EnsureSafeCoroutineRunner(itemExchangeType, "GetExchangeRunner");
        if (getExchangeRunner != null && tryExchangeMethod.HasBody &&
            !tryExchangeMethod.Body.Instructions.Any(i => i.Operand?.ToString()?.Contains("GetExchangeRunner") == true))
        {
            var hostLdarg0 = tryExchangeMethod.Body.Instructions.FirstOrDefault(i =>
                i.OpCode == OpCodes.Ldarg_0 && i.Next?.OpCode == OpCodes.Ldarg_0);
            if (hostLdarg0 != null)
            {
                tryExchangeMethod.Body.SimplifyMacros();
                var ilTry = tryExchangeMethod.Body.GetILProcessor();
                ilTry.InsertAfter(hostLdarg0, ilTry.Create(OpCodes.Call, getExchangeRunner));
                tryExchangeMethod.Body.OptimizeMacros();
            }
        }

        // B. Гарантированная разблокировка вкладок CatInventory.Tabs.EnableAllTabs(true) по завершении ExchangeRoutine
        var exchangeStateMachine = itemExchangeType.NestedTypes.FirstOrDefault(nt => nt.Name.StartsWith("<ExchangeRoutine>d__"));
        var exMoveNext = exchangeStateMachine?.Methods.FirstOrDefault(m => m.Name == "MoveNext");
        if (exMoveNext is { HasBody: true } &&
            !exMoveNext.Body.Instructions.Any(i => i.Operand?.ToString()?.Contains("EnableAllTabs") == true))
        {
            var finalLoadZero = exMoveNext.Body.Instructions.LastOrDefault(i =>
                i.OpCode == OpCodes.Ldc_I4_0 && i.Next?.OpCode == OpCodes.Ret);
            if (finalLoadZero != null)
            {
                exMoveNext.Body.SimplifyMacros();
                var ilEx = exMoveNext.Body.GetILProcessor();
                ilEx.InsertBefore(finalLoadZero, ilEx.Create(OpCodes.Ldsfld, catInvInstanceField));
                ilEx.InsertBefore(finalLoadZero, ilEx.Create(OpCodes.Call, ctx.OpImplicitRef));
                ilEx.InsertBefore(finalLoadZero, ilEx.Create(OpCodes.Brfalse, finalLoadZero));
                ilEx.InsertBefore(finalLoadZero, ilEx.Create(OpCodes.Ldsfld, catInvInstanceField));
                ilEx.InsertBefore(finalLoadZero, ilEx.Create(OpCodes.Ldfld, catInvTabsField));
                ilEx.InsertBefore(finalLoadZero, ilEx.Create(OpCodes.Call, ctx.OpImplicitRef));
                ilEx.InsertBefore(finalLoadZero, ilEx.Create(OpCodes.Brfalse, finalLoadZero));
                ilEx.InsertBefore(finalLoadZero, ilEx.Create(OpCodes.Ldsfld, catInvInstanceField));
                ilEx.InsertBefore(finalLoadZero, ilEx.Create(OpCodes.Ldfld, catInvTabsField));
                ilEx.InsertBefore(finalLoadZero, ilEx.Create(OpCodes.Ldc_I4_1));
                ilEx.InsertBefore(finalLoadZero, ilEx.Create(OpCodes.Callvirt, enableAllTabsMethod));
                exMoveNext.Body.OptimizeMacros();
            }
        }

        // C. Инъекция TryAutoExchangeDuplicates() для актуальной архитектуры v_dec02+ (TryGetFillableQuality + _tabGroups)
        var exchangeGroupType = ctx.FindType("BongoCat.Steam.Exchanges.ExchangeGroup");
        var qualityCategoryType = ctx.FindType("BongoCat.SteamJsonParser.QualityCategory");
        var tryGetFillableMethod = itemExchangeType.Methods.FirstOrDefault(
            m => m.Name == "TryGetFillableQuality" && m.Parameters.Count == 2);
        var slotByQualityMethod = itemExchangeType.Methods.FirstOrDefault(
            m => m.Name == "SlotDuplicates" && m.Parameters.Count == 1 &&
                 m.Parameters[0].ParameterType.FullName == "BongoCat.SteamJsonParser.QualityCategory");
        var tabGroupsField = itemExchangeType.Fields.FirstOrDefault(f => f.Name == "_tabGroups");
        var categoryTabsField = itemExchangeType.Fields.FirstOrDefault(f => f.Name == "_categoryTabs");
        var tabsCurrentField = tabsType.Fields.FirstOrDefault(f => f.Name == "_currentTab");
        var tabsGetCurrentMethod = tabsType.Methods.FirstOrDefault(m => m.Name == "get_CurrentTab" && m.Parameters.Count == 0);

        if (exchangeGroupType == null || qualityCategoryType == null || tryGetFillableMethod == null ||
            slotByQualityMethod == null || tabGroupsField == null || categoryTabsField == null ||
            tabsCurrentField == null || tabsGetCurrentMethod == null)
        {
            log?.Invoke("  [-] Не найдены поля/методы новой системы BongoCat.Steam.Exchanges для Auto-Exchange.");
            return;
        }

        PatchContext.EnsurePublic(tabsType);
        PatchContext.EnsurePublic(tabsGetCurrentMethod);
        PatchContext.EnsurePublic(exchangeGroupType);
        PatchContext.EnsurePublic(qualityCategoryType);
        PatchContext.EnsurePublic(tryGetFillableMethod);
        PatchContext.EnsurePublic(slotByQualityMethod);

        // Тихий сеттер вкладки Tabs.SetCurrentTabSilent(int) без вызова UI-анимаций и без изменения видимости полей
        var setTabSilentMethod = tabsType.Methods.FirstOrDefault(m => m.Name == "SetCurrentTabSilent");
        if (setTabSilentMethod == null)
        {
            setTabSilentMethod = new MethodDefinition(
                "SetCurrentTabSilent",
                MethodAttributes.Public | MethodAttributes.HideBySig,
                module.TypeSystem.Void);
            setTabSilentMethod.Parameters.Add(new ParameterDefinition("tab", ParameterAttributes.None, module.TypeSystem.Int32));
            var ilTab = setTabSilentMethod.Body.GetILProcessor();
            ilTab.Emit(OpCodes.Ldarg_0);
            ilTab.Emit(OpCodes.Ldarg_1);
            ilTab.Emit(OpCodes.Stfld, tabsCurrentField);
            ilTab.Emit(OpCodes.Ret);
            tabsType.Methods.Add(setTabSilentMethod);
        }

        var openList = ctx.OpenListType;
        var listGroupIndexOfRef = ctx.MakeHostInstanceGeneric(
            openList.Methods.First(m => m.Name == "IndexOf" && m.Parameters.Count == 1),
            exchangeGroupType);

        // Вспомогательные методы переключения и возврата вкладки группы внутри ItemExchange
        var switchGroupTabMethod = itemExchangeType.Methods.FirstOrDefault(m => m.Name == "SwitchGroupTabSilent");
        if (switchGroupTabMethod == null)
        {
            switchGroupTabMethod = new MethodDefinition(
                "SwitchGroupTabSilent",
                MethodAttributes.Public | MethodAttributes.HideBySig,
                module.TypeSystem.Int32);
            switchGroupTabMethod.Parameters.Add(new ParameterDefinition("group", ParameterAttributes.None, exchangeGroupType));
            switchGroupTabMethod.Body.InitLocals = true;

            var vIdx = new VariableDefinition(module.TypeSystem.Int32);
            var vPrev = new VariableDefinition(module.TypeSystem.Int32);
            switchGroupTabMethod.Body.Variables.Add(vIdx);
            switchGroupTabMethod.Body.Variables.Add(vPrev);

            var ilSw = switchGroupTabMethod.Body.GetILProcessor();
            var retNeg1 = ilSw.Create(OpCodes.Ldc_I4_M1);

            ilSw.Emit(OpCodes.Ldarg_0);
            ilSw.Emit(OpCodes.Ldfld, tabGroupsField);
            ilSw.Emit(OpCodes.Brfalse, retNeg1);

            ilSw.Emit(OpCodes.Ldarg_0);
            ilSw.Emit(OpCodes.Ldfld, categoryTabsField);
            ilSw.Emit(OpCodes.Call, ctx.OpImplicitRef);
            ilSw.Emit(OpCodes.Brfalse, retNeg1);

            ilSw.Emit(OpCodes.Ldarg_0);
            ilSw.Emit(OpCodes.Ldfld, tabGroupsField);
            ilSw.Emit(OpCodes.Ldarg_1);
            ilSw.Emit(OpCodes.Callvirt, listGroupIndexOfRef);
            ilSw.Emit(OpCodes.Stloc, vIdx);
            ilSw.Emit(OpCodes.Ldloc, vIdx);
            ilSw.Emit(OpCodes.Ldc_I4_0);
            ilSw.Emit(OpCodes.Blt, retNeg1);

            ilSw.Emit(OpCodes.Ldarg_0);
            ilSw.Emit(OpCodes.Ldfld, categoryTabsField);
            ilSw.Emit(OpCodes.Callvirt, tabsGetCurrentMethod);
            ilSw.Emit(OpCodes.Stloc, vPrev);

            ilSw.Emit(OpCodes.Ldarg_0);
            ilSw.Emit(OpCodes.Ldfld, categoryTabsField);
            ilSw.Emit(OpCodes.Ldloc, vIdx);
            ilSw.Emit(OpCodes.Callvirt, setTabSilentMethod);

            ilSw.Emit(OpCodes.Ldloc, vPrev);
            ilSw.Emit(OpCodes.Ret);

            ilSw.Append(retNeg1);
            ilSw.Emit(OpCodes.Ret);
            switchGroupTabMethod.Body.OptimizeMacros();
            itemExchangeType.Methods.Add(switchGroupTabMethod);
        }

        var restoreTabMethod = itemExchangeType.Methods.FirstOrDefault(m => m.Name == "RestoreTabSilent");
        if (restoreTabMethod == null)
        {
            restoreTabMethod = new MethodDefinition(
                "RestoreTabSilent",
                MethodAttributes.Public | MethodAttributes.HideBySig,
                module.TypeSystem.Void);
            restoreTabMethod.Parameters.Add(new ParameterDefinition("prevTab", ParameterAttributes.None, module.TypeSystem.Int32));

            var ilRes = restoreTabMethod.Body.GetILProcessor();
            var retDone = ilRes.Create(OpCodes.Ret);

            ilRes.Emit(OpCodes.Ldarg_1);
            ilRes.Emit(OpCodes.Ldc_I4_0);
            ilRes.Emit(OpCodes.Blt, retDone);

            ilRes.Emit(OpCodes.Ldarg_0);
            ilRes.Emit(OpCodes.Ldfld, categoryTabsField);
            ilRes.Emit(OpCodes.Call, ctx.OpImplicitRef);
            ilRes.Emit(OpCodes.Brfalse, retDone);

            ilRes.Emit(OpCodes.Ldarg_0);
            ilRes.Emit(OpCodes.Ldfld, categoryTabsField);
            ilRes.Emit(OpCodes.Ldarg_1);
            ilRes.Emit(OpCodes.Callvirt, setTabSilentMethod);

            ilRes.Append(retDone);
            restoreTabMethod.Body.OptimizeMacros();
            itemExchangeType.Methods.Add(restoreTabMethod);
        }

        var tickField = PatchContext.EnsureStaticField(itemExchangeType, "_autoExchangeTick", module.TypeSystem.Int32);

        var autoExchangeMethod = itemExchangeType.Methods.FirstOrDefault(m => m.Name == "TryAutoExchangeDuplicates");
        if (autoExchangeMethod == null)
        {
            autoExchangeMethod = new MethodDefinition(
                "TryAutoExchangeDuplicates",
                MethodAttributes.Public | MethodAttributes.Static | MethodAttributes.HideBySig,
                module.TypeSystem.Void);
            autoExchangeMethod.Body.InitLocals = true;

            var vEx = new VariableDefinition(itemExchangeType);
            var vQuality = new VariableDefinition(qualityCategoryType);
            var vGroup = new VariableDefinition(exchangeGroupType);
            var vPrevTab = new VariableDefinition(module.TypeSystem.Int32);
            autoExchangeMethod.Body.Variables.Add(vEx);
            autoExchangeMethod.Body.Variables.Add(vQuality);
            autoExchangeMethod.Body.Variables.Add(vGroup);
            autoExchangeMethod.Body.Variables.Add(vPrevTab);

            var il = autoExchangeMethod.Body.GetILProcessor();
            var retOut = il.Create(OpCodes.Ret);

            // Проверка раз в 12 секунд
            il.Emit(OpCodes.Ldsfld, tickField);
            il.Emit(OpCodes.Ldc_I4_1);
            il.Emit(OpCodes.Add);
            il.Emit(OpCodes.Dup);
            il.Emit(OpCodes.Stsfld, tickField);
            il.Emit(OpCodes.Ldc_I4_S, (sbyte)12);
            il.Emit(OpCodes.Blt, retOut);

            il.Emit(OpCodes.Ldc_I4_0);
            il.Emit(OpCodes.Stsfld, tickField);

            il.Emit(OpCodes.Ldsfld, catInvInstanceField);
            il.Emit(OpCodes.Call, ctx.OpImplicitRef);
            il.Emit(OpCodes.Brfalse, retOut);

            il.Emit(OpCodes.Ldsfld, catInvInstanceField);
            il.Emit(OpCodes.Ldfld, catInvInitField);
            il.Emit(OpCodes.Brfalse, retOut);

            il.Emit(OpCodes.Ldsfld, catInvInstanceField);
            il.Emit(OpCodes.Ldfld, catInvFetchingField);
            il.Emit(OpCodes.Brtrue, retOut);

            il.Emit(OpCodes.Ldsfld, chestIsExchangingField);
            il.Emit(OpCodes.Brtrue, retOut);

            il.Emit(OpCodes.Ldsfld, exInstanceField);
            il.Emit(OpCodes.Stloc, vEx);
            il.Emit(OpCodes.Ldloc, vEx);
            il.Emit(OpCodes.Call, ctx.OpImplicitRef);
            il.Emit(OpCodes.Brfalse, retOut);

            il.Emit(OpCodes.Ldloc, vEx);
            il.Emit(OpCodes.Callvirt, isVisibleMethod);
            il.Emit(OpCodes.Brtrue, retOut);

            il.Emit(OpCodes.Ldloc, vEx);
            il.Emit(OpCodes.Ldfld, isExchangingField);
            il.Emit(OpCodes.Brtrue, retOut);

            il.Emit(OpCodes.Ldloc, vEx);
            il.Emit(OpCodes.Callvirt, hasItemsSlottedMethod);
            il.Emit(OpCodes.Brtrue, retOut);

            var tryStart = il.Create(OpCodes.Ldloc, vEx);
            var checkEmotes = il.Create(OpCodes.Ldloc, vEx);
            var doSlot = il.Create(OpCodes.Ldloc, vEx);
            var unslotLbl = il.Create(OpCodes.Ldloc, vEx);
            var leaveRet = il.Create(OpCodes.Leave, retOut);

            // Группа ExchangeGroup.Cosmetics (= 1)
            il.Append(tryStart);
            il.Emit(OpCodes.Ldc_I4_1);
            il.Emit(OpCodes.Ldloca, vQuality);
            il.Emit(OpCodes.Callvirt, tryGetFillableMethod);
            il.Emit(OpCodes.Brfalse, checkEmotes);

            il.Emit(OpCodes.Ldc_I4_1);
            il.Emit(OpCodes.Stloc, vGroup);
            il.Emit(OpCodes.Br, doSlot);

            // Группа ExchangeGroup.Emotes (= 2)
            il.Append(checkEmotes);
            il.Emit(OpCodes.Ldc_I4_2);
            il.Emit(OpCodes.Ldloca, vQuality);
            il.Emit(OpCodes.Callvirt, tryGetFillableMethod);
            il.Emit(OpCodes.Brfalse, leaveRet);

            il.Emit(OpCodes.Ldc_I4_2);
            il.Emit(OpCodes.Stloc, vGroup);

            // Временно выставляем нужную вкладку группы, заполняем 10 дублей выбранной редкости и возвращаем вкладку
            il.Append(doSlot);
            il.Emit(OpCodes.Ldloc, vGroup);
            il.Emit(OpCodes.Callvirt, switchGroupTabMethod);
            il.Emit(OpCodes.Stloc, vPrevTab);
            il.Emit(OpCodes.Ldloc, vPrevTab);
            il.Emit(OpCodes.Ldc_I4_0);
            il.Emit(OpCodes.Blt, leaveRet);

            il.Emit(OpCodes.Ldloc, vEx);
            il.Emit(OpCodes.Ldloc, vQuality);
            il.Emit(OpCodes.Callvirt, slotByQualityMethod);

            il.Emit(OpCodes.Ldloc, vEx);
            il.Emit(OpCodes.Ldloc, vPrevTab);
            il.Emit(OpCodes.Callvirt, restoreTabMethod);

            il.Emit(OpCodes.Ldloc, vEx);
            il.Emit(OpCodes.Ldfld, possibleExchangesField);
            il.Emit(OpCodes.Ldc_I4_0);
            il.Emit(OpCodes.Ble, unslotLbl);

            il.Emit(OpCodes.Ldloc, vEx);
            il.Emit(OpCodes.Callvirt, tryExchangeMethod);
            il.Emit(OpCodes.Br, leaveRet);

            il.Append(unslotLbl);
            il.Emit(OpCodes.Callvirt, unslotAllMethod);

            il.Append(leaveRet);

            var catchStart = il.Create(OpCodes.Pop);
            il.Append(catchStart);
            il.Emit(OpCodes.Leave, retOut);
            il.Append(retOut);

            autoExchangeMethod.Body.ExceptionHandlers.Add(new ExceptionHandler(ExceptionHandlerType.Catch)
            {
                CatchType = ctx.ExceptionRef,
                TryStart = tryStart,
                TryEnd = catchStart,
                HandlerStart = catchStart,
                HandlerEnd = retOut
            });

            autoExchangeMethod.Body.OptimizeMacros();
            itemExchangeType.Methods.Add(autoExchangeMethod);
        }

        PatchContext.RegisterScheduledCall(dispatcher, autoExchangeMethod);
        log?.Invoke("  [+] ItemExchange.TryAutoExchangeDuplicates -> авто-крафт 10 реальных дубликатов (Cosmetics/Emotes)");
    }
}
