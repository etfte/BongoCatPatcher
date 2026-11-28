using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace BongoCatPatcher;

public sealed class MarketForm : Form
{
    private MarketCacheData cache;
    private List<InventoryValuationRow> allInventoryRows = [];
    private List<InventoryValuationRow> displayedInventoryRows = [];
    private List<LootDropRow> dropRows = [];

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

    private BufferedDataGridView gridInventory = null!;
    private BufferedDataGridView gridDrops = null!;

    private CancellationTokenSource? scanCts;
    private string sortColumn = nameof(InventoryValuationRow.TotalBuyerValue);
    private bool sortDesc = true;
    private bool suppressEvents;

    public MarketForm()
    {
        DoubleBuffered = true;
        cache = MarketScanner.LoadCache();
        InitializeComponents();
        LoadInitialState();
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        CancelOngoingScan();
        base.OnFormClosing(e);
    }

    private CancellationToken ResetScanToken()
    {
        CancelOngoingScan();
        scanCts = new CancellationTokenSource();
        return scanCts.Token;
    }

    private void CancelOngoingScan()
    {
        if (scanCts != null)
        {
            scanCts.Cancel();
            scanCts.Dispose();
            scanCts = null;
        }
    }

    private void InitializeComponents()
    {
        Text = "💰 Сканер цен ТП Steam, Оценка инвентаря и Лог лута — Bongo Cat";
        Size = new Size(1080, 720);
        MinimumSize = new Size(940, 600);
        StartPosition = FormStartPosition.CenterParent;
        BackColor = UiTheme.BgDark;
        ForeColor = UiTheme.TextPrimary;
        Font = new Font("Segoe UI", 9.5f, FontStyle.Regular);

        var pnlKpi = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            Height = 86,
            ColumnCount = 4,
            RowCount = 1,
            Padding = new Padding(12, 10, 12, 6),
            BackColor = UiTheme.BgSubHeader
        };
        for (int i = 0; i < 4; i++)
            pnlKpi.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 25f));

        pnlKpi.Controls.Add(UiTheme.CreateKpiCard("💰 Полная стоимость (цены ТП)", out lblTotalGross, UiTheme.AccentPurple), 0, 0);
        pnlKpi.Controls.Add(UiTheme.CreateKpiCard("🏦 Чистыми на баланс (-13% Steam)", out lblTotalNet, UiTheme.AccentMint), 1, 0);
        pnlKpi.Controls.Add(UiTheme.CreateKpiCard("♻️ Чистыми за лишние дубли (>1 шт.)", out lblDuplicatesNet, UiTheme.AccentSky), 2, 0);
        pnlKpi.Controls.Add(UiTheme.CreateKpiCard("🎁 Нафармлено по истории дропов", out lblDropsNet, UiTheme.AccentGold), 3, 0);

        var pnlControls = new FlowLayoutPanel
        {
            Dock = DockStyle.Top,
            Height = 82,
            Padding = new Padding(14, 8, 14, 6),
            BackColor = UiTheme.BgPanel,
            WrapContents = true
        };

        var lblCur = new Label { Text = "Валюта:", AutoSize = true, Margin = new Padding(0, 7, 4, 4), ForeColor = UiTheme.TextLabel };
        cmbCurrency = new ComboBox
        {
            DropDownStyle = ComboBoxStyle.DropDownList,
            Width = 95,
            BackColor = UiTheme.BgDark,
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
            ForeColor = UiTheme.AccentYellow,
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
            BackColor = UiTheme.BgDark,
            ForeColor = Color.White,
            Margin = new Padding(0, 3, 16, 4)
        };
        numThreshold.ValueChanged += OnProtectionChanged;

        var toolbarBtnMargin = new Padding(0, 2, 10, 4);
        btnRefresh = UiTheme.CreateButton("🔄 Сканировать ТП и Инвентарь", UiTheme.AccentEmerald, 235, 30, 9f, toolbarBtnMargin);
        btnRefresh.Click += async (_, _) => await RunFullScanAsync();

        btnOpenSteam = UiTheme.CreateButton("🌐 Открыть лот в Steam", UiTheme.AccentIndigo, 185, 30, 9f, toolbarBtnMargin);
        btnOpenSteam.Click += OnOpenSelectedInSteam;

        var lblSearch = new Label { Text = "Поиск:", AutoSize = true, Margin = new Padding(0, 9, 4, 0), ForeColor = UiTheme.TextLabel };
        txtSearch = new TextBox
        {
            Width = 210,
            BackColor = UiTheme.BgDark,
            ForeColor = Color.White,
            BorderStyle = BorderStyle.FixedSingle,
            Margin = new Padding(0, 6, 14, 0)
        };
        txtSearch.TextChanged += (_, _) => RefreshInventoryGrid();

        var lblFilter = new Label { Text = "Фильтр:", AutoSize = true, Margin = new Padding(0, 9, 4, 0), ForeColor = UiTheme.TextLabel };
        cmbFilter = new ComboBox
        {
            DropDownStyle = ComboBoxStyle.DropDownList,
            Width = 240,
            BackColor = UiTheme.BgDark,
            ForeColor = Color.White,
            FlatStyle = FlatStyle.Flat,
            Margin = new Padding(0, 5, 14, 0)
        };
        cmbFilter.Items.AddRange([
            "Все предметы инвентаря",
            "Только продаваемые на ТП Steam",
            "Только лишние дубликаты (> 1 шт.)",
            "Защищённые от авто-крафта (дорогие)"
        ]);
        cmbFilter.SelectedIndex = 0;
        cmbFilter.SelectedIndexChanged += (_, _) => RefreshInventoryGrid();

        pnlControls.Controls.AddRange([
            lblCur, cmbCurrency, chkProtect, numThreshold, btnRefresh, btnOpenSteam,
            lblSearch, txtSearch, lblFilter, cmbFilter
        ]);

        var tabs = new TabControl
        {
            Dock = DockStyle.Fill,
            Font = new Font("Segoe UI", 9.5f, FontStyle.Bold)
        };

        var tabInv = new TabPage("📦 Оценка инвентаря и Защита от крафта")
        {
            BackColor = UiTheme.BgDark,
            Padding = new Padding(8)
        };

        gridInventory = UiTheme.CreateStyledGrid();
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
        gridInventory.CellDoubleClick += OnOpenSelectedInSteam;
        tabInv.Controls.Add(gridInventory);

        var tabDrops = new TabPage("📜 Живой лог выпавшего лута")
        {
            BackColor = UiTheme.BgDark,
            Padding = new Padding(8)
        };

        var pnlDropsTop = new FlowLayoutPanel
        {
            Dock = DockStyle.Top,
            Height = 40,
            BackColor = UiTheme.BgDark
        };
        var btnReloadDrops = UiTheme.CreateButton("🔄 Обновить лог дропов", UiTheme.AccentBlue, 190, 30, 9f, toolbarBtnMargin);
        btnReloadDrops.Click += (_, _) => ReloadDropHistory();
        var btnClearDrops = UiTheme.CreateButton("🗑️ Очистить историю", UiTheme.AccentRed, 170, 30, 9f, toolbarBtnMargin);
        btnClearDrops.Click += OnClearDropsClicked;
        pnlDropsTop.Controls.Add(btnReloadDrops);
        pnlDropsTop.Controls.Add(btnClearDrops);

        gridDrops = UiTheme.CreateStyledGrid();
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

        var pnlBottom = new Panel
        {
            Dock = DockStyle.Bottom,
            Height = 30,
            BackColor = UiTheme.BgSubHeader,
            Padding = new Padding(14, 5, 14, 4)
        };
        lblStatus = new Label
        {
            Text = "Готов к сканированию. Двойной клик по строке открывает предмет на Торговой площадке Steam.",
            AutoSize = true,
            ForeColor = UiTheme.TextMuted
        };
        pnlBottom.Controls.Add(lblStatus);

        Controls.Add(tabs);
        Controls.Add(pnlControls);
        Controls.Add(pnlKpi);
        Controls.Add(pnlBottom);
    }

    private async void LoadInitialState()
    {
        suppressEvents = true;
        cmbCurrency.SelectedItem = MarketScanner.GetCurrencyById(cache.CurrencyId);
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
            await ReloadInventoryAndDropsAsync(ResetScanToken());
        }
    }

    private async Task RunFullScanAsync()
    {
        var ct = ResetScanToken();
        btnRefresh.Enabled = false;
        try
        {
            var cur = (cmbCurrency.SelectedItem as CurrencyOption) ?? MarketScanner.SupportedCurrencies[0];
            cache = await MarketScanner.RefreshMarketPricesAsync(
                cache,
                cur,
                msg =>
                {
                    if (!IsDisposed && !ct.IsCancellationRequested)
                        BeginInvoke(() => { if (!IsDisposed) lblStatus.Text = msg; });
                },
                ct);

            if (!IsDisposed && !ct.IsCancellationRequested)
                await ReloadInventoryAndDropsAsync(ct);
        }
        catch (OperationCanceledException)
        {
            // Scan superseded or window closed
        }
        catch (Exception ex)
        {
            if (!IsDisposed)
                lblStatus.Text = $"Ошибка загрузки ТП Steam: {ex.Message}";
        }
        finally
        {
            if (!IsDisposed)
                btnRefresh.Enabled = true;
        }
    }

    private async Task ReloadInventoryAndDropsAsync(CancellationToken ct)
    {
        if (IsDisposed) return;
        lblStatus.Text = "Чтение инвентаря Steam...";

        var (rows, sourceLabel) = await MarketScanner.LoadInventoryValuationAsync(cache, ct);
        if (IsDisposed || ct.IsCancellationRequested) return;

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
        {
            q = q.Where(r =>
                r.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                r.Rarity.Contains(query, StringComparison.OrdinalIgnoreCase));
        }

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
            nameof(InventoryValuationRow.Rarity) => r => UiTheme.GetRarityRank(r.Rarity),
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
            gridRow.Cells[1].Style.ForeColor = UiTheme.GetRarityColor(r.Rarity);
            if (r.IsProtectedFromCraft)
            {
                gridRow.Cells[9].Style.ForeColor = UiTheme.AccentYellow;
                gridRow.Cells[5].Style.ForeColor = UiTheme.AccentMint;
            }
        }
        gridInventory.ResumeLayout();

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
            gridDrops.Rows[idx].Cells[2].Style.ForeColor = UiTheme.GetRarityColor(d.Rarity);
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
            catch
            {
                // Ignore IO lock
            }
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
        catch
        {
            // Ignore shell launch error
        }
    }
}
