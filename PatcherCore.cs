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

    public static bool CheckIfPatched(string assemblyPath)
    {
        try
        {
            string managedDir = Path.GetDirectoryName(assemblyPath)!;
            using var resolver = new DefaultAssemblyResolver();
            resolver.AddSearchDirectory(managedDir);

            using var asm = AssemblyDefinition.ReadAssembly(assemblyPath, new ReaderParameters { AssemblyResolver = resolver });
            var type = asm.MainModule.Types.FirstOrDefault(t => t.FullName == "BongoCat.SteamItemRuntime");
            var isOwned = type?.Methods.FirstOrDefault(m => m.Name == "get_IsOwned");
            if (isOwned == null || isOwned.Body.Instructions.Count < 2) return false;

            return isOwned.Body.Instructions[0].OpCode == OpCodes.Ldc_I4_1 &&
                   isOwned.Body.Instructions[1].OpCode == OpCodes.Ret;
        }
        catch
        {
            return false;
        }
    }

    public static bool CheckAutoChestPatched(string assemblyPath)
    {
        try
        {
            string managedDir = Path.GetDirectoryName(assemblyPath)!;
            using var resolver = new DefaultAssemblyResolver();
            resolver.AddSearchDirectory(managedDir);

            using var asm = AssemblyDefinition.ReadAssembly(assemblyPath, new ReaderParameters { AssemblyResolver = resolver });
            var shopType = asm.MainModule.Types.FirstOrDefault(t => t.FullName == "BongoCat.Shop");
            return shopType?.Methods.Any(m => m.Name == "TryAutoOpenChest") == true;
        }
        catch
        {
            return false;
        }
    }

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

        // Также учитываем версионные чистые бэкапы (Assembly-CSharp.dll.*.clean.bak)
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

    public static bool ApplyPatch(string assemblyPath, Action<string>? log = null, bool autoOpenChests = true)
    {
        string managedDir = Path.GetDirectoryName(assemblyPath)!;
        string backupPath = Path.Combine(managedDir, "Assembly-CSharp.dll.bak");
        string cleanBackupPath = Path.Combine(managedDir, "Assembly-CSharp.dll.clean.bak");

        bool alreadyPatched = CheckIfPatched(assemblyPath);
        Guid? currentMvid = ReadModuleMvid(assemblyPath);

        if (!alreadyPatched)
        {
            // Текущая сборка на диске — чистый официальный оригинал актуальной версии Steam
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
            // Если сборка уже пропатчена, накатываем поверх чистого оригинала ТОЙ ЖЕ версии (по MVID),
            // чтобы переключение опций (например, вкл/выкл авто-сундуков) работало чисто и обратимо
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

            // Инициализация IsNew = false в конструкторе, чтобы открытые скины не считались новыми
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
        if (autoOpenChests)
        {
            PatchAutoOpenChests(module, resolver, log);
        }

        // Без накрутки монет (оригинальный баланс остаётся нетронутым)

        try
        {
            assembly.Write();
            log?.Invoke("[V] Сборка Assembly-CSharp.dll успешно сохранена!");

            // Prepare Mods/Skins directory
            EnsureModsDirectory(assemblyPath, log);

            return true;
        }
        catch (Exception ex)
        {
            log?.Invoke($"[-] Ошибка сохранения сборки: {ex.Message}");
            return false;
        }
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
            var start = isNewInst.Previous.Previous; // ldarg.0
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
            normalShopField.IsPublic = true;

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

            // Патчим OpenChest: замена первого ldarg.0 (хост StartCoroutine) на GetSafeRunner(this)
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

            // Патчим повторную попытку (retry) в DisplayClass ExchangeWhenReady
            foreach (var nested in chestExchangerType.NestedTypes)
            {
                foreach (var nm in nested.Methods.Where(m => m.HasBody))
                {
                    var startCoroInst = nm.Body.Instructions.FirstOrDefault(i =>
                        (i.OpCode == OpCodes.Call || i.OpCode == OpCodes.Callvirt) &&
                        i.Operand?.ToString()?.Contains("StartCoroutine") == true);
                    if (startCoroInst == null) continue;

                    // Ищем первую пару ldarg.0; ldfld <>4__this перед вызовом ExchangeWhenReady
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

        // B. Защита Vfx.PricePaid.Animate(int) при авто-скрытии счётчика (AutoHideCounter / GamingMode)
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

        // C. Подавление модального окна ошибки Steam в фоне (!Application.isFocused), так как игра сама делает ретрай через 60 сек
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

        // D. Инъекция метода Shop.TryAutoOpenChest() и подключение к ежесекундному таймеру и триггеру тапов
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

        // Открываем доступ ко всем межклассовым полям и методам для CLR верификации без FieldAccessException/MethodAccessException
        settingsInstanceField.IsPublic = true;
        isExchangingField.IsPublic = true;
        waitingForServerField.IsPublic = true;
        canGetShownChestMethod.IsPublic = true;
        buyMethod.IsPublic = true;

        var tryAutoMethod = shopType.Methods.FirstOrDefault(m => m.Name == "TryAutoOpenChest");
        if (tryAutoMethod == null)
        {
            tryAutoMethod = new MethodDefinition(
                "TryAutoOpenChest",
                MethodAttributes.Public | MethodAttributes.HideBySig,
                module.TypeSystem.Void);

            var il = tryAutoMethod.Body.GetILProcessor();
            var retInst = il.Create(OpCodes.Ret);

            // 1. SettingsManager.Instance != null
            il.Emit(OpCodes.Ldsfld, settingsInstanceField);
            il.Emit(OpCodes.Call, opImplicitRef);
            il.Emit(OpCodes.Brfalse, retInst);

            // 2. !this._openingChest
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldfld, openingChestField);
            il.Emit(OpCodes.Brtrue, retInst);

            // 3. !ChestExchanger.IsExchanging (защита от одновременного обмена двух сундуков)
            il.Emit(OpCodes.Ldsfld, isExchangingField);
            il.Emit(OpCodes.Brtrue, retInst);

            // 4. this._shopItem != null && !this._shopItem._waitingForServer
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldfld, shopItemField);
            il.Emit(OpCodes.Call, opImplicitRef);
            il.Emit(OpCodes.Brfalse, retInst);

            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldfld, shopItemField);
            il.Emit(OpCodes.Ldfld, waitingForServerField);
            il.Emit(OpCodes.Brtrue, retInst);

            // 5. this.CanGetShownChest (ChestIsReady && CanAffordChest && включен тип сундука в настройках)
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Call, canGetShownChestMethod);
            il.Emit(OpCodes.Brfalse, retInst);

            // 6. Покупка и открытие сундука
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldfld, shopItemField);
            il.Emit(OpCodes.Callvirt, buyMethod);

            il.Append(retInst);
            tryAutoMethod.Body.OptimizeMacros();
            shopType.Methods.Add(tryAutoMethod);
        }

        // Хук 1: Ежесекундная проверка в корутине Shop.<TimerUpdate>d__::MoveNext() перед yield return true
        var timerStateMachine = shopType.NestedTypes.FirstOrDefault(nt => nt.Name.StartsWith("<TimerUpdate>d__"));
        var moveNext = timerStateMachine?.Methods.FirstOrDefault(m => m.Name == "MoveNext");
        var stateThisField = timerStateMachine?.Fields.FirstOrDefault(f => f.Name == "<>4__this");
        if (moveNext?.HasBody == true && stateThisField != null &&
            !moveNext.Body.Instructions.Any(i => i.Operand?.ToString()?.Contains("TryAutoOpenChest") == true))
        {
            // Ищем финальную пару ldc.i4.1; ret сразу после записи <>1__state = 1 (WaitForSecondsRealtime)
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

        // Хук 2: Мгновенная реакция в ShopItem.CheckAffordable() при достижении нужного числа тапов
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

    public static void StartWatcher(string assemblyPath, Action<string> log, CancellationToken cancellationToken, bool autoOpenChests = true)
    {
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
            Thread.Sleep(1500); // Даем Steam закончить запись

            if (!CheckIfPatched(assemblyPath))
            {
                log("[*] Сборка вернулась к оригинальной. Автоматическое применение патча...");
                if (ApplyPatch(assemblyPath, log, autoOpenChests))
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
