namespace DnfAutoUp;

public partial class MainForm : Form
{
    private const int WinW = 640;
    private const int WinH = 506;
    private const int Edge = 16;

    private readonly Dictionary<string, TemplateRow> _templateRows = new(StringComparer.OrdinalIgnoreCase);

    private sealed class TemplateRow
    {
        public required string Key;
        public required Label Status;
        public required AntButton Collect;
        public required AntButton Clear;
    }

    private static readonly Font FontTitle = AntStyle.GetFont(12f, FontStyle.Bold);
    private static readonly Font FontSection = AntStyle.GetFont(10.5f, FontStyle.Bold);
    private static readonly Font FontNormal = AntStyle.GetFont(9f);
    private static readonly Font FontSmall = AntStyle.GetFont(8f);

    private void BuildUi()
    {
        Text = "DNF 自动增幅";
        Font = FontNormal;
        // 硬编码像素布局不参与 WinForms 自动缩放，避免不同 DPI 下文字挤压/错位
        AutoScaleMode = AutoScaleMode.None;
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = Color.White;
        ClientSize = new Size(WinW, WinH);

        _background = BuildBackgroundGradient(ClientSize);
        BackgroundImage = _background;
        BackgroundImageLayout = ImageLayout.None;

        // ---------- 标题 ----------
        var header = new AntPanel { Location = new Point(0, 0), Size = new Size(WinW, 50), BackColor = Color.Transparent };
        header.Controls.Add(new Label
        {
            Text = "DNF 自动增幅",
            Location = new Point(20, 12),
            AutoSize = true,
            Font = FontTitle,
            ForeColor = AntStyle.TextPri,
            BackColor = Color.Transparent
        });
        string versionText = $"v{ConfigManager.AppVersion} · 鹏多多";
        int versionW = TextWidth(versionText, FontSmall);
        var version = new RightText
        {
            Text = versionText,
            Size = new Size(versionW, 18),
            Font = FontSmall,
            ForeColor = AntStyle.TextTertiary
        };
        header.Controls.Add(version);
        version.Location = new Point(WinW - Edge - versionW, 16);
        Controls.Add(header);

        // ---------- 任务设置（去掉标题和描述，压缩高度） ----------
        var task = Section(50, 46, null, null);
        Controls.Add(task);
        task.Controls.Add(MakeLabel("目标等级", 20, 12));
        numTarget = new AntNumber { Location = new Point(92, 8), Size = new Size(84, 30), Min = Limits.TargetMin, Max = Limits.TargetMax };
        numTarget.SetValue(Limits.TargetDefault);
        task.Controls.Add(numTarget);
        task.Controls.Add(MakeLabel("级", 184, 12));

        task.Controls.Add(MakeLabel("装备数量", 236, 12));
        numEquip = new AntNumber { Location = new Point(308, 8), Size = new Size(84, 30), Min = Limits.EquipmentMin, Max = Limits.EquipmentMax };
        numEquip.SetValue(Limits.EquipmentDefault);
        task.Controls.Add(numEquip);
        task.Controls.Add(MakeLabel("件", 400, 12));

        int logW = TextWidth("查看日志", FontSmall);
        btnLogs = new AntButton
        {
            Kind = AntButton.AntKind.Text,
            AlignRight = true,
            Text = "查看日志",
            Location = new Point(WinW - Edge - logW, 10),
            Size = new Size(logW, 26),
            Font = FontSmall
        };
        task.Controls.Add(btnLogs);

        // ---------- 识别模板 ----------
        var tpl = Section(96, 254, "识别模板", "采集一次即可，之后自动使用");
        Controls.Add(tpl);
        var tip = new ToolTip();
        for (int i = 0; i < TemplateKeys.All.Length; i++)
        {
            var (key, name, hint) = TemplateKeys.All[i];
            int y = 40 + i * 26;

            var help = new HelpBadge { Location = new Point(20, y + 1) };
            tip.SetToolTip(help, "查看采集示例图");
            help.Click += (_, _) => ShowHelpImage(key, name);
            tpl.Controls.Add(help);

            tpl.Controls.Add(MakeLabel(name, 42, y, AntStyle.TextPri, bold: true));

            var status = new Label
            {
                Text = "未采集",
                Location = new Point(136, y),
                Size = new Size(66, 22),
                Font = FontNormal,
                ForeColor = AntStyle.TextDisabled,
                BackColor = Color.Transparent
            };
            tpl.Controls.Add(status);

            var collect = new AntButton
            {
                Text = "采集",
                Location = new Point(210, y - 3),
                Size = new Size(60, 22),
                Font = FontSmall
            };
            var clear = new AntButton
            {
                Kind = AntButton.AntKind.Text,
                Text = "清除",
                Location = new Point(278, y - 3),
                Size = new Size(50, 22),
                Font = FontSmall
            };
            tpl.Controls.Add(collect);
            tpl.Controls.Add(clear);

            var hintLabel = new Label
            {
                Text = hint,
                Location = new Point(334, y),
                Size = new Size(286, 22),
                Font = FontSmall,
                ForeColor = AntStyle.TextTertiary,
                BackColor = Color.Transparent
            };
            tip.SetToolTip(hintLabel, hint);
            tpl.Controls.Add(hintLabel);

            _templateRows[key] = new TemplateRow { Key = key, Status = status, Collect = collect, Clear = clear };
        }

        // ---------- 运行控制 ----------
        var run = Section(350, 110, "运行控制", null);
        Controls.Add(run);
        btnStart = new AntButton
        {
            Text = $"开始 · {_config.StartHotkey}",
            Location = new Point(20, 38),
            Size = new Size(170, 40),
            Font = AntStyle.GetFont(10f)
        };
        btnStop = new AntButton
        {
            Kind = AntButton.AntKind.Default,
            Text = $"停止 · {_config.StopHotkey}",
            Location = new Point(200, 38),
            Size = new Size(170, 40),
            Font = AntStyle.GetFont(10f),
            Enabled = false
        };
        run.Controls.Add(btnStart);
        run.Controls.Add(btnStop);

        lblHotkeyHint = new Label
        {
            Text = "按 F6 开始 / F7 停止，随时可暂停。",
            Location = new Point(400, 12),
            Size = new Size(WinW - Edge - 400, 22),
            Font = FontSmall,
            ForeColor = AntStyle.TextTertiary,
            BackColor = Color.Transparent,
            TextAlign = ContentAlignment.MiddleLeft
        };
        run.Controls.Add(lblHotkeyHint);

        run.Controls.Add(MakeLabel("开始热键", 400, 44));
        cboStartHotkey = MakeHotkeySelect(new Point(474, 40));
        run.Controls.Add(cboStartHotkey);
        run.Controls.Add(MakeLabel("停止热键", 400, 76));
        cboStopHotkey = MakeHotkeySelect(new Point(474, 72));
        run.Controls.Add(cboStopHotkey);

        lblState = new Label
        {
            Text = "就绪 · 等待开始",
            Location = new Point(20, 86),
            AutoSize = true,
            Font = AntStyle.GetFont(9f, FontStyle.Bold),
            ForeColor = AntStyle.Primary,
            BackColor = Color.Transparent
        };
        run.Controls.Add(lblState);

        // ---------- 状态 ----------
        // 热键说明挪到开始热键上方后，这里仍会显示采集提示、运行进度和结束原因。
        // 这些文案放到原来「查看日志」所在的右侧。
        var statusPanel = new AntPanel
        {
            Location = new Point(0, 460),
            Size = new Size(WinW, WinH - 460),
            BackColor = Color.Transparent
        };
        statusPanel.Controls.Add(MakeLabel("运行状态", 20, 14, AntStyle.TextSec, bold: true));
        lblStatus = new Label
        {
            Text = "先采集模板，再点开始。",
            Location = new Point(108, 6),
            Size = new Size(WinW - Edge - 108, 18),
            Font = FontSmall,
            ForeColor = AntStyle.TextTertiary,
            BackColor = Color.Transparent,
            TextAlign = ContentAlignment.MiddleRight
        };
        lblDetail = new Label
        {
            Text = "",
            Location = new Point(108, 26),
            Size = new Size(WinW - Edge - 108, 18),
            Font = FontSmall,
            ForeColor = AntStyle.TextTertiary,
            BackColor = Color.Transparent,
            TextAlign = ContentAlignment.MiddleRight
        };
        statusPanel.Controls.Add(lblStatus);
        statusPanel.Controls.Add(lblDetail);
        Controls.Add(statusPanel);
    }

