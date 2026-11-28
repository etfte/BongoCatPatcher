using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace BongoCatPatcher;

public class MarketForm : Form
{
    private MarketCacheData cache;
    private List<InventoryValuationRow> allInventoryRows = new();
    private List<InventoryValuationRow> displayedInventoryRows = new();
    private List<LootDropRow> dropRows = new();

    private Label lblTotalGross = null!;
    private Label lblTotalNet = null!;
    private Label lblDuplicatesNet = null!;
    private Label lblDropsNet = null!;
    private Label lblStatus = null!;

    private ComboBox cmbCurrency = null!;
    private CheckBox chkProtect = null!;
    private NumericUpDown numThreshold = null!;
    private TextBox txtSearch = null!;
    private ComboBox cmbFilter = null!;
    private Button btnRefresh = null!;
    private Button btnOpenSteam = null!;

    private DataGridView gridInventory = null!;
    private DataGridView gridDrops = null!;

    private string sortColumn = nameof(InventoryValuationRow.TotalBuyerValue);
    private bool sortDesc = true;
    private bool suppressEvents;

    public MarketForm()
    {
        cache = MarketScanner.LoadCache();
        InitializeComponents();
        LoadInitialState();
    }

    private void InitializeComponents()
    {
        Text = "💰 Сканер цен ТП Steam, Оценка инвентаря и Лог лута — Bongo Cat";
        Size = new Size(1080, 720);
        MinimumSize = new Size(940, 600);
        StartPosition = FormStartPosition.CenterParent;
        BackColor = Color.FromArgb(24, 24, 27);
        ForeColor = Color.FromArgb(244, 244, 245);
        Font = new Font("Segoe UI", 9.5f, FontStyle.Regular);

        // 1. Top KPI Cards
        var pnlKpi = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            Height = 86,
            ColumnCount = 4,
            RowCount = 1,
            Padding = new Padding(12, 10, 12, 6),
            BackColor = Color.FromArgb(32, 32, 36)
        };
        for (int i = 0; i < 4; i++)
            pnlKpi.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 25f));

        pnlKpi.Controls.Add(CreateKpiCard("💰 Полная стоимость (цены ТП)", out lblTotalGross, Color.FromArgb(167, 139, 250)), 0, 0);
        pnlKpi.Controls.Add(CreateKpiCard("🏦 Чистыми на баланс (-13% Steam)", out lblTotalNet, Color.FromArgb(52, 211, 153)), 1, 0);
        pnlKpi.Controls.Add(CreateKpiCard("♻️ Чистыми за лишние дубли (>1 шт.)", out lblDuplicatesNet, Color.FromArgb(56, 189, 248)), 2, 0);
        pnlKpi.Controls.Add(CreateKpiCard("🎁 Нафармлено по истории дропов", out lblDropsNet, Color.FromArgb(251, 191, 36)), 3, 0);

        // 2. Controls & Craft Protection Bar
        var pnlControls = new FlowLayoutPanel
        {
            Dock = DockStyle.Top,
            Height = 82,
            Padding = new Padding(14, 8, 14, 6),
            BackColor = Color.FromArgb(39, 39, 42),
            WrapContents = true
        };

        var lblCur = new Label { Text = "Валюта:", AutoSize = true, Margin = new Padding(0, 7, 4, 4), ForeColor = Color.FromArgb(212, 212, 216) };
        cmbCurrency = new ComboBox
        {
            DropDownStyle = ComboBoxStyle.DropDownList,
            Width = 95,
            BackColor = Color.FromArgb(24, 24, 27),
            ForeColor = Color.White,
            FlatStyle = FlatStyle.Flat,
            Margin = new Padding(0, 3, 14, 4)
        };
        cmbCurrency.Items.AddRange(MarketScanner.SupportedCurrencies);
        cmbCurrency.SelectedIndexChanged += OnCurrencyChanged;

        chkProtect = new CheckBox
        {
            Text = "🛡️ Защищать скины от крафта дороже:",
            AutoSize = true,
            ForeColor = Color.FromArgb(253, 224, 71),
            Font = new Font("Segoe UI", 9.5f, FontStyle.Bold),
            Margin = new Padding(0, 5, 6, 4),
            Cursor = Cursors.Hand
        };
        chkProtect.CheckedChanged += OnProtectionChanged;

        numThreshold = new NumericUpDown
        {
            DecimalPlaces = 2,
            Minimum = 0.01m,
            Maximum = 1000000m,
            Increment = 5.00m,
            Width = 85,
            BackColor = Color.FromArgb(24, 24, 27),
            ForeColor = Color.White,
            Margin = new Padding(0, 3, 16, 4)
        };
        numThreshold.ValueChanged += OnProtectionChanged;

        btnRefresh = CreateBtn("🔄 Сканировать ТП и Инвентарь", Color.FromArgb(16, 185, 129), 235);
        btnRefresh.Click += async (s, e) => await RunFullScanAsync();

        btnOpenSteam = CreateBtn("🌐 Открыть лот в Steam", Color.FromArgb(99, 102, 241), 185);
        btnOpenSteam.Click += OnOpenSelectedInSteam;

        var lblSearch = new Label { Text = "Поиск:", AutoSize = true, Margin = new Padding(0, 9, 4, 0), ForeColor = Color.FromArgb(212, 212, 216) };
        txtSearch = new TextBox
        {
            Width = 210,
            BackColor = Color.FromArgb(24, 24, 27),
            ForeColor = Color.White,
            BorderStyle = BorderStyle.FixedSingle,
            Margin = new Padding(0, 6, 14, 0)
        };
        txtSearch.TextChanged += (s, e) => RefreshInventoryGrid();

        var lblFilter = new Label { Text = "Фильтр:", AutoSize = true, Margin = new Padding(0, 9, 4, 0), ForeColor = Color.FromArgb(212, 212, 216) };
        cmbFilter = new ComboBox
        {
            DropDownStyle = ComboBoxStyle.DropDownList,
            Width = 240,
            BackColor = Color.FromArgb(24, 24, 27),
            ForeColor = Color.White,
            FlatStyle = FlatStyle.Flat,
            Margin = new Padding(0, 5, 14, 0)
        };
        cmbFilter.Items.AddRange(new object[]
        {
            "Все предметы инвентаря",
            "Только продаваемые на ТП Steam",
            "Только лишние дубликаты (> 1 шт.)",
            "Защищённые от авто-крафта (дорогие)"
        });
        cmbFilter.SelectedIndex = 0;
        cmbFilter.SelectedIndexChanged += (s, e) => RefreshInventoryGrid();

        pnlControls.Controls.AddRange(new Control[]
        {
            lblCur, cmbCurrency, chkProtect, numThreshold, btnRefresh, btnOpenSteam,
            lblSearch, txtSearch, lblFilter, cmbFilter
        });

        // 3. Tabs (Inventory Valuation & Drop Log)
        var tabs = new TabControl
        {
            Dock = DockStyle.Fill,
            Font = new Font("Segoe UI", 9.5f, FontStyle.Bold)
        };

        var tabInv = new TabPage("📦 Оценка инвентаря и Защита от крафта")
        {
            BackColor = Color.FromArgb(24, 24, 27),
            Padding = new Padding(8)
        };

        gridInventory = CreateStyledGrid();
        gridInventory.Columns.Add(new DataGridViewTextBoxColumn { Name = nameof(InventoryValuationRow.Name), HeaderText = "Предмет", FillWeight = 24f });
        gridInventory.Columns.Add(new DataGridViewTextBoxColumn { Name = nameof(InventoryValuationRow.Rarity), HeaderText = "Редкость", FillWeight = 11f });
        gridInventory.Columns.Add(new DataGridViewTextBoxColumn { Name = nameof(InventoryValuationRow.Slot), HeaderText = "Слот", FillWeight = 9f });
        gridInventory.Columns.Add(new DataGridViewTextBoxColumn { Name = nameof(InventoryValuationRow.Quantity), HeaderText = "Кол-во", FillWeight = 7f });
        gridInventory.Columns.Add(new DataGridViewTextBoxColumn { Name = nameof(InventoryValuationRow.DuplicateCount), HeaderText = "Дублей", FillWeight = 7f });
        gridInventory.Columns.Add(new DataGridViewTextBoxColumn { Name = nameof(InventoryValuationRow.UnitBuyerPrice), HeaderText = "Цена ТП (1 шт.)", FillWeight = 12f });
        gridInventory.Columns.Add(new DataGridViewTextBoxColumn { Name = nameof(InventoryValuationRow.UnitSellerNet), HeaderText = "Чистыми (1 шт.)", FillWeight = 12f });
        gridInventory.Columns.Add(new DataGridViewTextBoxColumn { Name = nameof(InventoryValuationRow.TotalBuyerValue), HeaderText = "Сумма ТП", FillWeight = 12f });
        gridInventory.Columns.Add(new DataGridViewTextBoxColumn { Name = nameof(InventoryValuationRow.MarketListings), HeaderText = "Лотов", FillWeight = 8f });
        gridInventory.Columns.Add(new DataGridViewTextBoxColumn { Name = nameof(InventoryValuationRow.IsProtectedFromCraft), HeaderText = "Крафт-защита", FillWeight = 11f });

        gridInventory.ColumnHeaderMouseClick += OnInventoryColumnHeaderClick;
        gridInventory.CellDoubleClick += (s, e) => OnOpenSelectedInSteam(s, e);
        tabInv.Controls.Add(gridInventory);

        var tabDrops = new TabPage("📜 Живой лог выпавшего лута")
        {
            BackColor = Color.FromArgb(24, 24, 27),
            Padding = new Padding(8)
        };

        var pnlDropsTop = new FlowLayoutPanel
        {
            Dock = DockStyle.Top,
            Height = 40,
            BackColor = Color.FromArgb(24, 24, 27)
        };
        var btnReloadDrops = CreateBtn("🔄 Обновить лог дропов", Color.FromArgb(59, 130, 246), 190);
        btnReloadDrops.Click += (s, e) => ReloadDropHistory();
        var btnClearDrops = CreateBtn("🗑️ Очистить историю", Color.FromArgb(239, 68, 68), 170);
        btnClearDrops.Click += OnClearDropsClicked;
        pnlDropsTop.Controls.Add(btnReloadDrops);
        pnlDropsTop.Controls.Add(btnClearDrops);

        gridDrops = CreateStyledGrid();
        gridDrops.Columns.Add(new DataGridViewTextBoxColumn { Name = "Time", HeaderText = "Время выпадения", FillWeight = 18f });
        gridDrops.Columns.Add(new DataGridViewTextBoxColumn { Name = "Name", HeaderText = "Предмет", FillWeight = 28f });
        gridDrops.Columns.Add(new DataGridViewTextBoxColumn { Name = "Rarity", HeaderText = "Редкость", FillWeight = 14f });
        gridDrops.Columns.Add(new DataGridViewTextBoxColumn { Name = "Stack", HeaderText = "Стало в стеке", FillWeight = 12f });
        gridDrops.Columns.Add(new DataGridViewTextBoxColumn { Name = "Buyer", HeaderText = "Цена на ТП", FillWeight = 14f });
        gridDrops.Columns.Add(new DataGridViewTextBoxColumn { Name = "Net", HeaderText = "Чистыми (-13%)", FillWeight = 14f });

        tabDrops.Controls.Add(gridDrops);
        tabDrops.Controls.Add(pnlDropsTop);

        tabs.TabPages.Add(tabInv);
        tabs.TabPages.Add(tabDrops);

        // 4. Bottom Status Bar
        var pnlBottom = new Panel
        {
            Dock = DockStyle.Bottom,
            Height = 30,
            BackColor = Color.FromArgb(32, 32, 36),
            Padding = new Padding(14, 5, 14, 4)
        };
        lblStatus = new Label
        {
            Text = "Готов к сканированию. Двойной клик по строке открывает предмет на Торговой площадке Steam.",
            AutoSize = true,
            ForeColor = Color.FromArgb(161, 161, 170)
        };
        pnlBottom.Controls.Add(lblStatus);

        Controls.Add(tabs);
        Controls.Add(pnlControls);
        Controls.Add(pnlKpi);
        Controls.Add(pnlBottom);
    }

    private Panel CreateKpiCard(string title, out Label valueLabel, Color accent)
    {
        var card = new Panel
        {
            Dock = DockStyle.Fill,
            Margin = new Padding(4, 2, 4, 2),
            BackColor = Color.FromArgb(39, 39, 42),
            Padding = new Padding(10, 6, 10, 6)
        };

        var lblTitle = new Label
        {
            Text = title,
            Font = new Font("Segoe UI", 8.5f, FontStyle.Regular),
            ForeColor = Color.FromArgb(161, 161, 170),
            AutoSize = true,
            Location = new Point(10, 7)
        };

        valueLabel = new Label
        {
            Text = "—",
            Font = new Font("Segoe UI", 13.5f, FontStyle.Bold),
            ForeColor = accent,
            AutoSize = true,
            Location = new Point(10, 30)
        };

        card.Controls.Add(lblTitle);
        card.Controls.Add(valueLabel);
        return card;
    }

    private Button CreateBtn(string text, Color bg, int width)
    {
        var btn = new Button
        {
            Text = text,
            Size = new Size(width, 30),
            BackColor = bg,
            ForeColor = Color.White,
            FlatStyle = FlatStyle.Flat,
            Font = new Font("Segoe UI", 9f, FontStyle.Bold),
            Cursor = Cursors.Hand,
            Margin = new Padding(0, 2, 10, 4)
        };
        btn.FlatAppearance.BorderSize = 0;
        return btn;
    }

    private DataGridView CreateStyledGrid()
    {
        var grid = new DataGridView
        {
            Dock = DockStyle.Fill,
            BackgroundColor = Color.FromArgb(15, 23, 42),
            BorderStyle = BorderStyle.None,
            AllowUserToAddRows = false,
            AllowUserToDeleteRows = false,
            AllowUserToResizeRows = false,
            ReadOnly = true,
            SelectionMode = DataGridViewSelectionMode.FullRowSelect,
            MultiSelect = false,
            RowHeadersVisible = false,
            AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
            EnableHeadersVisualStyles = false,
            GridColor = Color.FromArgb(39, 39, 42)
        };

        grid.ColumnHeadersDefaultCellStyle = new DataGridViewCellStyle
        {
            BackColor = Color.FromArgb(30, 41, 59),
            ForeColor = Color.FromArgb(226, 232, 240),
            Font = new Font("Segoe UI", 9f, FontStyle.Bold),
            Padding = new Padding(4)
        };
        grid.ColumnHeadersHeight = 32;

        grid.DefaultCellStyle = new DataGridViewCellStyle
        {
            BackColor = Color.FromArgb(15, 23, 42),
            ForeColor = Color.FromArgb(226, 232, 240),
            SelectionBackColor = Color.FromArgb(55, 48, 163),
            SelectionForeColor = Color.White,
            Font = new Font("Segoe UI", 9f, FontStyle.Regular)
        };
        grid.RowTemplate.Height = 28;
        return grid;
    }

    private async void LoadInitialState()
    {
        suppressEvents = true;
        var cur = MarketScanner.GetCurrencyById(cache.CurrencyId);
        cmbCurrency.SelectedItem = cur;
        chkProtect.Checked = cache.ProtectExpensiveFromCraft;
        numThreshold.Value = (decimal)Math.Clamp(cache.MaxCraftPriceThreshold, 0.01, 1000000);
        suppressEvents = false;

        bool needsFreshPrices = cache.Prices.Count == 0 || (DateTime.UtcNow - cache.LastUpdatedUtc) > TimeSpan.FromMinutes(30);
        if (needsFreshPrices)
        {
            await RunFullScanAsync();
        }
        else
        {
            MarketScanner.WriteGameConfigTsv(cache);
            await ReloadInventoryAndDropsAsync();
        }
    }

    private async Task RunFullScanAsync()
    {
        btnRefresh.Enabled = false;
        try
        {
            var cur = (cmbCurrency.SelectedItem as CurrencyOption) ?? MarketScanner.SupportedCurrencies[0];
            cache = await MarketScanner.RefreshMarketPricesAsync(
                cache,
                cur,
                msg => { if (!IsDisposed) Invoke(() => lblStatus.Text = msg); });

            await ReloadInventoryAndDropsAsync();
        }
        catch (Exception ex)
        {
            lblStatus.Text = $"Ошибка загрузки ТП Steam: {ex.Message}";
        }
        finally
        {
            if (!IsDisposed) btnRefresh.Enabled = true;
        }
    }

    private async Task ReloadInventoryAndDropsAsync()
    {
        lblStatus.Text = "Чтение инвентаря Steam...";
        var (rows, sourceLabel) = await MarketScanner.LoadInventoryValuationAsync(cache);
        allInventoryRows = rows;
        RefreshInventoryGrid();
        ReloadDropHistory();

        string updatedText = cache.LastUpdatedUtc > DateTime.MinValue
            ? cache.LastUpdatedUtc.ToLocalTime().ToString("HH:mm:ss")
            : "нет";
        lblStatus.Text = $"{sourceLabel} | База цен ТП: {cache.Prices.Count} лотов (обновлено в {updatedText}) | Порог крафт-защиты синхронизирован с игрой.";
    }

    private void OnCurrencyChanged(object? sender, EventArgs e)
    {
        if (suppressEvents) return;
        _ = RunFullScanAsync();
    }

    private void OnProtectionChanged(object? sender, EventArgs e)
    {
        if (suppressEvents) return;
        cache.ProtectExpensiveFromCraft = chkProtect.Checked;
        cache.MaxCraftPriceThreshold = (double)numThreshold.Value;
        MarketScanner.SaveCacheAndSyncGameConfig(cache);
        MarketScanner.ApplyPricesToInventoryRows(allInventoryRows, cache);
        RefreshInventoryGrid();
        lblStatus.Text = "Настройки защиты от авто-крафта сохранены и мгновенно переданы в игру!";
    }

    private void OnInventoryColumnHeaderClick(object? sender, DataGridViewCellMouseEventArgs e)
    {
        string colName = gridInventory.Columns[e.ColumnIndex].Name;
        if (sortColumn == colName)
            sortDesc = !sortDesc;
        else
        {
            sortColumn = colName;
            sortDesc = true;
        }
        RefreshInventoryGrid();
    }

    private void RefreshInventoryGrid()
    {
        var cur = MarketScanner.GetCurrencyById(cache.CurrencyId);
        string query = txtSearch.Text.Trim();
        int filterIdx = cmbFilter.SelectedIndex;

        IEnumerable<InventoryValuationRow> q = allInventoryRows;
        if (!string.IsNullOrEmpty(query))
            q = q.Where(r => r.Name.Contains(query, StringComparison.OrdinalIgnoreCase) || r.Rarity.Contains(query, StringComparison.OrdinalIgnoreCase));

        q = filterIdx switch
        {
            1 => q.Where(r => r.Marketable),
            2 => q.Where(r => r.DuplicateCount > 0),
            3 => q.Where(r => r.IsProtectedFromCraft),
            _ => q
        };

        Func<InventoryValuationRow, object> keySelector = sortColumn switch
        {
            nameof(InventoryValuationRow.Name) => r => r.Name,
            nameof(InventoryValuationRow.Rarity) => r => GetRarityRank(r.Rarity),
            nameof(InventoryValuationRow.Slot) => r => r.Slot,
            nameof(InventoryValuationRow.Quantity) => r => r.Quantity,
            nameof(InventoryValuationRow.DuplicateCount) => r => r.DuplicateCount,
            nameof(InventoryValuationRow.UnitBuyerPrice) => r => r.UnitBuyerPrice,
            nameof(InventoryValuationRow.UnitSellerNet) => r => r.UnitSellerNet,
            nameof(InventoryValuationRow.MarketListings) => r => r.MarketListings,
            nameof(InventoryValuationRow.IsProtectedFromCraft) => r => r.IsProtectedFromCraft ? 1 : 0,
            _ => r => r.TotalBuyerValue
        };

        displayedInventoryRows = (sortDesc ? q.OrderByDescending(keySelector) : q.OrderBy(keySelector)).ToList();

        gridInventory.SuspendLayout();
        gridInventory.Rows.Clear();

        foreach (var r in displayedInventoryRows)
        {
            string protText = r.IsProtectedFromCraft
                ? "🛡️ ЗАЩИЩЁН"
                : (r.IsFavorite ? "⭐ Избранное" : (r.Marketable ? "Разрешён" : "Не прод."));

            int rowIdx = gridInventory.Rows.Add(
                r.Name,
                r.Rarity,
                r.Slot,
                r.Quantity,
                r.DuplicateCount,
                r.Marketable && r.UnitBuyerPrice > 0 ? MarketScanner.FormatMoney(r.UnitBuyerPrice, cur) : "—",
                r.Marketable && r.UnitSellerNet > 0 ? MarketScanner.FormatMoney(r.UnitSellerNet, cur) : "—",
                r.Marketable && r.TotalBuyerValue > 0 ? MarketScanner.FormatMoney(r.TotalBuyerValue, cur) : "—",
                r.Marketable && r.MarketListings > 0 ? r.MarketListings.ToString("N0") : "—",
                protText);

            var gridRow = gridInventory.Rows[rowIdx];
            gridRow.Cells[1].Style.ForeColor = GetRarityColor(r.Rarity);
            if (r.IsProtectedFromCraft)
            {
                gridRow.Cells[9].Style.ForeColor = Color.FromArgb(253, 224, 71);
                gridRow.Cells[5].Style.ForeColor = Color.FromArgb(52, 211, 153);
            }
        }
        gridInventory.ResumeLayout();

        // Update KPI totals across ALL inventory items
        double totalGross = allInventoryRows.Sum(r => r.TotalBuyerValue);
        double totalNet = allInventoryRows.Sum(r => r.TotalSellerNet);
        double dupesNet = allInventoryRows.Sum(r => r.DuplicatesSellerNet);
        int totalDupeItems = allInventoryRows.Sum(r => r.DuplicateCount);

        lblTotalGross.Text = $"{MarketScanner.FormatMoney(totalGross, cur)} ({allInventoryRows.Sum(r => r.Quantity)} шт.)";
        lblTotalNet.Text = MarketScanner.FormatMoney(totalNet, cur);
        lblDuplicatesNet.Text = $"{MarketScanner.FormatMoney(dupesNet, cur)} ({totalDupeItems} дубл.)";
    }

    private void ReloadDropHistory()
    {
        var cur = MarketScanner.GetCurrencyById(cache.CurrencyId);
        dropRows = MarketScanner.LoadDropHistory(cache);

        gridDrops.SuspendLayout();
        gridDrops.Rows.Clear();

        foreach (var d in dropRows)
        {
            int idx = gridDrops.Rows.Add(
                d.Timestamp,
                d.ItemName,
                d.Rarity,
                d.TotalAfterDrop,
                d.UnitBuyerPrice > 0 ? MarketScanner.FormatMoney(d.UnitBuyerPrice, cur) : "Не продаётся",
                d.UnitSellerNet > 0 ? MarketScanner.FormatMoney(d.UnitSellerNet, cur) : "—");
            gridDrops.Rows[idx].Cells[2].Style.ForeColor = GetRarityColor(d.Rarity);
        }
        gridDrops.ResumeLayout();

        double farmedNet = dropRows.Sum(d => d.UnitSellerNet);
        lblDropsNet.Text = $"{MarketScanner.FormatMoney(farmedNet, cur)} ({dropRows.Count} дропов)";
    }

    private void OnClearDropsClicked(object? sender, EventArgs e)
    {
        var res = MessageBox.Show("Очистить файл истории выпавшего лута?", "Подтверждение", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
        if (res == DialogResult.Yes)
        {
            try
            {
                string path = MarketScanner.GetLootDropsTsvPath();
                if (File.Exists(path)) File.Delete(path);
            }
            catch { }
            ReloadDropHistory();
        }
    }

    private void OnOpenSelectedInSteam(object? sender, EventArgs e)
    {
        if (gridInventory.SelectedRows.Count == 0) return;
        int idx = gridInventory.SelectedRows[0].Index;
        if (idx < 0 || idx >= displayedInventoryRows.Count) return;

        var row = displayedInventoryRows[idx];
        string url = $"steam://openurl/https://steamcommunity.com/market/listings/{MarketScanner.BongoCatAppId}/{Uri.EscapeDataString(row.HashName)}";
        try
        {
            Process.Start(new ProcessStartInfo { FileName = url, UseShellExecute = true });
        }
        catch { }
    }

    private static int GetRarityRank(string rarity) => rarity.ToLowerInvariant() switch
    {
        var s when s.Contains("legend") => 5,
        var s when s.Contains("epic") => 4,
        var s when s.Contains("rare") => 3,
        var s when s.Contains("uncommon") => 2,
        var s when s.Contains("common") => 1,
        _ => 0
    };

    private static Color GetRarityColor(string rarity) => rarity.ToLowerInvariant() switch
    {
        var s when s.Contains("legend") => Color.FromArgb(250, 204, 21),
        var s when s.Contains("epic") => Color.FromArgb(192, 132, 252),
        var s when s.Contains("rare") => Color.FromArgb(96, 165, 250),
        var s when s.Contains("uncommon") => Color.FromArgb(74, 222, 128),
        var s when s.Contains("unique") => Color.FromArgb(244, 114, 182),
        _ => Color.FromArgb(203, 213, 225)
    };
}
