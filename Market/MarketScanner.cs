using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace BongoCatPatcher;

public static partial class MarketScanner
{
    public const int BongoCatAppId = GameLocator.BongoCatAppId;
    private const int SearchPageSize = 100;
    private const int MaxParallelPages = 4;

    private static readonly CultureInfo RuCulture = CultureInfo.GetCultureInfo("ru-RU");
    private static readonly JsonSerializerOptions CacheJsonOptions = new() { WriteIndented = true };

    public static readonly CurrencyOption[] SupportedCurrencies =
    [
        new(5,  "RUB", "₽", "руб.", 82.0),
        new(37, "KZT", "₸", "₸",    495.0),
        new(18, "UAH", "₴", "₴",    41.5),
        new(1,  "USD", "$", "$",    1.0),
        new(3,  "EUR", "€", "€",    0.92)
    ];

    private static readonly HttpClient Http = CreateHttpClient();

    [GeneratedRegex(@"\d(?:[\d\s\u00A0]*\d)?(?:[,\.]\d+)?", RegexOptions.CultureInvariant)]
    private static partial Regex PriceNumericTokenRegex();

    [GeneratedRegex(@"[\s\u00A0]+", RegexOptions.CultureInvariant)]
    private static partial Regex WhitespaceStripRegex();

