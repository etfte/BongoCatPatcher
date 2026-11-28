using System.Drawing;
using System.Windows.Forms;

namespace BongoCatPatcher;

public sealed class BufferedDataGridView : DataGridView
{
    public BufferedDataGridView()
    {
        DoubleBuffered = true;
    }
}

public static class UiTheme
{
    public static readonly Color BgDark = Color.FromArgb(24, 24, 27);
    public static readonly Color BgSubHeader = Color.FromArgb(32, 32, 36);
    public static readonly Color BgPanel = Color.FromArgb(39, 39, 42);
    public static readonly Color BgMutedButton = Color.FromArgb(63, 63, 70);
    public static readonly Color BgSecondaryButton = Color.FromArgb(75, 85, 99);
    public static readonly Color BgConsole = Color.FromArgb(15, 23, 42);
    public static readonly Color BgGridHeader = Color.FromArgb(30, 41, 59);
    public static readonly Color BgGridSelection = Color.FromArgb(55, 48, 163);

    public static readonly Color TextPrimary = Color.FromArgb(244, 244, 245);
    public static readonly Color TextSecondary = Color.FromArgb(228, 228, 231);
    public static readonly Color TextLabel = Color.FromArgb(212, 212, 216);
    public static readonly Color TextMuted = Color.FromArgb(161, 161, 170);

    public static readonly Color AccentPurple = Color.FromArgb(167, 139, 250);
    public static readonly Color AccentViolet = Color.FromArgb(139, 92, 246);
    public static readonly Color AccentIndigo = Color.FromArgb(99, 102, 241);
    public static readonly Color AccentBlue = Color.FromArgb(59, 130, 246);
    public static readonly Color AccentSky = Color.FromArgb(56, 189, 248);
    public static readonly Color AccentEmerald = Color.FromArgb(16, 185, 129);
    public static readonly Color AccentMint = Color.FromArgb(52, 211, 153);
    public static readonly Color AccentGreen = Color.FromArgb(34, 197, 94);
    public static readonly Color AccentAmber = Color.FromArgb(217, 119, 6);
    public static readonly Color AccentOrange = Color.FromArgb(245, 158, 11);
    public static readonly Color AccentGold = Color.FromArgb(251, 191, 36);
    public static readonly Color AccentYellow = Color.FromArgb(253, 224, 71);
    public static readonly Color AccentRed = Color.FromArgb(239, 68, 68);
    public static readonly Color AccentNeutral = Color.FromArgb(107, 114, 128);

    public static Button CreateButton(
        string text,
        Color backColor,
        int width,
        int height = 36,
        float fontSize = 9.5f,
        Padding? margin = null)
    {
        var btn = new Button
        {
            Text = text,
            Size = new Size(width, height),
            BackColor = backColor,
            ForeColor = Color.White,
            FlatStyle = FlatStyle.Flat,
            Margin = margin ?? new Padding(0, 0, 8, 8),
            Font = new Font("Segoe UI", fontSize, FontStyle.Bold),
            Cursor = Cursors.Hand
        };
        btn.FlatAppearance.BorderSize = 0;
        return btn;
    }

    public static CheckBox CreateOptionCheckBox(string text, bool isChecked = true) => new()
    {
        Text = text,
        Checked = isChecked,
        AutoSize = true,
        Dock = DockStyle.Fill,
        ForeColor = TextSecondary,
        Font = new Font("Segoe UI", 9f, FontStyle.Regular),
        Cursor = Cursors.Hand,
        Margin = new Padding(2, 2, 8, 2)
    };

    public static Panel CreateKpiCard(string title, out Label valueLabel, Color accent)
    {
        var card = new Panel
        {
            Dock = DockStyle.Fill,
            Margin = new Padding(4, 2, 4, 2),
            BackColor = BgPanel,
            Padding = new Padding(10, 6, 10, 6)
        };

        var lblTitle = new Label
        {
            Text = title,
            Font = new Font("Segoe UI", 8.5f, FontStyle.Regular),
            ForeColor = TextMuted,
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

    public static BufferedDataGridView CreateStyledGrid()
    {
        var grid = new BufferedDataGridView
        {
            Dock = DockStyle.Fill,
            BackgroundColor = BgConsole,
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
            GridColor = BgPanel
        };

        grid.ColumnHeadersDefaultCellStyle = new DataGridViewCellStyle
        {
            BackColor = BgGridHeader,
            ForeColor = Color.FromArgb(226, 232, 240),
            Font = new Font("Segoe UI", 9f, FontStyle.Bold),
            Padding = new Padding(4)
        };
        grid.ColumnHeadersHeight = 32;

        grid.DefaultCellStyle = new DataGridViewCellStyle
        {
            BackColor = BgConsole,
            ForeColor = Color.FromArgb(226, 232, 240),
            SelectionBackColor = BgGridSelection,
            SelectionForeColor = Color.White,
            Font = new Font("Segoe UI", 9f, FontStyle.Regular)
        };
        grid.RowTemplate.Height = 28;
        return grid;
    }

    public static int GetRarityRank(string rarity) => rarity.ToLowerInvariant() switch
    {
        var s when s.Contains("legend") => 5,
        var s when s.Contains("epic") => 4,
        var s when s.Contains("rare") => 3,
        var s when s.Contains("uncommon") => 2,
        var s when s.Contains("common") => 1,
        _ => 0
    };

    public static Color GetRarityColor(string rarity) => rarity.ToLowerInvariant() switch
    {
        var s when s.Contains("legend") => Color.FromArgb(250, 204, 21),
        var s when s.Contains("epic") => Color.FromArgb(192, 132, 252),
        var s when s.Contains("rare") => Color.FromArgb(96, 165, 250),
        var s when s.Contains("uncommon") => Color.FromArgb(74, 222, 128),
        var s when s.Contains("unique") => Color.FromArgb(244, 114, 182),
        _ => Color.FromArgb(203, 213, 225)
    };
}
