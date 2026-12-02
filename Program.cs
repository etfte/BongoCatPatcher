using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace BongoCatPatcher;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;

        // 1. Steam Launch Hook: автоматическая проверка и восстановление патча после обновлений игры
        if (args.Length > 0 && args[0].Equals("--steam-launch", StringComparison.OrdinalIgnoreCase))
        {
            string? gameExe = args.Length > 1 ? args[1] : null;
            string[] extraArgs = args.Length > 2 ? args.Skip(2).ToArray() : [];

            static void SafeLog(string msg)
            {
                try { Console.WriteLine(msg); } catch { }
            }

            string? resolvedExe = GameLocator.ResolveGameExePath(gameExe, SafeLog);
            string? asmPath = GameLocator.ResolveAssemblyPath(resolvedExe ?? gameExe);
            if (!string.IsNullOrEmpty(asmPath) && File.Exists(asmPath) && !PatcherCore.CheckIfPatched(asmPath))
            {
                SafeLog("[*] Обнаружено обновление сборки Bongo Cat — автоматическое переприменение патча...");
                PatcherCore.ApplyPatch(asmPath, SafeLog, PatchOptions.LoadSaved());
            }

            return PatcherCore.LaunchGame(resolvedExe ?? gameExe, extraArgs, SafeLog) ? 0 : 1;
        }

        var savedDefaults = PatchOptions.LoadSaved();
        string? customPath = null;
        bool isRestore = false;
        bool isStatusCheck = false;
        bool isWatch = false;
        bool isLaunch = false;
        bool isMarketScan = false;
        bool isOpenMarketGui = false;
        bool isInstallSteamHook = false;
        bool isRemoveSteamHook = false;
        bool forceCli = false;
        bool forceGui = false;

        bool autoOpenChests = savedDefaults.AutoOpenChests;
        bool autoGrantPromos = savedDefaults.AutoGrantPromos;
        bool autoExchangeDuplicates = savedDefaults.AutoExchangeDuplicates;
        bool autoClaimPawPass = savedDefaults.AutoClaimPawPass;
        bool marketIntegration = savedDefaults.MarketIntegration;
        AutoChestMode chestMode = savedDefaults.ChestMode;

        for (int i = 0; i < args.Length; i++)
        {
            switch (args[i].ToLowerInvariant())
            {
                case "-h" or "--help":
                    PrintBanner();
                    PrintHelp();
                    return 0;
                case "-g" or "--gui":
                    forceGui = true;
                    break;
                case "--cli":
                    forceCli = true;
                    break;
                case "-m" or "--market":
                    isMarketScan = true;
                    break;
                case "--market-gui":
                    isOpenMarketGui = true;
                    break;
                case "-w" or "--watch":
                    isWatch = true;
                    break;
                case "-r" or "--restore" or "--uninstall":
                    isRestore = true;
                    break;
                case "-s" or "--status" or "--check":
                    isStatusCheck = true;
                    break;
                case "-l" or "--launch":
                    isLaunch = true;
                    break;
                case "--install-steam-hook":
                    isInstallSteamHook = true;
                    break;
                case "--remove-steam-hook":
                    isRemoveSteamHook = true;
                    break;
                case "--no-auto-chest":
                    autoOpenChests = false;
                    break;
                case "--auto-chest":
                    autoOpenChests = true;
                    break;
                case "--no-auto-promo":
                    autoGrantPromos = false;
                    break;
                case "--auto-promo":
                    autoGrantPromos = true;
                    break;
                case "--no-auto-exchange":
                    autoExchangeDuplicates = false;
                    break;
                case "--auto-exchange":
                    autoExchangeDuplicates = true;
                    break;
                case "--no-auto-pawpass":
                    autoClaimPawPass = false;
                    break;
                case "--auto-pawpass":
                    autoClaimPawPass = true;
                    break;
                case "--no-market-guard":
                    marketIntegration = false;
                    break;
                case "--market-guard":
                    marketIntegration = true;
                    break;
                case "--chest-mode":
                    if (i + 1 < args.Length)
                    {
                        chestMode = args[++i].ToLowerInvariant() switch
                        {
                            "cosmetics" or "normal" or "1" => AutoChestMode.CosmeticsOnly,
                            "emotes" or "emote" or "2" => AutoChestMode.EmotesOnly,
                            _ => AutoChestMode.BothAlternating
                        };
                    }
                    else
                    {
                        Console.ForegroundColor = ConsoleColor.Red;
                        Console.WriteLine("[-] Ошибка: параметр --chest-mode требует значения (both | cosmetics | emotes).");
                        Console.ResetColor();
                        return 1;
                    }
                    break;
                case "-p" or "--path":
                    if (i + 1 < args.Length)
                    {
                        customPath = args[++i];
                    }
                    else
                    {
                        Console.ForegroundColor = ConsoleColor.Red;
                        Console.WriteLine("[-] Ошибка: параметр --path требует указания пути.");
                        Console.ResetColor();
                        return 1;
                    }
                    break;
            }
        }

        if (isOpenMarketGui)
        {
            ApplicationConfiguration.Initialize();
            Application.Run(new MarketForm());
            return 0;
        }

        if (forceGui || (args.Length == 0 && !forceCli && !isMarketScan))
        {
            ApplicationConfiguration.Initialize();
            Application.Run(new PatcherForm());
            return 0;
        }

        PrintBanner();

        static void LogCli(string msg)
        {
            Console.ForegroundColor = msg switch
            {
                _ when msg.StartsWith("[-]", StringComparison.Ordinal) => ConsoleColor.Red,
                _ when msg.StartsWith("[+]", StringComparison.Ordinal) || msg.StartsWith("[V]", StringComparison.Ordinal) => ConsoleColor.Green,
                _ when msg.StartsWith("[!]", StringComparison.Ordinal) => ConsoleColor.Yellow,
                _ when msg.StartsWith("[*]", StringComparison.Ordinal) || msg.StartsWith("[i]", StringComparison.Ordinal) => ConsoleColor.Cyan,
                _ => ConsoleColor.Gray
            };

            Console.WriteLine(msg);
            Console.ResetColor();
        }

        if (isMarketScan)
            return RunMarketScanCli(LogCli);

        if (isInstallSteamHook)
        {
            string currentExe = Environment.ProcessPath ?? Application.ExecutablePath;
            return SteamIntegration.InstallSteamLaunchHook(currentExe, LogCli) ? 0 : 1;
        }

        if (isRemoveSteamHook)
            return SteamIntegration.RemoveSteamLaunchHook(LogCli) ? 0 : 1;

        if (isLaunch)
        {
            string? gameExe = PatcherCore.ResolveGameExePath(customPath, LogCli);
            return PatcherCore.LaunchGame(gameExe, null, LogCli) ? 0 : 1;
        }

        string? assemblyPath = PatcherCore.ResolveAssemblyPath(customPath, LogCli);
        if (assemblyPath == null || !File.Exists(assemblyPath))
        {
            LogCli("[-] Не удалось найти файл Assembly-CSharp.dll!");
            LogCli("    Укажите путь вручную с помощью параметра: --path \"<путь к папке BongoCat>\"");
            return 1;
        }

        var status = PatcherCore.GetPatchStatus(assemblyPath);
        var options = new PatchOptions(autoOpenChests, autoGrantPromos, autoExchangeDuplicates, autoClaimPawPass, marketIntegration, chestMode);

        if (isStatusCheck)
        {
            Console.WriteLine();
            LogCli($"[STATUS] Сборка: {(status.IsPatched ? "ПРОПАТЧЕНА (все скины, экипировка, Календарь и PawPass разблокированы)" : "ОРИГИНАЛЬНАЯ / ЧИСТАЯ")}");
            LogCli($"[STATUS] Авто-открытие сундуков 24/7: {(status.AutoOpenChests ? $"АКТИВНО ({status.ChestMode.ToDisplayName()}, работает при скрытой иконке)" : "ВЫКЛЮЧЕНО")}");
            LogCli($"[STATUS] Авто-выдача промо-предметов Steam: {(status.AutoGrantPromos ? "АКТИВНО" : "ВЫКЛЮЧЕНО")}");
            LogCli($"[STATUS] Авто-крафт дубликатов (10 -> выше): {(status.AutoExchangeDuplicates ? "АКТИВНО" : "ВЫКЛЮЧЕНО")}");
            LogCli($"[STATUS] Авто-сбор наград PawPass: {(status.AutoClaimPawPass ? "АКТИВНО" : "ВЫКЛЮЧЕНО")}");
            LogCli($"[STATUS] Цены ТП в игре, лог дропов и крафт-защита: {(status.MarketIntegration ? "АКТИВНО" : "ВЫКЛЮЧЕНО")}");
            LogCli($"[STATUS] Steam Launch Hook: {(SteamIntegration.IsSteamHookInstalled() ? "АКТИВЕН" : "НЕ АКТИВЕН")}");
            return 0;
        }

        if (isRestore)
            return PatcherCore.Restore(assemblyPath, LogCli) ? 0 : 1;

        if (isWatch)
        {
            using var cts = new CancellationTokenSource();
            Console.CancelKeyPress += (_, e) =>
            {
                e.Cancel = true;
                cts.Cancel();
            };

            LogCli("[*] Запуск в режиме защиты от обновлений Steam (нажмите Ctrl+C для выхода)...");
            PatcherCore.StartWatcher(assemblyPath, LogCli, cts.Token, options);
            return 0;
        }

        if (status.IsPatched)
            LogCli("[!] Сборка уже пропатчена. Применяем актуальную конфигурацию модулей...");

        if (PatcherCore.ApplyPatch(assemblyPath, LogCli, options))
        {
            Console.WriteLine();
            LogCli($"[V] Патч успешно применён! Активно модулей: {PatcherCore.GetPatchStatus(assemblyPath).EnabledAutomationsCount}/5.");
            return 0;
        }

        return 1;
    }

    private static int RunMarketScanCli(Action<string> log)
    {
        try
        {
            var sw = Stopwatch.StartNew();
            var cache = MarketScanner.LoadCache();
            var cur = MarketScanner.GetCurrencyById(cache.CurrencyId);
            cache = MarketScanner.RefreshMarketPricesAsync(cache, cur, msg => log($"[*] {msg}")).GetAwaiter().GetResult();
            var (rows, src) = MarketScanner.LoadInventoryValuationAsync(cache).GetAwaiter().GetResult();
            sw.Stop();

            double gross = rows.Sum(r => r.TotalBuyerValue);
            double net = rows.Sum(r => r.TotalSellerNet);
            double dupesNet = rows.Sum(r => r.DuplicatesSellerNet);
            int protectedCount = rows.Count(r => r.IsProtectedFromCraft);

            Console.WriteLine();
            log($"[+] Время сканирования и оценки: {sw.Elapsed.TotalSeconds:F2} сек.");
            log($"[+] Источник инвентаря: {src}");
            log($"[+] Полная стоимость по ценам ТП: {MarketScanner.FormatMoney(gross, cur)}");
            log($"[+] Чистыми на кошелёк Steam (-13%): {MarketScanner.FormatMoney(net, cur)}");
            log($"[+] Чистыми за лишние дубликаты (>1 шт.): {MarketScanner.FormatMoney(dupesNet, cur)}");
            log($"[+] Защищено дорогих позиций от крафта (>= {MarketScanner.FormatMoney(cache.MaxCraftPriceThreshold, cur)}): {protectedCount}");

            Console.WriteLine("\nТоп-10 самых дорогих предметов вашего инвентаря:");
            foreach (var r in rows.Where(x => x.Marketable).OrderByDescending(x => x.TotalBuyerValue).Take(10))
            {
                string tag = r.IsProtectedFromCraft ? " [ЗАЩИЩЁН]" : string.Empty;
                Console.WriteLine($"  • {r.Name} x{r.Quantity} ({r.Rarity}) — {MarketScanner.FormatMoney(r.UnitBuyerPrice, cur)} / шт. | Всего: {MarketScanner.FormatMoney(r.TotalBuyerValue, cur)}{tag}");
            }

            var drops = MarketScanner.LoadDropHistory(cache);
            if (drops.Count > 0)
            {
                Console.WriteLine($"\nПоследние дропы из лога ({drops.Count} шт., всего чистыми {MarketScanner.FormatMoney(drops.Sum(d => d.UnitSellerNet), cur)}):");
                foreach (var d in drops.Take(5))
                    Console.WriteLine($"  [{d.Timestamp}] {d.ItemName} ({d.Rarity}) — {MarketScanner.FormatMoney(d.UnitBuyerPrice, cur)}");
            }

            return 0;
        }
        catch (Exception ex)
        {
            log($"[-] Ошибка сканирования ТП Steam: {ex.Message}");
            return 1;
        }
    }

    private static void PrintBanner()
    {
        Console.ForegroundColor = ConsoleColor.Magenta;
        Console.WriteLine(@"
=====================================================
       Bongo Cat Patcher & Steam Market Scanner      
        Skins, Automations & Market Valuation        
=====================================================
");
        Console.ResetColor();
    }

    private static void PrintHelp()
    {
        Console.WriteLine("Использование: BongoCatPatcher [ОПЦИИ]");
        Console.WriteLine();
        Console.WriteLine("Опции:");
        Console.WriteLine("  --gui, -g                 Открыть главное окно патчера (по умолчанию)");
        Console.WriteLine("  --market-gui              Открыть сразу окно Сканера цен ТП Steam и лога дропов");
        Console.WriteLine("  -m, --market              Сканировать цены ТП Steam и оценить инвентарь в консоли");
        Console.WriteLine("  --cli                     Принудительный режим командной строки");
        Console.WriteLine("  -l, --launch              Запустить Bongo Cat напрямую");
        Console.WriteLine("  --steam-launch <exe>      Режим запуска для Steam Launch Options (с авто-проверкой патча)");
        Console.WriteLine("  --install-steam-hook      Привязать запуск через утилиту в Steam");
        Console.WriteLine("  --remove-steam-hook       Удалить привязку из Steam");
        Console.WriteLine("  -p, --path <путь>         Указать путь к папке игры или к Assembly-CSharp.dll");
        Console.WriteLine("  -s, --status              Проверить статус сборки и всех 5 модулей");
        Console.WriteLine("  -r, --restore             Восстановить оригинальную сборку из резервной копии");
        Console.WriteLine("  -w, --watch               Запустить Steam Update Guardian (мониторинг)");
        Console.WriteLine("  --auto-chest / --no-auto-chest       Включить/отключить авто-открытие сундуков 24/7");
        Console.WriteLine("  --chest-mode <both|cosmetics|emotes> Режим авто-сундуков: оба 50/50 (по умолч.), косметика или эмоции");
        Console.WriteLine("  --auto-promo / --no-auto-promo       Включить/отключить авто-выдачу промо-предметов Steam");
        Console.WriteLine("  --auto-exchange / --no-auto-exchange Включить/отключить авто-крафт дубликатов");
        Console.WriteLine("  --auto-pawpass / --no-auto-pawpass   Включить/отключить авто-сбор наград PawPass");
        Console.WriteLine("  --market-guard / --no-market-guard   Включить/отключить цены ТП, лог дропов и крафт-защиту");
        Console.WriteLine("  -h, --help                Показать эту справку");
    }
}
