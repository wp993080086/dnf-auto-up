namespace DnfAutoUp;

public partial class MainForm : Form
{
    private const int WinW = 640;
    private const int WinH = 537;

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
        header.Controls.Add(new Label
        {
            Text = $"v{ConfigManager.AppVersion} · 鹏多多",
            Location = new Point(WinW - 130, 20),
            AutoSize = true,
            Font = FontSmall,
            ForeColor = AntStyle.TextTertiary,
            BackColor = Color.Transparent
        });
        Controls.Add(header);

        // ---------- 任务设置 ----------
        var task = Section(50, 92, "任务设置", "目标等级 10~30；起始等级是参考值，运行时按屏幕读数校正");
        Controls.Add(task);
        task.Controls.Add(MakeLabel("目标等级", 20, 44));
        numTarget = new AntNumber { Location = new Point(92, 40), Size = new Size(84, 30), Min = Limits.TargetMin, Max = Limits.TargetMax };
        numTarget.SetValue(Limits.TargetDefault);
        task.Controls.Add(numTarget);
        task.Controls.Add(MakeLabel("级", 184, 44));

        task.Controls.Add(MakeLabel("起始等级", 236, 44));
        numStart = new AntNumber { Location = new Point(308, 40), Size = new Size(84, 30), Min = Limits.LevelMin, Max = Limits.LevelMax };
        numStart.SetValue(Limits.LevelDefault);
        task.Controls.Add(numStart);
        task.Controls.Add(MakeLabel("级", 400, 44));

        task.Controls.Add(MakeLabel("装备数量", 456, 44));
        numEquip = new AntNumber { Location = new Point(528, 40), Size = new Size(84, 30), Min = Limits.EquipmentMin, Max = Limits.EquipmentMax };
        numEquip.SetValue(Limits.EquipmentDefault);
        task.Controls.Add(numEquip);
        task.Controls.Add(MakeLabel("件", 620, 44));

        // ---------- 识别模板 ----------
        var tpl = Section(142, 204, "识别模板", "增幅按钮 / 增幅确认必需；掉级重置时需采集装备 / 选择装备 / 增幅券完成确认");
        Controls.Add(tpl);
        var tip = new ToolTip();
        for (int i = 0; i < TemplateKeys.All.Length; i++)
        {
            var (key, name, hint) = TemplateKeys.All[i];
            int y = 40 + i * 23;
            tpl.Controls.Add(MakeLabel(name, 20, y, AntStyle.TextPri, bold: true));

            var status = new Label
            {
                Text = "未采集",
                Location = new Point(96, y),
                Size = new Size(72, 22),
                Font = FontNormal,
                ForeColor = AntStyle.TextDisabled,
                BackColor = Color.Transparent
            };
            tpl.Controls.Add(status);

            var collect = new AntButton
            {
                Text = "采集",
                Location = new Point(174, y - 3),
                Size = new Size(60, 26),
                Font = FontSmall
            };
            var clear = new AntButton
            {
                Kind = AntButton.AntKind.Text,
                Text = "清除",
                Location = new Point(242, y - 3),
                Size = new Size(50, 26),
                Font = FontSmall
            };
            tpl.Controls.Add(collect);
            tpl.Controls.Add(clear);

            var hintLabel = new Label
            {
                Text = hint,
                Location = new Point(306, y),
                Size = new Size(314, 22),
                Font = FontSmall,
                ForeColor = AntStyle.TextTertiary,
                BackColor = Color.Transparent
            };
            tip.SetToolTip(hintLabel, hint);
            tpl.Controls.Add(hintLabel);

            _templateRows[key] = new TemplateRow { Key = key, Status = status, Collect = collect, Clear = clear };
        }

        // ---------- 运行控制 ----------
        var run = Section(346, 110, "运行控制", null);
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
        var statusPanel = new AntPanel
        {
            Location = new Point(0, 456),
            Size = new Size(WinW, WinH - 456),
            BackColor = Color.Transparent
        };
        statusPanel.Controls.Add(MakeLabel("运行状态", 20, 8, AntStyle.TextSec, bold: true));
        lblStatus = new Label
        {
            Text = "请采集「增幅按钮 / 增幅确认」；另备「等级区域」用于读级判断成败。",
            Location = new Point(20, 30),
            Size = new Size(WinW - 40, 20),
            Font = FontSmall,
            ForeColor = AntStyle.TextTertiary,
            BackColor = Color.Transparent
        };
        lblDetail = new Label
        {
            Text = "点增幅 → 点确定 → 等结果；掉到 +10 及以下自动重置到 +12 后继续。",
            Location = new Point(20, 50),
            Size = new Size(WinW - 40, 20),
            Font = FontSmall,
            ForeColor = AntStyle.TextTertiary,
            BackColor = Color.Transparent
        };
        statusPanel.Controls.Add(lblStatus);
        statusPanel.Controls.Add(lblDetail);
        Controls.Add(statusPanel);
    }

    /// <summary>带标题的内容区（上半浅色渐变，容器透明透出背景）。</summary>
    private static AntPanel Section(int y, int height, string title, string? hint)
    {
        var panel = new AntPanel
        {
            Location = new Point(0, y),
            Size = new Size(WinW, height),
            BackColor = Color.Transparent
        };
        panel.Controls.Add(MakeLabel(title, 20, 10, AntStyle.TextPri, bold: true, size: 10.5f));
        if (hint != null)
        {
            var w = TextRenderer.MeasureText(title, AntStyle.GetFont(10.5f, FontStyle.Bold),
                Size.Empty, TextFormatFlags.NoPadding).Width;
            panel.Controls.Add(MakeLabel(hint, 20 + w + 12, 13, AntStyle.TextTertiary, size: 8f));
        }
        return panel;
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

    /// <summary>整窗背景渐变：顶部浅蓝到纯白，和参考项目一致。</summary>
    private static Bitmap BuildBackgroundGradient(Size size)
    {
        var bmp = new Bitmap(Math.Max(1, size.Width), Math.Max(1, size.Height));
        using var g = Graphics.FromImage(bmp);
        using var brush = new System.Drawing.Drawing2D.LinearGradientBrush(
            new Point(0, 0), new Point(0, Math.Max(1, size.Height / 2)),
            Color.FromArgb(232, 242, 255), Color.White);
        g.FillRectangle(brush, 0, 0, bmp.Width, Math.Max(1, size.Height / 2));
        g.FillRectangle(Brushes.White, 0, size.Height / 2, bmp.Width, bmp.Height - size.Height / 2);
        return bmp;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        using var brush = new SolidBrush(AntStyle.Split);
        foreach (int y in new[] { 48, 140, 344, 454 })
            e.Graphics.FillRectangle(brush, 0, y, Width, 2);
    }
}
