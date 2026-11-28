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
        Size = new Size(880, 720);
        MinimumSize = new Size(780, 620);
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
            Text = "Разблокировка скинов, авто-фарм Steam, сканер цен Торговой площадки и защита дорогих вещей",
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
            Location = new Point(625, 20),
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
            Width = 700,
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
        btnBrowse.Location = new Point(730, 28);
        btnBrowse.Anchor = AnchorStyles.Top | AnchorStyles.Right;
        btnBrowse.Click += OnBrowseClicked;

        pnlPath.Controls.Add(lblPath);
        pnlPath.Controls.Add(txtPath);
        pnlPath.Controls.Add(btnBrowse);

        var pnlOptions = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            Height = 96,
            ColumnCount = 2,
            RowCount = 3,
            Padding = new Padding(16, 2, 16, 4)
        };
        pnlOptions.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50f));
        pnlOptions.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50f));
        pnlOptions.RowStyles.Add(new RowStyle(SizeType.Percent, 33.3f));
        pnlOptions.RowStyles.Add(new RowStyle(SizeType.Percent, 33.3f));
        pnlOptions.RowStyles.Add(new RowStyle(SizeType.Percent, 33.3f));

        chkAutoChest = UiTheme.CreateOptionCheckBox("📦 Авто-открытие сундуков 24/7 (по таймеру за тапы)", saved.AutoOpenChests);
        chkAutoPromo = UiTheme.CreateOptionCheckBox("🎁 Авто-выдача секретных промо-предметов и кодов в Steam", saved.AutoGrantPromos);
        chkAutoExchange = UiTheme.CreateOptionCheckBox("♻️ Авто-крафт дубликатов (10 лишних ➔ редкость выше)", saved.AutoExchangeDuplicates);
        chkAutoPawPass = UiTheme.CreateOptionCheckBox("🐾 Авто-сбор достигнутых наград сезона PawPass", saved.AutoClaimPawPass);
        chkMarketGuard = UiTheme.CreateOptionCheckBox("💰 Цены ТП в игре, лог дропов и защита дорогих скинов от крафта", saved.MarketIntegration);
        chkMarketGuard.ForeColor = UiTheme.AccentYellow;

        pnlOptions.Controls.Add(chkAutoChest, 0, 0);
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
        MarketIntegration: chkMarketGuard.Checked);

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
                Log($"[i] Статус: Сборка пропатчена (Сундуки: {(status.AutoOpenChests ? "ВКЛ" : "ВЫКЛ")}, " +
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
            MessageBox.Show(
                "Патч успешно применён!\n\n" +
                "• Все скины, аксессуары и PawPass: РАЗБЛОКИРОВАНЫ\n" +
                $"• Авто-сундуки 24/7: {(options.AutoOpenChests ? "ВКЛ" : "ВЫКЛ")}\n" +
                $"• Секретные промо-предметы Steam: {(options.AutoGrantPromos ? "ВКЛ" : "ВЫКЛ")}\n" +
                $"• Авто-крафт дубликатов (10 ➔ выше): {(options.AutoExchangeDuplicates ? "ВКЛ" : "ВЫКЛ")}\n" +
                $"• Авто-сбор наград PawPass: {(options.AutoClaimPawPass ? "ВКЛ" : "ВЫКЛ")}\n" +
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
