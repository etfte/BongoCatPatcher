using System;
using System.Linq;
using Mono.Cecil;
using Mono.Cecil.Cil;
using Mono.Cecil.Rocks;

namespace BongoCatPatcher;

public sealed class AutoPawPassPatch : IPatchModule
{
    public string Name => "AutoClaimPawPass";

    public bool IsEnabled(PatchOptions options) => options.AutoClaimPawPass;

    public void Apply(PatchContext ctx, Action<string>? log)
    {
        var module = ctx.Module;
        var dispatcher = ctx.EnsureBackgroundScheduler();
        var pawPassMgrType = ctx.FindType("BongoCat.PawPass.PawPassManager");
        var pawPassEntityType = ctx.FindType("BongoCat.PawPass.PawPassEntity");
        var pawPassMilestoneType = ctx.FindType("BongoCat.PawPass.PawPassMilestone");
        var pawPassItemType = ctx.FindType("BongoCat.PawPass.PawPassItem");
        var steamExchangeType = ctx.FindType("BongoCat.SteamJsonParser.SteamExchange");
        var achievementStatsType = ctx.FindType("BongoCat.Achievements.AchievementStats");
        var steamIdRefType = ctx.FindType("BongoCat.SteamItemIdReference");
        var steamItemRuntimeType = ctx.FindType("BongoCat.SteamItemRuntime");
        var newItemPopupType = ctx.FindType("NewItemPopup");
        var catInventoryType = ctx.FindType("BongoCat.CatInventory");
        var chestExchangerType = ctx.FindType("Steam.ChestExchanger");
        var steamItemBaseType = ctx.FindType("BongoCat.SteamJsonParser.SteamItemBase");

        // Новые классы праздничного адвент-календаря (v_dec02+)
        var calLoaderType = ctx.FindType("BongoCat.Calendars.CalendarProgressLoader");
        var eventCalendarType = ctx.FindType("BongoCat.Calendars.EventCalendar");

        if (dispatcher == null || pawPassMgrType == null || pawPassEntityType == null || pawPassMilestoneType == null ||
            pawPassItemType == null || steamExchangeType == null || achievementStatsType == null || steamIdRefType == null ||
            steamItemRuntimeType == null || newItemPopupType == null || catInventoryType == null ||
            chestExchangerType == null || steamItemBaseType == null)
        {
            log?.Invoke("  [-] Классы PawPass не найдены в сборке, пропуск Auto-PawPass.");
            return;
        }

        var uObjectType = ctx.CoreModule.MainModule.Types.First(t => t.FullName == "UnityEngine.Object");
        var resourcesType = ctx.CoreModule.MainModule.Types.First(t => t.FullName == "UnityEngine.Resources");
        var sysType = ctx.Mscorlib.MainModule.Types.First(t => t.FullName == "System.Type");
        var actionType = ctx.Mscorlib.MainModule.Types.First(t => t.FullName == "System.Action");
        var openAction2Type = ctx.Mscorlib.MainModule.Types.First(t => t.FullName == "System.Action`2");
        var itemDetailType = ctx.Heathen.MainModule.Types.First(t => t.FullName == "Heathen.SteamworksIntegration.ItemDetail");
        var itemDataType = ctx.Heathen.MainModule.Types.First(t => t.FullName == "Heathen.SteamworksIntegration.ItemData");
        var steamUserStatsType = ctx.SteamworksNet.MainModule.Types.First(t => t.FullName == "Steamworks.SteamUserStats");

        var findObjectsAllRef = module.ImportReference(
            resourcesType.Methods.First(m => m.Name == "FindObjectsOfTypeAll" && !m.HasGenericParameters && m.Parameters.Count == 1));
        var getTypeFromHandleRef = module.ImportReference(
            sysType.Methods.First(m => m.Name == "GetTypeFromHandle" && m.Parameters.Count == 1));
        var uObjectArrayRef = new ArrayType(module.ImportReference(uObjectType));

        var actionInvokeRef = module.ImportReference(actionType.Methods.First(m => m.Name == "Invoke" && m.Parameters.Count == 0));
        var itemDetailRef = module.ImportReference(itemDetailType);
        var itemDetailArrayRef = new ArrayType(itemDetailRef);
        var getDefinitionRef = module.ImportReference(itemDetailType.Methods.First(m => m.Name == "get_Definition" && m.Parameters.Count == 0));
        var itemDataIdFieldRef = module.ImportReference(itemDataType.Fields.First(f => f.Name == "id"));
        var storeStatsRef = module.ImportReference(steamUserStatsType.Methods.First(m => m.Name == "StoreStats" && m.Parameters.Count == 0));

        var actionClaimCtorRef = ctx.MakeHostInstanceGeneric(
            openAction2Type.Methods.First(m => m.Name == ".ctor" && m.Parameters.Count == 2),
            module.TypeSystem.Boolean,
            itemDetailArrayRef);

        var openList = ctx.OpenListType;
        var listMilestoneType = new GenericInstanceType(module.ImportReference(openList));
        listMilestoneType.GenericArguments.Add(pawPassMilestoneType);
        var listMilestoneCountRef = ctx.MakeHostInstanceGeneric(openList.Methods.First(m => m.Name == "get_Count"), pawPassMilestoneType);
        var listMilestoneGetRef = ctx.MakeHostInstanceGeneric(openList.Methods.First(m => m.Name == "get_Item"), pawPassMilestoneType);

        var listPassType = new GenericInstanceType(module.ImportReference(openList));
        listPassType.GenericArguments.Add(pawPassEntityType);
        var listPassCountRef = ctx.MakeHostInstanceGeneric(openList.Methods.First(m => m.Name == "get_Count"), pawPassEntityType);
        var listPassGetRef = ctx.MakeHostInstanceGeneric(openList.Methods.First(m => m.Name == "get_Item"), pawPassEntityType);

        var mgrInstanceField = pawPassMgrType.Fields.FirstOrDefault(f => f.Name == "Instance" && f.IsStatic);
        var mgrInitField = pawPassMgrType.Fields.FirstOrDefault(f => f.Name == "IsInitialized");
        var mgrClaimingAllField = pawPassMgrType.Fields.FirstOrDefault(f => f.Name == "_isClaimingAll");
        var activePassField = pawPassMgrType.Fields.FirstOrDefault(f => f.Name == "ActivePass");
        var selectedPassField = pawPassMgrType.Fields.FirstOrDefault(f => f.Name == "SelectedPass");
        var playablePassesMethod = pawPassMgrType.Methods.FirstOrDefault(m => m.Name == "get_PlayablePasses");
        var resolveActivePassMethod = pawPassMgrType.Methods.FirstOrDefault(m => m.Name == "ResolveActivePass");
        var tapsForMethod = pawPassMgrType.Methods.FirstOrDefault(m => m.Name == "TapsFor" && m.Parameters.Count == 1);
        // В v_dec02 метод DismissClaimableHighlight заменён на UpdateNotifications
        var updateNotificationsMethod = pawPassMgrType.Methods.FirstOrDefault(m => m.Name == "UpdateNotifications" && m.Parameters.Count == 0)
                                     ?? pawPassMgrType.Methods.FirstOrDefault(m => m.Name == "DismissClaimableHighlight" && m.Parameters.Count == 0);
        var refreshMethod = pawPassMgrType.Methods.FirstOrDefault(m => m.Name == "Refresh" && m.Parameters.Count == 0);

        var reqTapsField = pawPassEntityType.Fields.FirstOrDefault(f => f.Name == "RequiredTapsPerMilestone");
        var totalMilestonesMethod = pawPassEntityType.Methods.FirstOrDefault(m => m.Name == "get_TotalMilestones");
        var freeKeyField = pawPassEntityType.Fields.FirstOrDefault(f => f.Name == "FreeKey");
        var premKeyField = pawPassEntityType.Fields.FirstOrDefault(f => f.Name == "PremiumKey");
        var freeMilestonesField = pawPassEntityType.Fields.FirstOrDefault(f => f.Name == "FreePassMilestones");
        var premMilestonesField = pawPassEntityType.Fields.FirstOrDefault(f => f.Name == "PremiumPassMilestones");
        var hasItemMethod = steamItemBaseType.Methods.FirstOrDefault(m => m.Name == "get_HasItem");

        var isUnclaimedMethod = pawPassMilestoneType.Methods.FirstOrDefault(m => m.Name == "get_IsUnclaimed");
        var claimExchangeField = pawPassMilestoneType.Fields.FirstOrDefault(f => f.Name == "ClaimExchange");
        var claimMilestoneMethod = pawPassMilestoneType.Methods.FirstOrDefault(m => m.Name == "Claim" && m.Parameters.Count == 1);
        var canExchangeMethod = steamExchangeType.Methods.FirstOrDefault(m => m.Name == "CanExchange" && m.Parameters.Count == 0);

        var isConsumableRewardMethod = pawPassItemType.Methods.FirstOrDefault(m => m.Name == "IsConsumableReward" && m.Parameters.Count == 2);
        var incrementItemsMethod = achievementStatsType.Methods.FirstOrDefault(m => m.Name == "IncrementItems" && m.Parameters.Count == 0);
        var idRefInstField = steamIdRefType.Fields.FirstOrDefault(f => f.Name == "Inst" && f.IsStatic);
        var tryGetItemMethod = steamIdRefType.Methods.FirstOrDefault(m => m.Name == "TryGetItem" && m.Parameters.Count == 2);
        var onItemUpdatedField = steamItemRuntimeType.Fields.FirstOrDefault(f => f.Name == "OnItemUpdated");
        var isConsumableProp = steamItemRuntimeType.Methods.FirstOrDefault(m => m.Name == "get_IsConsumable");
        var popupInstanceField = newItemPopupType.Fields.FirstOrDefault(f => f.Name == "Instance" && f.IsStatic);
        var showPopupMethod = newItemPopupType.Methods.FirstOrDefault(m => m.Name == "ShowPopup" && m.Parameters.Count == 1);
        var catInvInstanceField = catInventoryType.Fields.FirstOrDefault(f => f.Name == "Instance" && f.IsStatic);
        var catInvInitField = catInventoryType.Fields.FirstOrDefault(f => f.Name == "IsInitialized");
        var catInvUpdateVisualsMethod = catInventoryType.Methods.FirstOrDefault(m => m.Name == "UpdateVisuals" && m.Parameters.Count == 0);
        var chestIsExchangingField = chestExchangerType.Fields.FirstOrDefault(f => f.Name == "IsExchanging" && f.IsStatic);

        if (mgrInstanceField == null || mgrInitField == null || mgrClaimingAllField == null || activePassField == null ||
            selectedPassField == null || playablePassesMethod == null || resolveActivePassMethod == null || tapsForMethod == null ||
            updateNotificationsMethod == null || refreshMethod == null || reqTapsField == null || totalMilestonesMethod == null ||
            freeKeyField == null || premKeyField == null || hasItemMethod == null ||
            freeMilestonesField == null || premMilestonesField == null || isUnclaimedMethod == null || claimExchangeField == null ||
            claimMilestoneMethod == null || canExchangeMethod == null || isConsumableRewardMethod == null || incrementItemsMethod == null ||
            idRefInstField == null || tryGetItemMethod == null || onItemUpdatedField == null || isConsumableProp == null ||
            popupInstanceField == null || showPopupMethod == null || catInvInstanceField == null || catInvInitField == null ||
            catInvUpdateVisualsMethod == null || chestIsExchangingField == null)
        {
            log?.Invoke("  [-] Не найдены все поля/методы PawPass для Auto-Claim.");
            return;
        }

        PatchContext.EnsurePublic(pawPassMgrType);
        PatchContext.EnsurePublic(mgrInstanceField);
        PatchContext.EnsurePublic(mgrInitField);
        PatchContext.EnsurePublic(activePassField);
        PatchContext.EnsurePublic(selectedPassField);
        PatchContext.EnsurePublic(playablePassesMethod);
        PatchContext.EnsurePublic(resolveActivePassMethod);
        PatchContext.EnsurePublic(tapsForMethod);
        PatchContext.EnsurePublic(updateNotificationsMethod);
        PatchContext.EnsurePublic(refreshMethod);
        PatchContext.EnsurePublic(pawPassEntityType);
        PatchContext.EnsurePublic(reqTapsField);
        PatchContext.EnsurePublic(totalMilestonesMethod);
        PatchContext.EnsurePublic(freeKeyField);
        PatchContext.EnsurePublic(premKeyField);
        PatchContext.EnsurePublic(hasItemMethod);
        PatchContext.EnsurePublic(freeMilestonesField);
        PatchContext.EnsurePublic(premMilestonesField);
        PatchContext.EnsurePublic(pawPassMilestoneType);
        PatchContext.EnsurePublic(isUnclaimedMethod);
        PatchContext.EnsurePublic(claimExchangeField);
        PatchContext.EnsurePublic(claimMilestoneMethod);
        PatchContext.EnsurePublic(steamExchangeType);
        PatchContext.EnsurePublic(canExchangeMethod);
        PatchContext.EnsurePublic(pawPassItemType);
        PatchContext.EnsurePublic(isConsumableRewardMethod);
        PatchContext.EnsurePublic(achievementStatsType);
        PatchContext.EnsurePublic(incrementItemsMethod);
        PatchContext.EnsurePublic(idRefInstField);
        PatchContext.EnsurePublic(tryGetItemMethod);
        PatchContext.EnsurePublic(onItemUpdatedField);
        PatchContext.EnsurePublic(isConsumableProp);
        PatchContext.EnsurePublic(newItemPopupType);
        PatchContext.EnsurePublic(popupInstanceField);
        PatchContext.EnsurePublic(showPopupMethod);
        PatchContext.EnsurePublic(catInvInstanceField);
        PatchContext.EnsurePublic(catInvInitField);
        PatchContext.EnsurePublic(catInvUpdateVisualsMethod);
        PatchContext.EnsurePublic(chestIsExchangingField);

        var tickField = PatchContext.EnsureStaticField(pawPassMgrType, "_autoClaimTick", module.TypeSystem.Int32);
        var busyField = PatchContext.EnsureStaticField(pawPassMgrType, "_autoClaimBusy", module.TypeSystem.Boolean);
        var cooldownField = PatchContext.EnsureStaticField(pawPassMgrType, "_autoClaimCooldown", module.TypeSystem.Int32);
        var currentMsField = PatchContext.EnsureStaticField(pawPassMgrType, "_autoClaimCurrent", pawPassMilestoneType);

        // Подготовка доступа к EventCalendar / CalendarProgressLoader (если есть в текущей версии игры)
        MethodDefinition? getCalendarGetter = null;
        MethodDefinition? refreshCalBadgesMethod = null;
        FieldDefinition? calFreeKeyField = null;
        FieldDefinition? calPremKeyField = null;
        FieldDefinition? calFreeDaysField = null;
        FieldDefinition? calPremDaysField = null;

        if (calLoaderType != null && eventCalendarType != null)
        {
            var calPrivateField = calLoaderType.Fields.FirstOrDefault(f => f.Name == "_calendar");
            var refreshBadges = calLoaderType.Methods.FirstOrDefault(m => m.Name == "RefreshBadges" && m.Parameters.Count == 0);
            calFreeKeyField = eventCalendarType.Fields.FirstOrDefault(f => f.Name == "FreeKey");
            calPremKeyField = eventCalendarType.Fields.FirstOrDefault(f => f.Name == "PremiumKey");
            calFreeDaysField = eventCalendarType.Fields.FirstOrDefault(f => f.Name == "FreeDays");
            calPremDaysField = eventCalendarType.Fields.FirstOrDefault(f => f.Name == "PremiumDays");

            if (calPrivateField != null && refreshBadges != null &&
                calFreeKeyField != null && calPremKeyField != null &&
                calFreeDaysField != null && calPremDaysField != null)
            {
                PatchContext.EnsurePublic(calLoaderType);
                PatchContext.EnsurePublic(eventCalendarType);
                PatchContext.EnsurePublic(refreshBadges);
                PatchContext.EnsurePublic(calFreeKeyField);
                PatchContext.EnsurePublic(calPremKeyField);
                PatchContext.EnsurePublic(calFreeDaysField);
                PatchContext.EnsurePublic(calPremDaysField);
                getCalendarGetter = PatchContext.EnsureFieldGetter(calLoaderType, calPrivateField, "GetEventCalendar");
                refreshCalBadgesMethod = refreshBadges;
            }
        }

        bool hasCalendarSupport = getCalendarGetter != null && refreshCalBadgesMethod != null &&
                                  calLoaderType != null && eventCalendarType != null;

        // 1. Helper: FindClaimableInList(List<PawPassMilestone> list, int reachedCount) -> PawPassMilestone
        var findInListMethod = pawPassMgrType.Methods.FirstOrDefault(m => m.Name == "FindClaimableInList");
        if (findInListMethod == null)
        {
            findInListMethod = new MethodDefinition(
                "FindClaimableInList",
                MethodAttributes.Public | MethodAttributes.Static | MethodAttributes.HideBySig,
                pawPassMilestoneType);
            findInListMethod.Parameters.Add(new ParameterDefinition("list", ParameterAttributes.None, listMilestoneType));
            findInListMethod.Parameters.Add(new ParameterDefinition("reachedCount", ParameterAttributes.None, module.TypeSystem.Int32));
            findInListMethod.Body.InitLocals = true;

            var vLimit = new VariableDefinition(module.TypeSystem.Int32);
            var vI = new VariableDefinition(module.TypeSystem.Int32);
            var vM = new VariableDefinition(pawPassMilestoneType);
            findInListMethod.Body.Variables.Add(vLimit);
            findInListMethod.Body.Variables.Add(vI);
            findInListMethod.Body.Variables.Add(vM);

            var il = findInListMethod.Body.GetILProcessor();
            var retNull = il.Create(OpCodes.Ldnull);
            var storeLimit = il.Create(OpCodes.Stloc, vLimit);
            var useCount = il.Create(OpCodes.Ldloc, vLimit);
            var loopBody = il.Create(OpCodes.Ldarg_0);
            var loopNext = il.Create(OpCodes.Ldloc, vI);
            var loopCond = il.Create(OpCodes.Ldloc, vI);

            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Brfalse, retNull);

            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Callvirt, listMilestoneCountRef);
            il.Emit(OpCodes.Stloc, vLimit);

