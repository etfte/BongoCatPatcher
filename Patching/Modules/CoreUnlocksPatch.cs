using System;
using System.Linq;
using Mono.Cecil;
using Mono.Cecil.Cil;

namespace BongoCatPatcher;

public sealed class CoreUnlocksPatch : IPatchModule
{
    public string Name => "CoreUnlocks";

    public bool IsEnabled(PatchOptions options) => true;

    public void Apply(PatchContext ctx, Action<string>? log)
    {
        // 1. SteamItemRuntime: IsOwned -> true, IsHiddenInInventory -> false, .ctor -> IsNew = false
        var steamItemRuntime = ctx.FindType("BongoCat.SteamItemRuntime");
        if (steamItemRuntime != null)
        {
            var isOwned = steamItemRuntime.Methods.FirstOrDefault(m => m.Name == "get_IsOwned");
            if (isOwned != null)
            {
                PatchContext.PatchReturnBool(isOwned, true);
                log?.Invoke("  [+] SteamItemRuntime.IsOwned -> true (все предметы открыты)");
            }

            var isHidden = steamItemRuntime.Methods.FirstOrDefault(m => m.Name == "get_IsHiddenInInventory");
            if (isHidden != null)
            {
                PatchContext.PatchReturnBool(isHidden, false);
                log?.Invoke("  [+] SteamItemRuntime.IsHiddenInInventory -> false (ничего не скрыто)");
            }

            var ctor = steamItemRuntime.Methods.FirstOrDefault(m => m.Name == ".ctor");
            if (ctor != null)
            {
                var stfldIsNew = ctor.Body.Instructions.FirstOrDefault(
                    i => i.OpCode == OpCodes.Stfld && i.Operand?.ToString()?.Contains("IsNew") == true);
                if (stfldIsNew?.Previous != null)
                {
                    stfldIsNew.Previous.OpCode = OpCodes.Ldc_I4_0;
                    log?.Invoke("  [+] SteamItemRuntime.ctor -> IsNew = false (скины не помечаются новыми)");
                }
            }
        }

        // 2. ItemCollection: IsRevealed -> true
        var itemCollection = ctx.FindType("BongoCat.ItemCollection");
        var isRevealed = itemCollection?.Methods.FirstOrDefault(m => m.Name == "IsRevealed");
        if (isRevealed != null)
        {
            PatchContext.PatchReturnBool(isRevealed, true);
            log?.Invoke("  [+] ItemCollection.IsRevealed -> true (событийные скины видимы)");
        }

        // 3. CatCosmetics: EquipItem -> EQUIPPED_ITEMS_3, Validate -> validated = true
        var catCosmetics = ctx.FindType("BongoCat.CatCosmetics");
        if (catCosmetics != null)
        {
            var equipItem = catCosmetics.Methods.FirstOrDefault(m => m.Name == "EquipItem");
            if (equipItem != null)
            {
                PatchEquipItem(equipItem);
                log?.Invoke("  [+] CatCosmetics.EquipItem -> сохранение в постоянные скины (EQUIPPED_ITEMS_3)");
            }

            var validate = catCosmetics.Methods.FirstOrDefault(m => m.Name == "Validate");
            var validatedField = catCosmetics.Fields.FirstOrDefault(f => f.Name == "validated");
            if (validate != null && validatedField != null)
            {
                validate.Body.Instructions.Clear();
                validate.Body.Variables.Clear();
                validate.Body.ExceptionHandlers.Clear();
                var il = validate.Body.GetILProcessor();
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Ldc_I4_1);
                il.Emit(OpCodes.Stfld, validatedField);
                il.Emit(OpCodes.Ret);
                log?.Invoke("  [+] CatCosmetics.Validate -> защита экипировки от сброса при перезапуске");
            }
        }

        // 4. EmoteDonut: Validate -> return
        var emoteDonut = ctx.FindType("EmoteDonut");
        var emoteValidate = emoteDonut?.Methods.FirstOrDefault(m => m.Name == "Validate");
        if (emoteValidate != null)
        {
            emoteValidate.Body.Instructions.Clear();
            emoteValidate.Body.Variables.Clear();
            emoteValidate.Body.ExceptionHandlers.Clear();
            emoteValidate.Body.GetILProcessor().Emit(OpCodes.Ret);
            log?.Invoke("  [+] EmoteDonut.Validate -> защита от сброса колеса эмоций");
        }

        // 5. PawPassEntity: HasFreePass -> true, HasPremiumPass -> true
        var pawPassEntity = ctx.FindType("BongoCat.PawPass.PawPassEntity");
        if (pawPassEntity != null)
        {
            var freePass = pawPassEntity.Methods.FirstOrDefault(m => m.Name == "get_HasFreePass");
            if (freePass != null)
            {
                PatchContext.PatchReturnBool(freePass, true);
                log?.Invoke("  [+] PawPassEntity.HasFreePass -> true (бесплатный пропуск лапок)");
            }

            var premPass = pawPassEntity.Methods.FirstOrDefault(m => m.Name == "get_HasPremiumPass");
            if (premPass != null)
            {
                PatchContext.PatchReturnBool(premPass, true);
                log?.Invoke("  [+] PawPassEntity.HasPremiumPass -> true (премиальный пропуск лапок)");
            }
        }

