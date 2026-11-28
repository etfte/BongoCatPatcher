using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using Microsoft.Win32;
using Mono.Cecil;
using Mono.Cecil.Cil;
using Mono.Cecil.Rocks;

namespace BongoCatPatcher;

public record PatchOptions(
    bool AutoOpenChests = true,
    bool AutoGrantPromos = true,
    bool AutoExchangeDuplicates = true,
    bool AutoClaimPawPass = true,
    bool MarketIntegration = true);

public record PatchStatus(
    bool IsPatched,
    bool AutoOpenChests,
    bool AutoGrantPromos,
    bool AutoExchangeDuplicates,
    bool AutoClaimPawPass,
    bool MarketIntegration = false)
{
    public int EnabledAutomationsCount =>
        (AutoOpenChests ? 1 : 0) +
        (AutoGrantPromos ? 1 : 0) +
        (AutoExchangeDuplicates ? 1 : 0) +
        (AutoClaimPawPass ? 1 : 0) +
        (MarketIntegration ? 1 : 0);
}

public static class PatcherCore
{
    public static string? ResolveGameExePath(string? customPath = null, Action<string>? log = null)
    {
        if (!string.IsNullOrWhiteSpace(customPath))
        {
            string clean = customPath.Trim('\"', '\'');
            if (File.Exists(clean) && Path.GetFileName(clean).Equals("BongoCat.exe", StringComparison.OrdinalIgnoreCase))
                return clean;
            if (File.Exists(clean) && Path.GetFileName(clean).Equals("Assembly-CSharp.dll", StringComparison.OrdinalIgnoreCase))
            {
                string exeCandidate = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(clean)!, "..", "..", "BongoCat.exe"));
                if (File.Exists(exeCandidate)) return exeCandidate;
            }
            if (Directory.Exists(clean))
            {
                string inRoot = Path.Combine(clean, "BongoCat.exe");
                if (File.Exists(inRoot)) return inRoot;
                string inSub = Path.Combine(clean, "BongoCat", "BongoCat.exe");
                if (File.Exists(inSub)) return inSub;
            }
        }

        var candidates = GetSteamLibraryFolders();
        foreach (var library in candidates)
        {
            string checkPath = Path.Combine(library, "steamapps", "common", "BongoCat", "BongoCat.exe");
            if (File.Exists(checkPath))
            {
                return checkPath;
            }
        }

        string[] defaultPaths =
        {
            @"D:\SteamLibrary\steamapps\common\BongoCat\BongoCat.exe",
            @"C:\Program Files (x86)\Steam\steamapps\common\BongoCat\BongoCat.exe",
            @"C:\SteamLibrary\steamapps\common\BongoCat\BongoCat.exe",
            @"E:\SteamLibrary\steamapps\common\BongoCat\BongoCat.exe"
        };

        foreach (var path in defaultPaths)
        {
            if (File.Exists(path))
            {
                return path;
            }
        }

        return null;
    }

    public static string? ResolveAssemblyPath(string? customPath = null, Action<string>? log = null)
    {
        if (!string.IsNullOrWhiteSpace(customPath))
        {
            string clean = customPath.Trim('\"', '\'');
            if (File.Exists(clean) && Path.GetFileName(clean).Equals("Assembly-CSharp.dll", StringComparison.OrdinalIgnoreCase))
                return clean;
            if (Directory.Exists(clean))
            {
                string inRoot = Path.Combine(clean, "Assembly-CSharp.dll");
                if (File.Exists(inRoot)) return inRoot;
                string inManaged = Path.Combine(clean, "BongoCat_Data", "Managed", "Assembly-CSharp.dll");
                if (File.Exists(inManaged)) return inManaged;
                string inDirectManaged = Path.Combine(clean, "Managed", "Assembly-CSharp.dll");
                if (File.Exists(inDirectManaged)) return inDirectManaged;
            }
        }

        log?.Invoke("[*] Поиск Bongo Cat через реестр Steam и библиотеки...");

        var candidates = GetSteamLibraryFolders();
        foreach (var library in candidates)
        {
            string checkPath = Path.Combine(library, "steamapps", "common", "BongoCat", "BongoCat_Data", "Managed", "Assembly-CSharp.dll");
            if (File.Exists(checkPath))
            {
                log?.Invoke($"[+] Игра найдена в библиотеке Steam: {library}");
                return checkPath;
            }
        }

        string[] defaultPaths =
        {
            @"D:\SteamLibrary\steamapps\common\BongoCat\BongoCat_Data\Managed\Assembly-CSharp.dll",
            @"C:\Program Files (x86)\Steam\steamapps\common\BongoCat\BongoCat_Data\Managed\Assembly-CSharp.dll",
            @"C:\SteamLibrary\steamapps\common\BongoCat\BongoCat_Data\Managed\Assembly-CSharp.dll",
            @"E:\SteamLibrary\steamapps\common\BongoCat\BongoCat_Data\Managed\Assembly-CSharp.dll"
        };

        foreach (var path in defaultPaths)
        {
            if (File.Exists(path))
            {
                log?.Invoke($"[+] Игра найдена по стандартному пути: {path}");
                return path;
            }
        }

        return null;
    }

    public static List<string> GetSteamLibraryFolders()
    {
        var folders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam");
            if (key?.GetValue("SteamPath") is string steamPath)
            {
                steamPath = steamPath.Replace('/', '\\');
                folders.Add(steamPath);

                string vdf = Path.Combine(steamPath, "steamapps", "libraryfolders.vdf");
                if (File.Exists(vdf))
                {
                    string content = File.ReadAllText(vdf);
                    var matches = Regex.Matches(content, @"""path""\s+""([^""]+)""");
                    foreach (Match m in matches)
                    {
                        if (m.Groups.Count > 1)
                        {
                            string p = m.Groups[1].Value.Replace(@"\\", @"\");
                            if (Directory.Exists(p))
                            {
                                folders.Add(p);
                            }
                        }
                    }
                }
            }
        }
        catch { }

        return folders.ToList();
    }

    public static PatchStatus GetPatchStatus(string assemblyPath)
    {
        try
        {
            if (!File.Exists(assemblyPath))
                return new PatchStatus(false, false, false, false, false);

            string managedDir = Path.GetDirectoryName(assemblyPath)!;
            using var resolver = new DefaultAssemblyResolver();
            resolver.AddSearchDirectory(managedDir);

            using var asm = AssemblyDefinition.ReadAssembly(assemblyPath, new ReaderParameters { AssemblyResolver = resolver });
            var module = asm.MainModule;

            var runtimeType = module.Types.FirstOrDefault(t => t.FullName == "BongoCat.SteamItemRuntime");
            var isOwned = runtimeType?.Methods.FirstOrDefault(m => m.Name == "get_IsOwned");
            bool isPatched = isOwned != null &&
                             isOwned.Body.Instructions.Count >= 2 &&
                             isOwned.Body.Instructions[0].OpCode == OpCodes.Ldc_I4_1 &&
                             isOwned.Body.Instructions[1].OpCode == OpCodes.Ret;

            if (!isPatched)
                return new PatchStatus(false, false, false, false, false);

            var shopType = module.Types.FirstOrDefault(t => t.FullName == "BongoCat.Shop");
            var promoType = module.Types.FirstOrDefault(t => t.FullName == "Steam.PromoItemChecker");
            var exchangeType = module.Types.FirstOrDefault(t => t.FullName == "BongoCat.ItemExchange");
            var pawPassType = module.Types.FirstOrDefault(t => t.FullName == "BongoCat.PawPass.PawPassManager");

            bool autoChest = shopType?.Methods.Any(m => m.Name == "TryAutoOpenChest") == true;
            bool autoPromo = promoType?.Methods.Any(m => m.Name == "TryAutoGrantPromos") == true;
            bool autoExchange = exchangeType?.Methods.Any(m => m.Name == "TryAutoExchangeDuplicates") == true;
            bool autoPawPass = pawPassType?.Methods.Any(m => m.Name == "TryAutoClaimPawPass") == true;
            bool marketInt = module.Types.Any(t => t.FullName == "BongoCat.BongoMarketHelper");

            return new PatchStatus(true, autoChest, autoPromo, autoExchange, autoPawPass, marketInt);
        }
        catch
        {
            return new PatchStatus(false, false, false, false, false);
        }
    }

    public static bool CheckIfPatched(string assemblyPath) => GetPatchStatus(assemblyPath).IsPatched;
    public static bool CheckAutoChestPatched(string assemblyPath) => GetPatchStatus(assemblyPath).AutoOpenChests;
    public static bool CheckAutoPromoPatched(string assemblyPath) => GetPatchStatus(assemblyPath).AutoGrantPromos;
    public static bool CheckAutoExchangePatched(string assemblyPath) => GetPatchStatus(assemblyPath).AutoExchangeDuplicates;
    public static bool CheckAutoPawPassPatched(string assemblyPath) => GetPatchStatus(assemblyPath).AutoClaimPawPass;

    private static Guid? ReadModuleMvid(string dllPath)
    {
        try
        {
            if (!File.Exists(dllPath)) return null;
            using var asm = AssemblyDefinition.ReadAssembly(dllPath);
            return asm.MainModule.Mvid;
        }
        catch
        {
            return null;
        }
    }

    public static bool Restore(string assemblyPath, Action<string>? log = null)
    {
        string managedDir = Path.GetDirectoryName(assemblyPath)!;
        Guid? targetMvid = ReadModuleMvid(assemblyPath);

        string[] candidates =
        {
            Path.Combine(managedDir, "Assembly-CSharp.dll.clean.bak"),
            Path.Combine(managedDir, "Assembly-CSharp.dll.bak")
        };

        var versionedBackups = Directory.Exists(managedDir)
            ? Directory.GetFiles(managedDir, "Assembly-CSharp.dll.*.clean.bak")
            : Array.Empty<string>();

        string? sourceBackup = candidates.Concat(versionedBackups)
            .Where(File.Exists)
            .FirstOrDefault(p => targetMvid == null || ReadModuleMvid(p) == targetMvid)
            ?? candidates.FirstOrDefault(File.Exists);

        if (sourceBackup == null)
        {
            log?.Invoke("[-] Файл резервной копии не найден! (Assembly-CSharp.dll.bak отсутствует)");
            return false;
        }

        try
        {
            File.Copy(sourceBackup, assemblyPath, overwrite: true);
            log?.Invoke($"[+] Сборка успешно восстановлена из бэкапа: {sourceBackup}");
            return true;
        }
        catch (Exception ex)
        {
            log?.Invoke($"[-] Ошибка при восстановлении: {ex.Message}");
            return false;
        }
    }

    public static bool ApplyPatch(string assemblyPath, Action<string>? log = null, PatchOptions? options = null)
    {
        options ??= new PatchOptions();

        string managedDir = Path.GetDirectoryName(assemblyPath)!;
        string backupPath = Path.Combine(managedDir, "Assembly-CSharp.dll.bak");
        string cleanBackupPath = Path.Combine(managedDir, "Assembly-CSharp.dll.clean.bak");

        bool alreadyPatched = CheckIfPatched(assemblyPath);
        Guid? currentMvid = ReadModuleMvid(assemblyPath);

        if (!alreadyPatched)
        {
            try
            {
                File.Copy(assemblyPath, backupPath, overwrite: true);
                File.Copy(assemblyPath, cleanBackupPath, overwrite: true);
                log?.Invoke($"[+] Актуализирована резервная копия чистой сборки: {cleanBackupPath}");
            }
            catch (Exception ex)
            {
                log?.Invoke($"[-] Предупреждение при обновлении бэкапа: {ex.Message}");
            }
        }
        else if (currentMvid != null)
        {
            var allCleanCandidates = new[] { cleanBackupPath, backupPath }
                .Concat(Directory.GetFiles(managedDir, "Assembly-CSharp.dll.*.clean.bak"));

            string? matchingClean = allCleanCandidates.FirstOrDefault(p =>
                File.Exists(p) && ReadModuleMvid(p) == currentMvid && !CheckIfPatched(p));

            if (matchingClean != null)
            {
                try
                {
                    if (!string.Equals(matchingClean, cleanBackupPath, StringComparison.OrdinalIgnoreCase))
                    {
                        File.Copy(matchingClean, cleanBackupPath, overwrite: true);
                        File.Copy(matchingClean, backupPath, overwrite: true);
                    }
                    File.Copy(matchingClean, assemblyPath, overwrite: true);
                }
                catch { }
            }
        }

        using var resolver = new DefaultAssemblyResolver();
        resolver.AddSearchDirectory(managedDir);

        using var assembly = AssemblyDefinition.ReadAssembly(assemblyPath, new ReaderParameters
        {
            AssemblyResolver = resolver,
            ReadWrite = true
        });

        var module = assembly.MainModule;

        // 1. SteamItemRuntime: IsOwned -> true, IsHiddenInInventory -> false
        var steamItemRuntime = module.Types.FirstOrDefault(t => t.FullName == "BongoCat.SteamItemRuntime");
        if (steamItemRuntime != null)
        {
            var isOwned = steamItemRuntime.Methods.FirstOrDefault(m => m.Name == "get_IsOwned");
            if (isOwned != null)
            {
                PatchReturnBool(isOwned, true);
                log?.Invoke("  [+] SteamItemRuntime.IsOwned -> true (все предметы открыты)");
            }

            var isHidden = steamItemRuntime.Methods.FirstOrDefault(m => m.Name == "get_IsHiddenInInventory");
            if (isHidden != null)
            {
                PatchReturnBool(isHidden, false);
                log?.Invoke("  [+] SteamItemRuntime.IsHiddenInInventory -> false (ничего не скрыто)");
            }

            var ctor = steamItemRuntime.Methods.FirstOrDefault(m => m.Name == ".ctor");
            if (ctor != null)
            {
                var stfldIsNew = ctor.Body.Instructions.FirstOrDefault(i => i.OpCode == OpCodes.Stfld && i.Operand?.ToString()?.Contains("IsNew") == true);
                if (stfldIsNew?.Previous != null)
                {
                    stfldIsNew.Previous.OpCode = OpCodes.Ldc_I4_0;
                    log?.Invoke("  [+] SteamItemRuntime.ctor -> IsNew = false (скины не помечаются новыми)");
                }
            }
        }

        // 2. ItemCollection: IsRevealed -> true
        var itemCollection = module.Types.FirstOrDefault(t => t.FullName == "BongoCat.ItemCollection");
        if (itemCollection != null)
        {
            var isRevealed = itemCollection.Methods.FirstOrDefault(m => m.Name == "IsRevealed");
            if (isRevealed != null)
            {
                PatchReturnBool(isRevealed, true);
                log?.Invoke("  [+] ItemCollection.IsRevealed -> true (событийные скины видимы)");
            }
        }

        // 3. CatCosmetics: EquipItem flag = false, Validate -> validated = true
        var catCosmetics = module.Types.FirstOrDefault(t => t.FullName == "BongoCat.CatCosmetics");
        if (catCosmetics != null)
        {
            var equipItem = catCosmetics.Methods.FirstOrDefault(m => m.Name == "EquipItem");
            if (equipItem != null)
            {
                PatchEquipItem(equipItem);
                log?.Invoke("  [+] CatCosmetics.EquipItem -> сохранение в постоянные скины (EQUIPPED_ITEMS_3)");
            }

            var validate = catCosmetics.Methods.FirstOrDefault(m => m.Name == "Validate");
            if (validate != null)
            {
                var validatedField = catCosmetics.Fields.FirstOrDefault(f => f.Name == "validated");
                if (validatedField != null)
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
        }

        // 4. EmoteDonut: Validate -> return;
        var emoteDonut = module.Types.FirstOrDefault(t => t.FullName == "EmoteDonut");
        if (emoteDonut != null)
        {
            var emoteValidate = emoteDonut.Methods.FirstOrDefault(m => m.Name == "Validate");
            if (emoteValidate != null)
            {
                emoteValidate.Body.Instructions.Clear();
                emoteValidate.Body.Variables.Clear();
                emoteValidate.Body.ExceptionHandlers.Clear();
                var il = emoteValidate.Body.GetILProcessor();
                il.Emit(OpCodes.Ret);
                log?.Invoke("  [+] EmoteDonut.Validate -> защита от сброса колеса эмоций");
            }
        }

        // 5. PawPass: HasFreePass -> true, HasPremiumPass -> true
        var pawPassEntity = module.Types.FirstOrDefault(t => t.FullName == "BongoCat.PawPass.PawPassEntity");
        if (pawPassEntity != null)
        {
            var freePass = pawPassEntity.Methods.FirstOrDefault(m => m.Name == "get_HasFreePass");
            if (freePass != null)
            {
                PatchReturnBool(freePass, true);
                log?.Invoke("  [+] PawPassEntity.HasFreePass -> true (бесплатный пропуск лапок)");
            }

            var premPass = pawPassEntity.Methods.FirstOrDefault(m => m.Name == "get_HasPremiumPass");
            if (premPass != null)
            {
                PatchReturnBool(premPass, true);
                log?.Invoke("  [+] PawPassEntity.HasPremiumPass -> true (премиальный пропуск лапок)");
            }
        }

        // 6. InventoryItem: отключение индикатора новизны для открытых скинов
        var inventoryItem = module.Types.FirstOrDefault(t => t.FullName == "BongoCat.InventoryItem");
        if (inventoryItem != null)
        {
            var updateInventoryItem = inventoryItem.Methods.FirstOrDefault(m => m.Name == "UpdateInventoryItem");
            if (updateInventoryItem != null)
            {
                PatchInventoryItemIsNew(updateInventoryItem);
                log?.Invoke("  [+] InventoryItem.UpdateInventoryItem -> индикатор 'NEW' отключён");
            }

            var onItemUpdated = inventoryItem.Methods.FirstOrDefault(m => m.Name == "OnItemUpdated");
            if (onItemUpdated != null)
            {
                PatchOnItemUpdatedIsNew(onItemUpdated);
                log?.Invoke("  [+] InventoryItem.OnItemUpdated -> подсветка новизны отключена");
            }
        }

        // 7. CatInventory: сброс флага IsNew для всех предметов
        var catInventory = module.Types.FirstOrDefault(t => t.FullName == "BongoCat.CatInventory");
        if (catInventory != null)
        {
            var nestedC = catInventory.NestedTypes.FirstOrDefault(nt => nt.Name == "<>c");
            if (nestedC != null)
            {
                var isNewResetLambdas = nestedC.Methods.Where(m =>
                    m.Name.StartsWith("<HandleInventoryUpdate>") &&
                    m.ReturnType.FullName == "System.Boolean" &&
                    m.Body.Instructions.Any(i => i.Operand?.ToString()?.Contains("GetTotalQuantity") == true)).ToList();

                if (isNewResetLambdas.Count > 0)
                {
                    foreach (var lambda in isNewResetLambdas)
                    {
                        PatchReturnBool(lambda, true);
                    }
                    log?.Invoke("  [+] CatInventory.HandleInventoryUpdate -> авто-сброс IsNew для всех предметов");
                }
                else
                {
                    var fallback = nestedC.Methods.FirstOrDefault(m => m.Name == "<HandleInventoryUpdate>b__29_5" || m.Name == "<HandleInventoryUpdate>b__30_5");
                    if (fallback != null)
                    {
                        PatchReturnBool(fallback, true);
                        log?.Invoke("  [+] CatInventory.HandleInventoryUpdate -> авто-сброс IsNew для всех предметов");
                    }
                }
            }
        }

        // 8. Авто-открытие таймерных сундуков в фоне (Auto-Chest Farm 24/7)
        if (options.AutoOpenChests)
        {
            PatchAutoOpenChests(module, resolver, log);
        }

        // 9. Авто-выдача секретных промо-предметов и скрытых кодов лобби в Steam Inventory
        if (options.AutoGrantPromos)
        {
            PatchAutoGrantPromos(module, resolver, log);
        }

        // 10. Авто-крафт реальных дубликатов (10 лишних -> редкость выше)
        if (options.AutoExchangeDuplicates)
        {
            PatchAutoExchangeDuplicates(module, resolver, log);
        }

        // 11. Авто-сбор достигнутых наград сезона PawPass в фоне
        if (options.AutoClaimPawPass)
        {
            PatchAutoClaimPawPass(module, resolver, log);
        }

        // 12. Интеграция со сканером цен ТП Steam: защита дорогих скинов от крафта, цены в тултипах и логгер дропов
        if (options.MarketIntegration)
        {
            PatchMarketIntegration(module, resolver, log);
        }

        try
        {
            assembly.Write();
            log?.Invoke("[V] Сборка Assembly-CSharp.dll успешно сохранена!");

            EnsureModsDirectory(assemblyPath, log);

            return true;
        }
        catch (Exception ex)
        {
            log?.Invoke($"[-] Ошибка сохранения сборки: {ex.Message}");
            return false;
        }
    }

    private static void EnsurePublic(TypeDefinition? type)
    {
        if (type == null) return;
        if (type.IsNested)
        {
            EnsurePublic(type.DeclaringType);
            type.IsNestedPublic = true;
        }
        else
        {
            type.IsPublic = true;
        }
    }

    private static void EnsurePublic(FieldDefinition? field)
    {
        if (field == null) return;
        EnsurePublic(field.DeclaringType);
        if (field.IsPublic) return;
        if (!field.IsStatic)
        {
            throw new InvalidOperationException(
                $"Нельзя делать публичным нестатическое приватное поле {field.FullName}: это нарушит бинарную сериализацию сцен Unity (level0). Используйте метод-геттер.");
        }
        field.IsPublic = true;
    }

    private static MethodDefinition EnsureFieldGetter(TypeDefinition declaringType, FieldDefinition field, string getterName)
    {
        EnsurePublic(declaringType);
        var existing = declaringType.Methods.FirstOrDefault(m => m.Name == getterName && m.Parameters.Count == 0);
        if (existing != null) return existing;

        var getter = new MethodDefinition(
            getterName,
            MethodAttributes.Public | MethodAttributes.HideBySig,
            field.FieldType);
        var il = getter.Body.GetILProcessor();
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldfld, field);
        il.Emit(OpCodes.Ret);
        declaringType.Methods.Add(getter);
        return getter;
    }

    private static void EnsurePublic(MethodDefinition? method)
    {
        if (method == null) return;
        EnsurePublic(method.DeclaringType);
        method.IsPublic = true;
    }

    private static MethodReference MakeHostInstanceGeneric(ModuleDefinition module, MethodDefinition openMethodDef, params TypeReference[] typeArgs)
    {
        var openTypeRef = module.ImportReference(openMethodDef.DeclaringType);
        var git = new GenericInstanceType(openTypeRef);
        foreach (var arg in typeArgs)
        {
            git.GenericArguments.Add(arg);
        }

        TypeReference MapType(TypeReference t) => t switch
        {
            GenericParameter gp when gp.Type == GenericParameterType.Type => openTypeRef.GenericParameters[gp.Position],
            ByReferenceType br => new ByReferenceType(MapType(br.ElementType)),
            ArrayType arr => new ArrayType(MapType(arr.ElementType), arr.Rank),
            _ => module.ImportReference(t)
        };

        var methodRef = new MethodReference(openMethodDef.Name, MapType(openMethodDef.ReturnType), git)
        {
            HasThis = openMethodDef.HasThis,
            ExplicitThis = openMethodDef.ExplicitThis,
            CallingConvention = openMethodDef.CallingConvention
        };

        foreach (var p in openMethodDef.Parameters)
        {
            methodRef.Parameters.Add(new ParameterDefinition(p.Name, p.Attributes, MapType(p.ParameterType)));
        }

        return methodRef;
    }

    private static MethodDefinition? EnsureBackgroundScheduler(ModuleDefinition module)
    {
        var shopType = module.Types.FirstOrDefault(t => t.FullName == "BongoCat.Shop");
        var isEmoteShopField = shopType?.Fields.FirstOrDefault(f => f.Name == "_isEmoteShop");
        if (shopType == null || isEmoteShopField == null) return null;

        EnsurePublic(shopType);

        var dispatcher = shopType.Methods.FirstOrDefault(m => m.Name == "RunBackgroundAutomations");
        if (dispatcher == null)
        {
            dispatcher = new MethodDefinition(
                "RunBackgroundAutomations",
                MethodAttributes.Public | MethodAttributes.HideBySig,
                module.TypeSystem.Void);

            var il = dispatcher.Body.GetILProcessor();
            var finalRet = il.Create(OpCodes.Ret);
            var earlyRet = il.Create(OpCodes.Ret);

            // Выполняем строго 1 раз в секунду только на главном экземпляре Shop.NormalShop (!_isEmoteShop)
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldfld, isEmoteShopField);
            il.Emit(OpCodes.Brfalse, finalRet);
            il.Append(earlyRet);
            il.Append(finalRet);

            dispatcher.Body.OptimizeMacros();
            shopType.Methods.Add(dispatcher);
        }

        var timerStateMachine = shopType.NestedTypes.FirstOrDefault(nt => nt.Name.StartsWith("<TimerUpdate>d__"));
        var moveNext = timerStateMachine?.Methods.FirstOrDefault(m => m.Name == "MoveNext");
        var stateThisField = timerStateMachine?.Fields.FirstOrDefault(f => f.Name == "<>4__this");

        if (moveNext?.HasBody == true && stateThisField != null &&
            !moveNext.Body.Instructions.Any(i => i.Operand?.ToString()?.Contains("RunBackgroundAutomations") == true))
        {
            var yieldTrueLoad = moveNext.Body.Instructions.LastOrDefault(i =>
                i.OpCode == OpCodes.Ldc_I4_1 && i.Next?.OpCode == OpCodes.Ret);
            if (yieldTrueLoad != null)
            {
                moveNext.Body.SimplifyMacros();
                var ilTimer = moveNext.Body.GetILProcessor();
                ilTimer.InsertBefore(yieldTrueLoad, ilTimer.Create(OpCodes.Ldarg_0));
                ilTimer.InsertBefore(yieldTrueLoad, ilTimer.Create(OpCodes.Ldfld, stateThisField));
                ilTimer.InsertBefore(yieldTrueLoad, ilTimer.Create(OpCodes.Callvirt, dispatcher));
                moveNext.Body.OptimizeMacros();
            }
        }

        return dispatcher;
    }

    private static void RegisterScheduledCall(MethodDefinition dispatcher, MethodDefinition staticTarget)
    {
        if (dispatcher.Body.Instructions.Any(i => i.Operand is MethodReference mr && mr.Name == staticTarget.Name))
            return;

        dispatcher.Body.SimplifyMacros();
        var il = dispatcher.Body.GetILProcessor();
        var finalRet = dispatcher.Body.Instructions.Last(i => i.OpCode == OpCodes.Ret);
        var callInst = il.Create(OpCodes.Call, staticTarget);

        // Перенаправляем переходы, указывавшие на финальный ret, на добавляемый вызов (если это первый вызов после проверки !_isEmoteShop)
        foreach (var inst in dispatcher.Body.Instructions)
        {
            if (inst.Operand == finalRet && inst.OpCode == OpCodes.Brfalse)
            {
                inst.Operand = callInst;
            }
        }

        il.InsertBefore(finalRet, callInst);
        dispatcher.Body.OptimizeMacros();
    }

    private static void PatchReturnBool(MethodDefinition method, bool returnValue)
    {
        method.Body.Instructions.Clear();
        method.Body.Variables.Clear();
        method.Body.ExceptionHandlers.Clear();

        var il = method.Body.GetILProcessor();
        il.Emit(returnValue ? OpCodes.Ldc_I4_1 : OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Ret);
    }

    private static void PatchEquipItem(MethodDefinition equipItem)
    {
        var stloc1 = equipItem.Body.Instructions.FirstOrDefault(i => i.OpCode == OpCodes.Stloc_1);
        var stfldSteamItem = equipItem.Body.Instructions.FirstOrDefault(i => i.OpCode == OpCodes.Stfld && i.Operand?.ToString()?.Contains("steamItem") == true);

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
        if (stloc0 != null)
        {
            var curr = method.Body.Instructions[0];
            while (curr != null && curr != stloc0)
            {
                if (curr.Next == stloc0)
                {
                    curr.OpCode = OpCodes.Ldc_I4_0;
                    curr.Operand = null;
                }
                else
                {
                    curr.OpCode = OpCodes.Nop;
                    curr.Operand = null;
                }
                curr = curr.Next;
            }
        }
    }

    private static void PatchOnItemUpdatedIsNew(MethodDefinition method)
    {
        var isNewInst = method.Body.Instructions.FirstOrDefault(i => i.OpCode == OpCodes.Ldfld && i.Operand?.ToString()?.Contains("IsNew") == true);
        if (isNewInst?.Previous?.Previous != null)
        {
            var start = isNewInst.Previous.Previous;
            var curr = isNewInst;
            while (curr != null && curr.OpCode != OpCodes.Stloc_0)
            {
                curr = curr.Next;
            }

            var stloc0 = curr;
            if (stloc0 != null)
            {
                var p = start;
                while (p != null && p != stloc0)
                {
                    if (p.Next == stloc0)
                    {
                        p.OpCode = OpCodes.Ldc_I4_0;
                        p.Operand = null;
                    }
                    else
                    {
                        p.OpCode = OpCodes.Nop;
                        p.Operand = null;
                    }
                    p = p.Next;
                }
            }
        }
    }

    public static string EnsureModsDirectory(string assemblyPath, Action<string>? log = null)
    {
        try
        {
            string gameRoot = Directory.GetParent(Directory.GetParent(Path.GetDirectoryName(assemblyPath)!)!.FullName)!.FullName;
            string modsDir = Path.Combine(gameRoot, "Mods", "Skins");
            if (!Directory.Exists(modsDir))
            {
                Directory.CreateDirectory(modsDir);
                log?.Invoke($"[+] Создана папка для кастомных скинов: {modsDir}");

                string readmePath = Path.Combine(modsDir, "README.txt");
                if (!File.Exists(readmePath))
                {
                    File.WriteAllText(readmePath,
                        "Bongo Cat Custom Skins Folder\n" +
                        "=============================\n" +
                        "Поместите сюда PNG-изображения (например, CatDefault.png, CowboyHat.png, BongosDefault.png)\n" +
                        "для автоматической подмены спрайтов в игре.\n");
                }
            }
            return modsDir;
        }
        catch (Exception ex)
        {
            log?.Invoke($"[-] Не удалось инициализировать папку Mods: {ex.Message}");
            return string.Empty;
        }
    }

    public static bool LaunchGame(string? gameExePath, string[]? extraArgs, Action<string>? log)
    {
        if (string.IsNullOrEmpty(gameExePath) || !File.Exists(gameExePath))
        {
            gameExePath = ResolveGameExePath(null, log);
        }

        if (string.IsNullOrEmpty(gameExePath) || !File.Exists(gameExePath))
        {
            log?.Invoke("[-] Не удалось найти исполнимый файл BongoCat.exe!");
            return false;
        }

        log?.Invoke($"[>] Запуск игры: {gameExePath}");
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = gameExePath,
                Arguments = extraArgs != null && extraArgs.Length > 0 ? string.Join(" ", extraArgs) : "",
                WorkingDirectory = Path.GetDirectoryName(gameExePath)
            };
            Process.Start(psi);
            return true;
        }
        catch (Exception ex)
        {
            log?.Invoke($"[-] Ошибка запуска игры: {ex.Message}");
            return false;
        }
    }

    private static void PatchAutoOpenChests(ModuleDefinition module, DefaultAssemblyResolver resolver, Action<string>? log)
    {
        var shopType = module.Types.FirstOrDefault(t => t.FullName == "BongoCat.Shop");
        var shopItemType = module.Types.FirstOrDefault(t => t.FullName == "BongoCat.ShopItem");
        var chestExchangerType = module.Types.FirstOrDefault(t => t.FullName == "Steam.ChestExchanger");
        var settingsManagerType = module.Types.FirstOrDefault(t => t.FullName == "BongoCat.SettingsManager");

        if (shopType == null || shopItemType == null || chestExchangerType == null || settingsManagerType == null)
        {
            log?.Invoke("  [-] Классы магазина сундуков не найдены в сборке, пропуск Auto-Chest.");
            return;
        }

        var coreAsm = resolver.Resolve(new AssemblyNameReference("UnityEngine.CoreModule", new Version(0, 0, 0, 0)));
        var uObjectType = coreAsm.MainModule.Types.First(t => t.FullName == "UnityEngine.Object");
        var behaviourType = coreAsm.MainModule.Types.First(t => t.FullName == "UnityEngine.Behaviour");
        var monoBehaviourType = coreAsm.MainModule.Types.First(t => t.FullName == "UnityEngine.MonoBehaviour");
        var applicationType = coreAsm.MainModule.Types.First(t => t.FullName == "UnityEngine.Application");

        var opImplicitRef = module.ImportReference(uObjectType.Methods.First(m => m.Name == "op_Implicit" && m.Parameters.Count == 1));
        var isActiveAndEnabledRef = module.ImportReference(behaviourType.Methods.First(m => m.Name == "get_isActiveAndEnabled" && m.Parameters.Count == 0));
        var monoBehaviourRef = module.ImportReference(monoBehaviourType);
        var isFocusedRef = module.ImportReference(applicationType.Methods.First(m => m.Name == "get_isFocused" && m.Parameters.Count == 0));

        // A. Безопасный запуск корутины обмена сундука даже при скрытом UI (_shopVisuals inactive)
        var normalShopField = shopType.Fields.FirstOrDefault(f => f.Name == "NormalShop" && f.IsStatic);
        if (normalShopField != null && chestExchangerType.Methods.All(m => m.Name != "GetSafeRunner"))
        {
            EnsurePublic(normalShopField);
            EnsurePublic(chestExchangerType);

            var getSafeRunner = new MethodDefinition(
                "GetSafeRunner",
                MethodAttributes.Public | MethodAttributes.Static | MethodAttributes.HideBySig,
                monoBehaviourRef);
            getSafeRunner.Parameters.Add(new ParameterDefinition("self", ParameterAttributes.None, chestExchangerType));

            var ilRunner = getSafeRunner.Body.GetILProcessor();
            var lblCheckShop = ilRunner.Create(OpCodes.Ldsfld, normalShopField);
            var lblRetDup = ilRunner.Create(OpCodes.Ret);

            ilRunner.Emit(OpCodes.Ldarg_0);
            ilRunner.Emit(OpCodes.Brfalse_S, lblCheckShop);
            ilRunner.Emit(OpCodes.Ldarg_0);
            ilRunner.Emit(OpCodes.Callvirt, isActiveAndEnabledRef);
            ilRunner.Emit(OpCodes.Brfalse_S, lblCheckShop);
            ilRunner.Emit(OpCodes.Ldarg_0);
            ilRunner.Emit(OpCodes.Ret);

            ilRunner.Append(lblCheckShop);
            ilRunner.Emit(OpCodes.Dup);
            ilRunner.Emit(OpCodes.Call, opImplicitRef);
            ilRunner.Emit(OpCodes.Brtrue_S, lblRetDup);
            ilRunner.Emit(OpCodes.Pop);
            ilRunner.Emit(OpCodes.Ldarg_0);
            ilRunner.Emit(OpCodes.Ret);

            ilRunner.Append(lblRetDup);
            getSafeRunner.Body.OptimizeMacros();
            chestExchangerType.Methods.Add(getSafeRunner);

            var openChest = chestExchangerType.Methods.FirstOrDefault(m => m.Name == "OpenChest");
            if (openChest?.HasBody == true && openChest.Body.Instructions.Count >= 2 &&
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
                    var startCoroInst = nm.Body.Instructions.FirstOrDefault(i =>
                        (i.OpCode == OpCodes.Call || i.OpCode == OpCodes.Callvirt) &&
                        i.Operand?.ToString()?.Contains("StartCoroutine") == true);
                    if (startCoroInst == null) continue;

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
        var pricePaidType = module.Types.FirstOrDefault(t => t.FullName == "Vfx.PricePaid");
        var animateInt = pricePaidType?.Methods.FirstOrDefault(m => m.Name == "Animate" && m.Parameters.Count == 1);
        if (animateInt?.HasBody == true && !animateInt.Body.Instructions.Any(i => i.Operand?.ToString()?.Contains("get_isActiveAndEnabled") == true))
        {
            animateInt.Body.SimplifyMacros();
            var ilAnim = animateInt.Body.GetILProcessor();
            var firstInst = animateInt.Body.Instructions[0];
            ilAnim.InsertBefore(firstInst, ilAnim.Create(OpCodes.Ldarg_0));
            ilAnim.InsertBefore(firstInst, ilAnim.Create(OpCodes.Callvirt, isActiveAndEnabledRef));
            ilAnim.InsertBefore(firstInst, ilAnim.Create(OpCodes.Brtrue, firstInst));
            ilAnim.InsertBefore(firstInst, ilAnim.Create(OpCodes.Ret));
            animateInt.Body.OptimizeMacros();
        }

        // C. Подавление модального окна ошибки Steam в фоне (!Application.isFocused)
        var setSuccessVisuals = shopType.Methods.FirstOrDefault(m => m.Name == "SetSuccessVisuals");
        if (setSuccessVisuals?.HasBody == true && !setSuccessVisuals.Body.Instructions.Any(i => i.Operand?.ToString()?.Contains("get_isFocused") == true))
        {
            var errHandlerLoad = setSuccessVisuals.Body.Instructions.FirstOrDefault(i =>
                i.OpCode == OpCodes.Ldsfld && i.Operand?.ToString()?.Contains("ErrorMessageHandler::Instance") == true);
            var finalRet = setSuccessVisuals.Body.Instructions.LastOrDefault(i => i.OpCode == OpCodes.Ret);
            if (errHandlerLoad != null && finalRet != null)
            {
                setSuccessVisuals.Body.SimplifyMacros();
                var ilVis = setSuccessVisuals.Body.GetILProcessor();
                ilVis.InsertBefore(errHandlerLoad, ilVis.Create(OpCodes.Call, isFocusedRef));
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

        EnsurePublic(settingsInstanceField);
        EnsurePublic(isExchangingField);
        EnsurePublic(canGetShownChestMethod);
        EnsurePublic(buyMethod);
        EnsurePublic(shopType);
        var getWaitingForServerMethod = EnsureFieldGetter(shopItemType, waitingForServerField, "GetWaitingForServer");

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
            il.Emit(OpCodes.Call, opImplicitRef);
            il.Emit(OpCodes.Brfalse, retInst);

            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldfld, openingChestField);
            il.Emit(OpCodes.Brtrue, retInst);

            il.Emit(OpCodes.Ldsfld, isExchangingField);
            il.Emit(OpCodes.Brtrue, retInst);

            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldfld, shopItemField);
            il.Emit(OpCodes.Call, opImplicitRef);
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
        if (moveNext?.HasBody == true && stateThisField != null &&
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
        if (checkAffordable?.HasBody == true && itemShopField != null &&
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

    private static void PatchAutoGrantPromos(ModuleDefinition module, DefaultAssemblyResolver resolver, Action<string>? log)
    {
        var dispatcher = EnsureBackgroundScheduler(module);
        var promoCheckerType = module.Types.FirstOrDefault(t => t.FullName == "Steam.PromoItemChecker");
        var grantPromoCompType = module.Types.FirstOrDefault(t => t.FullName == "Steam.GrantPromoItem");
        var eventBannerType = module.Types.FirstOrDefault(t => t.FullName == "BongoCat.EventBanner");
        var lobbyRefType = module.Types.FirstOrDefault(t => t.FullName == "BongoCat.Multiplayer.SpecialLobbyCodeReferencer");
        var lobbyCodeType = module.Types.FirstOrDefault(t => t.FullName == "BongoCat.Multiplayer.SpecialLobbyCode");
        var steamItemBaseType = module.Types.FirstOrDefault(t => t.FullName == "BongoCat.SteamJsonParser.SteamItemBase");
        var steamIdRefType = module.Types.FirstOrDefault(t => t.FullName == "BongoCat.SteamItemIdReference");
        var steamItemRuntimeType = module.Types.FirstOrDefault(t => t.FullName == "BongoCat.SteamItemRuntime");
        var catInventoryType = module.Types.FirstOrDefault(t => t.FullName == "BongoCat.CatInventory");
        var steamGameType = module.Types.FirstOrDefault(t => t.FullName == "SteamTools.Game");
        var gameInventoryType = steamGameType?.NestedTypes.FirstOrDefault(nt => nt.Name == "Inventory");

        if (dispatcher == null || promoCheckerType == null || grantPromoCompType == null || eventBannerType == null ||
            lobbyRefType == null || lobbyCodeType == null || steamItemBaseType == null || steamIdRefType == null ||
            steamItemRuntimeType == null || catInventoryType == null || gameInventoryType == null)
        {
            log?.Invoke("  [-] Не найдены классы промо-предметов, пропуск Auto-Promo.");
            return;
        }

        var coreAsm = resolver.Resolve(new AssemblyNameReference("UnityEngine.CoreModule", new Version(0, 0, 0, 0)));
        var mscorlibAsm = resolver.Resolve(new AssemblyNameReference("mscorlib", new Version(4, 0, 0, 0)));
        var heathenAsm = resolver.Resolve(new AssemblyNameReference("Heathen.Steamworks", new Version(0, 0, 0, 0)));

        var uObjectType = coreAsm.MainModule.Types.First(t => t.FullName == "UnityEngine.Object");
        var behaviourType = coreAsm.MainModule.Types.First(t => t.FullName == "UnityEngine.Behaviour");
        var resourcesType = coreAsm.MainModule.Types.First(t => t.FullName == "UnityEngine.Resources");
        var sysType = mscorlibAsm.MainModule.Types.First(t => t.FullName == "System.Type");
        var exceptionType = mscorlibAsm.MainModule.Types.First(t => t.FullName == "System.Exception");
        var openListType = mscorlibAsm.MainModule.Types.First(t => t.FullName == "System.Collections.Generic.List`1");
        var itemDataType = heathenAsm.MainModule.Types.First(t => t.FullName == "Heathen.SteamworksIntegration.ItemData");

        var opImplicitRef = module.ImportReference(uObjectType.Methods.First(m => m.Name == "op_Implicit" && m.Parameters.Count == 1));
        var isActiveAndEnabledRef = module.ImportReference(behaviourType.Methods.First(m => m.Name == "get_isActiveAndEnabled" && m.Parameters.Count == 0));
        var findObjectsAllRef = module.ImportReference(resourcesType.Methods.First(m => m.Name == "FindObjectsOfTypeAll" && !m.HasGenericParameters && m.Parameters.Count == 1));
        var getTypeFromHandleRef = module.ImportReference(sysType.Methods.First(m => m.Name == "GetTypeFromHandle" && m.Parameters.Count == 1));
        var exceptionRef = module.ImportReference(exceptionType);
        var uObjectArrayRef = new ArrayType(module.ImportReference(uObjectType));

        var itemDataRef = module.ImportReference(itemDataType);
        var itemDataIdFieldRef = module.ImportReference(itemDataType.Fields.First(f => f.Name == "id"));
        var getTotalQuantityRef = module.ImportReference(itemDataType.Methods.First(m => m.Name == "GetTotalQuantity" && m.Parameters.Count == 0));

        // List<int>
        var listIntType = new GenericInstanceType(module.ImportReference(openListType));
        listIntType.GenericArguments.Add(module.TypeSystem.Int32);
        var listIntCtorRef = MakeHostInstanceGeneric(module, openListType.Methods.First(m => m.Name == ".ctor" && m.Parameters.Count == 0), module.TypeSystem.Int32);
        var listIntContainsRef = MakeHostInstanceGeneric(module, openListType.Methods.First(m => m.Name == "Contains" && m.Parameters.Count == 1), module.TypeSystem.Int32);
        var listIntAddRef = MakeHostInstanceGeneric(module, openListType.Methods.First(m => m.Name == "Add" && m.Parameters.Count == 1), module.TypeSystem.Int32);

        // List<SteamItemBase>
        var listItemBaseType = new GenericInstanceType(module.ImportReference(openListType));
        listItemBaseType.GenericArguments.Add(steamItemBaseType);
        var listItemBaseCountRef = MakeHostInstanceGeneric(module, openListType.Methods.First(m => m.Name == "get_Count"), steamItemBaseType);
        var listItemBaseGetRef = MakeHostInstanceGeneric(module, openListType.Methods.First(m => m.Name == "get_Item"), steamItemBaseType);

        // List<SpecialLobbyCode>
        var listLobbyCodeType = new GenericInstanceType(module.ImportReference(openListType));
        listLobbyCodeType.GenericArguments.Add(lobbyCodeType);
        var listLobbyCodeCountRef = MakeHostInstanceGeneric(module, openListType.Methods.First(m => m.Name == "get_Count"), lobbyCodeType);
        var listLobbyCodeGetRef = MakeHostInstanceGeneric(module, openListType.Methods.First(m => m.Name == "get_Item"), lobbyCodeType);

        // Поля и методы целевых классов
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

        if (promoInstanceField == null || grantPromoItemMethod == null || idRefInstField == null || tryGetItemMethod == null ||
            runtimeDataField == null || catInvInstanceField == null || catInvInitField == null || itemToGrantField == null ||
            ytItemIdField == null || bannerItemsField == null || specialCodesField == null || codeItemsField == null || baseIdField == null)
        {
            log?.Invoke("  [-] Не найдены все поля для Auto-Promo.");
            return;
        }

        EnsurePublic(promoCheckerType);
        EnsurePublic(promoInstanceField);
        EnsurePublic(grantPromoItemMethod);
        EnsurePublic(idRefInstField);
        EnsurePublic(tryGetItemMethod);
        EnsurePublic(runtimeDataField);
        EnsurePublic(catInvInstanceField);
        EnsurePublic(catInvInitField);
        EnsurePublic(grantPromoCompType);
        EnsurePublic(eventBannerType);
        EnsurePublic(lobbyRefType);
        EnsurePublic(specialCodesField);
        EnsurePublic(lobbyCodeType);
        EnsurePublic(codeItemsField);
        EnsurePublic(steamItemBaseType);
        EnsurePublic(baseIdField);
        EnsurePublic(headphonesField);
        EnsurePublic(followerField);

        var getItemToGrantMethod = EnsureFieldGetter(grantPromoCompType, itemToGrantField, "GetPromoItemBasic");
        var getYtItemIdMethod = EnsureFieldGetter(eventBannerType, ytItemIdField, "GetYouTubePromoId");
        var getBannerItemsMethod = EnsureFieldGetter(eventBannerType, bannerItemsField, "GetBannerPromoItems");

        var grantedFlagField = promoCheckerType.Fields.FirstOrDefault(f => f.Name == "_autoPromosGranted");
        if (grantedFlagField == null)
        {
            grantedFlagField = new FieldDefinition(
                "_autoPromosGranted",
                FieldAttributes.Public | FieldAttributes.Static,
                module.TypeSystem.Boolean);
            promoCheckerType.Fields.Add(grantedFlagField);
        }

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
            il.Emit(OpCodes.Call, opImplicitRef);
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

            var il = mainPromo.Body.GetILProcessor();
            var endRet = il.Create(OpCodes.Ret);

            // Быстрые проверки готовности до однократного срабатывания
            il.Emit(OpCodes.Ldsfld, grantedFlagField);
            il.Emit(OpCodes.Brtrue, endRet);

            il.Emit(OpCodes.Ldsfld, catInvInstanceField);
            il.Emit(OpCodes.Call, opImplicitRef);
            il.Emit(OpCodes.Brfalse, endRet);

            il.Emit(OpCodes.Ldsfld, catInvInstanceField);
            il.Emit(OpCodes.Ldfld, catInvInitField);
            il.Emit(OpCodes.Brfalse, endRet);

            il.Emit(OpCodes.Ldsfld, promoInstanceField);
            il.Emit(OpCodes.Call, opImplicitRef);
            il.Emit(OpCodes.Brfalse, endRet);

            il.Emit(OpCodes.Ldsfld, promoInstanceField);
            il.Emit(OpCodes.Callvirt, isActiveAndEnabledRef);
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
            if (headphonesField != null)
            {
                il.Emit(OpCodes.Ldsfld, headphonesField);
                il.Emit(OpCodes.Stloc, vItemData);
                il.Emit(OpCodes.Ldloca, vItemData);
                il.Emit(OpCodes.Ldfld, itemDataIdFieldRef);
                il.Emit(OpCodes.Ldloc, vSeen);
                il.Emit(OpCodes.Ldloca, vDelay);
                il.Emit(OpCodes.Call, tryQueueId);
            }
            if (followerField != null)
            {
                il.Emit(OpCodes.Ldsfld, followerField);
                il.Emit(OpCodes.Stloc, vItemData);
                il.Emit(OpCodes.Ldloca, vItemData);
                il.Emit(OpCodes.Ldfld, itemDataIdFieldRef);
                il.Emit(OpCodes.Ldloc, vSeen);
                il.Emit(OpCodes.Ldloca, vDelay);
                il.Emit(OpCodes.Call, tryQueueId);
            }

            // 2. Все компоненты Steam.GrantPromoItem (включая скрытые объекты сцены)
            var afterGpi = il.Create(OpCodes.Ldtoken, eventBannerType);
            var gpiBody = il.Create(OpCodes.Ldloc, vObjs);
            var gpiNext = il.Create(OpCodes.Ldloc, vI);
            var gpiCond = il.Create(OpCodes.Ldloc, vI);

            il.Emit(OpCodes.Ldtoken, grantPromoCompType);
            il.Emit(OpCodes.Call, getTypeFromHandleRef);
            il.Emit(OpCodes.Call, findObjectsAllRef);
            il.Emit(OpCodes.Stloc, vObjs);
            il.Emit(OpCodes.Ldloc, vObjs);
            il.Emit(OpCodes.Brfalse, afterGpi);
            il.Emit(OpCodes.Ldc_I4_0);
            il.Emit(OpCodes.Stloc, vI);
            il.Emit(OpCodes.Br, gpiCond);

            il.Append(gpiBody);
            il.Emit(OpCodes.Ldloc, vI);
            il.Emit(OpCodes.Ldelem_Ref);
            il.Emit(OpCodes.Isinst, grantPromoCompType);
            il.Emit(OpCodes.Stloc, vGpi);
            il.Emit(OpCodes.Ldloc, vGpi);
            il.Emit(OpCodes.Call, opImplicitRef);
            il.Emit(OpCodes.Brfalse, gpiNext);
            il.Emit(OpCodes.Ldloc, vGpi);
            il.Emit(OpCodes.Callvirt, getItemToGrantMethod);
            il.Emit(OpCodes.Call, opImplicitRef);
            il.Emit(OpCodes.Brfalse, gpiNext);
            il.Emit(OpCodes.Ldloc, vGpi);
            il.Emit(OpCodes.Callvirt, getItemToGrantMethod);
            il.Emit(OpCodes.Ldfld, baseIdField);
            il.Emit(OpCodes.Ldloc, vSeen);
            il.Emit(OpCodes.Ldloca, vDelay);
            il.Emit(OpCodes.Call, tryQueueId);

            il.Append(gpiNext);
            il.Emit(OpCodes.Ldc_I4_1);
            il.Emit(OpCodes.Add);
            il.Emit(OpCodes.Stloc, vI);

            il.Append(gpiCond);
            il.Emit(OpCodes.Ldloc, vObjs);
            il.Emit(OpCodes.Ldlen);
            il.Emit(OpCodes.Conv_I4);
            il.Emit(OpCodes.Blt, gpiBody);

            // 3. Все баннеры BongoCat.EventBanner (_youTubeItemId и _itemsToGrant)
            var afterBanner = il.Create(OpCodes.Ldtoken, lobbyRefType);
            var banBody = il.Create(OpCodes.Ldloc, vObjs);
            var banNext = il.Create(OpCodes.Ldloc, vI);
            var banCond = il.Create(OpCodes.Ldloc, vI);

            il.Append(afterGpi);
            il.Emit(OpCodes.Call, getTypeFromHandleRef);
            il.Emit(OpCodes.Call, findObjectsAllRef);
            il.Emit(OpCodes.Stloc, vObjs);
            il.Emit(OpCodes.Ldloc, vObjs);
            il.Emit(OpCodes.Brfalse, afterBanner);
            il.Emit(OpCodes.Ldc_I4_0);
            il.Emit(OpCodes.Stloc, vI);
            il.Emit(OpCodes.Br, banCond);

            il.Append(banBody);
            il.Emit(OpCodes.Ldloc, vI);
            il.Emit(OpCodes.Ldelem_Ref);
            il.Emit(OpCodes.Isinst, eventBannerType);
            il.Emit(OpCodes.Stloc, vBanner);
            il.Emit(OpCodes.Ldloc, vBanner);
            il.Emit(OpCodes.Call, opImplicitRef);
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

            // 4. Все секретные коды SpecialLobbyCodeReferencer.SpecialLobbyCodes (в обход SHA-хеша)
            var leaveEnd = il.Create(OpCodes.Leave, endRet);
            var refBody = il.Create(OpCodes.Ldloc, vObjs);
            var refNext = il.Create(OpCodes.Ldloc, vI);
            var refCond = il.Create(OpCodes.Ldloc, vI);
            var codeBody = il.Create(OpCodes.Ldloc, vCodes);
            var codeNext = il.Create(OpCodes.Ldloc, vJ);
            var codeCond = il.Create(OpCodes.Ldloc, vJ);

            il.Append(afterBanner);
            il.Emit(OpCodes.Call, getTypeFromHandleRef);
            il.Emit(OpCodes.Call, findObjectsAllRef);
            il.Emit(OpCodes.Stloc, vObjs);
            il.Emit(OpCodes.Ldloc, vObjs);
            il.Emit(OpCodes.Brfalse, leaveEnd);
            il.Emit(OpCodes.Ldc_I4_0);
            il.Emit(OpCodes.Stloc, vI);
            il.Emit(OpCodes.Br, refCond);

            il.Append(refBody);
            il.Emit(OpCodes.Ldloc, vI);
            il.Emit(OpCodes.Ldelem_Ref);
            il.Emit(OpCodes.Isinst, lobbyRefType);
            il.Emit(OpCodes.Stloc, vRefObj);
            il.Emit(OpCodes.Ldloc, vRefObj);
            il.Emit(OpCodes.Call, opImplicitRef);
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
            il.Emit(OpCodes.Call, opImplicitRef);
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

            il.Append(leaveEnd);

            var catchStart = il.Create(OpCodes.Pop);
            il.Append(catchStart);
            var catchLeave = il.Create(OpCodes.Leave, endRet);
            il.Append(catchLeave);

            il.Append(endRet);

            mainPromo.Body.ExceptionHandlers.Add(new ExceptionHandler(ExceptionHandlerType.Catch)
            {
                CatchType = exceptionRef,
                TryStart = tryStart,
                TryEnd = catchStart,
                HandlerStart = catchStart,
                HandlerEnd = endRet
            });

            mainPromo.Body.OptimizeMacros();
            promoCheckerType.Methods.Add(mainPromo);
        }

        RegisterScheduledCall(dispatcher, mainPromo);
        log?.Invoke("  [+] PromoItemChecker.TryAutoGrantPromos -> авто-выдача секретных промо-предметов и кодов в Steam");
    }

    private static void PatchAutoExchangeDuplicates(ModuleDefinition module, DefaultAssemblyResolver resolver, Action<string>? log)
    {
        var dispatcher = EnsureBackgroundScheduler(module);
        var itemExchangeType = module.Types.FirstOrDefault(t => t.FullName == "BongoCat.ItemExchange");
        var catInventoryType = module.Types.FirstOrDefault(t => t.FullName == "BongoCat.CatInventory");
        var tabsType = module.Types.FirstOrDefault(t => t.FullName == "Tabs");
        var shopType = module.Types.FirstOrDefault(t => t.FullName == "BongoCat.Shop");
        var chestExchangerType = module.Types.FirstOrDefault(t => t.FullName == "Steam.ChestExchanger");
        var qualityInfoType = module.Types.FirstOrDefault(t => t.FullName == "BongoCat.SteamJsonParser.QualityCategoryWithInfo");
        var exchangeGroupType = itemExchangeType?.NestedTypes.FirstOrDefault(nt => nt.Name == "ExchangeGroup");

        if (dispatcher == null || itemExchangeType == null || catInventoryType == null || tabsType == null ||
            shopType == null || chestExchangerType == null || qualityInfoType == null || exchangeGroupType == null)
        {
            log?.Invoke("  [-] Классы обмена дубликатов не найдены, пропуск Auto-Exchange.");
            return;
        }

        var coreAsm = resolver.Resolve(new AssemblyNameReference("UnityEngine.CoreModule", new Version(0, 0, 0, 0)));
        var mscorlibAsm = resolver.Resolve(new AssemblyNameReference("mscorlib", new Version(4, 0, 0, 0)));
        var uObjectType = coreAsm.MainModule.Types.First(t => t.FullName == "UnityEngine.Object");
        var behaviourType = coreAsm.MainModule.Types.First(t => t.FullName == "UnityEngine.Behaviour");
        var monoBehaviourType = coreAsm.MainModule.Types.First(t => t.FullName == "UnityEngine.MonoBehaviour");
        var exceptionType = mscorlibAsm.MainModule.Types.First(t => t.FullName == "System.Exception");

        var opImplicitRef = module.ImportReference(uObjectType.Methods.First(m => m.Name == "op_Implicit" && m.Parameters.Count == 1));
        var isActiveAndEnabledRef = module.ImportReference(behaviourType.Methods.First(m => m.Name == "get_isActiveAndEnabled" && m.Parameters.Count == 0));
        var monoBehaviourRef = module.ImportReference(monoBehaviourType);
        var exceptionRef = module.ImportReference(exceptionType);

        var normalShopField = shopType.Fields.FirstOrDefault(f => f.Name == "NormalShop" && f.IsStatic);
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

        if (normalShopField == null || catInvInstanceField == null || catInvInitField == null || catInvFetchingField == null ||
            catInvTabsField == null || enableAllTabsMethod == null || chestIsExchangingField == null || exInstanceField == null ||
            isVisibleMethod == null || isExchangingField == null || hasItemsSlottedMethod == null || canFillMethod == null ||
            curTabIdxField == null || slotDuplicatesMethod == null || possibleExchangesField == null ||
            tryExchangeMethod == null || unslotAllMethod == null)
        {
            log?.Invoke("  [-] Не найдены все поля/методы ItemExchange для Auto-Exchange.");
            return;
        }

        EnsurePublic(normalShopField);
        EnsurePublic(catInvInstanceField);
        EnsurePublic(catInvInitField);
        EnsurePublic(catInvFetchingField);
        EnsurePublic(catInvTabsField);
        EnsurePublic(enableAllTabsMethod);
        EnsurePublic(chestIsExchangingField);
        EnsurePublic(itemExchangeType);
        EnsurePublic(exchangeGroupType);
        EnsurePublic(qualityInfoType);
        EnsurePublic(exInstanceField);
        EnsurePublic(isVisibleMethod);
        EnsurePublic(hasItemsSlottedMethod);
        EnsurePublic(canFillMethod);
        EnsurePublic(slotDuplicatesMethod);
        EnsurePublic(tryExchangeMethod);
        EnsurePublic(unslotAllMethod);

        // A. Безопасный хост корутины ExchangeRoutine при скрытом окне инвентаря
        var getExchangeRunner = itemExchangeType.Methods.FirstOrDefault(m => m.Name == "GetExchangeRunner");
        if (getExchangeRunner == null)
        {
            getExchangeRunner = new MethodDefinition(
                "GetExchangeRunner",
                MethodAttributes.Public | MethodAttributes.Static | MethodAttributes.HideBySig,
                monoBehaviourRef);
            getExchangeRunner.Parameters.Add(new ParameterDefinition("self", ParameterAttributes.None, itemExchangeType));

            var ilRun = getExchangeRunner.Body.GetILProcessor();
            var lblShop = ilRun.Create(OpCodes.Ldsfld, normalShopField);
            var lblRetDup = ilRun.Create(OpCodes.Ret);

            ilRun.Emit(OpCodes.Ldarg_0);
            ilRun.Emit(OpCodes.Brfalse_S, lblShop);
            ilRun.Emit(OpCodes.Ldarg_0);
            ilRun.Emit(OpCodes.Callvirt, isActiveAndEnabledRef);
            ilRun.Emit(OpCodes.Brfalse_S, lblShop);
            ilRun.Emit(OpCodes.Ldarg_0);
            ilRun.Emit(OpCodes.Ret);

            ilRun.Append(lblShop);
            ilRun.Emit(OpCodes.Dup);
            ilRun.Emit(OpCodes.Call, opImplicitRef);
            ilRun.Emit(OpCodes.Brtrue_S, lblRetDup);
            ilRun.Emit(OpCodes.Pop);
            ilRun.Emit(OpCodes.Ldarg_0);
            ilRun.Emit(OpCodes.Ret);

            ilRun.Append(lblRetDup);
            getExchangeRunner.Body.OptimizeMacros();
            itemExchangeType.Methods.Add(getExchangeRunner);
        }

        if (tryExchangeMethod.HasBody &&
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
        if (exMoveNext?.HasBody == true &&
            !exMoveNext.Body.Instructions.Any(i => i.Operand?.ToString()?.Contains("EnableAllTabs") == true))
        {
            var finalLoadZero = exMoveNext.Body.Instructions.LastOrDefault(i =>
                i.OpCode == OpCodes.Ldc_I4_0 && i.Next?.OpCode == OpCodes.Ret);
            if (finalLoadZero != null)
            {
                exMoveNext.Body.SimplifyMacros();
                var ilEx = exMoveNext.Body.GetILProcessor();
                ilEx.InsertBefore(finalLoadZero, ilEx.Create(OpCodes.Ldsfld, catInvInstanceField));
                ilEx.InsertBefore(finalLoadZero, ilEx.Create(OpCodes.Call, opImplicitRef));
                ilEx.InsertBefore(finalLoadZero, ilEx.Create(OpCodes.Brfalse, finalLoadZero));
                ilEx.InsertBefore(finalLoadZero, ilEx.Create(OpCodes.Ldsfld, catInvInstanceField));
                ilEx.InsertBefore(finalLoadZero, ilEx.Create(OpCodes.Ldfld, catInvTabsField));
                ilEx.InsertBefore(finalLoadZero, ilEx.Create(OpCodes.Call, opImplicitRef));
                ilEx.InsertBefore(finalLoadZero, ilEx.Create(OpCodes.Brfalse, finalLoadZero));
                ilEx.InsertBefore(finalLoadZero, ilEx.Create(OpCodes.Ldsfld, catInvInstanceField));
                ilEx.InsertBefore(finalLoadZero, ilEx.Create(OpCodes.Ldfld, catInvTabsField));
                ilEx.InsertBefore(finalLoadZero, ilEx.Create(OpCodes.Ldc_I4_1));
                ilEx.InsertBefore(finalLoadZero, ilEx.Create(OpCodes.Callvirt, enableAllTabsMethod));
                exMoveNext.Body.OptimizeMacros();
            }
        }

        // C. Фоновый метод ItemExchange.TryAutoExchangeDuplicates()
        var tickField = itemExchangeType.Fields.FirstOrDefault(f => f.Name == "_autoExchangeTick");
        if (tickField == null)
        {
            tickField = new FieldDefinition(
                "_autoExchangeTick",
                FieldAttributes.Public | FieldAttributes.Static,
                module.TypeSystem.Int32);
            itemExchangeType.Fields.Add(tickField);
        }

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
            il.Emit(OpCodes.Call, opImplicitRef);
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
            il.Emit(OpCodes.Call, opImplicitRef);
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

            // Заполняем слоты реальными излишками (> 1 шт.) и запускаем обмен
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
                CatchType = exceptionRef,
                TryStart = tryStart,
                TryEnd = catchStart,
                HandlerStart = catchStart,
                HandlerEnd = retOut
            });

            autoExchangeMethod.Body.OptimizeMacros();
            itemExchangeType.Methods.Add(autoExchangeMethod);
        }

        RegisterScheduledCall(dispatcher, autoExchangeMethod);
        log?.Invoke("  [+] ItemExchange.TryAutoExchangeDuplicates -> авто-крафт 10 реальных дубликатов в редкость выше");
    }

    private static void PatchAutoClaimPawPass(ModuleDefinition module, DefaultAssemblyResolver resolver, Action<string>? log)
    {
        var dispatcher = EnsureBackgroundScheduler(module);
        var pawPassMgrType = module.Types.FirstOrDefault(t => t.FullName == "BongoCat.PawPass.PawPassManager");
        var pawPassEntityType = module.Types.FirstOrDefault(t => t.FullName == "BongoCat.PawPass.PawPassEntity");
        var pawPassMilestoneType = module.Types.FirstOrDefault(t => t.FullName == "BongoCat.PawPass.PawPassMilestone");
        var pawPassItemType = module.Types.FirstOrDefault(t => t.FullName == "BongoCat.PawPass.PawPassItem");
        var steamExchangeType = module.Types.FirstOrDefault(t => t.FullName == "BongoCat.SteamJsonParser.SteamExchange");
        var achievementStatsType = module.Types.FirstOrDefault(t => t.FullName == "BongoCat.Achievements.AchievementStats");
        var steamIdRefType = module.Types.FirstOrDefault(t => t.FullName == "BongoCat.SteamItemIdReference");
        var steamItemRuntimeType = module.Types.FirstOrDefault(t => t.FullName == "BongoCat.SteamItemRuntime");
        var newItemPopupType = module.Types.FirstOrDefault(t => t.FullName == "NewItemPopup");
        var catInventoryType = module.Types.FirstOrDefault(t => t.FullName == "BongoCat.CatInventory");
        var chestExchangerType = module.Types.FirstOrDefault(t => t.FullName == "Steam.ChestExchanger");

        if (dispatcher == null || pawPassMgrType == null || pawPassEntityType == null || pawPassMilestoneType == null ||
            pawPassItemType == null || steamExchangeType == null || achievementStatsType == null || steamIdRefType == null ||
            steamItemRuntimeType == null || newItemPopupType == null || catInventoryType == null || chestExchangerType == null)
        {
            log?.Invoke("  [-] Классы PawPass не найдены в сборке, пропуск Auto-PawPass.");
            return;
        }

        var coreAsm = resolver.Resolve(new AssemblyNameReference("UnityEngine.CoreModule", new Version(0, 0, 0, 0)));
        var mscorlibAsm = resolver.Resolve(new AssemblyNameReference("mscorlib", new Version(4, 0, 0, 0)));
        var heathenAsm = resolver.Resolve(new AssemblyNameReference("Heathen.Steamworks", new Version(0, 0, 0, 0)));
        var swnetAsm = resolver.Resolve(new AssemblyNameReference("com.rlabrecque.steamworks.net", new Version(0, 0, 0, 0)));

        var uObjectType = coreAsm.MainModule.Types.First(t => t.FullName == "UnityEngine.Object");
        var exceptionType = mscorlibAsm.MainModule.Types.First(t => t.FullName == "System.Exception");
        var actionType = mscorlibAsm.MainModule.Types.First(t => t.FullName == "System.Action");
        var openAction2Type = mscorlibAsm.MainModule.Types.First(t => t.FullName == "System.Action`2");
        var openListType = mscorlibAsm.MainModule.Types.First(t => t.FullName == "System.Collections.Generic.List`1");
        var itemDetailType = heathenAsm.MainModule.Types.First(t => t.FullName == "Heathen.SteamworksIntegration.ItemDetail");
        var itemDataType = heathenAsm.MainModule.Types.First(t => t.FullName == "Heathen.SteamworksIntegration.ItemData");
        var steamUserStatsType = swnetAsm.MainModule.Types.First(t => t.FullName == "Steamworks.SteamUserStats");

        var opImplicitRef = module.ImportReference(uObjectType.Methods.First(m => m.Name == "op_Implicit" && m.Parameters.Count == 1));
        var exceptionRef = module.ImportReference(exceptionType);
        var actionInvokeRef = module.ImportReference(actionType.Methods.First(m => m.Name == "Invoke" && m.Parameters.Count == 0));
        var itemDetailRef = module.ImportReference(itemDetailType);
        var itemDetailArrayRef = new ArrayType(itemDetailRef);
        var getDefinitionRef = module.ImportReference(itemDetailType.Methods.First(m => m.Name == "get_Definition" && m.Parameters.Count == 0));
        var itemDataIdFieldRef = module.ImportReference(itemDataType.Fields.First(f => f.Name == "id"));
        var storeStatsRef = module.ImportReference(steamUserStatsType.Methods.First(m => m.Name == "StoreStats" && m.Parameters.Count == 0));

        // Action<bool, ItemDetail[]>::.ctor(object, IntPtr)
        var actionClaimCtorRef = MakeHostInstanceGeneric(
            module,
            openAction2Type.Methods.First(m => m.Name == ".ctor" && m.Parameters.Count == 2),
            module.TypeSystem.Boolean,
            itemDetailArrayRef);

        // List<PawPassMilestone>
        var listMilestoneType = new GenericInstanceType(module.ImportReference(openListType));
        listMilestoneType.GenericArguments.Add(pawPassMilestoneType);
        var listMilestoneCountRef = MakeHostInstanceGeneric(module, openListType.Methods.First(m => m.Name == "get_Count"), pawPassMilestoneType);
        var listMilestoneGetRef = MakeHostInstanceGeneric(module, openListType.Methods.First(m => m.Name == "get_Item"), pawPassMilestoneType);

        // List<PawPassEntity>
        var listPassType = new GenericInstanceType(module.ImportReference(openListType));
        listPassType.GenericArguments.Add(pawPassEntityType);
        var listPassCountRef = MakeHostInstanceGeneric(module, openListType.Methods.First(m => m.Name == "get_Count"), pawPassEntityType);
        var listPassGetRef = MakeHostInstanceGeneric(module, openListType.Methods.First(m => m.Name == "get_Item"), pawPassEntityType);

        // Поля и методы PawPass и инвентаря
        var mgrInstanceField = pawPassMgrType.Fields.FirstOrDefault(f => f.Name == "Instance" && f.IsStatic);
        var mgrInitField = pawPassMgrType.Fields.FirstOrDefault(f => f.Name == "IsInitialized");
        var mgrClaimingAllField = pawPassMgrType.Fields.FirstOrDefault(f => f.Name == "_isClaimingAll");
        var activePassField = pawPassMgrType.Fields.FirstOrDefault(f => f.Name == "ActivePass");
        var selectedPassField = pawPassMgrType.Fields.FirstOrDefault(f => f.Name == "SelectedPass");
        var playablePassesMethod = pawPassMgrType.Methods.FirstOrDefault(m => m.Name == "get_PlayablePasses");
        var resolveActivePassMethod = pawPassMgrType.Methods.FirstOrDefault(m => m.Name == "ResolveActivePass");
        var tapsForMethod = pawPassMgrType.Methods.FirstOrDefault(m => m.Name == "TapsFor" && m.Parameters.Count == 1);
        var dismissHighlightMethod = pawPassMgrType.Methods.FirstOrDefault(m => m.Name == "DismissClaimableHighlight");
        var refreshMethod = pawPassMgrType.Methods.FirstOrDefault(m => m.Name == "Refresh" && m.Parameters.Count == 0);

        var reqTapsField = pawPassEntityType.Fields.FirstOrDefault(f => f.Name == "RequiredTapsPerMilestone");
        var totalMilestonesMethod = pawPassEntityType.Methods.FirstOrDefault(m => m.Name == "get_TotalMilestones");
        var freeKeyField = pawPassEntityType.Fields.FirstOrDefault(f => f.Name == "FreeKey");
        var premKeyField = pawPassEntityType.Fields.FirstOrDefault(f => f.Name == "PremiumKey");
        var freeMilestonesField = pawPassEntityType.Fields.FirstOrDefault(f => f.Name == "FreePassMilestones");
        var premMilestonesField = pawPassEntityType.Fields.FirstOrDefault(f => f.Name == "PremiumPassMilestones");

        var steamItemBaseType = module.Types.FirstOrDefault(t => t.FullName == "BongoCat.SteamJsonParser.SteamItemBase");
        var hasItemMethod = steamItemBaseType?.Methods.FirstOrDefault(m => m.Name == "get_HasItem");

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
            dismissHighlightMethod == null || refreshMethod == null || reqTapsField == null || totalMilestonesMethod == null ||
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

        EnsurePublic(pawPassMgrType);
        EnsurePublic(mgrInstanceField);
        EnsurePublic(mgrInitField);
        EnsurePublic(activePassField);
        EnsurePublic(selectedPassField);
        EnsurePublic(playablePassesMethod);
        EnsurePublic(resolveActivePassMethod);
        EnsurePublic(tapsForMethod);
        EnsurePublic(dismissHighlightMethod);
        EnsurePublic(refreshMethod);
        EnsurePublic(pawPassEntityType);
        EnsurePublic(reqTapsField);
        EnsurePublic(totalMilestonesMethod);
        EnsurePublic(freeKeyField);
        EnsurePublic(premKeyField);
        EnsurePublic(hasItemMethod);
        EnsurePublic(freeMilestonesField);
        EnsurePublic(premMilestonesField);
        EnsurePublic(pawPassMilestoneType);
        EnsurePublic(isUnclaimedMethod);
        EnsurePublic(claimExchangeField);
        EnsurePublic(claimMilestoneMethod);
        EnsurePublic(steamExchangeType);
        EnsurePublic(canExchangeMethod);
        EnsurePublic(pawPassItemType);
        EnsurePublic(isConsumableRewardMethod);
        EnsurePublic(achievementStatsType);
        EnsurePublic(incrementItemsMethod);
        EnsurePublic(idRefInstField);
        EnsurePublic(tryGetItemMethod);
        EnsurePublic(onItemUpdatedField);
        EnsurePublic(isConsumableProp);
        EnsurePublic(newItemPopupType);
        EnsurePublic(popupInstanceField);
        EnsurePublic(showPopupMethod);
        EnsurePublic(catInvInstanceField);
        EnsurePublic(catInvInitField);
        EnsurePublic(catInvUpdateVisualsMethod);
        EnsurePublic(chestIsExchangingField);

        FieldDefinition EnsureStaticField(string name, TypeReference type)
        {
            var existing = pawPassMgrType.Fields.FirstOrDefault(f => f.Name == name);
            if (existing != null) return existing;
            var created = new FieldDefinition(name, FieldAttributes.Public | FieldAttributes.Static, type);
            pawPassMgrType.Fields.Add(created);
            return created;
        }

        var tickField = EnsureStaticField("_autoClaimTick", module.TypeSystem.Int32);
        var busyField = EnsureStaticField("_autoClaimBusy", module.TypeSystem.Boolean);
        var cooldownField = EnsureStaticField("_autoClaimCooldown", module.TypeSystem.Int32);
        var currentMsField = EnsureStaticField("_autoClaimCurrent", pawPassMilestoneType);

        // 1. Callback: OnAutoClaimCompleted(bool success, ItemDetail[] rewards)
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
            il.Emit(OpCodes.Call, opImplicitRef);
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
            il.Emit(OpCodes.Call, opImplicitRef);
            il.Emit(OpCodes.Brfalse, updateMgr);
            il.Emit(OpCodes.Ldsfld, catInvInstanceField);
            il.Emit(OpCodes.Callvirt, catInvUpdateVisualsMethod);

            il.Append(updateMgr);
            il.Emit(OpCodes.Call, opImplicitRef);
            il.Emit(OpCodes.Brfalse, leaveEnd);
            il.Emit(OpCodes.Ldsfld, mgrInstanceField);
            il.Emit(OpCodes.Callvirt, dismissHighlightMethod);
            il.Emit(OpCodes.Ldsfld, mgrInstanceField);
            il.Emit(OpCodes.Callvirt, refreshMethod);

            il.Append(leaveEnd);

            var catchStart = il.Create(OpCodes.Pop);
            il.Append(catchStart);
            il.Emit(OpCodes.Leave, retEnd);

            il.Append(retEnd);

            onCompletedMethod.Body.ExceptionHandlers.Add(new ExceptionHandler(ExceptionHandlerType.Catch)
            {
                CatchType = exceptionRef,
                TryStart = tryStart,
                TryEnd = catchStart,
                HandlerStart = catchStart,
                HandlerEnd = retEnd
            });

            onCompletedMethod.Body.OptimizeMacros();
            pawPassMgrType.Methods.Add(onCompletedMethod);
        }

        // 2. Helper: FindClaimableInList(List<PawPassMilestone> list, int reachedCount) -> PawPassMilestone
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
            il.Emit(OpCodes.Call, opImplicitRef);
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

        // 3. Helper: FindClaimableInPass(PawPassEntity pass) -> PawPassMilestone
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

            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Call, opImplicitRef);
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

            var checkPremTrack = il.Create(OpCodes.Ldarg_0);

            // Проверяем реальное наличие FreeKey в Steam перед обходом бесплатной ветки
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldfld, freeKeyField);
            il.Emit(OpCodes.Call, opImplicitRef);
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

            // Проверяем реальное наличие PremiumKey в Steam перед обходом премиум-ветки (без спама в лог)
            il.Append(checkPremTrack);
            il.Emit(OpCodes.Ldfld, premKeyField);
            il.Emit(OpCodes.Call, opImplicitRef);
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

        // 4. Main: TryAutoClaimPawPass()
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
            il.Emit(OpCodes.Call, opImplicitRef);
            il.Emit(OpCodes.Brfalse, retOut);
            il.Emit(OpCodes.Ldsfld, catInvInstanceField);
            il.Emit(OpCodes.Ldfld, catInvInitField);
            il.Emit(OpCodes.Brfalse, retOut);

            il.Emit(OpCodes.Ldsfld, chestIsExchangingField);
            il.Emit(OpCodes.Brtrue, retOut);

            il.Emit(OpCodes.Ldsfld, mgrInstanceField);
            il.Emit(OpCodes.Stloc, vMgr);
            il.Emit(OpCodes.Ldloc, vMgr);
            il.Emit(OpCodes.Call, opImplicitRef);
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

            il.Append(tryStart);
            il.Emit(OpCodes.Ldfld, activePassField);
            il.Emit(OpCodes.Call, opImplicitRef);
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
            il.Emit(OpCodes.Brfalse, leaveRet);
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
            il.Emit(OpCodes.Br, leaveRet);

            // Нашли готовую награду -> синхронизируем статы в Steam и забираем напрямую без UI-анимаций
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
                CatchType = exceptionRef,
                TryStart = tryStart,
                TryEnd = catchStart,
                HandlerStart = catchStart,
                HandlerEnd = retOut
            });

            mainClaimMethod.Body.OptimizeMacros();
            pawPassMgrType.Methods.Add(mainClaimMethod);
        }

        RegisterScheduledCall(dispatcher, mainClaimMethod);
        log?.Invoke("  [+] PawPassManager.TryAutoClaimPawPass -> фоновый авто-сбор достигнутых наград сезона PawPass");
    }

    private static void PatchMarketIntegration(ModuleDefinition module, DefaultAssemblyResolver resolver, Action<string>? log)
    {
        var steamItemRuntimeType = module.Types.FirstOrDefault(t => t.FullName == "BongoCat.SteamItemRuntime");
        var steamIdRefType = module.Types.FirstOrDefault(t => t.FullName == "BongoCat.SteamItemIdReference");
        var catInventoryType = module.Types.FirstOrDefault(t => t.FullName == "BongoCat.CatInventory");
        var itemExchangeType = module.Types.FirstOrDefault(t => t.FullName == "BongoCat.ItemExchange");
        var itemTooltipType = module.Types.FirstOrDefault(t => t.FullName == "UI.Tooltips.ItemTooltip");
        var newItemPopupType = module.Types.FirstOrDefault(t => t.FullName == "NewItemPopup");
        var qualityCatType = module.Types.FirstOrDefault(t => t.FullName == "BongoCat.SteamJsonParser.QualityCategory");

        if (steamItemRuntimeType == null || steamIdRefType == null || catInventoryType == null ||
            itemExchangeType == null || itemTooltipType == null || newItemPopupType == null || qualityCatType == null)
        {
            log?.Invoke("  [-] Не найдены целевые классы для MarketIntegration.");
            return;
        }

        var coreAsm = resolver.Resolve(new AssemblyNameReference("UnityEngine.CoreModule", new Version(0, 0, 0, 0)));
        var mscorlibAsm = resolver.Resolve(new AssemblyNameReference("mscorlib", new Version(4, 0, 0, 0)));
        var heathenAsm = resolver.Resolve(new AssemblyNameReference("Heathen.Steamworks", new Version(0, 0, 0, 0)));

        var uObjectType = coreAsm.MainModule.Types.First(t => t.FullName == "UnityEngine.Object");
        var applicationType = coreAsm.MainModule.Types.First(t => t.FullName == "UnityEngine.Application");
        var pathType = mscorlibAsm.MainModule.Types.First(t => t.FullName == "System.IO.Path");
        var fileType = mscorlibAsm.MainModule.Types.First(t => t.FullName == "System.IO.File");
        var dateTimeType = mscorlibAsm.MainModule.Types.First(t => t.FullName == "System.DateTime");
        var int32Type = mscorlibAsm.MainModule.Types.First(t => t.FullName == "System.Int32");
        var int64Type = mscorlibAsm.MainModule.Types.First(t => t.FullName == "System.Int64");
        var stringType = mscorlibAsm.MainModule.Types.First(t => t.FullName == "System.String");
        var objectType = mscorlibAsm.MainModule.Types.First(t => t.FullName == "System.Object");
        var exceptionType = mscorlibAsm.MainModule.Types.First(t => t.FullName == "System.Exception");
        var openDictType = mscorlibAsm.MainModule.Types.First(t => t.FullName == "System.Collections.Generic.Dictionary`2");
        var openListType = mscorlibAsm.MainModule.Types.First(t => t.FullName == "System.Collections.Generic.List`1");
        var itemDataType = heathenAsm.MainModule.Types.First(t => t.FullName == "Heathen.SteamworksIntegration.ItemData");

        var opImplicitRef = module.ImportReference(uObjectType.Methods.First(m => m.Name == "op_Implicit" && m.Parameters.Count == 1));
        var persistentDataPathRef = module.ImportReference(applicationType.Methods.First(m => m.Name == "get_persistentDataPath" && m.Parameters.Count == 0));
        var pathCombineRef = module.ImportReference(pathType.Methods.First(m => m.Name == "Combine" && m.Parameters.Count == 2 && m.Parameters[0].ParameterType.FullName == "System.String"));
        var fileExistsRef = module.ImportReference(fileType.Methods.First(m => m.Name == "Exists" && m.Parameters.Count == 1));
        var getLastWriteRef = module.ImportReference(fileType.Methods.First(m => m.Name == "GetLastWriteTime" && m.Parameters.Count == 1));
        var readAllTextRef = module.ImportReference(fileType.Methods.First(m => m.Name == "ReadAllText" && m.Parameters.Count == 1));
        var writeAllTextRef = module.ImportReference(fileType.Methods.First(m => m.Name == "WriteAllText" && m.Parameters.Count == 2 && m.Parameters[1].ParameterType.FullName == "System.String"));

        var dateTimeRef = module.ImportReference(dateTimeType);
        var dtNowRef = module.ImportReference(dateTimeType.Methods.First(m => m.Name == "get_Now" && m.Parameters.Count == 0));
        var dtEqualsRef = module.ImportReference(dateTimeType.Methods.First(m => m.Name == "op_Equality" && m.Parameters.Count == 2));

        var int32ToStringRef = module.ImportReference(int32Type.Methods.First(m => m.Name == "ToString" && m.Parameters.Count == 0));
        var int64ToStringRef = module.ImportReference(int64Type.Methods.First(m => m.Name == "ToString" && m.Parameters.Count == 0));
        var objToStringRef = module.ImportReference(objectType.Methods.First(m => m.Name == "ToString" && m.Parameters.Count == 0));
        var strIsNullOrEmptyRef = module.ImportReference(stringType.Methods.First(m => m.Name == "IsNullOrEmpty" && m.Parameters.Count == 1));
        var strOpEqRef = module.ImportReference(stringType.Methods.First(m => m.Name == "op_Equality" && m.Parameters.Count == 2));
        var strConcat2Ref = module.ImportReference(stringType.Methods.First(m => m.Name == "Concat" && m.Parameters.Count == 2 && m.Parameters[0].ParameterType.FullName == "System.String"));
        var strSplitOptRef = module.ImportReference(stringType.Methods.First(m => m.Name == "Split" && m.Parameters.Count == 2 && m.Parameters[0].ParameterType.FullName == "System.Char"));

        var exceptionRef = module.ImportReference(exceptionType);
        var getTotalQuantityRef = module.ImportReference(itemDataType.Methods.First(m => m.Name == "GetTotalQuantity" && m.Parameters.Count == 0));

        // Dictionary<string, string>
        var dictStrStrType = new GenericInstanceType(module.ImportReference(openDictType));
        dictStrStrType.GenericArguments.Add(module.TypeSystem.String);
        dictStrStrType.GenericArguments.Add(module.TypeSystem.String);
        var dictStrStrCtor = MakeHostInstanceGeneric(module, openDictType.Methods.First(m => m.Name == ".ctor" && m.Parameters.Count == 0), module.TypeSystem.String, module.TypeSystem.String);
        var dictStrStrSet = MakeHostInstanceGeneric(module, openDictType.Methods.First(m => m.Name == "set_Item" && m.Parameters.Count == 2), module.TypeSystem.String, module.TypeSystem.String);
        var dictStrStrTryGet = MakeHostInstanceGeneric(module, openDictType.Methods.First(m => m.Name == "TryGetValue" && m.Parameters.Count == 2), module.TypeSystem.String, module.TypeSystem.String);

        // Dictionary<string, bool>
        var dictStrBoolType = new GenericInstanceType(module.ImportReference(openDictType));
        dictStrBoolType.GenericArguments.Add(module.TypeSystem.String);
        dictStrBoolType.GenericArguments.Add(module.TypeSystem.Boolean);
        var dictStrBoolCtor = MakeHostInstanceGeneric(module, openDictType.Methods.First(m => m.Name == ".ctor" && m.Parameters.Count == 0), module.TypeSystem.String, module.TypeSystem.Boolean);
        var dictStrBoolSet = MakeHostInstanceGeneric(module, openDictType.Methods.First(m => m.Name == "set_Item" && m.Parameters.Count == 2), module.TypeSystem.String, module.TypeSystem.Boolean);
        var dictStrBoolTryGet = MakeHostInstanceGeneric(module, openDictType.Methods.First(m => m.Name == "TryGetValue" && m.Parameters.Count == 2), module.TypeSystem.String, module.TypeSystem.Boolean);

        // List<SteamItemRuntime>
        var listRuntimeCountRef = MakeHostInstanceGeneric(module, openListType.Methods.First(m => m.Name == "get_Count"), steamItemRuntimeType);
        var listRuntimeGetRef = MakeHostInstanceGeneric(module, openListType.Methods.First(m => m.Name == "get_Item"), steamItemRuntimeType);

        // Целевые члены игровых классов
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

        EnsurePublic(steamItemRuntimeType);
        EnsurePublic(steamIdRefType);
        EnsurePublic(catInventoryType);
        EnsurePublic(qualityCatType);
        EnsurePublic(idRefInstField);
        EnsurePublic(tryGetItemMethod);
        EnsurePublic(getIdMethod);
        EnsurePublic(getItemNameMethod);
        EnsurePublic(getIsFavMethod);
        EnsurePublic(runtimeDataField);
        EnsurePublic(qualityField);
        EnsurePublic(itemSlotField);
        EnsurePublic(marketableField);
        EnsurePublic(catInvItemsField);

        var helperType = module.Types.FirstOrDefault(t => t.FullName == "BongoCat.BongoMarketHelper");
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
            var fCheckThrottle = new FieldDefinition("CheckThrottle", FieldAttributes.Public | FieldAttributes.Static, module.TypeSystem.Int32);

            helperType.Fields.Add(fPrices);
            helperType.Fields.Add(fProtected);
            helperType.Fields.Add(fLastCfgTime);
            helperType.Fields.Add(fCheckThrottle);

            // 1. ReloadConfigIfNeeded()
            var mReload = new MethodDefinition(
                "ReloadConfigIfNeeded",
                MethodAttributes.Public | MethodAttributes.Static | MethodAttributes.HideBySig,
                module.TypeSystem.Void);
            mReload.Body.InitLocals = true;
            {
                var vPath = new VariableDefinition(module.TypeSystem.String);
                var vFileDt = new VariableDefinition(dateTimeRef);
                var vNewPrices = new VariableDefinition(dictStrStrType);
                var vNewProt = new VariableDefinition(dictStrBoolType);
                var vLines = new VariableDefinition(new ArrayType(module.TypeSystem.String));
                var vI = new VariableDefinition(module.TypeSystem.Int32);
                var vParts = new VariableDefinition(new ArrayType(module.TypeSystem.String));
                mReload.Body.Variables.Add(vPath);
                mReload.Body.Variables.Add(vFileDt);
                mReload.Body.Variables.Add(vNewPrices);
                mReload.Body.Variables.Add(vNewProt);
                mReload.Body.Variables.Add(vLines);
                mReload.Body.Variables.Add(vI);
                mReload.Body.Variables.Add(vParts);

                var il = mReload.Body.GetILProcessor();
                var retEnd = il.Create(OpCodes.Ret);
                var resetThrottle = il.Create(OpCodes.Ldc_I4_0);

                il.Emit(OpCodes.Ldsfld, fPrices);
                il.Emit(OpCodes.Brfalse, resetThrottle);
                il.Emit(OpCodes.Ldsfld, fCheckThrottle);
                il.Emit(OpCodes.Ldc_I4_1);
                il.Emit(OpCodes.Add);
                il.Emit(OpCodes.Dup);
                il.Emit(OpCodes.Stsfld, fCheckThrottle);
                il.Emit(OpCodes.Ldc_I4_S, (sbyte)15);
                il.Emit(OpCodes.Blt, retEnd);

                il.Append(resetThrottle);
                il.Emit(OpCodes.Stsfld, fCheckThrottle);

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
                    CatchType = exceptionRef,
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

                il.Emit(OpCodes.Ldarg_0);
                var checkName = il.Create(OpCodes.Ldarg_0);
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

            // 5. LogLootDrop(int itemId) -> void
            var mLogDrop = new MethodDefinition(
                "LogLootDrop",
                MethodAttributes.Public | MethodAttributes.Static | MethodAttributes.HideBySig,
                module.TypeSystem.Void);
            mLogDrop.Parameters.Add(new ParameterDefinition("itemId", ParameterAttributes.None, module.TypeSystem.Int32));
            mLogDrop.Body.InitLocals = true;
            {
                var vRt = new VariableDefinition(steamItemRuntimeType);
                var vQty = new VariableDefinition(module.TypeSystem.Int64);
                var vLine = new VariableDefinition(module.TypeSystem.String);
                var vDropPath = new VariableDefinition(module.TypeSystem.String);
                mLogDrop.Body.Variables.Add(vRt);
                mLogDrop.Body.Variables.Add(vQty);
                mLogDrop.Body.Variables.Add(vLine);
                mLogDrop.Body.Variables.Add(vDropPath);

                var il = mLogDrop.Body.GetILProcessor();
                var retEnd = il.Create(OpCodes.Ret);
                var tryStart = il.Create(OpCodes.Ldsfld, idRefInstField);
                var leaveEnd = il.Create(OpCodes.Leave, retEnd);

                il.Append(tryStart);
                il.Emit(OpCodes.Brfalse, leaveEnd);
                il.Emit(OpCodes.Ldsfld, idRefInstField);
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Ldloca, vRt);
                il.Emit(OpCodes.Callvirt, tryGetItemMethod);
                il.Emit(OpCodes.Brfalse, leaveEnd);
                il.Emit(OpCodes.Ldloc, vRt);
                il.Emit(OpCodes.Brfalse, leaveEnd);

                il.Emit(OpCodes.Ldloc, vRt);
                il.Emit(OpCodes.Ldflda, runtimeDataField);
                il.Emit(OpCodes.Call, getTotalQuantityRef);
                il.Emit(OpCodes.Stloc, vQty);

                // Собираем TSV-строку последовательными вызовами String.Concat(string, string)
                il.Emit(OpCodes.Call, dtNowRef);
                il.Emit(OpCodes.Box, dateTimeRef);
                il.Emit(OpCodes.Callvirt, objToStringRef);
                il.Emit(OpCodes.Ldstr, "\t");
                il.Emit(OpCodes.Call, strConcat2Ref);

                il.Emit(OpCodes.Ldarga, mLogDrop.Parameters[0]);
                il.Emit(OpCodes.Call, int32ToStringRef);
                il.Emit(OpCodes.Call, strConcat2Ref);
                il.Emit(OpCodes.Ldstr, "\t");
                il.Emit(OpCodes.Call, strConcat2Ref);

                il.Emit(OpCodes.Ldloc, vRt);
                il.Emit(OpCodes.Callvirt, getItemNameMethod);
                il.Emit(OpCodes.Call, strConcat2Ref);
                il.Emit(OpCodes.Ldstr, "\t");
                il.Emit(OpCodes.Call, strConcat2Ref);

                il.Emit(OpCodes.Ldloc, vRt);
                il.Emit(OpCodes.Ldfld, qualityField);
                il.Emit(OpCodes.Box, qualityCatType);
                il.Emit(OpCodes.Callvirt, objToStringRef);
                il.Emit(OpCodes.Call, strConcat2Ref);
                il.Emit(OpCodes.Ldstr, "\t");
                il.Emit(OpCodes.Call, strConcat2Ref);

                il.Emit(OpCodes.Ldloca, vQty);
                il.Emit(OpCodes.Call, int64ToStringRef);
                il.Emit(OpCodes.Call, strConcat2Ref);
                il.Emit(OpCodes.Ldstr, "\n");
                il.Emit(OpCodes.Call, strConcat2Ref);
                il.Emit(OpCodes.Stloc, vLine);

                il.Emit(OpCodes.Call, persistentDataPathRef);
                il.Emit(OpCodes.Ldstr, "loot_drops.tsv");
                il.Emit(OpCodes.Call, pathCombineRef);
                il.Emit(OpCodes.Stloc, vDropPath);

                var writeNew = il.Create(OpCodes.Ldloc, vDropPath);
                il.Emit(OpCodes.Ldloc, vDropPath);
                il.Emit(OpCodes.Call, fileExistsRef);
                il.Emit(OpCodes.Brfalse, writeNew);

                il.Emit(OpCodes.Ldloc, vDropPath);
                il.Emit(OpCodes.Ldloc, vDropPath);
                il.Emit(OpCodes.Call, readAllTextRef);
                il.Emit(OpCodes.Ldloc, vLine);
                il.Emit(OpCodes.Call, strConcat2Ref);
                il.Emit(OpCodes.Call, writeAllTextRef);
                il.Emit(OpCodes.Br, leaveEnd);

                il.Append(writeNew);
                il.Emit(OpCodes.Ldloc, vLine);
                il.Emit(OpCodes.Call, writeAllTextRef);

                il.Append(leaveEnd);
                var catchStart = il.Create(OpCodes.Pop);
                il.Append(catchStart);
                il.Emit(OpCodes.Leave, retEnd);
                il.Append(retEnd);

                mLogDrop.Body.ExceptionHandlers.Add(new ExceptionHandler(ExceptionHandlerType.Catch)
                {
                    CatchType = exceptionRef,
                    TryStart = tryStart,
                    TryEnd = catchStart,
                    HandlerStart = catchStart,
                    HandlerEnd = retEnd
                });
                mLogDrop.Body.OptimizeMacros();
                helperType.Methods.Add(mLogDrop);
            }

            // 6. ExportInventory(CatInventory inv) -> void
            var mExportInv = new MethodDefinition(
                "ExportInventory",
                MethodAttributes.Public | MethodAttributes.Static | MethodAttributes.HideBySig,
                module.TypeSystem.Void);
            mExportInv.Parameters.Add(new ParameterDefinition("inv", ParameterAttributes.None, catInventoryType));
            mExportInv.Body.InitLocals = true;
            {
                var vAcc = new VariableDefinition(module.TypeSystem.String);
                var vIdx = new VariableDefinition(module.TypeSystem.Int32);
                var vCnt = new VariableDefinition(module.TypeSystem.Int32);
                var vRt = new VariableDefinition(steamItemRuntimeType);
                var vQty = new VariableDefinition(module.TypeSystem.Int64);
                var vId = new VariableDefinition(module.TypeSystem.Int32);
                mExportInv.Body.Variables.Add(vAcc);
                mExportInv.Body.Variables.Add(vIdx);
                mExportInv.Body.Variables.Add(vCnt);
                mExportInv.Body.Variables.Add(vRt);
                mExportInv.Body.Variables.Add(vQty);
                mExportInv.Body.Variables.Add(vId);

                var il = mExportInv.Body.GetILProcessor();
                var retEnd = il.Create(OpCodes.Ret);
                var tryStart = il.Create(OpCodes.Ldarg_0);
                var leaveEnd = il.Create(OpCodes.Leave, retEnd);
                var loopBody = il.Create(OpCodes.Ldarg_0);
                var loopNext = il.Create(OpCodes.Ldloc, vIdx);
                var loopCond = il.Create(OpCodes.Ldloc, vIdx);

                il.Append(tryStart);
                il.Emit(OpCodes.Call, opImplicitRef);
                il.Emit(OpCodes.Brfalse, leaveEnd);
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Ldfld, catInvItemsField);
                il.Emit(OpCodes.Brfalse, leaveEnd);

                il.Emit(OpCodes.Ldstr, "");
                il.Emit(OpCodes.Stloc, vAcc);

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

                il.Emit(OpCodes.Ldloc, vRt);
                il.Emit(OpCodes.Callvirt, getIdMethod);
                il.Emit(OpCodes.Stloc, vId);

                il.Emit(OpCodes.Ldloc, vAcc);
                il.Emit(OpCodes.Ldloca, vId);
                il.Emit(OpCodes.Call, int32ToStringRef);
                il.Emit(OpCodes.Call, strConcat2Ref);
                il.Emit(OpCodes.Ldstr, "\t");
                il.Emit(OpCodes.Call, strConcat2Ref);

                il.Emit(OpCodes.Ldloc, vRt);
                il.Emit(OpCodes.Callvirt, getItemNameMethod);
                il.Emit(OpCodes.Call, strConcat2Ref);
                il.Emit(OpCodes.Ldstr, "\t");
                il.Emit(OpCodes.Call, strConcat2Ref);

                il.Emit(OpCodes.Ldloc, vRt);
                il.Emit(OpCodes.Ldfld, qualityField);
                il.Emit(OpCodes.Box, qualityCatType);
                il.Emit(OpCodes.Callvirt, objToStringRef);
                il.Emit(OpCodes.Call, strConcat2Ref);
                il.Emit(OpCodes.Ldstr, "\t");
                il.Emit(OpCodes.Call, strConcat2Ref);

                var slotOk = il.Create(OpCodes.Call, strConcat2Ref);
                il.Emit(OpCodes.Ldloc, vRt);
                il.Emit(OpCodes.Ldfld, itemSlotField);
                il.Emit(OpCodes.Dup);
                il.Emit(OpCodes.Brtrue, slotOk);
                il.Emit(OpCodes.Pop);
                il.Emit(OpCodes.Ldstr, "");
                il.Append(slotOk);
                il.Emit(OpCodes.Ldstr, "\t");
                il.Emit(OpCodes.Call, strConcat2Ref);

                var mkt0 = il.Create(OpCodes.Ldstr, "0");
                var mktCat = il.Create(OpCodes.Call, strConcat2Ref);
                il.Emit(OpCodes.Ldloc, vRt);
                il.Emit(OpCodes.Ldfld, marketableField);
                il.Emit(OpCodes.Brfalse, mkt0);
                il.Emit(OpCodes.Ldstr, "1");
                il.Emit(OpCodes.Br, mktCat);
                il.Append(mkt0);
                il.Append(mktCat);
                il.Emit(OpCodes.Ldstr, "\t");
                il.Emit(OpCodes.Call, strConcat2Ref);

                var fav0 = il.Create(OpCodes.Ldstr, "0");
                var favCat = il.Create(OpCodes.Call, strConcat2Ref);
                il.Emit(OpCodes.Ldloc, vRt);
                il.Emit(OpCodes.Callvirt, getIsFavMethod);
                il.Emit(OpCodes.Brfalse, fav0);
                il.Emit(OpCodes.Ldstr, "1");
                il.Emit(OpCodes.Br, favCat);
                il.Append(fav0);
                il.Append(favCat);
                il.Emit(OpCodes.Ldstr, "\t");
                il.Emit(OpCodes.Call, strConcat2Ref);

                il.Emit(OpCodes.Ldloca, vQty);
                il.Emit(OpCodes.Call, int64ToStringRef);
                il.Emit(OpCodes.Call, strConcat2Ref);
                il.Emit(OpCodes.Ldstr, "\n");
                il.Emit(OpCodes.Call, strConcat2Ref);
                il.Emit(OpCodes.Stloc, vAcc);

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
                il.Emit(OpCodes.Ldloc, vAcc);
                il.Emit(OpCodes.Call, writeAllTextRef);

                il.Append(leaveEnd);
                var catchStart = il.Create(OpCodes.Pop);
                il.Append(catchStart);
                il.Emit(OpCodes.Leave, retEnd);
                il.Append(retEnd);

                mExportInv.Body.ExceptionHandlers.Add(new ExceptionHandler(ExceptionHandlerType.Catch)
                {
                    CatchType = exceptionRef,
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

        // Хук A: Защита дорогих скинов в ItemExchange.CanSlotDuplicate(SteamItemRuntime item, bool ignoreTab)
        var canSlotDup = itemExchangeType.Methods.FirstOrDefault(m => m.Name == "CanSlotDuplicate" && m.Parameters.Count == 2);
        if (canSlotDup?.HasBody == true &&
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

        // Хук B: Отображение цены и метки защиты при наведении на предмет (ItemTooltip.Show)
        var showTooltip = itemTooltipType.Methods.FirstOrDefault(m =>
            m.Name == "Show" && m.Parameters.Count == 3 && m.Parameters[2].ParameterType.FullName == "BongoCat.SteamItemRuntime");
        if (showTooltip?.HasBody == true)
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
        if (initVisuals?.HasBody == true &&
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

        // Хук D: Запись каждого выпавшего предмета в loot_drops.tsv (NewItemPopup.ShowPopup)
        var showPopup = newItemPopupType.Methods.FirstOrDefault(m => m.Name == "ShowPopup" && m.Parameters.Count == 1);
        if (showPopup?.HasBody == true &&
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

        // Хук E: Экспорт снимка реального инвентаря при каждом обновлении CatInventory.HandleInventoryUpdate
        var handleInvUpdate = catInventoryType.Methods.FirstOrDefault(m => m.Name == "HandleInventoryUpdate");
        if (handleInvUpdate?.HasBody == true &&
            !handleInvUpdate.Body.Instructions.Any(i => i.Operand?.ToString()?.Contains("ExportInventory") == true))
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

        // Первичная синхронизация market_config.tsv из кэша патчера (если кэш уже есть)
        try
        {
            var existingCache = MarketScanner.LoadCache();
            if (existingCache.Prices.Count > 0)
                MarketScanner.WriteGameConfigTsv(existingCache);
        }
        catch { }

        log?.Invoke("  [+] BongoMarketHelper -> защита дорогих скинов от крафта, цены ТП в тултипах и логгер лута активны");
    }

    public static void StartWatcher(string assemblyPath, Action<string> log, CancellationToken cancellationToken, PatchOptions? options = null)
    {
        options ??= new PatchOptions();
        string managedDir = Path.GetDirectoryName(assemblyPath)!;
        string targetFile = Path.GetFileName(assemblyPath);

        log($"[i] Steam Update Guardian запущен. Отслеживание изменений в: {managedDir}");

        using var watcher = new FileSystemWatcher(managedDir, targetFile);
        watcher.NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.FileName;

        DateTime lastPatchTime = DateTime.MinValue;

        FileSystemEventHandler onChange = (sender, e) =>
        {
            if (DateTime.Now - lastPatchTime < TimeSpan.FromSeconds(3)) return;

            log($"[!] Замечено изменение файла {targetFile} (возможно обновление игры в Steam)!");
            Thread.Sleep(1500);

            if (!CheckIfPatched(assemblyPath))
            {
                log("[*] Сборка вернулась к оригинальной. Автоматическое применение патча...");
                if (ApplyPatch(assemblyPath, log, options))
                {
                    lastPatchTime = DateTime.Now;
                    log("[V] Авто-патч успешно завершён!");
                }
            }
            else
            {
                log("[i] Сборка уже пропатчена, повторное применение не требуется.");
            }
        };

        watcher.Changed += onChange;
        watcher.Created += onChange;
        watcher.EnableRaisingEvents = true;

        while (!cancellationToken.IsCancellationRequested)
        {
            Thread.Sleep(500);
        }

        log("[i] Steam Update Guardian остановлен.");
    }
}
