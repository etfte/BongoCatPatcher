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
        bool isInstallSteamHook = false;
        bool isRemoveSteamHook = false;
        bool forceCli = false;
        bool forceGui = false;

        bool autoOpenChests = true;
        bool autoGrantPromos = true;
        bool autoExchangeDuplicates = true;
        bool autoClaimPawPass = true;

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

        // If no arguments or explicitly asked for GUI, launch Windows Forms UI
        if (forceGui || (args.Length == 0 && !forceCli))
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
        var options = new PatchOptions(autoOpenChests, autoGrantPromos, autoExchangeDuplicates, autoClaimPawPass);

        if (isStatusCheck)
        {
            Console.WriteLine();
            logCli($"[STATUS] Сборка: {(status.IsPatched ? "ПРОПАТЧЕНА (все скины, экипировка и PawPass разблокированы)" : "ОРИГИНАЛЬНАЯ / ЧИСТАЯ")}");
            logCli($"[STATUS] Авто-открытие сундуков 24/7: {(status.AutoOpenChests ? "АКТИВНО" : "ВЫКЛЮЧЕНО")}");
            logCli($"[STATUS] Авто-выдача промо-предметов Steam: {(status.AutoGrantPromos ? "АКТИВНО" : "ВЫКЛЮЧЕНО")}");
            logCli($"[STATUS] Авто-крафт дубликатов (10 -> выше): {(status.AutoExchangeDuplicates ? "АКТИВНО" : "ВЫКЛЮЧЕНО")}");
            logCli($"[STATUS] Авто-сбор наград PawPass: {(status.AutoClaimPawPass ? "АКТИВНО" : "ВЫКЛЮЧЕНО")}");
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
            logCli($"[V] Патч успешно применён! Активно фоновых модулей: {PatcherCore.GetPatchStatus(assemblyPath).EnabledAutomationsCount}/4.");
            return 0;
        }

        return 1;
    }

    static void PrintBanner()
    {
        Console.ForegroundColor = ConsoleColor.Magenta;
        Console.WriteLine(@"
=====================================================
            Bongo Cat Assembly Patcher               
        Skins, Cosmetics & Steam Automations         
=====================================================
");
        Console.ResetColor();
    }

    static void PrintHelp()
    {
        Console.WriteLine("Использование: BongoCatPatcher [ОПЦИИ]");
        Console.WriteLine();
        Console.WriteLine("Опции:");
        Console.WriteLine("  --gui, -g                 Открыть графический интерфейс (по умолчанию при даблклике)");
        Console.WriteLine("  --cli                     Принудительный режим командной строки");
        Console.WriteLine("  -l, --launch              Запустить Bongo Cat напрямую");
        Console.WriteLine("  --steam-launch <exe>      Режим запуска для Steam Launch Options");
        Console.WriteLine("  --install-steam-hook      Привязать запуск через утилиту в Steam");
        Console.WriteLine("  --remove-steam-hook       Удалить привязку из Steam");
        Console.WriteLine("  -p, --path <путь>         Указать путь к папке игры или к Assembly-CSharp.dll");
        Console.WriteLine("  -s, --status              Проверить статус сборки и модулей автоматизации");
        Console.WriteLine("  -r, --restore             Восстановить оригинальную сборку из резервной копии");
        Console.WriteLine("  -w, --watch               Запустить Steam Update Guardian (мониторинг)");
        Console.WriteLine("  --no-auto-chest           Отключить авто-открытие сундуков 24/7");
        Console.WriteLine("  --no-auto-promo           Отключить авто-выдачу секретных промо-предметов Steam");
        Console.WriteLine("  --no-auto-exchange        Отключить авто-крафт дубликатов (10 -> редкость выше)");
        Console.WriteLine("  --no-auto-pawpass         Отключить авто-сбор достигнутых наград PawPass");
        Console.WriteLine("  -h, --help                Показать эту справку");
        Console.WriteLine();
        Console.WriteLine("Примеры:");
        Console.WriteLine("  BongoCatPatcher --launch              # Запустить игру");
        Console.WriteLine("  BongoCatPatcher --cli                 # Применить полный патч (все 4 авто-модуля)");
        Console.WriteLine("  BongoCatPatcher --cli --restore       # Восстановить оригинальную сборку");
        Console.WriteLine("  BongoCatPatcher --cli --status        # Проверить статус сборки");
    }
}