        // 6. PremiumCalendarBanner (декабрьское обновление): визуальный доступ к панели премиум-календаря
        var premCalendarBanner = ctx.FindType("BongoCat.Calendars.PremiumCalendarBanner");
        var calIsOwned = premCalendarBanner?.Methods.FirstOrDefault(m => m.Name == "get_IsOwned" && m.Parameters.Count == 0);
        if (calIsOwned != null)
        {
            PatchContext.PatchReturnBool(calIsOwned, true);
            log?.Invoke("  [+] PremiumCalendarBanner.IsOwned -> true (доступ к панели праздничного календаря)");
        }

        // 7. InventoryItem: отключение индикатора 'NEW' (UpdateInventoryItem + Refresh / OnItemUpdated)
        var inventoryItem = ctx.FindType("BongoCat.InventoryItem");
        if (inventoryItem != null)
        {
            var updateInventoryItem = inventoryItem.Methods.FirstOrDefault(m => m.Name == "UpdateInventoryItem");
            if (updateInventoryItem != null)
            {
                PatchInventoryItemIsNew(updateInventoryItem);
                log?.Invoke("  [+] InventoryItem.UpdateInventoryItem -> индикатор 'NEW' отключён");
            }

            var refreshOrUpdated = inventoryItem.Methods.FirstOrDefault(m => m.Name == "Refresh" && m.Parameters.Count == 0)
                                ?? inventoryItem.Methods.FirstOrDefault(m => m.Name == "OnItemUpdated");
            if (refreshOrUpdated != null)
            {
                PatchOnItemUpdatedIsNew(refreshOrUpdated);
                log?.Invoke($"  [+] InventoryItem.{refreshOrUpdated.Name} -> подсветка новизны отключена");
            }
        }

        // 8. CatInventory: авто-сброс флага IsNew (исключая лямбду аналитики IsPremium в v_dec02+)
        var catInventory = ctx.FindType("BongoCat.CatInventory");
        var nestedC = catInventory?.NestedTypes.FirstOrDefault(nt => nt.Name == "<>c");
        if (nestedC != null)
        {
            var isNewResetLambdas = nestedC.Methods.Where(m =>
                m.Name.StartsWith("<HandleInventoryUpdate>") &&
                m.ReturnType.FullName == "System.Boolean" &&
                m.Body.Instructions.Any(i => i.Operand?.ToString()?.Contains("GetTotalQuantity") == true) &&
                !m.Body.Instructions.Any(i => i.Operand?.ToString()?.Contains("IsPremium") == true)).ToList();

            if (isNewResetLambdas.Count > 0)
            {
                foreach (var lambda in isNewResetLambdas)
                    PatchContext.PatchReturnBool(lambda, true);

                log?.Invoke("  [+] CatInventory.HandleInventoryUpdate -> авто-сброс IsNew для всех предметов");
            }
            else
            {
                var fallback = nestedC.Methods.FirstOrDefault(
                    m => m.Name is "<HandleInventoryUpdate>b__39_5" or "<HandleInventoryUpdate>b__29_5" or "<HandleInventoryUpdate>b__30_5");
                if (fallback != null)
                {
                    PatchContext.PatchReturnBool(fallback, true);
                    log?.Invoke("  [+] CatInventory.HandleInventoryUpdate -> авто-сброс IsNew для всех предметов");
                }
            }
        }
    }

    private static void PatchEquipItem(MethodDefinition equipItem)
    {
        var stloc1 = equipItem.Body.Instructions.FirstOrDefault(i => i.OpCode == OpCodes.Stloc_1);
        var stfldSteamItem = equipItem.Body.Instructions.FirstOrDefault(
            i => i.OpCode == OpCodes.Stfld && i.Operand?.ToString()?.Contains("steamItem") == true);

        if (stloc1 != null && stfldSteamItem != null)
        {
            var il = equipItem.Body.GetILProcessor();
            var curr = stfldSteamItem.Next;
            while (curr != null && curr != stloc1)
            {
                var next = curr.Next;
                il.Remove(curr);
                curr = next;
            }
            il.InsertBefore(stloc1, il.Create(OpCodes.Ldc_I4_0));
        }
    }

    private static void PatchInventoryItemIsNew(MethodDefinition method)
    {
        var stloc0 = method.Body.Instructions.FirstOrDefault(i => i.OpCode == OpCodes.Stloc_0);
        if (stloc0 == null) return;

        var curr = method.Body.Instructions[0];
        while (curr != null && curr != stloc0)
        {
            curr.OpCode = curr.Next == stloc0 ? OpCodes.Ldc_I4_0 : OpCodes.Nop;
            curr.Operand = null;
            curr = curr.Next;
        }
    }

    private static void PatchOnItemUpdatedIsNew(MethodDefinition method)
    {
        var isNewInst = method.Body.Instructions.FirstOrDefault(
            i => i.OpCode == OpCodes.Ldfld && i.Operand?.ToString()?.Contains("IsNew") == true);
        if (isNewInst?.Previous?.Previous == null) return;

        var start = isNewInst.Previous.Previous;
        var curr = isNewInst;
        while (curr != null && curr.OpCode != OpCodes.Stloc_0)
            curr = curr.Next;

        if (curr == null) return;

        var p = start;
        while (p != null && p != curr)
        {
            p.OpCode = p.Next == curr ? OpCodes.Ldc_I4_0 : OpCodes.Nop;
            p.Operand = null;
            p = p.Next;
        }
    }
}
