using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using Mono.Cecil;
using Mono.Cecil.Cil;

namespace BongoCatPatcher;

public static class PatcherCore
{
    private static readonly IPatchModule[] Modules =
    [
        new CoreUnlocksPatch(),
        new AutoChestPatch(),
        new AutoPromoPatch(),
        new AutoExchangePatch(),
        new AutoPawPassPatch(),
        new MarketIntegrationPatch()
    ];

    public static string? ResolveGameExePath(string? customPath = null, Action<string>? log = null) =>
        GameLocator.ResolveGameExePath(customPath, log);

    public static string? ResolveAssemblyPath(string? customPath = null, Action<string>? log = null) =>
        GameLocator.ResolveAssemblyPath(customPath, log);

    public static List<string> GetSteamLibraryFolders() =>
        GameLocator.GetSteamLibraryFolders();

    public static PatchStatus GetPatchStatus(string assemblyPath)
    {
        try
        {
            if (!File.Exists(assemblyPath))
                return PatchStatus.Unpatched;

            string managedDir = Path.GetDirectoryName(assemblyPath)!;
            using var resolver = new DefaultAssemblyResolver();
            resolver.AddSearchDirectory(managedDir);

            using var asm = AssemblyDefinition.ReadAssembly(assemblyPath, new ReaderParameters { AssemblyResolver = resolver });
            var module = asm.MainModule;

            var runtimeType = module.Types.FirstOrDefault(t => t.FullName == "BongoCat.SteamItemRuntime");
            var isOwned = runtimeType?.Methods.FirstOrDefault(m => m.Name == "get_IsOwned");
            bool isPatched = isOwned is { HasBody: true } &&
                             isOwned.Body.Instructions.Count >= 2 &&
                             isOwned.Body.Instructions[0].OpCode == OpCodes.Ldc_I4_1 &&
                             isOwned.Body.Instructions[1].OpCode == OpCodes.Ret;

            if (!isPatched)
                return PatchStatus.Unpatched;

            var shopType = module.Types.FirstOrDefault(t => t.FullName == "BongoCat.Shop");
            var promoType = module.Types.FirstOrDefault(t => t.FullName == "Steam.PromoItemChecker");
            var exchangeType = module.Types.FirstOrDefault(t => t.FullName == "BongoCat.ItemExchange");
            var pawPassType = module.Types.FirstOrDefault(t => t.FullName == "BongoCat.PawPass.PawPassManager");

            bool autoChest = shopType?.Methods.Any(m => m.Name == "TryAutoOpenChest") == true;
            bool autoPromo = promoType?.Methods.Any(m => m.Name == "TryAutoGrantPromos") == true;
            bool autoExchange = exchangeType?.Methods.Any(m => m.Name == "TryAutoExchangeDuplicates") == true;
            bool autoPawPass = pawPassType?.Methods.Any(m => m.Name == "TryAutoClaimPawPass") == true;
            bool marketInt = module.Types.Any(t => t.FullName == "BongoCat.BongoMarketHelper");

            var chestMode = AutoChestMode.BothAlternating;
            var modeGetter = shopType?.Methods.FirstOrDefault(m => m.Name == "GetAutoChestMode" && m.HasBody);
            if (modeGetter != null && modeGetter.Body.Instructions.Count > 0)
            {
                chestMode = modeGetter.Body.Instructions[0].OpCode.Code switch
                {
                    Code.Ldc_I4_1 => AutoChestMode.CosmeticsOnly,
                    Code.Ldc_I4_2 => AutoChestMode.EmotesOnly,
                    _ => AutoChestMode.BothAlternating
                };
            }

            return new PatchStatus(true, autoChest, autoPromo, autoExchange, autoPawPass, marketInt, chestMode);
        }
        catch
        {
            return PatchStatus.Unpatched;
        }
    }

    public static bool CheckIfPatched(string assemblyPath) => GetPatchStatus(assemblyPath).IsPatched;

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

        string[] primaryCandidates =
        [
            Path.Combine(managedDir, "Assembly-CSharp.dll.clean.bak"),
            Path.Combine(managedDir, "Assembly-CSharp.dll.bak")
        ];

