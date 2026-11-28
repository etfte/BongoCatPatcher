using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace BongoCatPatcher;

public static partial class GameLocator
{
    public const int BongoCatAppId = 3419430;
    public const string BongoCatAppIdString = "3419430";
    public const string GameExeName = "BongoCat.exe";
    public const string TargetAssemblyName = "Assembly-CSharp.dll";

    private static readonly string[] FallbackSteamRoots =
    [
        @"D:\SteamLibrary",
        @"C:\Program Files (x86)\Steam",
        @"C:\SteamLibrary",
        @"E:\SteamLibrary"
    ];

    [GeneratedRegex(@"""path""\s+""([^""]+)""", RegexOptions.CultureInvariant)]
    private static partial Regex LibraryPathRegex();

    [GeneratedRegex(@"""(7656\d{13})""\s*\{([^}]*)\}", RegexOptions.CultureInvariant)]
    private static partial Regex LoginUserBlockRegex();

    [GeneratedRegex(@"""MostRecent""\s*""1""", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex MostRecentFlagRegex();

    public static string GetBongoCatPersistentDir()
    {
        string userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string dir = Path.Combine(userProfile, "AppData", "LocalLow", "Irox Games", "BongoCat");
        Directory.CreateDirectory(dir);
        return dir;
    }

    public static string GetPatcherSettingsJsonPath() => Path.Combine(GetBongoCatPersistentDir(), "patcher_settings.json");
    public static string GetMarketCacheJsonPath() => Path.Combine(GetBongoCatPersistentDir(), "market_cache.json");
    public static string GetGameMarketConfigTsvPath() => Path.Combine(GetBongoCatPersistentDir(), "market_config.tsv");
    public static string GetGameInventoryExportTsvPath() => Path.Combine(GetBongoCatPersistentDir(), "inventory_export.tsv");
    public static string GetLootDropsTsvPath() => Path.Combine(GetBongoCatPersistentDir(), "loot_drops.tsv");

    public static string? GetSteamRootPath()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam");
            if (key?.GetValue("SteamPath") is string steamPath && !string.IsNullOrWhiteSpace(steamPath))
            {
                string normalized = steamPath.Replace('/', '\\');
                if (Directory.Exists(normalized))
                    return normalized;
            }
        }
        catch
        {
            // Ignore registry errors
        }

        const string defaultSteam = @"C:\Program Files (x86)\Steam";
        return Directory.Exists(defaultSteam) ? defaultSteam : null;
    }

    public static List<string> GetSteamLibraryFolders()
    {
        var folders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        string? steamRoot = GetSteamRootPath();
        if (!string.IsNullOrEmpty(steamRoot))
        {
            folders.Add(steamRoot);
            try
            {
                string vdfPath = Path.Combine(steamRoot, "steamapps", "libraryfolders.vdf");
                if (File.Exists(vdfPath))
                {
                    string content = File.ReadAllText(vdfPath);
                    foreach (Match match in LibraryPathRegex().Matches(content))
                    {
                        if (match.Groups.Count > 1)
                        {
                            string libPath = match.Groups[1].Value.Replace(@"\\", @"\");
                            if (Directory.Exists(libPath))
                                folders.Add(libPath);
                        }
                    }
                }
            }
            catch
            {
                // Ignore unreadable VDF
            }
        }

        foreach (string fallback in FallbackSteamRoots)
        {
            if (Directory.Exists(fallback))
                folders.Add(fallback);
        }

        return folders.ToList();
    }

    public static List<string> FindSteamLocalConfigFiles()
    {
        var results = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void ScanUserdataRoot(string? root)
        {
            if (string.IsNullOrEmpty(root)) return;
            string userdataDir = Path.Combine(root, "userdata");
            if (!Directory.Exists(userdataDir)) return;

            try
            {
                foreach (string userDir in Directory.GetDirectories(userdataDir))
                {
                    string cfg = Path.Combine(userDir, "config", "localconfig.vdf");
                    if (File.Exists(cfg) && seen.Add(cfg))
                        results.Add(cfg);
                }
            }
            catch
            {
                // Ignore locked userdata dirs
            }
        }

        ScanUserdataRoot(GetSteamRootPath());
        ScanUserdataRoot(@"C:\Program Files (x86)\Steam");

        return results;
    }

    public static long? DetectActiveSteamId64()
    {
        try
        {
            using var activeKey = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam\ActiveProcess");
            if (activeKey?.GetValue("ActiveUser") is int activeUser && activeUser > 0)
            {
                return 76561197960265728L + (uint)activeUser;
            }
        }
        catch
        {
            // Fallback to loginusers.vdf
        }

        try
        {
            string? steamRoot = GetSteamRootPath();
            if (!string.IsNullOrEmpty(steamRoot))
            {
                string loginVdf = Path.Combine(steamRoot, "config", "loginusers.vdf");
                if (File.Exists(loginVdf))
                {
                    string vdf = File.ReadAllText(loginVdf);
                    long? fallbackId = null;
                    foreach (Match m in LoginUserBlockRegex().Matches(vdf))
                    {
                        if (long.TryParse(m.Groups[1].Value, out long sid))
                        {
                            fallbackId ??= sid;
                            if (MostRecentFlagRegex().IsMatch(m.Groups[2].Value))
                                return sid;
                        }
                    }
                    return fallbackId;
                }
            }
        }
        catch
        {
            // Ignore VDF parse errors
        }

        return null;
    }

    public static string? ResolveGameExePath(string? customPath = null, Action<string>? log = null)
    {
        if (!string.IsNullOrWhiteSpace(customPath))
        {
            string clean = customPath.Trim('\"', '\'');
            if (File.Exists(clean))
            {
                string fileName = Path.GetFileName(clean);
                if (fileName.Equals(GameExeName, StringComparison.OrdinalIgnoreCase))
                    return clean;

                if (fileName.Equals(TargetAssemblyName, StringComparison.OrdinalIgnoreCase))
                {
                    string exeCandidate = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(clean)!, "..", "..", GameExeName));
                    if (File.Exists(exeCandidate))
                        return exeCandidate;
                }
            }
            else if (Directory.Exists(clean))
            {
                string inRoot = Path.Combine(clean, GameExeName);
                if (File.Exists(inRoot)) return inRoot;

                string inSub = Path.Combine(clean, "BongoCat", GameExeName);
                if (File.Exists(inSub)) return inSub;
            }
        }

        foreach (string library in GetSteamLibraryFolders())
        {
            string checkPath = Path.Combine(library, "steamapps", "common", "BongoCat", GameExeName);
            if (File.Exists(checkPath))
                return checkPath;
        }

        return null;
    }

    public static string? ResolveAssemblyPath(string? customPath = null, Action<string>? log = null)
    {
        if (!string.IsNullOrWhiteSpace(customPath))
        {
            string clean = customPath.Trim('\"', '\'');
            if (File.Exists(clean))
            {
                string fileName = Path.GetFileName(clean);
                if (fileName.Equals(TargetAssemblyName, StringComparison.OrdinalIgnoreCase))
                    return clean;

                if (fileName.Equals(GameExeName, StringComparison.OrdinalIgnoreCase))
                {
                    string managedDll = Path.Combine(Path.GetDirectoryName(clean)!, "BongoCat_Data", "Managed", TargetAssemblyName);
                    if (File.Exists(managedDll))
                        return managedDll;
                }
            }
            else if (Directory.Exists(clean))
            {
                string inRoot = Path.Combine(clean, TargetAssemblyName);
                if (File.Exists(inRoot)) return inRoot;

                string inManaged = Path.Combine(clean, "BongoCat_Data", "Managed", TargetAssemblyName);
                if (File.Exists(inManaged)) return inManaged;

                string inDirectManaged = Path.Combine(clean, "Managed", TargetAssemblyName);
                if (File.Exists(inDirectManaged)) return inDirectManaged;
            }
        }

        log?.Invoke("[*] Поиск Bongo Cat через реестр Steam и библиотеки...");

        foreach (string library in GetSteamLibraryFolders())
        {
            string checkPath = Path.Combine(library, "steamapps", "common", "BongoCat", "BongoCat_Data", "Managed", TargetAssemblyName);
            if (File.Exists(checkPath))
            {
                log?.Invoke($"[+] Игра найдена в библиотеке Steam: {library}");
                return checkPath;
            }
        }

        return null;
    }

    public static string? GetGameRootFromAssemblyPath(string assemblyPath)
    {
        try
        {
            string? managedDir = Path.GetDirectoryName(assemblyPath);
            if (string.IsNullOrEmpty(managedDir)) return null;
            return Directory.GetParent(managedDir)?.Parent?.FullName;
        }
        catch
        {
            return null;
        }
    }
}
