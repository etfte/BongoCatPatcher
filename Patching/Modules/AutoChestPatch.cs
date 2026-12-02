using System;
using System.Linq;
using Mono.Cecil;
using Mono.Cecil.Cil;
using Mono.Cecil.Rocks;

namespace BongoCatPatcher;

public sealed class AutoChestPatch : IPatchModule
{
    public string Name => "AutoOpenChests";

    public bool IsEnabled(PatchOptions options) => options.AutoOpenChests;

    public void Apply(PatchContext ctx, Action<string>? log)
    {
        var module = ctx.Module;
        var shopType = ctx.FindType("BongoCat.Shop");
        var shopItemType = ctx.FindType("BongoCat.ShopItem");
        var chestExchangerType = ctx.FindType("Steam.ChestExchanger");
        var settingsManagerType = ctx.FindType("BongoCat.SettingsManager");
        var openScaleType = ctx.FindType("OpenScaleAnimation");
        var prefsToggleType = ctx.FindType("BongoCat.PlayerPrefsToggle");

        if (shopType == null || shopItemType == null || chestExchangerType == null ||
            settingsManagerType == null || openScaleType == null || prefsToggleType == null)
        {
            log?.Invoke("  [-] Классы магазина сундуков не найдены в сборке, пропуск Auto-Chest.");
            return;
        }

        // A. Безопасный запуск корутины обмена сундука даже при скрытом UI (_shopVisuals inactive)
        var getSafeRunner = ctx.EnsureSafeCoroutineRunner(chestExchangerType, "GetSafeRunner");
        if (getSafeRunner != null)
        {
            var openChest = chestExchangerType.Methods.FirstOrDefault(m => m.Name == "OpenChest");
            if (openChest is { HasBody: true } && openChest.Body.Instructions.Count >= 2 &&
                openChest.Body.Instructions[0].OpCode == OpCodes.Ldarg_0 &&
                openChest.Body.Instructions[1].OpCode == OpCodes.Ldarg_0)
            {
                openChest.Body.SimplifyMacros();
                var ilOpen = openChest.Body.GetILProcessor();
                ilOpen.InsertAfter(openChest.Body.Instructions[0], ilOpen.Create(OpCodes.Call, getSafeRunner));
                openChest.Body.OptimizeMacros();
            }

            foreach (var nested in chestExchangerType.NestedTypes)
            {
                foreach (var nm in nested.Methods.Where(m => m.HasBody))
                {
                    if (nm.Body.Instructions.Any(i => i.Operand?.ToString()?.Contains("GetSafeRunner") == true))
                        continue;

                    bool hasStartCoro = nm.Body.Instructions.Any(i =>
                        (i.OpCode == OpCodes.Call || i.OpCode == OpCodes.Callvirt) &&
                        i.Operand?.ToString()?.Contains("StartCoroutine") == true);
                    if (!hasStartCoro) continue;

                    var firstThisFld = nm.Body.Instructions.FirstOrDefault(i =>
                        i.OpCode == OpCodes.Ldfld &&
                        i.Operand is FieldReference fr &&
                        fr.FieldType.FullName == "Steam.ChestExchanger" &&
                        i.Next?.OpCode == OpCodes.Ldarg_0);
                    if (firstThisFld != null)
                    {
                        nm.Body.SimplifyMacros();
                        var ilRetry = nm.Body.GetILProcessor();
                        ilRetry.InsertAfter(firstThisFld, ilRetry.Create(OpCodes.Call, getSafeRunner));
                        nm.Body.OptimizeMacros();
                    }
                }
            }
        }

        // B. Защита Vfx.PricePaid.Animate(int) при авто-скрытии счётчика
        var pricePaidType = ctx.FindType("Vfx.PricePaid");
        var animateInt = pricePaidType?.Methods.FirstOrDefault(m => m.Name == "Animate" && m.Parameters.Count == 1);
        if (animateInt is { HasBody: true } &&
            !animateInt.Body.Instructions.Any(i => i.Operand?.ToString()?.Contains("get_isActiveAndEnabled") == true))
        {
            animateInt.Body.SimplifyMacros();
            var ilAnim = animateInt.Body.GetILProcessor();
            var firstInst = animateInt.Body.Instructions[0];
            ilAnim.InsertBefore(firstInst, ilAnim.Create(OpCodes.Ldarg_0));
            ilAnim.InsertBefore(firstInst, ilAnim.Create(OpCodes.Callvirt, ctx.IsActiveAndEnabledRef));
            ilAnim.InsertBefore(firstInst, ilAnim.Create(OpCodes.Brtrue, firstInst));
            ilAnim.InsertBefore(firstInst, ilAnim.Create(OpCodes.Ret));
            animateInt.Body.OptimizeMacros();
        }

        // C. Защита визуалов при полностью выключенной иконке сундука в настройках (ShowCosmeticChest / ShowEmoteChest == false)
        var showChestSettingMethod = shopType.Methods.FirstOrDefault(m => m.Name == "get_ShowChestSetting" && m.Parameters.Count == 0);
        var toggleGetValueMethod = prefsToggleType.Methods.FirstOrDefault(m => m.Name == "get_Value" && m.Parameters.Count == 0);
        var shopVisualsField = shopType.Fields.FirstOrDefault(f => f.Name == "_shopVisuals");
        var isShownMethod = openScaleType.Methods.FirstOrDefault(m => m.Name == "get_IsShown" && m.Parameters.Count == 0);

        if (showChestSettingMethod != null && toggleGetValueMethod != null)
        {
            PatchContext.EnsurePublic(prefsToggleType);
            PatchContext.EnsurePublic(toggleGetValueMethod);
            PatchContext.EnsurePublic(showChestSettingMethod);

            // Не даём OnChestReady насильно показывать _shopVisuals.Show(), если пользователь скрыл иконку сундука в настройках
            var onChestReady = shopType.Methods.FirstOrDefault(m => m.Name == "OnChestReady" && m.Parameters.Count == 0);
            if (onChestReady is { HasBody: true } &&
                !onChestReady.Body.Instructions.Any(i => i.Operand?.ToString()?.Contains("get_ShowChestSetting") == true))
            {
                var showCall = onChestReady.Body.Instructions.FirstOrDefault(
                    i => i.OpCode == OpCodes.Callvirt && i.Operand?.ToString()?.Contains("OpenScaleAnimation::Show") == true);
                var finalRet = onChestReady.Body.Instructions.LastOrDefault(i => i.OpCode == OpCodes.Ret);
                if (showCall?.Previous?.Previous != null && finalRet != null)
                {
                    // Перед this._shopVisuals.Show() вставляем: if (!this.ShowChestSetting.Value) return;
                    var targetLoadThis = showCall.Previous.Previous;
                    onChestReady.Body.SimplifyMacros();
                    var ilReady = onChestReady.Body.GetILProcessor();
                    ilReady.InsertBefore(targetLoadThis, ilReady.Create(OpCodes.Ldarg_0));
                    ilReady.InsertBefore(targetLoadThis, ilReady.Create(OpCodes.Call, showChestSettingMethod));
                    ilReady.InsertBefore(targetLoadThis, ilReady.Create(OpCodes.Callvirt, toggleGetValueMethod));
                    ilReady.InsertBefore(targetLoadThis, ilReady.Create(OpCodes.Brfalse, finalRet));
                    onChestReady.Body.OptimizeMacros();
                }
            }
        }

        // D. Подавление анимаций на скрытом сундуке и модального окна ошибки Steam в фоне (!Application.isFocused)
        var setSuccessVisuals = shopType.Methods.FirstOrDefault(m => m.Name == "SetSuccessVisuals");
        if (setSuccessVisuals is { HasBody: true })
        {
            if (shopVisualsField != null && isShownMethod != null &&
                !setSuccessVisuals.Body.Instructions.Any(i => i.Operand?.ToString()?.Contains("OpenScaleAnimation::get_IsShown") == true))
            {
                PatchContext.EnsurePublic(openScaleType);
                PatchContext.EnsurePublic(isShownMethod);

                // В начале if (success && AnimateChestPurchase.Value ...) пропускаем анимации, если _shopVisuals скрыт
                var firstBrFalse = setSuccessVisuals.Body.Instructions.FirstOrDefault(i => i.OpCode == OpCodes.Brfalse_S || i.OpCode == OpCodes.Brfalse);
                if (firstBrFalse?.Operand is Instruction afterAnimTarget)
                {
                    setSuccessVisuals.Body.SimplifyMacros();
                    var ilVis = setSuccessVisuals.Body.GetILProcessor();
                    var afterFirstCheck = firstBrFalse.Next!;
                    ilVis.InsertBefore(afterFirstCheck, ilVis.Create(OpCodes.Ldarg_0));
                    ilVis.InsertBefore(afterFirstCheck, ilVis.Create(OpCodes.Ldfld, shopVisualsField));
                    ilVis.InsertBefore(afterFirstCheck, ilVis.Create(OpCodes.Callvirt, isShownMethod));
                    ilVis.InsertBefore(afterFirstCheck, ilVis.Create(OpCodes.Brfalse, afterAnimTarget));
                    setSuccessVisuals.Body.OptimizeMacros();
                }
            }

            if (!setSuccessVisuals.Body.Instructions.Any(i => i.Operand?.ToString()?.Contains("get_isFocused") == true))
            {
                var errHandlerLoad = setSuccessVisuals.Body.Instructions.FirstOrDefault(i =>
                    i.OpCode == OpCodes.Ldsfld && i.Operand?.ToString()?.Contains("ErrorMessageHandler::Instance") == true);
                var finalRet = setSuccessVisuals.Body.Instructions.LastOrDefault(i => i.OpCode == OpCodes.Ret);
                if (errHandlerLoad != null && finalRet != null)
                {
                    setSuccessVisuals.Body.SimplifyMacros();
                    var ilVis = setSuccessVisuals.Body.GetILProcessor();
                    ilVis.InsertBefore(errHandlerLoad, ilVis.Create(OpCodes.Call, ctx.IsFocusedRef));
                    ilVis.InsertBefore(errHandlerLoad, ilVis.Create(OpCodes.Brfalse, finalRet));
                    setSuccessVisuals.Body.OptimizeMacros();
                }
            }
        }

        // E. Инъекция метода Shop.TryAutoOpenChest() с поддержкой скрытой иконки (CanGetChest) и выбора магазинов (Both 50/50, Cosmetics, Emotes)
        var settingsInstanceField = settingsManagerType.Fields.FirstOrDefault(f => f.Name == "Instance" && f.IsStatic);
        var normalShopField = shopType.Fields.FirstOrDefault(f => f.Name == "NormalShop" && f.IsStatic);
        var emoteShopField = shopType.Fields.FirstOrDefault(f => f.Name == "EmoteShop" && f.IsStatic);
        var isEmoteShopField = shopType.Fields.FirstOrDefault(f => f.Name == "_isEmoteShop");
        var openingChestField = shopType.Fields.FirstOrDefault(f => f.Name == "_openingChest");
        var isExchangingField = chestExchangerType.Fields.FirstOrDefault(f => f.Name == "IsExchanging" && f.IsStatic);
        var shopItemField = shopType.Fields.FirstOrDefault(f => f.Name == "_shopItem");
        var waitingForServerField = shopItemType.Fields.FirstOrDefault(f => f.Name == "_waitingForServer");
        var canGetChestMethod = shopType.Methods.FirstOrDefault(m => m.Name == "get_CanGetChest" && m.Parameters.Count == 0);
        var buyMethod = shopItemType.Methods.FirstOrDefault(m => m.Name == "Buy" && m.Parameters.Count == 0);

        if (settingsInstanceField == null || normalShopField == null || emoteShopField == null ||
            isEmoteShopField == null || openingChestField == null || isExchangingField == null ||
            shopItemField == null || waitingForServerField == null || canGetChestMethod == null || buyMethod == null)
        {
            log?.Invoke("  [-] Не удалось найти все поля Shop/ShopItem для Auto-Chest.");
            return;
        }

        PatchContext.EnsurePublic(settingsInstanceField);
        PatchContext.EnsurePublic(normalShopField);
        PatchContext.EnsurePublic(emoteShopField);
        PatchContext.EnsurePublic(isExchangingField);
        PatchContext.EnsurePublic(canGetChestMethod);
        PatchContext.EnsurePublic(buyMethod);
        PatchContext.EnsurePublic(shopType);
        var getWaitingForServerMethod = PatchContext.EnsureFieldGetter(shopItemType, waitingForServerField, "GetWaitingForServer");
        var preferEmoteNextField = PatchContext.EnsureStaticField(shopType, "_preferEmoteNext", module.TypeSystem.Boolean);

        // Метод конфигурации режима авто-сундуков: 0 = BothAlternating (50/50), 1 = CosmeticsOnly, 2 = EmotesOnly
        var getModeMethod = shopType.Methods.FirstOrDefault(m => m.Name == "GetAutoChestMode");
        if (getModeMethod == null)
        {
            getModeMethod = new MethodDefinition(
                "GetAutoChestMode",
                MethodAttributes.Public | MethodAttributes.Static | MethodAttributes.HideBySig,
                module.TypeSystem.Int32);
            shopType.Methods.Add(getModeMethod);
        }
        getModeMethod.Body.Instructions.Clear();
        var ilMode = getModeMethod.Body.GetILProcessor();
        ilMode.Emit(ctx.Options.ChestMode switch
        {
            AutoChestMode.CosmeticsOnly => OpCodes.Ldc_I4_1,
            AutoChestMode.EmotesOnly => OpCodes.Ldc_I4_2,
            _ => OpCodes.Ldc_I4_0
        });
        ilMode.Emit(OpCodes.Ret);

        var tryAutoMethod = shopType.Methods.FirstOrDefault(m => m.Name == "TryAutoOpenChest");
        if (tryAutoMethod == null)
        {
            tryAutoMethod = new MethodDefinition(
                "TryAutoOpenChest",
                MethodAttributes.Public | MethodAttributes.HideBySig,
                module.TypeSystem.Void);
            tryAutoMethod.Body.InitLocals = true;

            var vMode = new VariableDefinition(module.TypeSystem.Int32);
            var vOther = new VariableDefinition(shopType);
            tryAutoMethod.Body.Variables.Add(vMode);
            tryAutoMethod.Body.Variables.Add(vOther);

            var il = tryAutoMethod.Body.GetILProcessor();
            var retInst = il.Create(OpCodes.Ret);
            var checkMode2 = il.Create(OpCodes.Ldloc, vMode);
            var checkBoth = il.Create(OpCodes.Ldarg_0);
            var loadNormal = il.Create(OpCodes.Ldsfld, normalShopField);
            var storeOther = il.Create(OpCodes.Stloc, vOther);
            var doBuy = il.Create(OpCodes.Ldarg_0);

            il.Emit(OpCodes.Ldsfld, settingsInstanceField);
            il.Emit(OpCodes.Call, ctx.OpImplicitRef);
            il.Emit(OpCodes.Brfalse, retInst);

            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldfld, openingChestField);
            il.Emit(OpCodes.Brtrue, retInst);

            il.Emit(OpCodes.Ldsfld, isExchangingField);
            il.Emit(OpCodes.Brtrue, retInst);

            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldfld, shopItemField);
            il.Emit(OpCodes.Call, ctx.OpImplicitRef);
            il.Emit(OpCodes.Brfalse, retInst);

            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldfld, shopItemField);
            il.Emit(OpCodes.Callvirt, getWaitingForServerMethod);
            il.Emit(OpCodes.Brtrue, retInst);

            // Используем CanGetChest вместо CanGetShownChest — фарм работает 24/7 даже при скрытой иконке сундука!
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Call, canGetChestMethod);
            il.Emit(OpCodes.Brfalse, retInst);

            il.Emit(OpCodes.Call, getModeMethod);
            il.Emit(OpCodes.Stloc, vMode);

            // Mode 1: CosmeticsOnly (!this._isEmoteShop)
            il.Emit(OpCodes.Ldloc, vMode);
            il.Emit(OpCodes.Ldc_I4_1);
            il.Emit(OpCodes.Bne_Un, checkMode2);
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldfld, isEmoteShopField);
            il.Emit(OpCodes.Brtrue, retInst);
            il.Emit(OpCodes.Br, doBuy);

            // Mode 2: EmotesOnly (this._isEmoteShop)
            il.Append(checkMode2);
            il.Emit(OpCodes.Ldc_I4_2);
            il.Emit(OpCodes.Bne_Un, checkBoth);
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldfld, isEmoteShopField);
            il.Emit(OpCodes.Brfalse, retInst);
            il.Emit(OpCodes.Br, doBuy);

            // Mode 0: BothAlternating — честное чередование 50/50, когда оба сундука готовы одновременно
            il.Append(checkBoth);
            il.Emit(OpCodes.Ldfld, isEmoteShopField);
            il.Emit(OpCodes.Brtrue, loadNormal);
            il.Emit(OpCodes.Ldsfld, emoteShopField);
            il.Emit(OpCodes.Br, storeOther);
            il.Append(loadNormal);
            il.Append(storeOther);

            il.Emit(OpCodes.Ldloc, vOther);
            il.Emit(OpCodes.Call, ctx.OpImplicitRef);
            il.Emit(OpCodes.Brfalse, doBuy);

            il.Emit(OpCodes.Ldloc, vOther);
            il.Emit(OpCodes.Callvirt, canGetChestMethod);
            il.Emit(OpCodes.Brfalse, doBuy);

            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldfld, isEmoteShopField);
            il.Emit(OpCodes.Ldsfld, preferEmoteNextField);
            il.Emit(OpCodes.Bne_Un, retInst);

            // Переключаем очередь на противоположный магазин и совершаем покупку
            il.Append(doBuy);
            il.Emit(OpCodes.Ldfld, isEmoteShopField);
            il.Emit(OpCodes.Ldc_I4_0);
            il.Emit(OpCodes.Ceq);
            il.Emit(OpCodes.Stsfld, preferEmoteNextField);

            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldfld, shopItemField);
            il.Emit(OpCodes.Callvirt, buyMethod);

            il.Append(retInst);
            tryAutoMethod.Body.OptimizeMacros();
            shopType.Methods.Add(tryAutoMethod);
        }

        var timerStateMachine = shopType.NestedTypes.FirstOrDefault(nt => nt.Name.StartsWith("<TimerUpdate>d__"));
        var moveNext = timerStateMachine?.Methods.FirstOrDefault(m => m.Name == "MoveNext");
        var stateThisField = timerStateMachine?.Fields.FirstOrDefault(f => f.Name == "<>4__this");
        if (moveNext is { HasBody: true } && stateThisField != null &&
            !moveNext.Body.Instructions.Any(i => i.Operand?.ToString()?.Contains("TryAutoOpenChest") == true))
        {
            var yieldTrueLoad = moveNext.Body.Instructions.LastOrDefault(i =>
                i.OpCode == OpCodes.Ldc_I4_1 && i.Next?.OpCode == OpCodes.Ret);
            if (yieldTrueLoad != null)
            {
                moveNext.Body.SimplifyMacros();
                var ilTimer = moveNext.Body.GetILProcessor();
                ilTimer.InsertBefore(yieldTrueLoad, ilTimer.Create(OpCodes.Ldarg_0));
                ilTimer.InsertBefore(yieldTrueLoad, ilTimer.Create(OpCodes.Ldfld, stateThisField));
                ilTimer.InsertBefore(yieldTrueLoad, ilTimer.Create(OpCodes.Callvirt, tryAutoMethod));
                moveNext.Body.OptimizeMacros();
            }
        }

        var checkAffordable = shopItemType.Methods.FirstOrDefault(m => m.Name == "CheckAffordable");
        var itemShopField = shopItemType.Fields.FirstOrDefault(f => f.Name == "_shop");
        if (checkAffordable is { HasBody: true } && itemShopField != null &&
            !checkAffordable.Body.Instructions.Any(i => i.Operand?.ToString()?.Contains("TryAutoOpenChest") == true))
        {
            var lastRet = checkAffordable.Body.Instructions.LastOrDefault(i => i.OpCode == OpCodes.Ret);
            if (lastRet != null)
            {
                checkAffordable.Body.SimplifyMacros();
                var ilAff = checkAffordable.Body.GetILProcessor();
                ilAff.InsertBefore(lastRet, ilAff.Create(OpCodes.Ldarg_0));
                ilAff.InsertBefore(lastRet, ilAff.Create(OpCodes.Ldfld, itemShopField));
                ilAff.InsertBefore(lastRet, ilAff.Create(OpCodes.Callvirt, tryAutoMethod));
                checkAffordable.Body.OptimizeMacros();
            }
        }

        log?.Invoke($"  [+] Shop.TryAutoOpenChest -> авто-открытие сундуков 24/7 даже при скрытой иконке ({ctx.Options.ChestMode.ToDisplayName()})");
    }
}