            il.Emit(OpCodes.Ldarg_1);
            il.Emit(OpCodes.Ldloc, vLimit);
            il.Emit(OpCodes.Bge, useCount);
            il.Emit(OpCodes.Ldarg_1);
            il.Emit(OpCodes.Br, storeLimit);

            il.Append(useCount);
            il.Append(storeLimit);

            il.Emit(OpCodes.Ldc_I4_0);
            il.Emit(OpCodes.Stloc, vI);
            il.Emit(OpCodes.Br, loopCond);

            il.Append(loopBody);
            il.Emit(OpCodes.Ldloc, vI);
            il.Emit(OpCodes.Callvirt, listMilestoneGetRef);
            il.Emit(OpCodes.Stloc, vM);

            il.Emit(OpCodes.Ldloc, vM);
            il.Emit(OpCodes.Brfalse, loopNext);

            il.Emit(OpCodes.Ldloc, vM);
            il.Emit(OpCodes.Callvirt, isUnclaimedMethod);
            il.Emit(OpCodes.Brfalse, loopNext);

            il.Emit(OpCodes.Ldloc, vM);
            il.Emit(OpCodes.Ldfld, claimExchangeField);
            il.Emit(OpCodes.Call, ctx.OpImplicitRef);
            il.Emit(OpCodes.Brfalse, loopNext);

