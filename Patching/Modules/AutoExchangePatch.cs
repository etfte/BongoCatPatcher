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
        var qualityInfoType = ctx.FindType("BongoCat.SteamJsonParser.QualityCategoryWithInfo");
        var exchangeGroupType = itemExchangeType?.NestedTypes.FirstOrDefault(nt => nt.Name == "ExchangeGroup");

        if (dispatcher == null || itemExchangeType == null || catInventoryType == null || tabsType == null ||
            chestExchangerType == null || qualityInfoType == null || exchangeGroupType == null)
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
        var canFillMethod = itemExchangeType.Methods.FirstOrDefault(m => m.Name == "CanFillExchangeWithDuplicates");
        var curTabIdxField = itemExchangeType.Fields.FirstOrDefault(f => f.Name == "_currentCategoryTabIndex");
        var slotDuplicatesMethod = itemExchangeType.Methods.FirstOrDefault(m => m.Name == "SlotDuplicates");
        var possibleExchangesField = itemExchangeType.Fields.FirstOrDefault(f => f.Name == "_possibleExchanges");
        var tryExchangeMethod = itemExchangeType.Methods.FirstOrDefault(m => m.Name == "TryExchange");
        var unslotAllMethod = itemExchangeType.Methods.FirstOrDefault(m => m.Name == "UnslotAllItems");

        if (catInvInstanceField == null || catInvInitField == null || catInvFetchingField == null ||
            catInvTabsField == null || enableAllTabsMethod == null || chestIsExchangingField == null || exInstanceField == null ||
            isVisibleMethod == null || isExchangingField == null || hasItemsSlottedMethod == null || canFillMethod == null ||
            curTabIdxField == null || slotDuplicatesMethod == null || possibleExchangesField == null ||
            tryExchangeMethod == null || unslotAllMethod == null)
        {
            log?.Invoke("  [-] Не найдены все поля/методы ItemExchange для Auto-Exchange.");
            return;
        }

        PatchContext.EnsurePublic(catInvInstanceField);
        PatchContext.EnsurePublic(catInvInitField);
        PatchContext.EnsurePublic(catInvFetchingField);
        PatchContext.EnsurePublic(catInvTabsField);
        PatchContext.EnsurePublic(enableAllTabsMethod);
        PatchContext.EnsurePublic(chestIsExchangingField);
        PatchContext.EnsurePublic(itemExchangeType);
        PatchContext.EnsurePublic(exchangeGroupType);
        PatchContext.EnsurePublic(qualityInfoType);
        PatchContext.EnsurePublic(exInstanceField);
        PatchContext.EnsurePublic(isVisibleMethod);
        PatchContext.EnsurePublic(hasItemsSlottedMethod);
        PatchContext.EnsurePublic(canFillMethod);
        PatchContext.EnsurePublic(slotDuplicatesMethod);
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

        // B. Разблокировка вкладок CatInventory.Tabs.EnableAllTabs(true) по завершении ExchangeRoutine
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

        // C. Фоновый метод ItemExchange.TryAutoExchangeDuplicates()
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
            var vQuality = new VariableDefinition(qualityInfoType);
            autoExchangeMethod.Body.Variables.Add(vEx);
            autoExchangeMethod.Body.Variables.Add(vQuality);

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

            // Группа 0: Cosmetics -> вкладка 0
            il.Append(tryStart);
            il.Emit(OpCodes.Ldc_I4_0);
            il.Emit(OpCodes.Ldloca, vQuality);
            il.Emit(OpCodes.Callvirt, canFillMethod);
            il.Emit(OpCodes.Brfalse, checkEmotes);

            il.Emit(OpCodes.Ldloc, vEx);
            il.Emit(OpCodes.Ldc_I4_0);
            il.Emit(OpCodes.Stfld, curTabIdxField);
            il.Emit(OpCodes.Br, doSlot);

            // Группа 1: Emotes -> вкладка 3
            il.Append(checkEmotes);
            il.Emit(OpCodes.Ldc_I4_1);
            il.Emit(OpCodes.Ldloca, vQuality);
            il.Emit(OpCodes.Callvirt, canFillMethod);
            il.Emit(OpCodes.Brfalse, leaveRet);

            il.Emit(OpCodes.Ldloc, vEx);
            il.Emit(OpCodes.Ldc_I4_3);
            il.Emit(OpCodes.Stfld, curTabIdxField);

            il.Append(doSlot);
            il.Emit(OpCodes.Callvirt, slotDuplicatesMethod);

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
        log?.Invoke("  [+] ItemExchange.TryAutoExchangeDuplicates -> авто-крафт 10 реальных дубликатов в редкость выше");
    }
}
