using System;
using System.Linq;
using Mono.Cecil;
using Mono.Cecil.Cil;
using Mono.Cecil.Rocks;

namespace BongoCatPatcher;

public sealed class AutoPromoPatch : IPatchModule
{
    public string Name => "AutoGrantPromos";

    public bool IsEnabled(PatchOptions options) => options.AutoGrantPromos;

    public void Apply(PatchContext ctx, Action<string>? log)
    {
        var module = ctx.Module;
        var dispatcher = ctx.EnsureBackgroundScheduler();
        var promoCheckerType = ctx.FindType("Steam.PromoItemChecker");
        var grantPromoCompType = ctx.FindType("Steam.GrantPromoItem");
        var eventBannerType = ctx.FindType("BongoCat.EventBanner");
        var lobbyRefType = ctx.FindType("BongoCat.Multiplayer.SpecialLobbyCodeReferencer");
        var lobbyCodeType = ctx.FindType("BongoCat.Multiplayer.SpecialLobbyCode");
        var battleRoyaleType = ctx.FindType("BattleRoyale");
        var steamItemBaseType = ctx.FindType("BongoCat.SteamJsonParser.SteamItemBase");
        var steamIdRefType = ctx.FindType("BongoCat.SteamItemIdReference");
        var steamItemRuntimeType = ctx.FindType("BongoCat.SteamItemRuntime");
        var catInventoryType = ctx.FindType("BongoCat.CatInventory");
        var steamGameType = ctx.FindType("SteamTools.Game");
        var gameInventoryType = steamGameType?.NestedTypes.FirstOrDefault(nt => nt.Name == "Inventory");

        if (dispatcher == null || promoCheckerType == null || grantPromoCompType == null || eventBannerType == null ||
            lobbyRefType == null || lobbyCodeType == null || steamItemBaseType == null || steamIdRefType == null ||
            steamItemRuntimeType == null || catInventoryType == null || gameInventoryType == null)
        {
            log?.Invoke("  [-] Не найдены классы промо-предметов, пропуск Auto-Promo.");
            return;
        }

        var uObjectType = ctx.CoreModule.MainModule.Types.First(t => t.FullName == "UnityEngine.Object");
        var resourcesType = ctx.CoreModule.MainModule.Types.First(t => t.FullName == "UnityEngine.Resources");
        var sysType = ctx.Mscorlib.MainModule.Types.First(t => t.FullName == "System.Type");
        var itemDataType = ctx.Heathen.MainModule.Types.First(t => t.FullName == "Heathen.SteamworksIntegration.ItemData");

        var findObjectsAllRef = module.ImportReference(
            resourcesType.Methods.First(m => m.Name == "FindObjectsOfTypeAll" && !m.HasGenericParameters && m.Parameters.Count == 1));
        var getTypeFromHandleRef = module.ImportReference(
            sysType.Methods.First(m => m.Name == "GetTypeFromHandle" && m.Parameters.Count == 1));
        var uObjectArrayRef = new ArrayType(module.ImportReference(uObjectType));

        var itemDataRef = module.ImportReference(itemDataType);
        var itemDataIdFieldRef = module.ImportReference(itemDataType.Fields.First(f => f.Name == "id"));
        var getTotalQuantityRef = module.ImportReference(
            itemDataType.Methods.First(m => m.Name == "GetTotalQuantity" && m.Parameters.Count == 0));

        // List<int>
        var openList = ctx.OpenListType;
        var listIntType = new GenericInstanceType(module.ImportReference(openList));
        listIntType.GenericArguments.Add(module.TypeSystem.Int32);
        var listIntCtorRef = ctx.MakeHostInstanceGeneric(openList.Methods.First(m => m.Name == ".ctor" && m.Parameters.Count == 0), module.TypeSystem.Int32);
        var listIntContainsRef = ctx.MakeHostInstanceGeneric(openList.Methods.First(m => m.Name == "Contains" && m.Parameters.Count == 1), module.TypeSystem.Int32);
        var listIntAddRef = ctx.MakeHostInstanceGeneric(openList.Methods.First(m => m.Name == "Add" && m.Parameters.Count == 1), module.TypeSystem.Int32);

        // List<SteamItemBase>
        var listItemBaseType = new GenericInstanceType(module.ImportReference(openList));
        listItemBaseType.GenericArguments.Add(steamItemBaseType);
        var listItemBaseCountRef = ctx.MakeHostInstanceGeneric(openList.Methods.First(m => m.Name == "get_Count"), steamItemBaseType);
        var listItemBaseGetRef = ctx.MakeHostInstanceGeneric(openList.Methods.First(m => m.Name == "get_Item"), steamItemBaseType);

        // List<SpecialLobbyCode>
        var listLobbyCodeType = new GenericInstanceType(module.ImportReference(openList));
        listLobbyCodeType.GenericArguments.Add(lobbyCodeType);
        var listLobbyCodeCountRef = ctx.MakeHostInstanceGeneric(openList.Methods.First(m => m.Name == "get_Count"), lobbyCodeType);
        var listLobbyCodeGetRef = ctx.MakeHostInstanceGeneric(openList.Methods.First(m => m.Name == "get_Item"), lobbyCodeType);

        var promoInstanceField = promoCheckerType.Fields.FirstOrDefault(f => f.Name == "Instance" && f.IsStatic);
        var grantPromoItemMethod = promoCheckerType.Methods.FirstOrDefault(m => m.Name == "GrantPromoItem" && m.Parameters.Count == 2);
        var idRefInstField = steamIdRefType.Fields.FirstOrDefault(f => f.Name == "Inst" && f.IsStatic);
        var tryGetItemMethod = steamIdRefType.Methods.FirstOrDefault(m => m.Name == "TryGetItem" && m.Parameters.Count == 2);
        var runtimeDataField = steamItemRuntimeType.Fields.FirstOrDefault(f => f.Name == "RuntimeData");
        var catInvInstanceField = catInventoryType.Fields.FirstOrDefault(f => f.Name == "Instance" && f.IsStatic);
        var catInvInitField = catInventoryType.Fields.FirstOrDefault(f => f.Name == "IsInitialized");
        var itemToGrantField = grantPromoCompType.Fields.FirstOrDefault(f => f.Name == "_itemToGrant");
        var ytItemIdField = eventBannerType.Fields.FirstOrDefault(f => f.Name == "_youTubeItemId");
        var bannerItemsField = eventBannerType.Fields.FirstOrDefault(f => f.Name == "_itemsToGrant");
        var specialCodesField = lobbyRefType.Fields.FirstOrDefault(f => f.Name == "SpecialLobbyCodes");
        var codeItemsField = lobbyCodeType.Fields.FirstOrDefault(f => f.Name == "Items");
        var baseIdField = steamItemBaseType.Fields.FirstOrDefault(f => f.Name == "Id");
        var headphonesField = gameInventoryType.Fields.FirstOrDefault(f => f.Name == "Headphones" && f.IsStatic);
        var followerField = gameInventoryType.Fields.FirstOrDefault(f => f.Name == "Follower" && f.IsStatic);
        var brWinnerItemField = battleRoyaleType?.Fields.FirstOrDefault(
            f => f.Name == "_winnerItem" && f.FieldType.FullName == steamItemBaseType.FullName);

        if (promoInstanceField == null || grantPromoItemMethod == null || idRefInstField == null || tryGetItemMethod == null ||
            runtimeDataField == null || catInvInstanceField == null || catInvInitField == null || itemToGrantField == null ||
            ytItemIdField == null || bannerItemsField == null || specialCodesField == null || codeItemsField == null || baseIdField == null)
        {
            log?.Invoke("  [-] Не найдены все поля для Auto-Promo.");
            return;
        }

        PatchContext.EnsurePublic(promoCheckerType);
        PatchContext.EnsurePublic(promoInstanceField);
        PatchContext.EnsurePublic(grantPromoItemMethod);
        PatchContext.EnsurePublic(idRefInstField);
        PatchContext.EnsurePublic(tryGetItemMethod);
        PatchContext.EnsurePublic(runtimeDataField);
        PatchContext.EnsurePublic(catInvInstanceField);
        PatchContext.EnsurePublic(catInvInitField);
        PatchContext.EnsurePublic(grantPromoCompType);
        PatchContext.EnsurePublic(eventBannerType);
        PatchContext.EnsurePublic(lobbyRefType);
        PatchContext.EnsurePublic(specialCodesField);
        PatchContext.EnsurePublic(lobbyCodeType);
        PatchContext.EnsurePublic(codeItemsField);
        PatchContext.EnsurePublic(steamItemBaseType);
        PatchContext.EnsurePublic(baseIdField);
        PatchContext.EnsurePublic(headphonesField);
        PatchContext.EnsurePublic(followerField);

        var getItemToGrantMethod = PatchContext.EnsureFieldGetter(grantPromoCompType, itemToGrantField, "GetPromoItemBasic");
        var getYtItemIdMethod = PatchContext.EnsureFieldGetter(eventBannerType, ytItemIdField, "GetYouTubePromoId");
        var getBannerItemsMethod = PatchContext.EnsureFieldGetter(eventBannerType, bannerItemsField, "GetBannerPromoItems");
        MethodDefinition? getBrWinnerMethod = battleRoyaleType != null && brWinnerItemField != null
            ? PatchContext.EnsureFieldGetter(battleRoyaleType, brWinnerItemField, "GetWinnerPromoItem")
            : null;

        var grantedFlagField = PatchContext.EnsureStaticField(promoCheckerType, "_autoPromosGranted", module.TypeSystem.Boolean);

        // Helper 1: TryQueuePromoId(int id, List<int> seen, ref float delay)
        var tryQueueId = promoCheckerType.Methods.FirstOrDefault(m => m.Name == "TryQueuePromoId");
        if (tryQueueId == null)
        {
            tryQueueId = new MethodDefinition(
                "TryQueuePromoId",
                MethodAttributes.Public | MethodAttributes.Static | MethodAttributes.HideBySig,
                module.TypeSystem.Void);
            tryQueueId.Parameters.Add(new ParameterDefinition("id", ParameterAttributes.None, module.TypeSystem.Int32));
            tryQueueId.Parameters.Add(new ParameterDefinition("seen", ParameterAttributes.None, listIntType));
            tryQueueId.Parameters.Add(new ParameterDefinition("delay", ParameterAttributes.None, new ByReferenceType(module.TypeSystem.Single)));
            tryQueueId.Body.InitLocals = true;
            var vRt = new VariableDefinition(steamItemRuntimeType);
            tryQueueId.Body.Variables.Add(vRt);

            var il = tryQueueId.Body.GetILProcessor();
            var retLbl = il.Create(OpCodes.Ret);

            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldc_I4_0);
            il.Emit(OpCodes.Ble, retLbl);

            il.Emit(OpCodes.Ldarg_1);
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Callvirt, listIntContainsRef);
            il.Emit(OpCodes.Brtrue, retLbl);