            il.Emit(OpCodes.Ldloc, vM);
            il.Emit(OpCodes.Ldfld, claimExchangeField);
            il.Emit(OpCodes.Callvirt, canExchangeMethod);
            il.Emit(OpCodes.Brfalse, loopNext);

            il.Emit(OpCodes.Ldloc, vM);
            il.Emit(OpCodes.Ret);

            il.Append(loopNext);
            il.Emit(OpCodes.Ldc_I4_1);
            il.Emit(OpCodes.Add);
            il.Emit(OpCodes.Stloc, vI);

            il.Append(loopCond);
            il.Emit(OpCodes.Ldloc, vLimit);
            il.Emit(OpCodes.Blt, loopBody);

            il.Append(retNull);
            il.Emit(OpCodes.Ret);

            findInListMethod.Body.OptimizeMacros();
            pawPassMgrType.Methods.Add(findInListMethod);
        }

        // 2. Опциональные хелперы праздничного адвент-календаря: FindClaimableInCalendars() и RefreshCalendarBadges()
        MethodDefinition? findInCalendarsMethod = null;
        MethodDefinition? refreshAllCalBadgesMethod = null;

        if (hasCalendarSupport)
        {
            var findInSingleCal = pawPassMgrType.Methods.FirstOrDefault(m => m.Name == "FindClaimableInSingleCalendar");
            if (findInSingleCal == null)
            {
                findInSingleCal = new MethodDefinition(
                    "FindClaimableInSingleCalendar",
                    MethodAttributes.Public | MethodAttributes.Static | MethodAttributes.HideBySig,
                    pawPassMilestoneType);
                findInSingleCal.Parameters.Add(new ParameterDefinition("cal", ParameterAttributes.None, eventCalendarType!));
                findInSingleCal.Body.InitLocals = true;
                var vRes = new VariableDefinition(pawPassMilestoneType);
                findInSingleCal.Body.Variables.Add(vRes);

                var il = findInSingleCal.Body.GetILProcessor();
                var retNull = il.Create(OpCodes.Ldnull);
                var retRes = il.Create(OpCodes.Ldloc, vRes);
                var checkPrem = il.Create(OpCodes.Ldarg_0);

                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Call, ctx.OpImplicitRef);
                il.Emit(OpCodes.Brfalse, retNull);

                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Ldfld, calFreeKeyField!);
                il.Emit(OpCodes.Call, ctx.OpImplicitRef);
                il.Emit(OpCodes.Brfalse, checkPrem);
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Ldfld, calFreeKeyField!);
                il.Emit(OpCodes.Callvirt, hasItemMethod);
                il.Emit(OpCodes.Brfalse, checkPrem);

                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Ldfld, calFreeDaysField!);
                il.Emit(OpCodes.Ldc_I4, int.MaxValue);
                il.Emit(OpCodes.Call, findInListMethod);
                il.Emit(OpCodes.Stloc, vRes);
                il.Emit(OpCodes.Ldloc, vRes);
                il.Emit(OpCodes.Brtrue, retRes);

                il.Append(checkPrem);
                il.Emit(OpCodes.Ldfld, calPremKeyField!);
                il.Emit(OpCodes.Call, ctx.OpImplicitRef);
                il.Emit(OpCodes.Brfalse, retNull);
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Ldfld, calPremKeyField!);
                il.Emit(OpCodes.Callvirt, hasItemMethod);
                il.Emit(OpCodes.Brfalse, retNull);

                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Ldfld, calPremDaysField!);
                il.Emit(OpCodes.Ldc_I4, int.MaxValue);
                il.Emit(OpCodes.Call, findInListMethod);
                il.Emit(OpCodes.Ret);

                il.Append(retRes);
                il.Emit(OpCodes.Ret);

                il.Append(retNull);
                il.Emit(OpCodes.Ret);

                findInSingleCal.Body.OptimizeMacros();
                pawPassMgrType.Methods.Add(findInSingleCal);
            }

            findInCalendarsMethod = pawPassMgrType.Methods.FirstOrDefault(m => m.Name == "FindClaimableInCalendars");
            if (findInCalendarsMethod == null)
            {
                findInCalendarsMethod = new MethodDefinition(
                    "FindClaimableInCalendars",
                    MethodAttributes.Public | MethodAttributes.Static | MethodAttributes.HideBySig,
                    pawPassMilestoneType);
                findInCalendarsMethod.Body.InitLocals = true;

                var vObjs = new VariableDefinition(uObjectArrayRef);
                var vI = new VariableDefinition(module.TypeSystem.Int32);
                var vLoader = new VariableDefinition(calLoaderType!);
                var vFound = new VariableDefinition(pawPassMilestoneType);
                findInCalendarsMethod.Body.Variables.Add(vObjs);
                findInCalendarsMethod.Body.Variables.Add(vI);
                findInCalendarsMethod.Body.Variables.Add(vLoader);
                findInCalendarsMethod.Body.Variables.Add(vFound);

                var il = findInCalendarsMethod.Body.GetILProcessor();
                var retNull = il.Create(OpCodes.Ldnull);
                var loopBody = il.Create(OpCodes.Ldloc, vObjs);
                var loopNext = il.Create(OpCodes.Ldloc, vI);
                var loopCond = il.Create(OpCodes.Ldloc, vI);

                il.Emit(OpCodes.Ldtoken, calLoaderType!);
                il.Emit(OpCodes.Call, getTypeFromHandleRef);
                il.Emit(OpCodes.Call, findObjectsAllRef);
                il.Emit(OpCodes.Stloc, vObjs);
                il.Emit(OpCodes.Ldloc, vObjs);
                il.Emit(OpCodes.Brfalse, retNull);

                il.Emit(OpCodes.Ldc_I4_0);
                il.Emit(OpCodes.Stloc, vI);
                il.Emit(OpCodes.Br, loopCond);

                il.Append(loopBody);
                il.Emit(OpCodes.Ldloc, vI);
                il.Emit(OpCodes.Ldelem_Ref);
                il.Emit(OpCodes.Isinst, calLoaderType!);
                il.Emit(OpCodes.Stloc, vLoader);
                il.Emit(OpCodes.Ldloc, vLoader);
                il.Emit(OpCodes.Call, ctx.OpImplicitRef);
                il.Emit(OpCodes.Brfalse, loopNext);

                il.Emit(OpCodes.Ldloc, vLoader);
                il.Emit(OpCodes.Callvirt, getCalendarGetter!);
                il.Emit(OpCodes.Call, findInSingleCal);
                il.Emit(OpCodes.Stloc, vFound);
                il.Emit(OpCodes.Ldloc, vFound);
                var retFound = il.Create(OpCodes.Ldloc, vFound);
                il.Emit(OpCodes.Brtrue, retFound);

                il.Append(loopNext);
                il.Emit(OpCodes.Ldc_I4_1);
                il.Emit(OpCodes.Add);
                il.Emit(OpCodes.Stloc, vI);

                il.Append(loopCond);
                il.Emit(OpCodes.Ldloc, vObjs);
                il.Emit(OpCodes.Ldlen);
                il.Emit(OpCodes.Conv_I4);
                il.Emit(OpCodes.Blt, loopBody);
                il.Emit(OpCodes.Br, retNull);

                il.Append(retFound);
                il.Emit(OpCodes.Ret);

                il.Append(retNull);
                il.Emit(OpCodes.Ret);

                findInCalendarsMethod.Body.OptimizeMacros();
                pawPassMgrType.Methods.Add(findInCalendarsMethod);
            }

            refreshAllCalBadgesMethod = pawPassMgrType.Methods.FirstOrDefault(m => m.Name == "RefreshAllCalendarBadges");
            if (refreshAllCalBadgesMethod == null)
            {
                refreshAllCalBadgesMethod = new MethodDefinition(
                    "RefreshAllCalendarBadges",
                    MethodAttributes.Public | MethodAttributes.Static | MethodAttributes.HideBySig,
                    module.TypeSystem.Void);
                refreshAllCalBadgesMethod.Body.InitLocals = true;

                var vObjs = new VariableDefinition(uObjectArrayRef);
                var vI = new VariableDefinition(module.TypeSystem.Int32);
                var vLoader = new VariableDefinition(calLoaderType!);
                refreshAllCalBadgesMethod.Body.Variables.Add(vObjs);
                refreshAllCalBadgesMethod.Body.Variables.Add(vI);
                refreshAllCalBadgesMethod.Body.Variables.Add(vLoader);

                var il = refreshAllCalBadgesMethod.Body.GetILProcessor();
                var retDone = il.Create(OpCodes.Ret);
                var loopBody = il.Create(OpCodes.Ldloc, vObjs);
                var loopNext = il.Create(OpCodes.Ldloc, vI);
                var loopCond = il.Create(OpCodes.Ldloc, vI);

                il.Emit(OpCodes.Ldtoken, calLoaderType!);
                il.Emit(OpCodes.Call, getTypeFromHandleRef);
                il.Emit(OpCodes.Call, findObjectsAllRef);
                il.Emit(OpCodes.Stloc, vObjs);
                il.Emit(OpCodes.Ldloc, vObjs);
                il.Emit(OpCodes.Brfalse, retDone);

                il.Emit(OpCodes.Ldc_I4_0);
                il.Emit(OpCodes.Stloc, vI);
                il.Emit(OpCodes.Br, loopCond);

                il.Append(loopBody);
                il.Emit(OpCodes.Ldloc, vI);
                il.Emit(OpCodes.Ldelem_Ref);
                il.Emit(OpCodes.Isinst, calLoaderType!);
                il.Emit(OpCodes.Stloc, vLoader);
                il.Emit(OpCodes.Ldloc, vLoader);
                il.Emit(OpCodes.Call, ctx.OpImplicitRef);
                il.Emit(OpCodes.Brfalse, loopNext);

                il.Emit(OpCodes.Ldloc, vLoader);
                il.Emit(OpCodes.Callvirt, refreshCalBadgesMethod!);

                il.Append(loopNext);
                il.Emit(OpCodes.Ldc_I4_1);
                il.Emit(OpCodes.Add);
                il.Emit(OpCodes.Stloc, vI);

                il.Append(loopCond);
                il.Emit(OpCodes.Ldloc, vObjs);
                il.Emit(OpCodes.Ldlen);
                il.Emit(OpCodes.Conv_I4);
                il.Emit(OpCodes.Blt, loopBody);

                il.Append(retDone);
                refreshAllCalBadgesMethod.Body.OptimizeMacros();
                pawPassMgrType.Methods.Add(refreshAllCalBadgesMethod);
            }
        }

        // 3. Callback: OnAutoClaimCompleted(bool success, ItemDetail[] rewards)
        var onCompletedMethod = pawPassMgrType.Methods.FirstOrDefault(m => m.Name == "OnAutoClaimCompleted");
        if (onCompletedMethod == null)
        {
            onCompletedMethod = new MethodDefinition(
                "OnAutoClaimCompleted",
                MethodAttributes.Public | MethodAttributes.Static | MethodAttributes.HideBySig,
                module.TypeSystem.Void);
            onCompletedMethod.Parameters.Add(new ParameterDefinition("success", ParameterAttributes.None, module.TypeSystem.Boolean));
            onCompletedMethod.Parameters.Add(new ParameterDefinition("rewards", ParameterAttributes.None, itemDetailArrayRef));
            onCompletedMethod.Body.InitLocals = true;

            var vMs = new VariableDefinition(pawPassMilestoneType);
            var vI = new VariableDefinition(module.TypeSystem.Int32);
            var vDetail = new VariableDefinition(itemDetailRef);
            var vDefId = new VariableDefinition(module.TypeSystem.Int32);
            var vRt = new VariableDefinition(steamItemRuntimeType);

            onCompletedMethod.Body.Variables.Add(vMs);
            onCompletedMethod.Body.Variables.Add(vI);
            onCompletedMethod.Body.Variables.Add(vDetail);
            onCompletedMethod.Body.Variables.Add(vDefId);
            onCompletedMethod.Body.Variables.Add(vRt);

            var il = onCompletedMethod.Body.GetILProcessor();
            var retEnd = il.Create(OpCodes.Ret);
            var onSuccess = il.Create(OpCodes.Ldc_I4_2);

            il.Emit(OpCodes.Ldsfld, currentMsField);
            il.Emit(OpCodes.Stloc, vMs);
            il.Emit(OpCodes.Ldnull);
            il.Emit(OpCodes.Stsfld, currentMsField);
            il.Emit(OpCodes.Ldc_I4_0);
            il.Emit(OpCodes.Stsfld, busyField);

            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Brtrue, onSuccess);
            il.Emit(OpCodes.Ldc_I4_S, (sbyte)30);
            il.Emit(OpCodes.Stsfld, cooldownField);
            il.Emit(OpCodes.Ret);

            il.Append(onSuccess);
            il.Emit(OpCodes.Stsfld, cooldownField);

            var tryStart = il.Create(OpCodes.Ldarg_1);
            var afterLoop = il.Create(OpCodes.Ldsfld, catInvInstanceField);
            var loopBody = il.Create(OpCodes.Ldarg_1);
            var loopNext = il.Create(OpCodes.Ldloc, vI);
            var loopCond = il.Create(OpCodes.Ldloc, vI);
            var invokeAct = il.Create(OpCodes.Callvirt, actionInvokeRef);
            var checkPopup = il.Create(OpCodes.Ldloc, vMs);
            var fallbackConsumable = il.Create(OpCodes.Ldloc, vRt);
            var checkShowPopup = il.Create(OpCodes.Brtrue, loopNext);
            var updateMgr = il.Create(OpCodes.Ldsfld, mgrInstanceField);
            var leaveEnd = il.Create(OpCodes.Leave, retEnd);
            var afterMgrUpdate = refreshAllCalBadgesMethod != null
                ? il.Create(OpCodes.Call, refreshAllCalBadgesMethod)
                : leaveEnd;

            il.Append(tryStart);
            il.Emit(OpCodes.Brfalse, afterLoop);
            il.Emit(OpCodes.Ldc_I4_0);
            il.Emit(OpCodes.Stloc, vI);
            il.Emit(OpCodes.Br, loopCond);

            il.Append(loopBody);
            il.Emit(OpCodes.Ldloc, vI);
            il.Emit(OpCodes.Ldelem_Any, itemDetailRef);
            il.Emit(OpCodes.Stloc, vDetail);

            il.Emit(OpCodes.Call, incrementItemsMethod);

            il.Emit(OpCodes.Ldloca, vDetail);
            il.Emit(OpCodes.Call, getDefinitionRef);
            il.Emit(OpCodes.Ldfld, itemDataIdFieldRef);
            il.Emit(OpCodes.Stloc, vDefId);

            il.Emit(OpCodes.Ldsfld, idRefInstField);
            il.Emit(OpCodes.Brfalse, loopNext);
            il.Emit(OpCodes.Ldsfld, idRefInstField);
            il.Emit(OpCodes.Ldloc, vDefId);
            il.Emit(OpCodes.Ldloca, vRt);
            il.Emit(OpCodes.Callvirt, tryGetItemMethod);
            il.Emit(OpCodes.Brfalse, loopNext);
            il.Emit(OpCodes.Ldloc, vRt);
            il.Emit(OpCodes.Brfalse, loopNext);

            il.Emit(OpCodes.Ldloc, vRt);
            il.Emit(OpCodes.Ldfld, onItemUpdatedField);
            il.Emit(OpCodes.Dup);
            il.Emit(OpCodes.Brtrue, invokeAct);
            il.Emit(OpCodes.Pop);
            il.Emit(OpCodes.Br, checkPopup);

            il.Append(invokeAct);

            il.Append(checkPopup);
            il.Emit(OpCodes.Brfalse, fallbackConsumable);
            il.Emit(OpCodes.Ldloc, vMs);
            il.Emit(OpCodes.Ldloc, vDefId);
            il.Emit(OpCodes.Call, isConsumableRewardMethod);
            il.Emit(OpCodes.Br, checkShowPopup);

            il.Append(fallbackConsumable);
            il.Emit(OpCodes.Callvirt, isConsumableProp);

            il.Append(checkShowPopup);
            il.Emit(OpCodes.Ldsfld, popupInstanceField);
            il.Emit(OpCodes.Call, ctx.OpImplicitRef);
            il.Emit(OpCodes.Brfalse, loopNext);
            il.Emit(OpCodes.Ldsfld, popupInstanceField);
            il.Emit(OpCodes.Ldloc, vDefId);
            il.Emit(OpCodes.Callvirt, showPopupMethod);

            il.Append(loopNext);
            il.Emit(OpCodes.Ldc_I4_1);
            il.Emit(OpCodes.Add);
            il.Emit(OpCodes.Stloc, vI);

            il.Append(loopCond);
            il.Emit(OpCodes.Ldarg_1);
            il.Emit(OpCodes.Ldlen);
            il.Emit(OpCodes.Conv_I4);
            il.Emit(OpCodes.Blt, loopBody);

            il.Append(afterLoop);
            il.Emit(OpCodes.Call, ctx.OpImplicitRef);
            il.Emit(OpCodes.Brfalse, updateMgr);
            il.Emit(OpCodes.Ldsfld, catInvInstanceField);
            il.Emit(OpCodes.Callvirt, catInvUpdateVisualsMethod);

            il.Append(updateMgr);
            il.Emit(OpCodes.Call, ctx.OpImplicitRef);
            il.Emit(OpCodes.Brfalse, afterMgrUpdate);
            il.Emit(OpCodes.Ldsfld, mgrInstanceField);
            il.Emit(OpCodes.Callvirt, updateNotificationsMethod);
            il.Emit(OpCodes.Ldsfld, mgrInstanceField);
            il.Emit(OpCodes.Callvirt, refreshMethod);

            if (refreshAllCalBadgesMethod != null)
                il.Append(afterMgrUpdate);

            il.Append(leaveEnd);

            var catchStart = il.Create(OpCodes.Pop);
            il.Append(catchStart);
            il.Emit(OpCodes.Leave, retEnd);
            il.Append(retEnd);

            onCompletedMethod.Body.ExceptionHandlers.Add(new ExceptionHandler(ExceptionHandlerType.Catch)
            {
                CatchType = ctx.ExceptionRef,
                TryStart = tryStart,
                TryEnd = catchStart,
                HandlerStart = catchStart,
                HandlerEnd = retEnd
            });

            onCompletedMethod.Body.OptimizeMacros();
            pawPassMgrType.Methods.Add(onCompletedMethod);
        }

        // 4. Helper: FindClaimableInPass(PawPassEntity pass) -> PawPassMilestone
        var findInPassMethod = pawPassMgrType.Methods.FirstOrDefault(m => m.Name == "FindClaimableInPass");
        if (findInPassMethod == null)
        {
            findInPassMethod = new MethodDefinition(
                "FindClaimableInPass",
                MethodAttributes.Public | MethodAttributes.Static | MethodAttributes.HideBySig,
                pawPassMilestoneType);
            findInPassMethod.Parameters.Add(new ParameterDefinition("pass", ParameterAttributes.None, pawPassEntityType));
            findInPassMethod.Body.InitLocals = true;

            var vReq = new VariableDefinition(module.TypeSystem.Int32);
            var vReached = new VariableDefinition(module.TypeSystem.Int32);
            var vTotal = new VariableDefinition(module.TypeSystem.Int32);
            var vRes = new VariableDefinition(pawPassMilestoneType);
            findInPassMethod.Body.Variables.Add(vReq);
            findInPassMethod.Body.Variables.Add(vReached);
            findInPassMethod.Body.Variables.Add(vTotal);
            findInPassMethod.Body.Variables.Add(vRes);

            var il = findInPassMethod.Body.GetILProcessor();
            var retNull = il.Create(OpCodes.Ldnull);
            var checkReachedPos = il.Create(OpCodes.Ldloc, vReached);
            var retRes = il.Create(OpCodes.Ldloc, vRes);
            var checkPremTrack = il.Create(OpCodes.Ldarg_0);

            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Call, ctx.OpImplicitRef);
            il.Emit(OpCodes.Brfalse, retNull);

            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldfld, reqTapsField);
            il.Emit(OpCodes.Stloc, vReq);
            il.Emit(OpCodes.Ldloc, vReq);
            il.Emit(OpCodes.Ldc_I4_0);
            il.Emit(OpCodes.Ble, retNull);

            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Call, tapsForMethod);
            il.Emit(OpCodes.Ldloc, vReq);
            il.Emit(OpCodes.Div);
            il.Emit(OpCodes.Stloc, vReached);

            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Callvirt, totalMilestonesMethod);
            il.Emit(OpCodes.Stloc, vTotal);

            il.Emit(OpCodes.Ldloc, vReached);
            il.Emit(OpCodes.Ldloc, vTotal);
            il.Emit(OpCodes.Ble, checkReachedPos);
            il.Emit(OpCodes.Ldloc, vTotal);
            il.Emit(OpCodes.Stloc, vReached);

            il.Append(checkReachedPos);
            il.Emit(OpCodes.Ldc_I4_0);
            il.Emit(OpCodes.Ble, retNull);

            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldfld, freeKeyField);
            il.Emit(OpCodes.Call, ctx.OpImplicitRef);
            il.Emit(OpCodes.Brfalse, checkPremTrack);
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldfld, freeKeyField);
            il.Emit(OpCodes.Callvirt, hasItemMethod);
            il.Emit(OpCodes.Brfalse, checkPremTrack);

            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldfld, freeMilestonesField);
            il.Emit(OpCodes.Ldloc, vReached);
            il.Emit(OpCodes.Call, findInListMethod);
            il.Emit(OpCodes.Stloc, vRes);
            il.Emit(OpCodes.Ldloc, vRes);
            il.Emit(OpCodes.Brtrue, retRes);

            il.Append(checkPremTrack);
            il.Emit(OpCodes.Ldfld, premKeyField);
            il.Emit(OpCodes.Call, ctx.OpImplicitRef);
            il.Emit(OpCodes.Brfalse, retNull);
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldfld, premKeyField);
            il.Emit(OpCodes.Callvirt, hasItemMethod);
            il.Emit(OpCodes.Brfalse, retNull);

            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldfld, premMilestonesField);
            il.Emit(OpCodes.Ldloc, vReached);
            il.Emit(OpCodes.Call, findInListMethod);
            il.Emit(OpCodes.Ret);

            il.Append(retRes);
            il.Emit(OpCodes.Ret);

            il.Append(retNull);
            il.Emit(OpCodes.Ret);

            findInPassMethod.Body.OptimizeMacros();
            pawPassMgrType.Methods.Add(findInPassMethod);
        }

        // 5. Main: TryAutoClaimPawPass() (PawPass + праздничные дверцы EventCalendar)
        var mainClaimMethod = pawPassMgrType.Methods.FirstOrDefault(m => m.Name == "TryAutoClaimPawPass");
        if (mainClaimMethod == null)
        {
            mainClaimMethod = new MethodDefinition(
                "TryAutoClaimPawPass",
                MethodAttributes.Public | MethodAttributes.Static | MethodAttributes.HideBySig,
                module.TypeSystem.Void);
            mainClaimMethod.Body.InitLocals = true;

            var vMgr = new VariableDefinition(pawPassMgrType);
            var vTarget = new VariableDefinition(pawPassMilestoneType);
            var vPlayable = new VariableDefinition(listPassType);
            var vI = new VariableDefinition(module.TypeSystem.Int32);
            mainClaimMethod.Body.Variables.Add(vMgr);
            mainClaimMethod.Body.Variables.Add(vTarget);
            mainClaimMethod.Body.Variables.Add(vPlayable);
            mainClaimMethod.Body.Variables.Add(vI);

            var il = mainClaimMethod.Body.GetILProcessor();
            var retOut = il.Create(OpCodes.Ret);
            var checkTick = il.Create(OpCodes.Ldsfld, tickField);

            il.Emit(OpCodes.Ldsfld, busyField);
            il.Emit(OpCodes.Brtrue, retOut);

            il.Emit(OpCodes.Ldsfld, cooldownField);
            il.Emit(OpCodes.Ldc_I4_0);
            il.Emit(OpCodes.Ble, checkTick);
            il.Emit(OpCodes.Ldsfld, cooldownField);
            il.Emit(OpCodes.Ldc_I4_1);
            il.Emit(OpCodes.Sub);
            il.Emit(OpCodes.Stsfld, cooldownField);
            il.Emit(OpCodes.Ret);

            il.Append(checkTick);
            il.Emit(OpCodes.Ldc_I4_1);
            il.Emit(OpCodes.Add);
            il.Emit(OpCodes.Dup);
            il.Emit(OpCodes.Stsfld, tickField);
            il.Emit(OpCodes.Ldc_I4_5);
            il.Emit(OpCodes.Blt, retOut);
            il.Emit(OpCodes.Ldc_I4_0);
            il.Emit(OpCodes.Stsfld, tickField);

            il.Emit(OpCodes.Ldsfld, catInvInstanceField);
            il.Emit(OpCodes.Call, ctx.OpImplicitRef);
            il.Emit(OpCodes.Brfalse, retOut);
            il.Emit(OpCodes.Ldsfld, catInvInstanceField);
            il.Emit(OpCodes.Ldfld, catInvInitField);
            il.Emit(OpCodes.Brfalse, retOut);

            il.Emit(OpCodes.Ldsfld, chestIsExchangingField);
            il.Emit(OpCodes.Brtrue, retOut);

            il.Emit(OpCodes.Ldsfld, mgrInstanceField);
            il.Emit(OpCodes.Stloc, vMgr);
            il.Emit(OpCodes.Ldloc, vMgr);
            il.Emit(OpCodes.Call, ctx.OpImplicitRef);
            il.Emit(OpCodes.Brfalse, retOut);
            il.Emit(OpCodes.Ldloc, vMgr);
            il.Emit(OpCodes.Ldfld, mgrInitField);
            il.Emit(OpCodes.Brfalse, retOut);
            il.Emit(OpCodes.Ldloc, vMgr);
            il.Emit(OpCodes.Ldfld, mgrClaimingAllField);
            il.Emit(OpCodes.Brtrue, retOut);

            var tryStart = il.Create(OpCodes.Ldloc, vMgr);
            var afterResolve = il.Create(OpCodes.Ldloc, vMgr);
            var doClaim = il.Create(OpCodes.Ldc_I4_1);
            var checkPlayable = il.Create(OpCodes.Ldloc, vMgr);
            var pBody = il.Create(OpCodes.Ldloc, vPlayable);
            var pCond = il.Create(OpCodes.Ldloc, vI);
            var leaveRet = il.Create(OpCodes.Leave, retOut);
            var checkCalendars = findInCalendarsMethod != null
                ? il.Create(OpCodes.Call, findInCalendarsMethod)
                : leaveRet;

            il.Append(tryStart);
            il.Emit(OpCodes.Ldfld, activePassField);
            il.Emit(OpCodes.Call, ctx.OpImplicitRef);
            il.Emit(OpCodes.Brtrue, afterResolve);
            il.Emit(OpCodes.Ldloc, vMgr);
            il.Emit(OpCodes.Callvirt, resolveActivePassMethod);

            il.Append(afterResolve);
            il.Emit(OpCodes.Ldfld, activePassField);
            il.Emit(OpCodes.Call, findInPassMethod);
            il.Emit(OpCodes.Stloc, vTarget);
            il.Emit(OpCodes.Ldloc, vTarget);
            il.Emit(OpCodes.Brtrue, doClaim);

            il.Emit(OpCodes.Ldloc, vMgr);
            il.Emit(OpCodes.Ldfld, selectedPassField);
            il.Emit(OpCodes.Call, findInPassMethod);
            il.Emit(OpCodes.Stloc, vTarget);
            il.Emit(OpCodes.Ldloc, vTarget);
            il.Emit(OpCodes.Brtrue, doClaim);

            il.Append(checkPlayable);
            il.Emit(OpCodes.Callvirt, playablePassesMethod);
            il.Emit(OpCodes.Stloc, vPlayable);
            il.Emit(OpCodes.Ldloc, vPlayable);
            il.Emit(OpCodes.Brfalse, checkCalendars);
            il.Emit(OpCodes.Ldc_I4_0);
            il.Emit(OpCodes.Stloc, vI);
            il.Emit(OpCodes.Br, pCond);

            il.Append(pBody);
            il.Emit(OpCodes.Ldloc, vI);
            il.Emit(OpCodes.Callvirt, listPassGetRef);
            il.Emit(OpCodes.Call, findInPassMethod);
            il.Emit(OpCodes.Stloc, vTarget);
            il.Emit(OpCodes.Ldloc, vTarget);
            il.Emit(OpCodes.Brtrue, doClaim);

            il.Emit(OpCodes.Ldloc, vI);
            il.Emit(OpCodes.Ldc_I4_1);
            il.Emit(OpCodes.Add);
            il.Emit(OpCodes.Stloc, vI);

            il.Append(pCond);
            il.Emit(OpCodes.Ldloc, vPlayable);
            il.Emit(OpCodes.Callvirt, listPassCountRef);
            il.Emit(OpCodes.Blt, pBody);

            if (findInCalendarsMethod != null)
            {
                il.Append(checkCalendars);
                il.Emit(OpCodes.Stloc, vTarget);
                il.Emit(OpCodes.Ldloc, vTarget);
                il.Emit(OpCodes.Brtrue, doClaim);
            }

            il.Emit(OpCodes.Br, leaveRet);

            il.Append(doClaim);
            il.Emit(OpCodes.Stsfld, busyField);
            il.Emit(OpCodes.Ldloc, vTarget);
            il.Emit(OpCodes.Stsfld, currentMsField);

            il.Emit(OpCodes.Call, storeStatsRef);
            il.Emit(OpCodes.Pop);

            il.Emit(OpCodes.Ldloc, vTarget);
            il.Emit(OpCodes.Ldnull);
            il.Emit(OpCodes.Ldftn, onCompletedMethod);
            il.Emit(OpCodes.Newobj, actionClaimCtorRef);
            il.Emit(OpCodes.Callvirt, claimMilestoneMethod);

            il.Append(leaveRet);

            var catchStart = il.Create(OpCodes.Pop);
            il.Append(catchStart);
            il.Emit(OpCodes.Ldc_I4_0);
            il.Emit(OpCodes.Stsfld, busyField);
            il.Emit(OpCodes.Ldnull);
            il.Emit(OpCodes.Stsfld, currentMsField);
            il.Emit(OpCodes.Leave, retOut);

            il.Append(retOut);

            mainClaimMethod.Body.ExceptionHandlers.Add(new ExceptionHandler(ExceptionHandlerType.Catch)
            {
                CatchType = ctx.ExceptionRef,
                TryStart = tryStart,
                TryEnd = catchStart,
                HandlerStart = catchStart,
                HandlerEnd = retOut
            });

            mainClaimMethod.Body.OptimizeMacros();
            pawPassMgrType.Methods.Add(mainClaimMethod);
        }

        PatchContext.RegisterScheduledCall(dispatcher, mainClaimMethod);
        log?.Invoke(hasCalendarSupport
            ? "  [+] PawPassManager.TryAutoClaimPawPass -> фоновый авто-сбор наград PawPass и дверец EventCalendar"
            : "  [+] PawPassManager.TryAutoClaimPawPass -> фоновый авто-сбор достигнутых наград сезона PawPass");
    }
}
