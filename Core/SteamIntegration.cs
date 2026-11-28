using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;

namespace BongoCatPatcher;

public static partial class SteamIntegration
{
    public const string BongoCatAppId = GameLocator.BongoCatAppIdString;

    [GeneratedRegex(@"""3419430""\s*\{[^}]*""LaunchOptions""\s*""([^""]*)""", RegexOptions.CultureInvariant)]
    private static partial Regex ExistingLaunchOptionsRegex();

    [GeneratedRegex(@"""3419430""\s*\{", RegexOptions.CultureInvariant)]
    private static partial Regex AppBlockHeaderRegex();

    [GeneratedRegex(@"\t*""LaunchOptions""\s*""[^""]*--steam-launch[^""]*""\r?\n?", RegexOptions.CultureInvariant)]
    private static partial Regex RemoveSteamLaunchOptionRegex();

    public static string GetRecommendedLaunchOption(string patcherExePath) =>
        $"\"{patcherExePath}\" --steam-launch %command%";

    public static List<string> FindLocalConfigFiles() =>
        GameLocator.FindSteamLocalConfigFiles();

    public static bool IsSteamHookInstalled(string? patcherExePath = null)
    {
        string? exeFileName = string.IsNullOrEmpty(patcherExePath) ? null : Path.GetFileName(patcherExePath);

        foreach (string cfg in FindLocalConfigFiles())
        {
            try
            {
                string text = File.ReadAllText(cfg);
                if (text.Contains(BongoCatAppId, StringComparison.Ordinal) &&
                    text.Contains("--steam-launch", StringComparison.OrdinalIgnoreCase))
                {
                    if (exeFileName == null || text.Contains(exeFileName, StringComparison.OrdinalIgnoreCase))
                        return true;
                }
            }
            catch
            {
                // Ignore inaccessible VDF
            }
        }

        return false;
    }

    public static bool InstallSteamLaunchHook(string patcherExePath, Action<string>? log = null)
    {
        var configs = FindLocalConfigFiles();
        if (configs.Count == 0)
        {
            log?.Invoke("[-] Файлы конфигурации Steam (localconfig.vdf) не найдены!");
            return false;
        }

        string launchOptionValue = GetRecommendedLaunchOption(patcherExePath);
        string escapedVal = launchOptionValue.Replace("\\", "\\\\").Replace("\"", "\\\"");
        bool anySuccess = false;

        foreach (string cfg in configs)
        {
            try
            {
                string text = File.ReadAllText(cfg);
                string backup = cfg + ".bak";
                if (!File.Exists(backup))
                    File.Copy(cfg, backup, overwrite: false);

                if (ExistingLaunchOptionsRegex().IsMatch(text))
                {
                    text = ExistingLaunchOptionsRegex().Replace(
                        text,
                        $"\"{BongoCatAppId}\"\n\t\t\t{{\n\t\t\t\t\"LaunchOptions\"\t\t\"{escapedVal}\"");
                }
                else if (text.Contains($"\"{BongoCatAppId}\"", StringComparison.Ordinal))
                {
                    text = AppBlockHeaderRegex().Replace(
                        text,
                        $"\"{BongoCatAppId}\"\n\t\t\t{{\n\t\t\t\t\"LaunchOptions\"\t\t\"{escapedVal}\"");
                }
                else
                {
                    int appsIdx = text.IndexOf("\"apps\"", StringComparison.Ordinal);
                    if (appsIdx >= 0)
                    {
                        int openBrace = text.IndexOf('{', appsIdx);
                        if (openBrace >= 0)
                        {
                            string entry = $"\n\t\t\t\"{BongoCatAppId}\"\n\t\t\t{{\n\t\t\t\t\"LaunchOptions\"\t\t\"{escapedVal}\"\n\t\t\t}}";
                            text = text.Insert(openBrace + 1, entry);
                        }
                    }
                }

                File.WriteAllText(cfg, text);
                log?.Invoke($"[+] Параметр запуска Steam успешно установлен в: {cfg}");
                anySuccess = true;
            }
            catch (Exception ex)
            {
                log?.Invoke($"[-] Ошибка при настройке {cfg}: {ex.Message}");
            }
        }

        if (anySuccess)
        {
            log?.Invoke("[V] Steam Hook активен: при запуске Bongo Cat из Steam сборка будет автоматически проверяться и патчиться!");
        }

        return anySuccess;
    }

    public static bool RemoveSteamLaunchHook(Action<string>? log = null)
    {
        bool anySuccess = false;

        foreach (string cfg in FindLocalConfigFiles())
        {
            try
            {
                string text = File.ReadAllText(cfg);
                if (RemoveSteamLaunchOptionRegex().IsMatch(text))
                {
                    text = RemoveSteamLaunchOptionRegex().Replace(text, string.Empty);
                    File.WriteAllText(cfg, text);
                    log?.Invoke($"[+] Параметр авто-запуска удалён из: {cfg}");
                    anySuccess = true;
                }
            }
            catch (Exception ex)
            {
                log?.Invoke($"[-] Ошибка при очистке {cfg}: {ex.Message}");
            }
        }

        return anySuccess;
    }
}