            il.Emit(OpCodes.Ldarg_1);
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Callvirt, listIntAddRef);

            il.Emit(OpCodes.Ldsfld, idRefInstField);
            il.Emit(OpCodes.Brfalse, retLbl);

            il.Emit(OpCodes.Ldsfld, idRefInstField);
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldloca, vRt);
            il.Emit(OpCodes.Callvirt, tryGetItemMethod);
            il.Emit(OpCodes.Brfalse, retLbl);

            il.Emit(OpCodes.Ldloc, vRt);
            il.Emit(OpCodes.Brfalse, retLbl);

            il.Emit(OpCodes.Ldloc, vRt);
            il.Emit(OpCodes.Ldflda, runtimeDataField);
            il.Emit(OpCodes.Call, getTotalQuantityRef);
            il.Emit(OpCodes.Ldc_I4_0);
            il.Emit(OpCodes.Conv_I8);
            il.Emit(OpCodes.Bgt, retLbl);

            il.Emit(OpCodes.Ldsfld, promoInstanceField);
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldarg_2);
            il.Emit(OpCodes.Ldind_R4);
            il.Emit(OpCodes.Callvirt, grantPromoItemMethod);

            il.Emit(OpCodes.Ldarg_2);
            il.Emit(OpCodes.Ldarg_2);
            il.Emit(OpCodes.Ldind_R4);
            il.Emit(OpCodes.Ldc_R4, 2.0f);
            il.Emit(OpCodes.Add);
            il.Emit(OpCodes.Stind_R4);

            il.Append(retLbl);
            tryQueueId.Body.OptimizeMacros();
            promoCheckerType.Methods.Add(tryQueueId);
        }

        // Helper 2: TryQueuePromoList(List<SteamItemBase> list, List<int> seen, ref float delay)
        var tryQueueList = promoCheckerType.Methods.FirstOrDefault(m => m.Name == "TryQueuePromoList");
        if (tryQueueList == null)
        {
            tryQueueList = new MethodDefinition(
                "TryQueuePromoList",
                MethodAttributes.Public | MethodAttributes.Static | MethodAttributes.HideBySig,
                module.TypeSystem.Void);
            tryQueueList.Parameters.Add(new ParameterDefinition("list", ParameterAttributes.None, listItemBaseType));
            tryQueueList.Parameters.Add(new ParameterDefinition("seen", ParameterAttributes.None, listIntType));
            tryQueueList.Parameters.Add(new ParameterDefinition("delay", ParameterAttributes.None, new ByReferenceType(module.TypeSystem.Single)));
            tryQueueList.Body.InitLocals = true;
            var vIdx = new VariableDefinition(module.TypeSystem.Int32);
            var vCnt = new VariableDefinition(module.TypeSystem.Int32);
            var vItem = new VariableDefinition(steamItemBaseType);
            tryQueueList.Body.Variables.Add(vIdx);
            tryQueueList.Body.Variables.Add(vCnt);
            tryQueueList.Body.Variables.Add(vItem);

            var il = tryQueueList.Body.GetILProcessor();
            var retLbl = il.Create(OpCodes.Ret);
            var loopBody = il.Create(OpCodes.Ldarg_0);
            var loopNext = il.Create(OpCodes.Ldloc, vIdx);
            var loopCond = il.Create(OpCodes.Ldloc, vIdx);

            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Brfalse, retLbl);

            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Callvirt, listItemBaseCountRef);
            il.Emit(OpCodes.Stloc, vCnt);

            il.Emit(OpCodes.Ldc_I4_0);
            il.Emit(OpCodes.Stloc, vIdx);
            il.Emit(OpCodes.Br, loopCond);

            il.Append(loopBody);
            il.Emit(OpCodes.Ldloc, vIdx);
            il.Emit(OpCodes.Callvirt, listItemBaseGetRef);
            il.Emit(OpCodes.Stloc, vItem);

            il.Emit(OpCodes.Ldloc, vItem);
            il.Emit(OpCodes.Call, ctx.OpImplicitRef);
            il.Emit(OpCodes.Brfalse, loopNext);

            il.Emit(OpCodes.Ldloc, vItem);
            il.Emit(OpCodes.Ldfld, baseIdField);
            il.Emit(OpCodes.Ldarg_1);
            il.Emit(OpCodes.Ldarg_2);
            il.Emit(OpCodes.Call, tryQueueId);

            il.Append(loopNext);
            il.Emit(OpCodes.Ldc_I4_1);
            il.Emit(OpCodes.Add);
            il.Emit(OpCodes.Stloc, vIdx);

            il.Append(loopCond);
            il.Emit(OpCodes.Ldloc, vCnt);
            il.Emit(OpCodes.Blt, loopBody);

            il.Append(retLbl);
            tryQueueList.Body.OptimizeMacros();
            promoCheckerType.Methods.Add(tryQueueList);
        }

        // Main: TryAutoGrantPromos()
        var mainPromo = promoCheckerType.Methods.FirstOrDefault(m => m.Name == "TryAutoGrantPromos");
        if (mainPromo == null)
        {
            mainPromo = new MethodDefinition(
                "TryAutoGrantPromos",
                MethodAttributes.Public | MethodAttributes.Static | MethodAttributes.HideBySig,
                module.TypeSystem.Void);
            mainPromo.Body.InitLocals = true;

            var vSeen = new VariableDefinition(listIntType);
            var vDelay = new VariableDefinition(module.TypeSystem.Single);
            var vItemData = new VariableDefinition(itemDataRef);
            var vObjs = new VariableDefinition(uObjectArrayRef);
            var vI = new VariableDefinition(module.TypeSystem.Int32);
            var vGpi = new VariableDefinition(grantPromoCompType);
            var vBanner = new VariableDefinition(eventBannerType);
            var vRefObj = new VariableDefinition(lobbyRefType);
            var vCodes = new VariableDefinition(listLobbyCodeType);
            var vJ = new VariableDefinition(module.TypeSystem.Int32);
            var vCode = new VariableDefinition(lobbyCodeType);
            VariableDefinition? vBr = battleRoyaleType != null && getBrWinnerMethod != null
                ? new VariableDefinition(battleRoyaleType)
                : null;

            mainPromo.Body.Variables.Add(vSeen);
            mainPromo.Body.Variables.Add(vDelay);
            mainPromo.Body.Variables.Add(vItemData);
            mainPromo.Body.Variables.Add(vObjs);
            mainPromo.Body.Variables.Add(vI);
            mainPromo.Body.Variables.Add(vGpi);
            mainPromo.Body.Variables.Add(vBanner);
            mainPromo.Body.Variables.Add(vRefObj);
            mainPromo.Body.Variables.Add(vCodes);
            mainPromo.Body.Variables.Add(vJ);
            mainPromo.Body.Variables.Add(vCode);
            if (vBr != null) mainPromo.Body.Variables.Add(vBr);

            var il = mainPromo.Body.GetILProcessor();
            var endRet = il.Create(OpCodes.Ret);

            il.Emit(OpCodes.Ldsfld, grantedFlagField);
            il.Emit(OpCodes.Brtrue, endRet);

            il.Emit(OpCodes.Ldsfld, catInvInstanceField);
            il.Emit(OpCodes.Call, ctx.OpImplicitRef);
            il.Emit(OpCodes.Brfalse, endRet);

            il.Emit(OpCodes.Ldsfld, catInvInstanceField);
            il.Emit(OpCodes.Ldfld, catInvInitField);
            il.Emit(OpCodes.Brfalse, endRet);

            il.Emit(OpCodes.Ldsfld, promoInstanceField);
            il.Emit(OpCodes.Call, ctx.OpImplicitRef);
            il.Emit(OpCodes.Brfalse, endRet);

            il.Emit(OpCodes.Ldsfld, promoInstanceField);
            il.Emit(OpCodes.Callvirt, ctx.IsActiveAndEnabledRef);
            il.Emit(OpCodes.Brfalse, endRet);

            il.Emit(OpCodes.Ldsfld, idRefInstField);
            il.Emit(OpCodes.Brfalse, endRet);

            il.Emit(OpCodes.Ldc_I4_1);
            il.Emit(OpCodes.Stsfld, grantedFlagField);

            var tryStart = il.Create(OpCodes.Newobj, listIntCtorRef);
            il.Append(tryStart);
            il.Emit(OpCodes.Stloc, vSeen);
            il.Emit(OpCodes.Ldc_R4, 2.0f);
            il.Emit(OpCodes.Stloc, vDelay);

            // 1. Статические промо-предметы SteamTools.Game.Inventory (Headphones, Follower)
            void EmitStaticItemDataGrant(FieldDefinition? staticField)
            {
                if (staticField == null) return;
                il.Emit(OpCodes.Ldsfld, staticField);
                il.Emit(OpCodes.Stloc, vItemData);
                il.Emit(OpCodes.Ldloca, vItemData);
                il.Emit(OpCodes.Ldfld, itemDataIdFieldRef);
                il.Emit(OpCodes.Ldloc, vSeen);
                il.Emit(OpCodes.Ldloca, vDelay);
                il.Emit(OpCodes.Call, tryQueueId);
            }

            EmitStaticItemDataGrant(headphonesField);
            EmitStaticItemDataGrant(followerField);

            // Универсальный обход Unity-компонентов с полем SteamItemBase через безопасный геттер
            void EmitSingleItemComponentScan(TypeDefinition compType, VariableDefinition vComp, MethodDefinition getterMethod, Instruction nextSectionFirst)
            {
                var bodyLbl = il.Create(OpCodes.Ldloc, vObjs);
                var nextLbl = il.Create(OpCodes.Ldloc, vI);
                var condLbl = il.Create(OpCodes.Ldloc, vI);

                il.Emit(OpCodes.Ldtoken, compType);
                il.Emit(OpCodes.Call, getTypeFromHandleRef);
                il.Emit(OpCodes.Call, findObjectsAllRef);
                il.Emit(OpCodes.Stloc, vObjs);
                il.Emit(OpCodes.Ldloc, vObjs);
                il.Emit(OpCodes.Brfalse, nextSectionFirst);
                il.Emit(OpCodes.Ldc_I4_0);
                il.Emit(OpCodes.Stloc, vI);
                il.Emit(OpCodes.Br, condLbl);

                il.Append(bodyLbl);
                il.Emit(OpCodes.Ldloc, vI);
                il.Emit(OpCodes.Ldelem_Ref);
                il.Emit(OpCodes.Isinst, compType);
                il.Emit(OpCodes.Stloc, vComp);
                il.Emit(OpCodes.Ldloc, vComp);
                il.Emit(OpCodes.Call, ctx.OpImplicitRef);
                il.Emit(OpCodes.Brfalse, nextLbl);

                il.Emit(OpCodes.Ldloc, vComp);
                il.Emit(OpCodes.Callvirt, getterMethod);
                il.Emit(OpCodes.Call, ctx.OpImplicitRef);
                il.Emit(OpCodes.Brfalse, nextLbl);

                il.Emit(OpCodes.Ldloc, vComp);
                il.Emit(OpCodes.Callvirt, getterMethod);
                il.Emit(OpCodes.Ldfld, baseIdField);
                il.Emit(OpCodes.Ldloc, vSeen);
                il.Emit(OpCodes.Ldloca, vDelay);
                il.Emit(OpCodes.Call, tryQueueId);

                il.Append(nextLbl);
                il.Emit(OpCodes.Ldc_I4_1);
                il.Emit(OpCodes.Add);
                il.Emit(OpCodes.Stloc, vI);

                il.Append(condLbl);
                il.Emit(OpCodes.Ldloc, vObjs);
                il.Emit(OpCodes.Ldlen);
                il.Emit(OpCodes.Conv_I4);
                il.Emit(OpCodes.Blt, bodyLbl);
            }

            // 2. Все компоненты Steam.GrantPromoItem
            var sectionBannerStart = il.Create(OpCodes.Ldtoken, eventBannerType);
            EmitSingleItemComponentScan(grantPromoCompType, vGpi, getItemToGrantMethod, sectionBannerStart);

            // 3. Все баннеры BongoCat.EventBanner (_youTubeItemId и _itemsToGrant)
            var sectionLobbyStart = il.Create(OpCodes.Ldtoken, lobbyRefType);
            var banBody = il.Create(OpCodes.Ldloc, vObjs);
            var banNext = il.Create(OpCodes.Ldloc, vI);
            var banCond = il.Create(OpCodes.Ldloc, vI);

            il.Append(sectionBannerStart);
            il.Emit(OpCodes.Call, getTypeFromHandleRef);
            il.Emit(OpCodes.Call, findObjectsAllRef);
            il.Emit(OpCodes.Stloc, vObjs);
            il.Emit(OpCodes.Ldloc, vObjs);
            il.Emit(OpCodes.Brfalse, sectionLobbyStart);
            il.Emit(OpCodes.Ldc_I4_0);
            il.Emit(OpCodes.Stloc, vI);
            il.Emit(OpCodes.Br, banCond);

            il.Append(banBody);
            il.Emit(OpCodes.Ldloc, vI);
            il.Emit(OpCodes.Ldelem_Ref);
            il.Emit(OpCodes.Isinst, eventBannerType);
            il.Emit(OpCodes.Stloc, vBanner);
            il.Emit(OpCodes.Ldloc, vBanner);
            il.Emit(OpCodes.Call, ctx.OpImplicitRef);
            il.Emit(OpCodes.Brfalse, banNext);

            il.Emit(OpCodes.Ldloc, vBanner);
            il.Emit(OpCodes.Callvirt, getYtItemIdMethod);
            il.Emit(OpCodes.Ldloc, vSeen);
            il.Emit(OpCodes.Ldloca, vDelay);
            il.Emit(OpCodes.Call, tryQueueId);

            il.Emit(OpCodes.Ldloc, vBanner);
            il.Emit(OpCodes.Callvirt, getBannerItemsMethod);
            il.Emit(OpCodes.Ldloc, vSeen);
            il.Emit(OpCodes.Ldloca, vDelay);
            il.Emit(OpCodes.Call, tryQueueList);

            il.Append(banNext);
            il.Emit(OpCodes.Ldc_I4_1);
            il.Emit(OpCodes.Add);
            il.Emit(OpCodes.Stloc, vI);

            il.Append(banCond);
            il.Emit(OpCodes.Ldloc, vObjs);
            il.Emit(OpCodes.Ldlen);
            il.Emit(OpCodes.Conv_I4);
            il.Emit(OpCodes.Blt, banBody);

            // 4. Все секретные коды SpecialLobbyCodeReferencer.SpecialLobbyCodes
            var leaveEnd = il.Create(OpCodes.Leave, endRet);
            var afterLobbyTarget = (battleRoyaleType != null && getBrWinnerMethod != null && vBr != null)
                ? il.Create(OpCodes.Nop)
                : leaveEnd;

            var refBody = il.Create(OpCodes.Ldloc, vObjs);
            var refNext = il.Create(OpCodes.Ldloc, vI);
            var refCond = il.Create(OpCodes.Ldloc, vI);
            var codeBody = il.Create(OpCodes.Ldloc, vCodes);
            var codeNext = il.Create(OpCodes.Ldloc, vJ);
            var codeCond = il.Create(OpCodes.Ldloc, vJ);

            il.Append(sectionLobbyStart);
            il.Emit(OpCodes.Call, getTypeFromHandleRef);
            il.Emit(OpCodes.Call, findObjectsAllRef);
            il.Emit(OpCodes.Stloc, vObjs);
            il.Emit(OpCodes.Ldloc, vObjs);
            il.Emit(OpCodes.Brfalse, afterLobbyTarget);
            il.Emit(OpCodes.Ldc_I4_0);
            il.Emit(OpCodes.Stloc, vI);
            il.Emit(OpCodes.Br, refCond);

            il.Append(refBody);
            il.Emit(OpCodes.Ldloc, vI);
            il.Emit(OpCodes.Ldelem_Ref);
            il.Emit(OpCodes.Isinst, lobbyRefType);
            il.Emit(OpCodes.Stloc, vRefObj);
            il.Emit(OpCodes.Ldloc, vRefObj);
            il.Emit(OpCodes.Call, ctx.OpImplicitRef);
            il.Emit(OpCodes.Brfalse, refNext);

            il.Emit(OpCodes.Ldloc, vRefObj);
            il.Emit(OpCodes.Ldfld, specialCodesField);
            il.Emit(OpCodes.Stloc, vCodes);
            il.Emit(OpCodes.Ldloc, vCodes);
            il.Emit(OpCodes.Brfalse, refNext);
            il.Emit(OpCodes.Ldc_I4_0);
            il.Emit(OpCodes.Stloc, vJ);
            il.Emit(OpCodes.Br, codeCond);

            il.Append(codeBody);
            il.Emit(OpCodes.Ldloc, vJ);
            il.Emit(OpCodes.Callvirt, listLobbyCodeGetRef);
            il.Emit(OpCodes.Stloc, vCode);
            il.Emit(OpCodes.Ldloc, vCode);
            il.Emit(OpCodes.Call, ctx.OpImplicitRef);
            il.Emit(OpCodes.Brfalse, codeNext);

            il.Emit(OpCodes.Ldloc, vCode);
            il.Emit(OpCodes.Ldfld, codeItemsField);
            il.Emit(OpCodes.Ldloc, vSeen);
            il.Emit(OpCodes.Ldloca, vDelay);
            il.Emit(OpCodes.Call, tryQueueList);

            il.Append(codeNext);
            il.Emit(OpCodes.Ldc_I4_1);
            il.Emit(OpCodes.Add);
            il.Emit(OpCodes.Stloc, vJ);

            il.Append(codeCond);
            il.Emit(OpCodes.Ldloc, vCodes);
            il.Emit(OpCodes.Callvirt, listLobbyCodeCountRef);
            il.Emit(OpCodes.Blt, codeBody);

            il.Append(refNext);
            il.Emit(OpCodes.Ldc_I4_1);
            il.Emit(OpCodes.Add);
            il.Emit(OpCodes.Stloc, vI);

            il.Append(refCond);
            il.Emit(OpCodes.Ldloc, vObjs);
            il.Emit(OpCodes.Ldlen);
            il.Emit(OpCodes.Conv_I4);
            il.Emit(OpCodes.Blt, refBody);

            // 5. Награда победителя BattleRoyale (_winnerItem)
            if (battleRoyaleType != null && getBrWinnerMethod != null && vBr != null)
            {
                il.Append(afterLobbyTarget);
                EmitSingleItemComponentScan(battleRoyaleType, vBr, getBrWinnerMethod, leaveEnd);
            }

            il.Append(leaveEnd);

            var catchStart = il.Create(OpCodes.Pop);
            il.Append(catchStart);
            il.Emit(OpCodes.Leave, endRet);
            il.Append(endRet);

            mainPromo.Body.ExceptionHandlers.Add(new ExceptionHandler(ExceptionHandlerType.Catch)
            {
                CatchType = ctx.ExceptionRef,
                TryStart = tryStart,
                TryEnd = catchStart,
                HandlerStart = catchStart,
                HandlerEnd = endRet
            });

            mainPromo.Body.OptimizeMacros();
            promoCheckerType.Methods.Add(mainPromo);
        }

        PatchContext.RegisterScheduledCall(dispatcher, mainPromo);
        log?.Invoke("  [+] PromoItemChecker.TryAutoGrantPromos -> авто-выдача всех промо-предметов, кодов и BattleRoyale в Steam");
    }
}
