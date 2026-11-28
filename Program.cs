using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Forms;

namespace BongoCatPatcher;

class Program
{
    [STAThread]
    static int Main(string[] args)
    {
        Console.OutputEncoding = System.Text.Encoding.UTF8;

        // 1. Steam Launch: Fast & Direct
        if (args.Length > 0 && args[0].Equals("--steam-launch", StringComparison.OrdinalIgnoreCase))
        {
            string? gameExe = args.Length > 1 ? args[1] : null;
            string[] extraArgs = args.Length > 2 ? args.Skip(2).ToArray() : Array.Empty<string>();

            Action<string> log = msg =>
            {
                try { Console.WriteLine(msg); } catch { }
            };

            bool launched = PatcherCore.LaunchGame(gameExe, extraArgs, log);
            return launched ? 0 : 1;
        }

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

        bool autoOpenChests = true;
        bool autoGrantPromos = true;
        bool autoExchangeDuplicates = true;
        bool autoClaimPawPass = true;
        bool marketIntegration = true;

        for (int i = 0; i < args.Length; i++)
        {
            string arg = args[i].ToLowerInvariant();
            if (arg is "-h" or "--help")
            {
                PrintBanner();
                PrintHelp();
                return 0;
            }
            if (arg is "-g" or "--gui") forceGui = true;
            else if (arg is "--cli") forceCli = true;
            else if (arg is "-m" or "--market") isMarketScan = true;
            else if (arg is "--market-gui") isOpenMarketGui = true;
            else if (arg is "-w" or "--watch") isWatch = true;
            else if (arg is "-r" or "--restore" or "--uninstall") isRestore = true;
            else if (arg is "-s" or "--status" or "--check") isStatusCheck = true;
            else if (arg is "-l" or "--launch") isLaunch = true;
            else if (arg is "--install-steam-hook") isInstallSteamHook = true;
            else if (arg is "--remove-steam-hook") isRemoveSteamHook = true;
            else if (arg is "--no-auto-chest") autoOpenChests = false;
            else if (arg is "--auto-chest") autoOpenChests = true;
            else if (arg is "--no-auto-promo") autoGrantPromos = false;
            else if (arg is "--auto-promo") autoGrantPromos = true;
            else if (arg is "--no-auto-exchange") autoExchangeDuplicates = false;
            else if (arg is "--auto-exchange") autoExchangeDuplicates = true;
            else if (arg is "--no-auto-pawpass") autoClaimPawPass = false;
            else if (arg is "--auto-pawpass") autoClaimPawPass = true;
            else if (arg is "--no-market-guard") marketIntegration = false;
            else if (arg is "--market-guard") marketIntegration = true;
            else if (arg is "-p" or "--path")
            {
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
            }
        }

        if (isOpenMarketGui)
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new MarketForm());
            return 0;
        }

        // If no arguments or explicitly asked for GUI, launch Windows Forms UI
        if (forceGui || (args.Length == 0 && !forceCli && !isMarketScan))
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new PatcherForm());
            return 0;
        }

        PrintBanner();

        Action<string> logCli = msg =>
        {
            if (msg.StartsWith("[-]")) Console.ForegroundColor = ConsoleColor.Red;
            else if (msg.StartsWith("[+]") || msg.StartsWith("[V]")) Console.ForegroundColor = ConsoleColor.Green;
            else if (msg.StartsWith("[!]")) Console.ForegroundColor = ConsoleColor.Yellow;
            else if (msg.StartsWith("[*]") || msg.StartsWith("[i]")) Console.ForegroundColor = ConsoleColor.Cyan;
            else Console.ForegroundColor = ConsoleColor.Gray;

            Console.WriteLine(msg);
            Console.ResetColor();
        };

        if (isMarketScan)
        {
            return RunMarketScanCli(logCli);
        }

        if (isInstallSteamHook)
        {
            string currentExe = Environment.ProcessPath ?? Application.ExecutablePath;
            return SteamIntegration.InstallSteamLaunchHook(currentExe, logCli) ? 0 : 1;
        }

        if (isRemoveSteamHook)
        {
            return SteamIntegration.RemoveSteamLaunchHook(logCli) ? 0 : 1;
        }

        if (isLaunch)
        {
            string? gameExe = PatcherCore.ResolveGameExePath(customPath, logCli);
            return PatcherCore.LaunchGame(gameExe, null, logCli) ? 0 : 1;
        }

        string? assemblyPath = PatcherCore.ResolveAssemblyPath(customPath, logCli);
        if (assemblyPath == null || !File.Exists(assemblyPath))
        {
            logCli("[-] Не удалось найти файл Assembly-CSharp.dll!");
            logCli("    Укажите путь вручную с помощью параметра: --path \"<путь к папке BongoCat>\"");
            return 1;
        }

        var status = PatcherCore.GetPatchStatus(assemblyPath);
        var options = new PatchOptions(autoOpenChests, autoGrantPromos, autoExchangeDuplicates, autoClaimPawPass, marketIntegration);

        if (isStatusCheck)
        {
            Console.WriteLine();
            logCli($"[STATUS] Сборка: {(status.IsPatched ? "ПРОПАТЧЕНА (все скины, экипировка и PawPass разблокированы)" : "ОРИГИНАЛЬНАЯ / ЧИСТАЯ")}");
            logCli($"[STATUS] Авто-открытие сундуков 24/7: {(status.AutoOpenChests ? "АКТИВНО" : "ВЫКЛЮЧЕНО")}");
            logCli($"[STATUS] Авто-выдача промо-предметов Steam: {(status.AutoGrantPromos ? "АКТИВНО" : "ВЫКЛЮЧЕНО")}");
            logCli($"[STATUS] Авто-крафт дубликатов (10 -> выше): {(status.AutoExchangeDuplicates ? "АКТИВНО" : "ВЫКЛЮЧЕНО")}");
            logCli($"[STATUS] Авто-сбор наград PawPass: {(status.AutoClaimPawPass ? "АКТИВНО" : "ВЫКЛЮЧЕНО")}");
            logCli($"[STATUS] Цены ТП в игре, лог дропов и крафт-защита: {(status.MarketIntegration ? "АКТИВНО" : "ВЫКЛЮЧЕНО")}");
            bool hookInstalled = SteamIntegration.IsSteamHookInstalled();
            logCli($"[STATUS] Steam Launch Hook: {(hookInstalled ? "АКТИВЕН" : "НЕ АКТИВЕН")}");
            return 0;
        }

        if (isRestore)
        {
            return PatcherCore.Restore(assemblyPath, logCli) ? 0 : 1;
        }

        if (isWatch)
        {
            var cts = new CancellationTokenSource();
            Console.CancelKeyPress += (s, e) =>
            {
                e.Cancel = true;
                cts.Cancel();
            };

            logCli("[*] Запуск в режиме защиты от обновлений Steam (нажмите Ctrl+C для выхода)...");
            PatcherCore.StartWatcher(assemblyPath, logCli, cts.Token, options);
            return 0;
        }

        if (status.IsPatched)
        {
            logCli("[!] Сборка уже пропатчена. Применяем актуальную конфигурацию модулей...");
        }

        bool success = PatcherCore.ApplyPatch(assemblyPath, logCli, options);
        if (success)
        {
            Console.WriteLine();
            logCli($"[V] Патч успешно применён! Активно модулей: {PatcherCore.GetPatchStatus(assemblyPath).EnabledAutomationsCount}/5.");
            return 0;
        }

        return 1;
    }

    static int RunMarketScanCli(Action<string> log)
    {
        try
        {
            var cache = MarketScanner.LoadCache();
            var cur = MarketScanner.GetCurrencyById(cache.CurrencyId);
            cache = MarketScanner.RefreshMarketPricesAsync(cache, cur, msg => log($"[*] {msg}")).GetAwaiter().GetResult();
            var (rows, src) = MarketScanner.LoadInventoryValuationAsync(cache).GetAwaiter().GetResult();

            double gross = rows.Sum(r => r.TotalBuyerValue);
            double net = rows.Sum(r => r.TotalSellerNet);
            double dupesNet = rows.Sum(r => r.DuplicatesSellerNet);
            int protectedCount = rows.Count(r => r.IsProtectedFromCraft);

            Console.WriteLine();
            log($"[+] Источник инвентаря: {src}");
            log($"[+] Полная стоимость по ценам ТП: {MarketScanner.FormatMoney(gross, cur)}");
            log($"[+] Чистыми на кошелёк Steam (-13%): {MarketScanner.FormatMoney(net, cur)}");
            log($"[+] Чистыми за лишние дубликаты (>1 шт.): {MarketScanner.FormatMoney(dupesNet, cur)}");
            log($"[+] Защищено дорогих позиций от крафта (>= {MarketScanner.FormatMoney(cache.MaxCraftPriceThreshold, cur)}): {protectedCount}");

            Console.WriteLine("\nТоп-10 самых дорогих предметов вашего инвентаря:");
            foreach (var r in rows.Where(x => x.Marketable).OrderByDescending(x => x.TotalBuyerValue).Take(10))
            {
                string tag = r.IsProtectedFromCraft ? " [ЗАЩИЩЁН]" : "";
                Console.WriteLine($"  • {r.Name} x{r.Quantity} ({r.Rarity}) — {MarketScanner.FormatMoney(r.UnitBuyerPrice, cur)} / шт. | Всего: {MarketScanner.FormatMoney(r.TotalBuyerValue, cur)}{tag}");
            }

            var drops = MarketScanner.LoadDropHistory(cache);
            if (drops.Count > 0)
            {
                Console.WriteLine($"\nПоследние дропы из лога ({drops.Count} шт., всего чистыми {MarketScanner.FormatMoney(drops.Sum(d => d.UnitSellerNet), cur)}):");
                foreach (var d in drops.Take(5))
                {
                    Console.WriteLine($"  [{d.Timestamp}] {d.ItemName} ({d.Rarity}) — {MarketScanner.FormatMoney(d.UnitBuyerPrice, cur)}");
                }
            }
            return 0;
        }
        catch (Exception ex)
        {
            log($"[-] Ошибка сканирования ТП Steam: {ex.Message}");
            return 1;
        }
    }

    static void PrintBanner()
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

    static void PrintHelp()
    {
        Console.WriteLine("Использование: BongoCatPatcher [ОПЦИИ]");
        Console.WriteLine();
        Console.WriteLine("Опции:");
        Console.WriteLine("  --gui, -g                 Открыть главное окно патчера (по умолчанию)");
        Console.WriteLine("  --market-gui              Открыть сразу окно Сканера цен ТП Steam и лога дропов");
        Console.WriteLine("  -m, --market              Сканировать цены ТП Steam и оценить инвентарь в консоли");
        Console.WriteLine("  --cli                     Принудительный режим командной строки");
        Console.WriteLine("  -l, --launch              Запустить Bongo Cat напрямую");
        Console.WriteLine("  --steam-launch <exe>      Режим запуска для Steam Launch Options");
        Console.WriteLine("  --install-steam-hook      Привязать запуск через утилиту в Steam");
        Console.WriteLine("  --remove-steam-hook       Удалить привязку из Steam");
        Console.WriteLine("  -p, --path <путь>         Указать путь к папке игры или к Assembly-CSharp.dll");
        Console.WriteLine("  -s, --status              Проверить статус сборки и всех 5 модулей");
        Console.WriteLine("  -r, --restore             Восстановить оригинальную сборку из резервной копии");
        Console.WriteLine("  -w, --watch               Запустить Steam Update Guardian (мониторинг)");
        Console.WriteLine("  --no-auto-chest           Отключить авто-открытие сундуков 24/7");
        Console.WriteLine("  --no-auto-promo           Отключить авто-выдачу секретных промо-предметов Steam");
        Console.WriteLine("  --no-auto-exchange        Отключить авто-крафт дубликатов (10 -> редкость выше)");
        Console.WriteLine("  --no-auto-pawpass         Отключить авто-сбор достигнутых наград PawPass");
        Console.WriteLine("  --no-market-guard         Отключить внутриигровые цены ТП, лог дропов и крафт-защиту");
        Console.WriteLine("  -h, --help                Показать эту справку");
    }
}
