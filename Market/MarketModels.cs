using System;
using System.Collections.Generic;

namespace BongoCatPatcher;

public sealed record CurrencyOption(int Id, string Code, string Symbol, string Suffix, double FallbackUsdRate)
{
    public override string ToString() => $"{Code} ({Symbol})";
}

public sealed class MarketPriceEntry
{
    public string HashName { get; set; } = string.Empty;
    public double SellerSubtotalUsd { get; set; }
    public double BuyerPriceUsd { get; set; }
    public int SellOrders { get; set; }
    public double BuyerPriceLocal { get; set; }
    public double SellerNetLocal { get; set; }
    public string FormattedBuyerPrice { get; set; } = string.Empty;
}

public sealed class MarketCacheData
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

public sealed class InventoryValuationRow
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

public sealed class LootDropRow
{
    public string Timestamp { get; set; } = string.Empty;
    public int ItemId { get; set; }
    public string ItemName { get; set; } = string.Empty;
    public string Rarity { get; set; } = string.Empty;
    public long TotalAfterDrop { get; set; }
    public double UnitBuyerPrice { get; set; }
    public double UnitSellerNet { get; set; }
}
