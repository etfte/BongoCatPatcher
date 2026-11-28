using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace BongoCatPatcher;

public record CurrencyOption(int Id, string Code, string Symbol, string Suffix, double FallbackUsdRate)
{
    public override string ToString() => $"{Code} ({Symbol})";
}

public class MarketPriceEntry
{
    public string HashName { get; set; } = string.Empty;
    public double SellerSubtotalUsd { get; set; }
    public double BuyerPriceUsd { get; set; }
    public int SellOrders { get; set; }
    public double BuyerPriceLocal { get; set; }
    public double SellerNetLocal { get; set; }
    public string FormattedBuyerPrice { get; set; } = string.Empty;
}

public class MarketCacheData
{
    public int CurrencyId { get; set; } = 5; // RUB
    public string CurrencyCode { get; set; } = "RUB";
    public string CurrencySuffix { get; set; } = "руб.";
    public double UsdToLocalRate { get; set; } = 82.0;
    public bool ProtectExpensiveFromCraft { get; set; } = true;
    public double MaxCraftPriceThreshold { get; set; } = 10.0;
    public DateTime LastUpdatedUtc { get; set; } = DateTime.MinValue;
    public Dictionary<string, MarketPriceEntry> Prices { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

public class InventoryValuationRow
{
    public string Name { get; set; } = string.Empty;
    public string HashName { get; set; } = string.Empty;
    public string Rarity { get; set; } = string.Empty;
    public string Slot { get; set; } = string.Empty;
    public int Quantity { get; set; }
    public int DuplicateCount => Math.Max(0, Quantity - 1);
    public bool Marketable { get; set; }
    public bool IsFavorite { get; set; }
    public double UnitBuyerPrice { get; set; }
    public double UnitSellerNet { get; set; }
    public double TotalBuyerValue => Math.Round(UnitBuyerPrice * Quantity, 2);
    public double TotalSellerNet => Math.Round(UnitSellerNet * Quantity, 2);
    public double DuplicatesSellerNet => Math.Round(UnitSellerNet * DuplicateCount, 2);
    public int MarketListings { get; set; }
    public bool IsProtectedFromCraft { get; set; }
}

public class LootDropRow
{
    public string Timestamp { get; set; } = string.Empty;
    public int ItemId { get; set; }
    public string ItemName { get; set; } = string.Empty;
    public string Rarity { get; set; } = string.Empty;
    public long TotalAfterDrop { get; set; }
    public double UnitBuyerPrice { get; set; }
    public double UnitSellerNet { get; set; }
}

public static class MarketScanner
{
    public const int BongoCatAppId = 3419430;

    public static readonly CurrencyOption[] SupportedCurrencies =
    {
        new(5,  "RUB", "₽", "руб.", 82.0),
        new(37, "KZT", "₸", "₸",    495.0),
        new(18, "UAH", "₴", "₴",    41.5),
        new(1,  "USD", "$", "$",    1.0),
        new(3,  "EUR", "€", "€",    0.92)
    };

    private static readonly HttpClient Http = CreateHttpClient();

    private static HttpClient CreateHttpClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 Chrome/130.0.0.0");
        client.DefaultRequestHeaders.TryAddWithoutValidation("Accept-Language", "ru-RU,ru;q=0.9,en-US;q=0.8");
        return client;
    }

    public static string GetBongoCatPersistentDir()
    {
        string userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string dir = Path.Combine(userProfile, "AppData", "LocalLow", "Irox Games", "BongoCat");
        Directory.CreateDirectory(dir);
        return dir;
    }

    public static string GetMarketCacheJsonPath() => Path.Combine(GetBongoCatPersistentDir(), "market_cache.json");
    public static string GetGameMarketConfigTsvPath() => Path.Combine(GetBongoCatPersistentDir(), "market_config.tsv");
    public static string GetGameInventoryExportTsvPath() => Path.Combine(GetBongoCatPersistentDir(), "inventory_export.tsv");
    public static string GetLootDropsTsvPath() => Path.Combine(GetBongoCatPersistentDir(), "loot_drops.tsv");

    public static CurrencyOption GetCurrencyById(int id) =>
        SupportedCurrencies.FirstOrDefault(c => c.Id == id) ?? SupportedCurrencies[0];

    public static string FormatMoney(double amount, CurrencyOption currency)
    {
        if (currency.Id == 1)
            return $"${amount.ToString("F2", CultureInfo.InvariantCulture)}";
        if (currency.Id == 3)
            return $"{amount.ToString("F2", CultureInfo.GetCultureInfo("ru-RU"))} €";
        return $"{amount.ToString("N2", CultureInfo.GetCultureInfo("ru-RU"))} {currency.Suffix}";
    }

    public static MarketCacheData LoadCache()
    {
        try
        {
            string path = GetMarketCacheJsonPath();
            if (File.Exists(path))
            {
                string json = File.ReadAllText(path, Encoding.UTF8);
                var data = JsonSerializer.Deserialize<MarketCacheData>(json);
                if (data != null)
                {
                    var caseInsensitive = new Dictionary<string, MarketPriceEntry>(StringComparer.OrdinalIgnoreCase);
                    foreach (var kv in data.Prices)
                        caseInsensitive[kv.Key] = kv.Value;
                    data.Prices = caseInsensitive;
                    return data;
                }
            }
        }
        catch { }

        return new MarketCacheData();
    }

    public static void SaveCacheAndSyncGameConfig(MarketCacheData cache)
    {
        try
        {
            string jsonPath = GetMarketCacheJsonPath();
            string json = JsonSerializer.Serialize(cache, new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(jsonPath, json, new UTF8Encoding(false));
        }
        catch { }

        WriteGameConfigTsv(cache);
    }

    public static void RecomputeLocalPrices(MarketCacheData cache, CurrencyOption currency)
    {
        cache.CurrencyId = currency.Id;
        cache.CurrencyCode = currency.Code;
        cache.CurrencySuffix = currency.Suffix;

        double rate = currency.Id == 1 ? 1.0 : (cache.UsdToLocalRate > 0.01 ? cache.UsdToLocalRate : currency.FallbackUsdRate);

        foreach (var entry in cache.Prices.Values)
        {
            entry.BuyerPriceLocal = Math.Round(entry.BuyerPriceUsd * rate, 2);
            entry.SellerNetLocal = Math.Round(entry.SellerSubtotalUsd * rate, 2);
            entry.FormattedBuyerPrice = FormatMoney(entry.BuyerPriceLocal, currency);
        }
    }

    public static void WriteGameConfigTsv(MarketCacheData cache)
    {
        try
        {
            var sb = new StringBuilder(32768);
            sb.Append("CFG\t")
              .Append(cache.ProtectExpensiveFromCraft ? "1" : "0")
              .Append('\t')
              .Append(cache.MaxCraftPriceThreshold.ToString("F2", CultureInfo.InvariantCulture))
              .Append('\n');

            foreach (var entry in cache.Prices.Values)
            {
                if (string.IsNullOrWhiteSpace(entry.HashName)) continue;
                bool isProtected = cache.ProtectExpensiveFromCraft &&
                                   entry.BuyerPriceLocal >= cache.MaxCraftPriceThreshold &&
                                   entry.BuyerPriceLocal > 0;

                string safeName = entry.HashName.Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' ');
                string safePrice = entry.FormattedBuyerPrice.Replace('\t', ' ');

                sb.Append("ITEM\t")
                  .Append(safeName).Append('\t')
                  .Append(safePrice).Append('\t')
                  .Append(isProtected ? "1" : "0")
                  .Append('\n');
            }

            string finalPath = GetGameMarketConfigTsvPath();
            string tmpPath = finalPath + ".tmp";
            File.WriteAllText(tmpPath, sb.ToString(), new UTF8Encoding(false));
            File.Move(tmpPath, finalPath, overwrite: true);
        }
        catch { }
    }

    public static async Task<MarketCacheData> RefreshMarketPricesAsync(
        MarketCacheData existingCache,
        CurrencyOption currency,
        Action<string>? progress = null,
        CancellationToken ct = default)
    {
        var rawEntries = new Dictionary<string, MarketPriceEntry>(StringComparer.OrdinalIgnoreCase);

        int start = 0;
        int totalCount = int.MaxValue;
        const int pageSize = 100;

        progress?.Invoke("Загрузка каталога цен Торговой площадки Steam...");

        while (start < totalCount && start < 2000)
        {
            ct.ThrowIfCancellationRequested();

            string qp = $"[{{\"appid\":{BongoCatAppId},\"start\":{start},\"count\":{pageSize}}}]";
            string url = $"https://steamcommunity.com/market/actions?q=Search&qp={Uri.EscapeDataString(qp)}";

            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            req.Headers.TryAddWithoutValidation("x-valve-request-type", "queryAction");
            req.Headers.TryAddWithoutValidation("Referer", $"https://steamcommunity.com/market/search?appid={BongoCatAppId}");

            using var resp = await Http.SendAsync(req, ct);
            resp.EnsureSuccessStatusCode();

            string body = await resp.Content.ReadAsStringAsync(ct);
            using var doc = JsonDocument.Parse(body);

            if (!doc.RootElement.TryGetProperty("data", out var dataEl))
                break;

            if (dataEl.TryGetProperty("total_count", out var tcEl) && tcEl.TryGetInt32(out int tc) && tc > 0)
                totalCount = tc;

            if (!dataEl.TryGetProperty("results", out var resultsEl) || resultsEl.ValueKind != JsonValueKind.Array)
                break;

            int gotThisPage = 0;
            foreach (var item in resultsEl.EnumerateArray())
            {
                gotThisPage++;
                string hashName = item.TryGetProperty("strHash", out var hEl) ? (hEl.GetString() ?? "") : "";
                if (string.IsNullOrWhiteSpace(hashName)) continue;

                int sellOrders = item.TryGetProperty("cSellOrders", out var soEl) && soEl.TryGetInt32(out int so) ? so : 0;
                int steamFeeCents = item.TryGetProperty("unSteamFee", out var sfEl) && sfEl.TryGetInt32(out int sf) ? sf : 0;
                int pubFeeCents = item.TryGetProperty("unPublisherFee", out var pfEl) && pfEl.TryGetInt32(out int pf) ? pf : 0;
                string subtotalStr = item.TryGetProperty("strMinSellSubtotal", out var subEl) ? (subEl.GetString() ?? "") : "";

                double subtotalUsd = ParsePriceNumber(subtotalStr);
                double buyerUsd = Math.Round(subtotalUsd + (steamFeeCents + pubFeeCents) / 100.0, 2);

                rawEntries[hashName] = new MarketPriceEntry
                {
                    HashName = hashName,
                    SellerSubtotalUsd = subtotalUsd,
                    BuyerPriceUsd = buyerUsd,
                    SellOrders = sellOrders
                };
            }

            if (gotThisPage == 0)
                break;

            start += gotThisPage;
            progress?.Invoke($"Загружено цен лотов Steam: {Math.Min(start, totalCount)} / {(totalCount == int.MaxValue ? start : totalCount)}...");
        }

        double rate = 1.0;
        if (currency.Id != 1)
        {
            rate = await CalibrateExchangeRateAsync(rawEntries.Values, currency, progress, ct);
        }

        if (rawEntries.Count > 0)
        {
            existingCache.Prices = rawEntries;
            existingCache.UsdToLocalRate = rate;
            existingCache.LastUpdatedUtc = DateTime.UtcNow;
        }

        RecomputeLocalPrices(existingCache, currency);
        SaveCacheAndSyncGameConfig(existingCache);

        progress?.Invoke($"Готово: обновлено {existingCache.Prices.Count} предметов ТП Steam (курс: {FormatMoney(rate, currency)} за $1).");
        return existingCache;
    }

    private static async Task<double> CalibrateExchangeRateAsync(
        IEnumerable<MarketPriceEntry> entries,
        CurrencyOption currency,
        Action<string>? progress,
        CancellationToken ct)
    {
        // Выбираем ликвидный предмет средней цены ($0.80 - $5.00), чтобы исключить погрешность округления до копейки/цента
        var anchor = entries
            .Where(e => e.BuyerPriceUsd >= 0.80 && e.BuyerPriceUsd <= 5.00 && e.SellOrders >= 5)
            .OrderByDescending(e => e.SellOrders)
            .FirstOrDefault()
            ?? entries.Where(e => e.BuyerPriceUsd >= 0.20 && e.SellOrders >= 5).OrderByDescending(e => e.BuyerPriceUsd).FirstOrDefault();

        if (anchor == null)
            return currency.FallbackUsdRate;

        try
        {
            progress?.Invoke($"Калибровка курса кошелька Steam ({currency.Code})...");
            string url = $"https://steamcommunity.com/market/priceoverview/?appid={BongoCatAppId}&currency={currency.Id}&market_hash_name={Uri.EscapeDataString(anchor.HashName)}";
            string json = await Http.GetStringAsync(url, ct);
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.TryGetProperty("lowest_price", out var lpEl))
            {
                double localPrice = ParsePriceNumber(lpEl.GetString() ?? "");
                if (localPrice > 0.01 && anchor.BuyerPriceUsd > 0.01)
                {
                    double calibrated = localPrice / anchor.BuyerPriceUsd;
                    if (calibrated > 0.05 && calibrated < 100000)
                        return calibrated;
                }
            }
        }
        catch { }

        return currency.FallbackUsdRate;
    }