    /// <summary>带标题的内容区（上半浅色渐变，容器透明透出背景）。</summary>
    private static AntPanel Section(int y, int height, string? title, string? hint)
    {
        var panel = new AntPanel
        {
            Location = new Point(0, y),
            Size = new Size(WinW, height),
            BackColor = Color.Transparent
        };
        if (title != null)
            panel.Controls.Add(MakeLabel(title, 20, 10, AntStyle.TextPri, bold: true, size: 10.5f));
        if (hint != null)
        {
            var w = TextRenderer.MeasureText(title, AntStyle.GetFont(10.5f, FontStyle.Bold),
                Size.Empty, TextFormatFlags.NoPadding).Width;
            panel.Controls.Add(MakeLabel(hint, 20 + w + 12, 13, AntStyle.TextTertiary, size: 8f));
        }
        return panel;
    }

    private static int TextWidth(string text, Font font) =>
        TextRenderer.MeasureText(text, font, Size.Empty, TextFormatFlags.NoPadding).Width;

    /// <summary>文字贴着控件右缘画，和右对齐按钮用同一套测量。</summary>
    private sealed class RightText : Control
    {
        public RightText()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor, true);
            BackColor = Color.Transparent;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            TextRenderer.DrawText(e.Graphics, Text, Font, ClientRectangle, ForeColor,
                TextFormatFlags.Right | TextFormatFlags.VerticalCenter |
                TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);
        }
    }

    private static Label MakeLabel(string text, int x, int y, Color? color = null,
        bool bold = false, float size = 9f)
    {
        return new Label
        {
            Text = text,
            Location = new Point(x, y),
            AutoSize = true,
            Font = AntStyle.GetFont(size, bold ? FontStyle.Bold : FontStyle.Regular),
            ForeColor = color ?? AntStyle.TextSec,
            BackColor = Color.Transparent
        };
    }

    private static AntSelect MakeHotkeySelect(Point loc)
    {
        var sel = new AntSelect { Location = loc, Width = 96 };
        sel.Inner.DropDownWidth = 96;
        for (int i = 1; i <= 12; i++) sel.Inner.Items.Add("F" + i);
        sel.SelectedIndex = 0;
        return sel;
    }

    /// <summary>整窗背景渐变：顶部浅金到纯白，贴近图标的奶油色。</summary>
    private static Bitmap BuildBackgroundGradient(Size size)
    {
        var bmp = new Bitmap(Math.Max(1, size.Width), Math.Max(1, size.Height));
        using var g = Graphics.FromImage(bmp);
        using var brush = new System.Drawing.Drawing2D.LinearGradientBrush(
            new Point(0, 0), new Point(0, Math.Max(1, size.Height / 2)),
            Color.FromArgb(255, 241, 214), Color.White);
        g.FillRectangle(brush, 0, 0, bmp.Width, Math.Max(1, size.Height / 2));
        g.FillRectangle(Brushes.White, 0, size.Height / 2, bmp.Width, bmp.Height - size.Height / 2);
        return bmp;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        using var brush = new SolidBrush(AntStyle.Split);
        foreach (int y in new[] { 48, 94, 348, 458 })
            e.Graphics.FillRectangle(brush, 0, y, Width, 2);
    }
}