        string[] versionedBackups = Directory.Exists(managedDir)
            ? Directory.GetFiles(managedDir, "Assembly-CSharp.dll.*.clean.bak")
            : [];

        string? sourceBackup = primaryCandidates.Concat(versionedBackups)
            .Where(File.Exists)
            .FirstOrDefault(p => targetMvid == null || ReadModuleMvid(p) == targetMvid)
            ?? primaryCandidates.FirstOrDefault(File.Exists);

        if (sourceBackup == null)
        {
            log?.Invoke("[-] Файл резервной копии не найден! (Assembly-CSharp.dll.clean.bak отсутствует)");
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
        options ??= PatchOptions.LoadSaved();
        options.Save();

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
                catch
                {
                    // Proceed in-place if clean copy is temporarily locked
                }
            }
        }

        using var resolver = new DefaultAssemblyResolver();
        resolver.AddSearchDirectory(managedDir);

        try
        {
            using var assembly = AssemblyDefinition.ReadAssembly(assemblyPath, new ReaderParameters
            {
                AssemblyResolver = resolver,
                ReadWrite = true
            });

            var ctx = new PatchContext(assembly.MainModule, resolver, options);

            foreach (var patchModule in Modules)
            {
                if (patchModule.IsEnabled(options))
                {
                    patchModule.Apply(ctx, log);
                }
            }

            assembly.Write();
            log?.Invoke("[V] Сборка Assembly-CSharp.dll успешно сохранена!");

            EnsureModsDirectory(assemblyPath, log);
            return true;
        }
        catch (Exception ex)
        {
            log?.Invoke($"[-] Ошибка модификации или сохранения сборки: {ex.Message}");
            return false;
        }
    }

    public static string EnsureModsDirectory(string assemblyPath, Action<string>? log = null)
    {
        try
        {
            string? gameRoot = GameLocator.GetGameRootFromAssemblyPath(assemblyPath);
            if (string.IsNullOrEmpty(gameRoot))
                return string.Empty;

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
            gameExePath = GameLocator.ResolveGameExePath(null, log);
        }

        if (string.IsNullOrEmpty(gameExePath) || !File.Exists(gameExePath))
        {
            log?.Invoke("[-] Не удалось найти исполняемый файл BongoCat.exe!");
            return false;
        }

        log?.Invoke($"[>] Запуск игры: {gameExePath}");
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = gameExePath,
                Arguments = extraArgs is { Length: > 0 } ? string.Join(' ', extraArgs) : string.Empty,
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

    public static void StartWatcher(string assemblyPath, Action<string> log, CancellationToken cancellationToken, PatchOptions? options = null)
    {
        options ??= PatchOptions.LoadSaved();
        string managedDir = Path.GetDirectoryName(assemblyPath)!;
        string targetFile = Path.GetFileName(assemblyPath);

        log($"[i] Steam Update Guardian запущен. Отслеживание изменений в: {managedDir}");

        using var watcher = new FileSystemWatcher(managedDir, targetFile)
        {
            NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.FileName
        };

        DateTime lastPatchTime = DateTime.MinValue;

        void OnFileChanged(object sender, FileSystemEventArgs e)
        {
            if (DateTime.UtcNow - lastPatchTime < TimeSpan.FromSeconds(3)) return;

            log($"[!] Замечено изменение файла {targetFile} (возможно обновление игры в Steam)!");
            Thread.Sleep(1500);

            if (!CheckIfPatched(assemblyPath))
            {
                log("[*] Сборка вернулась к оригинальной. Автоматическое применение патча...");
                if (ApplyPatch(assemblyPath, log, options))
                {
                    lastPatchTime = DateTime.UtcNow;
                    log("[V] Авто-патч успешно завершён!");
                }
            }
            else
            {
                log("[i] Сборка уже пропатчена, повторное применение не требуется.");
            }
        }

        watcher.Changed += OnFileChanged;
        watcher.Created += OnFileChanged;
        watcher.EnableRaisingEvents = true;

        cancellationToken.WaitHandle.WaitOne();
        log("[i] Steam Update Guardian остановлен.");
    }
}