    public static double ParsePriceNumber(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return 0.0;

        // Извлекаем строго числовой токен без валютного суффикса (чтобы точка в "руб." не склеивалась с числом!)
        var match = Regex.Match(text, @"\d(?:[\d\s\u00A0]*\d)?(?:[,\.]\d+)?");
        if (!match.Success) return 0.0;

        string cleaned = Regex.Replace(match.Value, @"[\s\u00A0]", "");
        int lastComma = cleaned.LastIndexOf(',');
        int lastDot = cleaned.LastIndexOf('.');

        if (lastComma > lastDot)
        {
            cleaned = cleaned.Replace(".", "").Replace(',', '.');
        }
        else if (lastDot > lastComma)
        {
            cleaned = cleaned.Replace(",", "");
        }

        if (double.TryParse(cleaned, NumberStyles.Float, CultureInfo.InvariantCulture, out double val))
            return val;

        return 0.0;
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
        catch { }

        try
        {
            using var steamKey = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam");
            if (steamKey?.GetValue("SteamPath") is string steamPath)
            {
                string loginVdf = Path.Combine(steamPath.Replace('/', '\\'), "config", "loginusers.vdf");
                if (File.Exists(loginVdf))
                {
                    string vdf = File.ReadAllText(loginVdf);
                    var matches = Regex.Matches(vdf, @"""(7656\d{13})""\s*\{([^}]*)\}");
                    long? fallbackId = null;
                    foreach (Match m in matches)
                    {
                        if (long.TryParse(m.Groups[1].Value, out long sid))
                        {
                            fallbackId ??= sid;
                            if (Regex.IsMatch(m.Groups[2].Value, @"""MostRecent""\s*""1""", RegexOptions.IgnoreCase))
                                return sid;
                        }
                    }
                    return fallbackId;
                }
            }
        }
        catch { }

        return null;
    }

    public static async Task<(List<InventoryValuationRow> Rows, string SourceLabel)> LoadInventoryValuationAsync(
        MarketCacheData cache,
        CancellationToken ct = default)
    {
        // Считываем локальные флаги избранного и резервный снимок из игры (работает даже при приватном профиле Steam)
        var localExport = ReadLocalInventoryExport();
        var favoriteNames = new HashSet<string>(
            localExport.Where(x => x.IsFavorite).Select(x => x.HashName),
            StringComparer.OrdinalIgnoreCase);

        long? steamId64 = DetectActiveSteamId64();
        if (steamId64 != null)
        {
            try
            {
                var onlineRows = await FetchOnlineSteamInventoryAsync(steamId64.Value, favoriteNames, ct);
                if (onlineRows.Count > 0)
                {
                    ApplyPricesToInventoryRows(onlineRows, cache);
                    return (onlineRows, $"Онлайн-инвентарь Steam ({onlineRows.Sum(r => r.Quantity)} предм.)");
                }
            }
            catch { }
        }

        if (localExport.Count > 0)
        {
            ApplyPricesToInventoryRows(localExport, cache);
            return (localExport, $"Локальный снимок игры ({localExport.Sum(r => r.Quantity)} предм.)");
        }

        return (new List<InventoryValuationRow>(), "Инвентарь недоступен (откройте профиль Steam или запустите игру)");
    }

    private static async Task<List<InventoryValuationRow>> FetchOnlineSteamInventoryAsync(
        long steamId64,
        HashSet<string> favoriteNames,
        CancellationToken ct)
    {
        var countsByClass = new Dictionary<string, int>(StringComparer.Ordinal);
        var descByClass = new Dictionary<string, (string Name, string Hash, bool Marketable, string Rarity, string Slot)>(StringComparer.Ordinal);

        string? startAssetId = null;
        int safetyPages = 0;

        while (safetyPages++ < 6)
        {
            string url = $"https://steamcommunity.com/inventory/{steamId64}/{BongoCatAppId}/2?l=english&count=2000";
            if (!string.IsNullOrEmpty(startAssetId))
                url += $"&start_assetid={Uri.EscapeDataString(startAssetId)}";

            string json = await Http.GetStringAsync(url, ct);
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            if (root.TryGetProperty("descriptions", out var descsEl) && descsEl.ValueKind == JsonValueKind.Array)
            {
                foreach (var d in descsEl.EnumerateArray())
                {
                    string cid = d.TryGetProperty("classid", out var cEl) ? (cEl.GetString() ?? "") : "";
                    if (string.IsNullOrEmpty(cid) || descByClass.ContainsKey(cid)) continue;

                    string name = d.TryGetProperty("name", out var nEl) ? (nEl.GetString() ?? "") : "";
                    string hash = d.TryGetProperty("market_hash_name", out var hEl) ? (hEl.GetString() ?? name) : name;
                    bool mkt = d.TryGetProperty("marketable", out var mEl) && mEl.ValueKind == JsonValueKind.Number && mEl.GetInt32() == 1;

                    string rarity = "Other";
                    string slot = "Token / Key";
                    if (d.TryGetProperty("tags", out var tagsEl) && tagsEl.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var tag in tagsEl.EnumerateArray())
                        {
                            string cat = tag.TryGetProperty("category", out var catEl) ? (catEl.GetString() ?? "") : "";
                            string loc = tag.TryGetProperty("localized_tag_name", out var locEl) ? (locEl.GetString() ?? "") : "";
                            if (cat.Equals("quality", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrEmpty(loc))
                                rarity = loc;
                            else if (cat.Equals("itemslot", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrEmpty(loc))
                                slot = loc;
                        }
                    }

                    descByClass[cid] = (name, hash, mkt, rarity, slot);
                }
            }

            if (root.TryGetProperty("assets", out var assetsEl) && assetsEl.ValueKind == JsonValueKind.Array)
            {
                foreach (var a in assetsEl.EnumerateArray())
                {
                    string cid = a.TryGetProperty("classid", out var cEl) ? (cEl.GetString() ?? "") : "";
                    if (string.IsNullOrEmpty(cid)) continue;

                    int amt = 1;
                    if (a.TryGetProperty("amount", out var aEl))
                    {
                        if (aEl.ValueKind == JsonValueKind.String && int.TryParse(aEl.GetString(), out int parsed))
                            amt = parsed;
                        else if (aEl.ValueKind == JsonValueKind.Number && aEl.TryGetInt32(out int num))
                            amt = num;
                    }

                    countsByClass[cid] = countsByClass.GetValueOrDefault(cid) + amt;
                }
            }

            bool more = root.TryGetProperty("more_items", out var moreEl) &&
                        ((moreEl.ValueKind == JsonValueKind.Number && moreEl.GetInt32() == 1) || moreEl.ValueKind == JsonValueKind.True);
            if (!more) break;

            startAssetId = root.TryGetProperty("last_assetid", out var lastEl) ? lastEl.GetString() : null;
            if (string.IsNullOrEmpty(startAssetId)) break;
        }

        // Агрегируем по market_hash_name (на случай если у одного предмета разные classid)
        var byHash = new Dictionary<string, InventoryValuationRow>(StringComparer.OrdinalIgnoreCase);
        foreach (var kv in countsByClass)
        {
            if (!descByClass.TryGetValue(kv.Key, out var meta)) continue;
            // Скрываем технические системные токены PawPass/сундуков, если они не продаваемые и являются токенами
            if (!meta.Marketable && (meta.Hash.Contains("Token", StringComparison.OrdinalIgnoreCase) || meta.Hash.StartsWith("PP2", StringComparison.OrdinalIgnoreCase)))
                continue;

            if (!byHash.TryGetValue(meta.Hash, out var row))
            {
                row = new InventoryValuationRow
                {
                    Name = meta.Name,
                    HashName = meta.Hash,
                    Marketable = meta.Marketable,
                    Rarity = meta.Rarity,
                    Slot = meta.Slot,
                    IsFavorite = favoriteNames.Contains(meta.Hash)
                };
                byHash[meta.Hash] = row;
            }
            row.Quantity += kv.Value;
        }

        return byHash.Values.ToList();
    }

    public static List<InventoryValuationRow> ReadLocalInventoryExport()
    {
        var list = new List<InventoryValuationRow>();
        try
        {
            string path = GetGameInventoryExportTsvPath();
            if (!File.Exists(path)) return list;

            foreach (string line in File.ReadAllLines(path, Encoding.UTF8))
            {
                if (string.IsNullOrWhiteSpace(line)) continue;
                var parts = line.Split('\t');
                if (parts.Length < 7) continue;

                string name = parts[1];
                string rarity = parts[2];
                string slot = parts[3];
                bool mkt = parts[4] == "1";
                bool fav = parts[5] == "1";
                if (!int.TryParse(parts[6], out int qty) || qty <= 0) continue;

                list.Add(new InventoryValuationRow
                {
                    Name = name,
                    HashName = name,
                    Rarity = rarity,
                    Slot = slot,
                    Marketable = mkt,
                    IsFavorite = fav,
                    Quantity = qty
                });
            }
        }
        catch { }

        return list;
    }

    public static void ApplyPricesToInventoryRows(List<InventoryValuationRow> rows, MarketCacheData cache)
    {
        foreach (var row in rows)
        {
            if (row.Marketable && cache.Prices.TryGetValue(row.HashName, out var price))
            {
                row.UnitBuyerPrice = price.BuyerPriceLocal;
                row.UnitSellerNet = price.SellerNetLocal;
                row.MarketListings = price.SellOrders;
                row.IsProtectedFromCraft = cache.ProtectExpensiveFromCraft &&
                                           price.BuyerPriceLocal >= cache.MaxCraftPriceThreshold &&
                                           price.BuyerPriceLocal > 0;
            }
            else
            {
                row.UnitBuyerPrice = 0;
                row.UnitSellerNet = 0;
                row.MarketListings = 0;
                row.IsProtectedFromCraft = false;
            }
        }
    }

    public static List<LootDropRow> LoadDropHistory(MarketCacheData cache)
    {
        var result = new List<LootDropRow>();
        try
        {
            string path = GetLootDropsTsvPath();
            if (!File.Exists(path)) return result;

            foreach (string line in File.ReadAllLines(path, Encoding.UTF8).Reverse())
            {
                if (string.IsNullOrWhiteSpace(line)) continue;
                var p = line.Split('\t');
                if (p.Length < 5) continue;

                int.TryParse(p[1], out int id);
                long.TryParse(p[4], out long totalAfter);
                string name = p[2];

                double buyer = 0, net = 0;
                if (cache.Prices.TryGetValue(name, out var pr))
                {
                    buyer = pr.BuyerPriceLocal;
                    net = pr.SellerNetLocal;
                }

                result.Add(new LootDropRow
                {
                    Timestamp = p[0],
                    ItemId = id,
                    ItemName = name,
                    Rarity = p[3],
                    TotalAfterDrop = totalAfter,
                    UnitBuyerPrice = buyer,
                    UnitSellerNet = net
                });
            }
        }
        catch { }

        return result;
    }
}