    private static HttpClient CreateHttpClient()
    {
        var handler = new SocketsHttpHandler
        {
            AutomaticDecompression = DecompressionMethods.All,
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            MaxConnectionsPerServer = 6
        };

        var client = new HttpClient(handler)
        {
            Timeout = TimeSpan.FromSeconds(15),
            DefaultRequestVersion = HttpVersion.Version20,
            DefaultVersionPolicy = HttpVersionPolicy.RequestVersionOrLower
        };

        client.DefaultRequestHeaders.TryAddWithoutValidation(
            "User-Agent",
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 Chrome/131.0.0.0");
        client.DefaultRequestHeaders.TryAddWithoutValidation(
            "Accept-Language",
            "ru-RU,ru;q=0.9,en-US;q=0.8");
        return client;
    }

    public static string GetBongoCatPersistentDir() => GameLocator.GetBongoCatPersistentDir();
    public static string GetMarketCacheJsonPath() => GameLocator.GetMarketCacheJsonPath();
    public static string GetGameMarketConfigTsvPath() => GameLocator.GetGameMarketConfigTsvPath();
    public static string GetGameInventoryExportTsvPath() => GameLocator.GetGameInventoryExportTsvPath();
    public static string GetLootDropsTsvPath() => GameLocator.GetLootDropsTsvPath();

    public static CurrencyOption GetCurrencyById(int id) =>
        SupportedCurrencies.FirstOrDefault(c => c.Id == id) ?? SupportedCurrencies[0];

    public static string FormatMoney(double amount, CurrencyOption currency) => currency.Id switch
    {
        1 => $"${amount.ToString("F2", CultureInfo.InvariantCulture)}",
        3 => $"{amount.ToString("F2", RuCulture)} €",
        _ => $"{amount.ToString("N2", RuCulture)} {currency.Suffix}"
    };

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
                    data.Prices = new Dictionary<string, MarketPriceEntry>(data.Prices, StringComparer.OrdinalIgnoreCase);
                    return data;
                }
            }
        }
        catch
        {
            // Return clean cache on parse error
        }

        return new MarketCacheData();
    }

    public static void SaveCacheAndSyncGameConfig(MarketCacheData cache)
    {
        try
        {
            string jsonPath = GetMarketCacheJsonPath();
            string tmpPath = jsonPath + ".tmp";
            string json = JsonSerializer.Serialize(cache, CacheJsonOptions);
            File.WriteAllText(tmpPath, json, new UTF8Encoding(false));
            File.Move(tmpPath, jsonPath, overwrite: true);
        }
        catch
        {
            // Ignore IO failure
        }

        WriteGameConfigTsv(cache);
    }

    public static void RecomputeLocalPrices(MarketCacheData cache, CurrencyOption currency)
    {
        cache.CurrencyId = currency.Id;
        cache.CurrencyCode = currency.Code;
        cache.CurrencySuffix = currency.Suffix;

        double rate = currency.Id == 1
            ? 1.0
            : (cache.UsdToLocalRate > 0.01 ? cache.UsdToLocalRate : currency.FallbackUsdRate);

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
            var sb = new StringBuilder(Math.Max(4096, cache.Prices.Count * 48));
            sb.Append("CFG\t")
              .Append(cache.ProtectExpensiveFromCraft ? '1' : '0')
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
                  .Append(isProtected ? '1' : '0')
                  .Append('\n');
            }

            string finalPath = GetGameMarketConfigTsvPath();
            string tmpPath = finalPath + ".tmp";
            File.WriteAllText(tmpPath, sb.ToString(), new UTF8Encoding(false));
            File.Move(tmpPath, finalPath, overwrite: true);
        }
        catch
        {
            // Ignore transient lock
        }
    }

    public static async Task<MarketCacheData> RefreshMarketPricesAsync(
        MarketCacheData existingCache,
        CurrencyOption currency,
        Action<string>? progress = null,
        CancellationToken ct = default)
    {
        progress?.Invoke("Загрузка каталога цен Торговой площадки Steam...");

        var firstPage = await FetchSearchPageAsync(0, SearchPageSize, ct).ConfigureAwait(false);
        var collected = new ConcurrentDictionary<string, MarketPriceEntry>(StringComparer.OrdinalIgnoreCase);

        foreach (var item in firstPage.Items)
            collected[item.HashName] = item;

        int totalCount = Math.Min(firstPage.TotalCount > 0 ? firstPage.TotalCount : firstPage.Items.Count, 2000);
        progress?.Invoke($"Загружено цен лотов Steam: {collected.Count} / {totalCount}...");

        // Запускаем калибровку курса валюты параллельно с догрузкой остальных страниц, если на 1-й странице уже есть ликвидный якорь
        var earlyAnchor = SelectCalibrationAnchor(firstPage.Items);
        Task<double>? parallelRateTask = (currency.Id != 1 && earlyAnchor != null)
            ? CalibrateWithAnchorAsync(earlyAnchor, currency, progress, ct)
            : null;

        if (firstPage.Items.Count > 0 && totalCount > SearchPageSize)
        {
            var offsets = new List<int>();
            for (int offset = SearchPageSize; offset < totalCount; offset += SearchPageSize)
                offsets.Add(offset);

            using var gate = new SemaphoreSlim(MaxParallelPages, MaxParallelPages);
            int loadedItems = collected.Count;

            var pageTasks = offsets.Select(async offset =>
            {
                await gate.WaitAsync(ct).ConfigureAwait(false);
                try
                {
                    var page = await FetchSearchPageAsync(offset, SearchPageSize, ct).ConfigureAwait(false);
                    foreach (var entry in page.Items)
                        collected[entry.HashName] = entry;

                    int currentTotal = Interlocked.Add(ref loadedItems, page.Items.Count);
                    progress?.Invoke($"Загружено цен лотов Steam: {Math.Min(currentTotal, totalCount)} / {totalCount}...");
                }
                finally
                {
                    gate.Release();
                }
            });

            await Task.WhenAll(pageTasks).ConfigureAwait(false);
        }

        double rate = 1.0;
        if (currency.Id != 1)
        {
            if (parallelRateTask != null)
            {
                rate = await parallelRateTask.ConfigureAwait(false);
            }
            else
            {
                var fallbackAnchor = SelectCalibrationAnchor(collected.Values);
                rate = fallbackAnchor != null
                    ? await CalibrateWithAnchorAsync(fallbackAnchor, currency, progress, ct).ConfigureAwait(false)
                    : currency.FallbackUsdRate;
            }
        }

        if (!collected.IsEmpty)
        {
            var merged = new Dictionary<string, MarketPriceEntry>(existingCache.Prices, StringComparer.OrdinalIgnoreCase);
            foreach (var kv in collected)
                merged[kv.Key] = kv.Value;

            existingCache.Prices = merged;
            existingCache.UsdToLocalRate = rate;
            existingCache.LastUpdatedUtc = DateTime.UtcNow;
        }

        RecomputeLocalPrices(existingCache, currency);
        SaveCacheAndSyncGameConfig(existingCache);

        progress?.Invoke($"Готово: обновлено {existingCache.Prices.Count} предметов ТП Steam (курс: {FormatMoney(rate, currency)} за $1).");
        return existingCache;
    }

    private static async Task<(int TotalCount, List<MarketPriceEntry> Items)> FetchSearchPageAsync(
        int start,
        int count,
        CancellationToken ct)
    {
        string qp = $"[{{\"appid\":{BongoCatAppId},\"start\":{start},\"count\":{count}}}]";
        string url = $"https://steamcommunity.com/market/actions?q=Search&qp={Uri.EscapeDataString(qp)}";

        for (int attempt = 0; attempt < 2; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, url);
                req.Headers.TryAddWithoutValidation("x-valve-request-type", "queryAction");
                req.Headers.TryAddWithoutValidation("Referer", $"https://steamcommunity.com/market/search?appid={BongoCatAppId}");

                using var resp = await Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
                resp.EnsureSuccessStatusCode();

                await using var stream = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct).ConfigureAwait(false);

                var list = new List<MarketPriceEntry>(count);
                if (!doc.RootElement.TryGetProperty("data", out var dataEl))
                    return (0, list);

                int totalCount = dataEl.TryGetProperty("total_count", out var tcEl) && tcEl.TryGetInt32(out int tc) ? tc : 0;
                if (!dataEl.TryGetProperty("results", out var resultsEl) || resultsEl.ValueKind != JsonValueKind.Array)
                    return (totalCount, list);

                foreach (var item in resultsEl.EnumerateArray())
                {
                    string hashName = item.TryGetProperty("strHash", out var hEl) ? (hEl.GetString() ?? string.Empty) : string.Empty;
                    if (string.IsNullOrWhiteSpace(hashName)) continue;

                    int sellOrders = item.TryGetProperty("cSellOrders", out var soEl) && soEl.TryGetInt32(out int so) ? so : 0;
                    int steamFeeCents = item.TryGetProperty("unSteamFee", out var sfEl) && sfEl.TryGetInt32(out int sf) ? sf : 0;
                    int pubFeeCents = item.TryGetProperty("unPublisherFee", out var pfEl) && pfEl.TryGetInt32(out int pf) ? pf : 0;
                    string subtotalStr = item.TryGetProperty("strMinSellSubtotal", out var subEl) ? (subEl.GetString() ?? string.Empty) : string.Empty;

                    double subtotalUsd = ParsePriceNumber(subtotalStr);
                    double buyerUsd = Math.Round(subtotalUsd + (steamFeeCents + pubFeeCents) / 100.0, 2);

                    list.Add(new MarketPriceEntry
                    {
                        HashName = hashName,
                        SellerSubtotalUsd = subtotalUsd,
                        BuyerPriceUsd = buyerUsd,
                        SellOrders = sellOrders
                    });
                }

                return (totalCount, list);
            }
            catch when (attempt == 0 && !ct.IsCancellationRequested)
            {
                await Task.Delay(350, ct).ConfigureAwait(false);
            }
        }

        return (0, []);
    }

    private static MarketPriceEntry? SelectCalibrationAnchor(IEnumerable<MarketPriceEntry> entries) =>
        entries
            .Where(e => e.BuyerPriceUsd is >= 0.80 and <= 5.00 && e.SellOrders >= 5)
            .OrderByDescending(e => e.SellOrders)
            .FirstOrDefault()
        ?? entries
            .Where(e => e.BuyerPriceUsd >= 0.20 && e.SellOrders >= 5)
            .OrderByDescending(e => e.BuyerPriceUsd)
            .FirstOrDefault();

    private static async Task<double> CalibrateWithAnchorAsync(
        MarketPriceEntry anchor,
        CurrencyOption currency,
        Action<string>? progress,
        CancellationToken ct)
    {
        try
        {
            progress?.Invoke($"Калибровка курса кошелька Steam ({currency.Code})...");
            string url = $"https://steamcommunity.com/market/priceoverview/?appid={BongoCatAppId}&currency={currency.Id}&market_hash_name={Uri.EscapeDataString(anchor.HashName)}";
            await using var stream = await Http.GetStreamAsync(url, ct).ConfigureAwait(false);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct).ConfigureAwait(false);

            if (doc.RootElement.TryGetProperty("lowest_price", out var lpEl))
            {
                double localPrice = ParsePriceNumber(lpEl.GetString() ?? string.Empty);
                if (localPrice > 0.01 && anchor.BuyerPriceUsd > 0.01)
                {
                    double calibrated = localPrice / anchor.BuyerPriceUsd;
                    if (calibrated is > 0.05 and < 100000)
                        return calibrated;
                }
            }
        }
        catch
        {
            // Fallback to configured rate
        }

        return currency.FallbackUsdRate;
    }

    public static double ParsePriceNumber(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return 0.0;

        var match = PriceNumericTokenRegex().Match(text);
        if (!match.Success) return 0.0;

        string cleaned = WhitespaceStripRegex().Replace(match.Value, string.Empty);
        int lastComma = cleaned.LastIndexOf(',');
        int lastDot = cleaned.LastIndexOf('.');

        if (lastComma > lastDot)
            cleaned = cleaned.Replace(".", string.Empty).Replace(',', '.');
        else if (lastDot > lastComma)
            cleaned = cleaned.Replace(",", string.Empty);

        return double.TryParse(cleaned, NumberStyles.Float, CultureInfo.InvariantCulture, out double val) ? val : 0.0;
    }

    public static long? DetectActiveSteamId64() => GameLocator.DetectActiveSteamId64();

    public static async Task<(List<InventoryValuationRow> Rows, string SourceLabel)> LoadInventoryValuationAsync(
        MarketCacheData cache,
        CancellationToken ct = default)
    {
        var localExport = ReadLocalInventoryExport();
        var favoriteNames = new HashSet<string>(
            localExport.Where(x => x.IsFavorite).Select(x => x.HashName),
            StringComparer.OrdinalIgnoreCase);

        long? steamId64 = DetectActiveSteamId64();
        if (steamId64 != null)
        {
            try
            {
                var onlineRows = await FetchOnlineSteamInventoryAsync(steamId64.Value, favoriteNames, ct).ConfigureAwait(false);
                if (onlineRows.Count > 0)
                {
                    ApplyPricesToInventoryRows(onlineRows, cache);
                    return (onlineRows, $"Онлайн-инвентарь Steam ({onlineRows.Sum(r => r.Quantity)} предм.)");
                }
            }
            catch
            {
                // Fall back to local game export if Steam profile inventory is private or rate-limited
            }
        }

        if (localExport.Count > 0)
        {
            ApplyPricesToInventoryRows(localExport, cache);
            return (localExport, $"Локальный снимок игры ({localExport.Sum(r => r.Quantity)} предм.)");
        }

        return ([], "Инвентарь недоступен (откройте профиль Steam или запустите игру)");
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

            await using var stream = await Http.GetStreamAsync(url, ct).ConfigureAwait(false);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct).ConfigureAwait(false);
            var root = doc.RootElement;

            if (root.TryGetProperty("descriptions", out var descsEl) && descsEl.ValueKind == JsonValueKind.Array)
            {
                foreach (var d in descsEl.EnumerateArray())
                {
                    string cid = d.TryGetProperty("classid", out var cEl) ? (cEl.GetString() ?? string.Empty) : string.Empty;
                    if (string.IsNullOrEmpty(cid) || descByClass.ContainsKey(cid)) continue;

                    string name = d.TryGetProperty("name", out var nEl) ? (nEl.GetString() ?? string.Empty) : string.Empty;
                    string hash = d.TryGetProperty("market_hash_name", out var hEl) ? (hEl.GetString() ?? name) : name;
                    bool mkt = d.TryGetProperty("marketable", out var mEl) && mEl.ValueKind == JsonValueKind.Number && mEl.GetInt32() == 1;

                    string rarity = "Other";
                    string slot = "Token / Key";
                    if (d.TryGetProperty("tags", out var tagsEl) && tagsEl.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var tag in tagsEl.EnumerateArray())
                        {
                            string cat = tag.TryGetProperty("category", out var catEl) ? (catEl.GetString() ?? string.Empty) : string.Empty;
                            string loc = tag.TryGetProperty("localized_tag_name", out var locEl) ? (locEl.GetString() ?? string.Empty) : string.Empty;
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
                    string cid = a.TryGetProperty("classid", out var cEl) ? (cEl.GetString() ?? string.Empty) : string.Empty;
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

        var byHash = new Dictionary<string, InventoryValuationRow>(StringComparer.OrdinalIgnoreCase);
        foreach (var kv in countsByClass)
        {
            if (!descByClass.TryGetValue(kv.Key, out var meta)) continue;
            if (!meta.Marketable &&
                (meta.Hash.Contains("Token", StringComparison.OrdinalIgnoreCase) ||
                 meta.Hash.StartsWith("PP2", StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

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

            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var reader = new StreamReader(fs, Encoding.UTF8);

            while (reader.ReadLine() is { } line)
            {
                if (string.IsNullOrWhiteSpace(line)) continue;
                string[] parts = line.Split('\t');
                if (parts.Length < 7) continue;

                if (!int.TryParse(parts[6], out int qty) || qty <= 0) continue;

                list.Add(new InventoryValuationRow
                {
                    Name = parts[1],
                    HashName = parts[1],
                    Rarity = parts[2],
                    Slot = parts[3],
                    Marketable = parts[4] == "1",
                    IsFavorite = parts[5] == "1",
                    Quantity = qty
                });
            }
        }
        catch
        {
            // Return partial or empty list on IO error
        }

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

            var lines = new List<string>();
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            using (var reader = new StreamReader(fs, Encoding.UTF8))
            {
                while (reader.ReadLine() is { } line)
                {
                    if (!string.IsNullOrWhiteSpace(line))
                        lines.Add(line);
                }
            }

            for (int i = lines.Count - 1; i >= 0; i--)
            {
                string[] p = lines[i].Split('\t');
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
        catch
        {
            // Ignore IO errors
        }

        return result;
    }
}
