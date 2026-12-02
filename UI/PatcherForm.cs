using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace BongoCatPatcher;

public sealed class PatcherForm : Form
{
    private TextBox txtPath = null!;
    private TextBox txtLog = null!;
    private Label lblStatus = null!;
    private Button btnLaunch = null!;
    private Button btnPatch = null!;
    private Button btnMarket = null!;
    private Button btnRestore = null!;
    private Button btnSteamHook = null!;
    private Button btnMods = null!;
    private Button btnGameDir = null!;
    private Button btnWatch = null!;

    private CheckBox chkAutoChest = null!;
    private ComboBox cmbChestMode = null!;
    private CheckBox chkAutoPromo = null!;
    private CheckBox chkAutoExchange = null!;
    private CheckBox chkAutoPawPass = null!;
    private CheckBox chkMarketGuard = null!;

    private string? currentAssemblyPath;
    private CancellationTokenSource? watcherCts;

    public PatcherForm()
    {
        DoubleBuffered = true;
        InitializeComponents();
        LoadDetectedPath();
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (watcherCts != null)
        {
            watcherCts.Cancel();
            watcherCts.Dispose();
            watcherCts = null;
        }
        base.OnFormClosing(e);
    }

    private void InitializeComponents()
    {
        var saved = PatchOptions.LoadSaved();

        Text = "Bongo Cat Assembly Patcher & Steam Market Scanner";
        Size = new Size(900, 730);
        MinimumSize = new Size(800, 630);
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = UiTheme.BgDark;
        ForeColor = UiTheme.TextPrimary;
        Font = new Font("Segoe UI", 9.5f, FontStyle.Regular);

        var pnlHeader = new Panel
        {
            Dock = DockStyle.Top,
            Height = 85,
            BackColor = UiTheme.BgPanel,
            Padding = new Padding(16, 12, 16, 12)
        };

        var lblTitle = new Label
        {
            Text = "🐱 Bongo Cat Patcher & Market Scanner",
            Font = new Font("Segoe UI", 15f, FontStyle.Bold),
            ForeColor = UiTheme.AccentPurple,
            AutoSize = true,
            Location = new Point(16, 12)
        };

        var lblSubtitle = new Label
        {
            Text = "Разблокировка скинов, авто-фарм сундуков (включая скрытые и эмоции), сканер цен ТП и защита лута",
            Font = new Font("Segoe UI", 9f),
            ForeColor = UiTheme.TextMuted,
            AutoSize = true,
            Location = new Point(18, 48)
        };

        lblStatus = new Label
        {
            Text = "СТАТУС: ПОИСК...",
            Font = new Font("Segoe UI", 9.5f, FontStyle.Bold),
            ForeColor = Color.White,
            BackColor = UiTheme.BgMutedButton,
            AutoSize = false,
            TextAlign = ContentAlignment.MiddleCenter,
            Size = new Size(225, 34),
            Location = new Point(645, 20),
            Anchor = AnchorStyles.Top | AnchorStyles.Right
        };

        pnlHeader.Controls.Add(lblTitle);
        pnlHeader.Controls.Add(lblSubtitle);
        pnlHeader.Controls.Add(lblStatus);

        var pnlPath = new Panel
        {
            Dock = DockStyle.Top,
            Height = 65,
            Padding = new Padding(16, 10, 16, 10)
        };

        var lblPath = new Label
        {
            Text = "Путь к игре (Assembly-CSharp.dll):",
            Location = new Point(16, 8),
            AutoSize = true,
            ForeColor = UiTheme.TextLabel
        };

        txtPath = new TextBox
        {
            Location = new Point(18, 30),
            Width = 720,
            Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
            BackColor = UiTheme.BgPanel,
            ForeColor = UiTheme.TextSecondary,
            BorderStyle = BorderStyle.FixedSingle
        };
        txtPath.TextChanged += (_, _) =>
        {
            currentAssemblyPath = txtPath.Text;
            UpdateStatus();
        };

        var btnBrowse = UiTheme.CreateButton("Обзор...", UiTheme.BgMutedButton, 110, 27, 9f, Padding.Empty);
        btnBrowse.Location = new Point(750, 28);
        btnBrowse.Anchor = AnchorStyles.Top | AnchorStyles.Right;
        btnBrowse.Click += OnBrowseClicked;

        pnlPath.Controls.Add(lblPath);
        pnlPath.Controls.Add(txtPath);
        pnlPath.Controls.Add(btnBrowse);

        var pnlOptions = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            Height = 104,
            ColumnCount = 2,
            RowCount = 3,
            Padding = new Padding(16, 2, 16, 4)
        };
        pnlOptions.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 54f));
        pnlOptions.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 46f));
        pnlOptions.RowStyles.Add(new RowStyle(SizeType.Percent, 35f));
        pnlOptions.RowStyles.Add(new RowStyle(SizeType.Percent, 32.5f));
        pnlOptions.RowStyles.Add(new RowStyle(SizeType.Percent, 32.5f));

        // Панель сундуков с выбором режима (Косметика + Эмоции 50/50 | Только косметика | Только эмоции)
        var pnlChestRow = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            WrapContents = false,
            Margin = Padding.Empty
        };

        chkAutoChest = new CheckBox
        {
            Text = "📦 Сундуки 24/7 (даже скрытые):",
            Checked = saved.AutoOpenChests,
            AutoSize = true,
            ForeColor = UiTheme.TextSecondary,
            Font = new Font("Segoe UI", 9f, FontStyle.Regular),
            Cursor = Cursors.Hand,
            Margin = new Padding(2, 5, 6, 2)
        };

        cmbChestMode = new ComboBox
        {
            DropDownStyle = ComboBoxStyle.DropDownList,
            Width = 198,
            BackColor = UiTheme.BgPanel,
            ForeColor = Color.White,
            FlatStyle = FlatStyle.Flat,
            Font = new Font("Segoe UI", 8.75f, FontStyle.Regular),
            Margin = new Padding(0, 3, 4, 2),
            Enabled = saved.AutoOpenChests
        };
        cmbChestMode.Items.AddRange([
            AutoChestMode.BothAlternating.ToDisplayName(),
            AutoChestMode.CosmeticsOnly.ToDisplayName(),
            AutoChestMode.EmotesOnly.ToDisplayName()
        ]);
        cmbChestMode.SelectedIndex = Math.Clamp((int)saved.ChestMode, 0, 2);
        chkAutoChest.CheckedChanged += (_, _) => cmbChestMode.Enabled = chkAutoChest.Checked;

        pnlChestRow.Controls.Add(chkAutoChest);
        pnlChestRow.Controls.Add(cmbChestMode);

        chkAutoPromo = UiTheme.CreateOptionCheckBox("🎁 Авто-выдача секретных промо-предметов и кодов в Steam", saved.AutoGrantPromos);
        chkAutoExchange = UiTheme.CreateOptionCheckBox("♻️ Авто-крафт дубликатов (10 лишних ➔ редкость выше)", saved.AutoExchangeDuplicates);
        chkAutoPawPass = UiTheme.CreateOptionCheckBox("🐾 Авто-сбор наград сезона PawPass и дверец Календаря", saved.AutoClaimPawPass);
        chkMarketGuard = UiTheme.CreateOptionCheckBox("💰 Цены ТП в игре, лог дропов и защита дорогих скинов (крафт + корзина)", saved.MarketIntegration);
        chkMarketGuard.ForeColor = UiTheme.AccentYellow;

        pnlOptions.Controls.Add(pnlChestRow, 0, 0);
        pnlOptions.Controls.Add(chkAutoPromo, 1, 0);
        pnlOptions.Controls.Add(chkAutoExchange, 0, 1);
        pnlOptions.Controls.Add(chkAutoPawPass, 1, 1);
        pnlOptions.Controls.Add(chkMarketGuard, 0, 2);
        pnlOptions.SetColumnSpan(chkMarketGuard, 2);

        var pnlButtons = new FlowLayoutPanel
        {
            Dock = DockStyle.Top,
            Height = 94,
            Padding = new Padding(16, 4, 16, 4),
            AutoScroll = false
        };

        btnLaunch = UiTheme.CreateButton("🎮 Запустить Bongo Cat", UiTheme.AccentEmerald, 195);
        btnLaunch.Click += OnLaunchClicked;

        btnPatch = UiTheme.CreateButton("🚀 Применить патч", UiTheme.AccentGreen, 160);
        btnPatch.Click += OnPatchClicked;

        btnMarket = UiTheme.CreateButton("💰 Рынок и Лут Steam", UiTheme.AccentAmber, 195);
        btnMarket.Click += OnMarketClicked;

        btnRestore = UiTheme.CreateButton("🔄 Восстановить", UiTheme.AccentRed, 140);
        btnRestore.Click += OnRestoreClicked;

        btnSteamHook = UiTheme.CreateButton("⚡ Интеграция в Steam", UiTheme.AccentViolet, 180);
        btnSteamHook.Click += OnToggleSteamHookClicked;

        btnWatch = UiTheme.CreateButton("🛡️ Защита Steam", UiTheme.AccentNeutral, 150);
        btnWatch.Click += OnToggleWatcherClicked;

        btnMods = UiTheme.CreateButton("🎨 Папка скинов", UiTheme.BgSecondaryButton, 140);
        btnMods.Click += OnOpenModsClicked;

        btnGameDir = UiTheme.CreateButton("📂 Папка игры", UiTheme.BgSecondaryButton, 130);
        btnGameDir.Click += OnOpenGameDirClicked;

        pnlButtons.Controls.AddRange([
            btnLaunch, btnPatch, btnMarket, btnRestore,
            btnSteamHook, btnWatch, btnMods, btnGameDir
        ]);

        var pnlLog = new Panel
        {
            Dock = DockStyle.Fill,
            Padding = new Padding(16, 0, 16, 16)
        };

        txtLog = new TextBox
        {
            Multiline = true,
            ReadOnly = true,
            Dock = DockStyle.Fill,
            BackColor = UiTheme.BgConsole,
            ForeColor = UiTheme.AccentMint,
            Font = new Font("Consolas", 9.5f),
            ScrollBars = ScrollBars.Vertical,
            BorderStyle = BorderStyle.FixedSingle
        };

        pnlLog.Controls.Add(txtLog);

        Controls.Add(pnlLog);
        Controls.Add(pnlButtons);
        Controls.Add(pnlOptions);
        Controls.Add(pnlPath);
        Controls.Add(pnlHeader);
    }

    private PatchOptions ReadSelectedOptions() => new(
        AutoOpenChests: chkAutoChest.Checked,
        AutoGrantPromos: chkAutoPromo.Checked,
        AutoExchangeDuplicates: chkAutoExchange.Checked,
        AutoClaimPawPass: chkAutoPawPass.Checked,
        MarketIntegration: chkMarketGuard.Checked,
        ChestMode: (AutoChestMode)Math.Clamp(cmbChestMode.SelectedIndex, 0, 2));

    private void SetBusyState(bool busy)
    {
        btnPatch.Enabled = !busy;
        btnRestore.Enabled = !busy;
        btnLaunch.Enabled = !busy;
    }

    private void Log(string message)
    {
        if (IsDisposed) return;
        if (InvokeRequired)
        {
            BeginInvoke(new Action<string>(Log), message);
            return;
        }

        txtLog.AppendText($"[{DateTime.Now:HH:mm:ss}] {message}{Environment.NewLine}");
    }

    private void LoadDetectedPath()
    {
        Log("Поиск установки Bongo Cat...");
        currentAssemblyPath = PatcherCore.ResolveAssemblyPath(null, Log);

        if (!string.IsNullOrEmpty(currentAssemblyPath))
        {
            txtPath.Text = currentAssemblyPath;
            var status = PatcherCore.GetPatchStatus(currentAssemblyPath);
            if (status.IsPatched && status.EnabledAutomationsCount > 0)
            {
                chkAutoChest.Checked = status.AutoOpenChests;
                cmbChestMode.SelectedIndex = Math.Clamp((int)status.ChestMode, 0, 2);
                cmbChestMode.Enabled = status.AutoOpenChests;
                chkAutoPromo.Checked = status.AutoGrantPromos;
                chkAutoExchange.Checked = status.AutoExchangeDuplicates;
                chkAutoPawPass.Checked = status.AutoClaimPawPass;
                chkMarketGuard.Checked = status.MarketIntegration;
            }
            UpdateStatus(announce: true);
        }
        else
        {
            Log("[-] Игра не найдена автоматически. Укажите путь вручную через 'Обзор...'.");
            lblStatus.Text = "ИГРА НЕ НАЙДЕНА";
            lblStatus.BackColor = UiTheme.AccentRed;
        }

        UpdateSteamHookButton();
    }

    private void UpdateStatus(bool announce = false)
    {
        if (string.IsNullOrEmpty(currentAssemblyPath) || !File.Exists(currentAssemblyPath))
        {
            lblStatus.Text = "ФАЙЛ НЕ НАЙДЕН";
            lblStatus.BackColor = UiTheme.AccentRed;
            return;
        }

        var status = PatcherCore.GetPatchStatus(currentAssemblyPath);
        if (status.IsPatched)
        {
            int count = status.EnabledAutomationsCount;
            lblStatus.Text = count > 0 ? $"✔ ПАТЧ + МОДУЛИ ({count}/5)" : "✔ ПРОПАТЧЕНА";
            lblStatus.BackColor = UiTheme.AccentEmerald;
            if (announce)
            {
                string chestText = status.AutoOpenChests ? $"ВКЛ [{status.ChestMode.ToDisplayName()}]" : "ВЫКЛ";
                Log($"[i] Статус: Сборка пропатчена (Сундуки: {chestText}, " +
                    $"Промо: {(status.AutoGrantPromos ? "ВКЛ" : "ВЫКЛ")}, " +
                    $"Крафт: {(status.AutoExchangeDuplicates ? "ВКЛ" : "ВЫКЛ")}, " +
                    $"PawPass: {(status.AutoClaimPawPass ? "ВКЛ" : "ВЫКЛ")}, " +
                    $"ТП-защита: {(status.MarketIntegration ? "ВКЛ" : "ВЫКЛ")}).");
            }
        }
        else
        {
            lblStatus.Text = "ORIGINAL / ЧИСТАЯ";
            lblStatus.BackColor = UiTheme.AccentOrange;
            if (announce) Log("[i] Статус: Сборка оригинальная / чистая.");
        }

        UpdateSteamHookButton();
    }

    private void UpdateSteamHookButton()
    {
        bool hooked = SteamIntegration.IsSteamHookInstalled();
        btnSteamHook.BackColor = hooked ? UiTheme.AccentEmerald : UiTheme.AccentViolet;
        btnSteamHook.Text = hooked ? "⚡ Steam Hook: ВКЛ" : "⚡ Интеграция в Steam";
    }

    private void OnMarketClicked(object? sender, EventArgs e)
    {
        using var marketForm = new MarketForm();
        marketForm.ShowDialog(this);
    }

    private void OnLaunchClicked(object? sender, EventArgs e)
    {
        Log("Запуск Bongo Cat...");
        string? exePath = PatcherCore.ResolveGameExePath(currentAssemblyPath, Log);
        Task.Run(() =>
        {
            bool ok = PatcherCore.LaunchGame(exePath, null, Log);
            if (ok && !IsDisposed)
                BeginInvoke(() => UpdateStatus());
        });
    }

    private void OnToggleSteamHookClicked(object? sender, EventArgs e)
    {
        string currentExe = Environment.ProcessPath ?? Application.ExecutablePath;
        bool hooked = SteamIntegration.IsSteamHookInstalled(currentExe);

        if (hooked)
        {
            var res = MessageBox.Show(
                "Параметр запуска в Steam уже установлен.\n\nЖелаете отключить интеграцию в Steam?",
                "Steam Launch Hook",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Question);

            if (res == DialogResult.Yes)
            {
                SteamIntegration.RemoveSteamLaunchHook(Log);
                UpdateSteamHookButton();
            }
        }
        else
        {
            bool ok = SteamIntegration.InstallSteamLaunchHook(currentExe, Log);
            UpdateSteamHookButton();
            if (ok)
            {
                string cmd = SteamIntegration.GetRecommendedLaunchOption(currentExe);
                try { Clipboard.SetText(cmd); } catch { }
                MessageBox.Show(
                    "Параметр запуска успешно привязан к Bongo Cat в Steam!\n\n" +
                    $"Параметр запуска: {cmd}\n(также скопирован в буфер обмена)",
                    "Успех",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Information);
            }
        }
    }

    private void OnBrowseClicked(object? sender, EventArgs e)
    {
        using var ofd = new OpenFileDialog
        {
            Title = "Выберите Assembly-CSharp.dll или BongoCat.exe",
            Filter = "Исполняемые файлы и библиотеки (*.dll;*.exe)|*.dll;*.exe|Все файлы (*.*)|*.*"
        };

        if (ofd.ShowDialog() == DialogResult.OK)
        {
            txtPath.Text = PatcherCore.ResolveAssemblyPath(ofd.FileName, Log) ?? ofd.FileName;
        }
    }

    private async void OnPatchClicked(object? sender, EventArgs e)
    {
        string? asmPath = currentAssemblyPath;
        if (string.IsNullOrEmpty(asmPath) || !File.Exists(asmPath))
        {
            MessageBox.Show("Укажите корректный путь к Assembly-CSharp.dll перед применением патча.", "Ошибка", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        var options = ReadSelectedOptions();
        SetBusyState(true);
        Log("Запуск процесса патчинга сборки...");

        bool ok;
        try
        {
            ok = await Task.Run(() => PatcherCore.ApplyPatch(asmPath, Log, options));
        }
        finally
        {
            if (!IsDisposed) SetBusyState(false);
        }

        if (IsDisposed) return;
        UpdateStatus();

        if (ok)
        {
            Log("[V] Патч успешно завершён!");
            string chestDesc = options.AutoOpenChests
                ? $"ВКЛ ({options.ChestMode.ToDisplayName()}, работает при скрытой иконке)"
                : "ВЫКЛ";
            MessageBox.Show(
                "Патч успешно применён!\n\n" +
                "• Все скины, аксессуары, Календарь и PawPass: РАЗБЛОКИРОВАНЫ\n" +
                $"• Авто-сундуки 24/7: {chestDesc}\n" +
                $"• Секретные промо-предметы Steam: {(options.AutoGrantPromos ? "ВКЛ" : "ВЫКЛ")}\n" +
                $"• Авто-крафт дубликатов (10 ➔ выше): {(options.AutoExchangeDuplicates ? "ВКЛ" : "ВЫКЛ")}\n" +
                $"• Авто-сбор наград PawPass и Календаря: {(options.AutoClaimPawPass ? "ВКЛ" : "ВЫКЛ")}\n" +
                $"• Цены ТП, лог дропов и защита скинов: {(options.MarketIntegration ? "ВКЛ" : "ВЫКЛ")}",
                "Успех",
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);
        }
    }

    private async void OnRestoreClicked(object? sender, EventArgs e)
    {
        string? asmPath = currentAssemblyPath;
        if (string.IsNullOrEmpty(asmPath) || !File.Exists(asmPath))
        {
            MessageBox.Show("Укажите корректный путь к Assembly-CSharp.dll.", "Ошибка", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        SetBusyState(true);
        Log("Восстановление оригинальной сборки...");

        bool ok;
        try
        {
            ok = await Task.Run(() => PatcherCore.Restore(asmPath, Log));
        }
        finally
        {
            if (!IsDisposed) SetBusyState(false);
        }

        if (IsDisposed) return;
        UpdateStatus();

        if (ok)
        {
            Log("[V] Сборка возвращена в исходное состояние.");
            MessageBox.Show("Оригинальная сборка успешно восстановлена!", "Восстановление", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
    }

    private void OnOpenModsClicked(object? sender, EventArgs e)
    {
        if (string.IsNullOrEmpty(currentAssemblyPath)) return;
        string modsDir = PatcherCore.EnsureModsDirectory(currentAssemblyPath, Log);
        if (Directory.Exists(modsDir))
            Process.Start("explorer.exe", modsDir);
    }

    private void OnOpenGameDirClicked(object? sender, EventArgs e)
    {
        if (string.IsNullOrEmpty(currentAssemblyPath)) return;
        string? gameDir = GameLocator.GetGameRootFromAssemblyPath(currentAssemblyPath);
        if (!string.IsNullOrEmpty(gameDir) && Directory.Exists(gameDir))
            Process.Start("explorer.exe", gameDir);
    }

    private void OnToggleWatcherClicked(object? sender, EventArgs e)
    {
        if (watcherCts != null)
        {
            watcherCts.Cancel();
            watcherCts.Dispose();
            watcherCts = null;
            btnWatch.BackColor = UiTheme.AccentNeutral;
            btnWatch.Text = "🛡️ Защита Steam";
            Log("[i] Защита Steam Update Guardian отключена.");
            return;
        }

        if (string.IsNullOrEmpty(currentAssemblyPath) || !File.Exists(currentAssemblyPath))
        {
            MessageBox.Show("Сначала укажите путь к игре.", "Ошибка", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        string targetPath = currentAssemblyPath;
        var cts = new CancellationTokenSource();
        watcherCts = cts;
        btnWatch.BackColor = UiTheme.AccentEmerald;
        btnWatch.Text = "🛡️ Защита активна";

        var options = ReadSelectedOptions();
        Task.Run(() => PatcherCore.StartWatcher(targetPath, Log, cts.Token, options));
    }
}
