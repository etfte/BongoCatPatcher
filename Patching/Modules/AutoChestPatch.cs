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

        if (shopType == null || shopItemType == null || chestExchangerType == null || settingsManagerType == null)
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

        // C. Подавление модального окна ошибки Steam в фоне (!Application.isFocused)
        var setSuccessVisuals = shopType.Methods.FirstOrDefault(m => m.Name == "SetSuccessVisuals");
        if (setSuccessVisuals is { HasBody: true } &&
            !setSuccessVisuals.Body.Instructions.Any(i => i.Operand?.ToString()?.Contains("get_isFocused") == true))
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

        // D. Инъекция метода Shop.TryAutoOpenChest()
        var settingsInstanceField = settingsManagerType.Fields.FirstOrDefault(f => f.Name == "Instance" && f.IsStatic);
        var openingChestField = shopType.Fields.FirstOrDefault(f => f.Name == "_openingChest");
        var isExchangingField = chestExchangerType.Fields.FirstOrDefault(f => f.Name == "IsExchanging" && f.IsStatic);
        var shopItemField = shopType.Fields.FirstOrDefault(f => f.Name == "_shopItem");
        var waitingForServerField = shopItemType.Fields.FirstOrDefault(f => f.Name == "_waitingForServer");
        var canGetShownChestMethod = shopType.Methods.FirstOrDefault(m => m.Name == "get_CanGetShownChest");
        var buyMethod = shopItemType.Methods.FirstOrDefault(m => m.Name == "Buy" && m.Parameters.Count == 0);

        if (settingsInstanceField == null || openingChestField == null || isExchangingField == null ||
            shopItemField == null || waitingForServerField == null || canGetShownChestMethod == null || buyMethod == null)
        {
            log?.Invoke("  [-] Не удалось найти все поля Shop/ShopItem для Auto-Chest.");
            return;
        }

        PatchContext.EnsurePublic(settingsInstanceField);
        PatchContext.EnsurePublic(isExchangingField);
        PatchContext.EnsurePublic(canGetShownChestMethod);
        PatchContext.EnsurePublic(buyMethod);
        PatchContext.EnsurePublic(shopType);
        var getWaitingForServerMethod = PatchContext.EnsureFieldGetter(shopItemType, waitingForServerField, "GetWaitingForServer");

        var tryAutoMethod = shopType.Methods.FirstOrDefault(m => m.Name == "TryAutoOpenChest");
        if (tryAutoMethod == null)
        {
            tryAutoMethod = new MethodDefinition(
                "TryAutoOpenChest",
                MethodAttributes.Public | MethodAttributes.HideBySig,
                module.TypeSystem.Void);

            var il = tryAutoMethod.Body.GetILProcessor();
            var retInst = il.Create(OpCodes.Ret);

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

            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Call, canGetShownChestMethod);
            il.Emit(OpCodes.Brfalse, retInst);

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

        log?.Invoke("  [+] Shop.TryAutoOpenChest -> авто-открытие таймерных сундуков в фоне 24/7 активно");
    }
}
