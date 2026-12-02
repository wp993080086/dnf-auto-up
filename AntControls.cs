using System.Drawing.Drawing2D;
using System.Globalization;
using System.Text.RegularExpressions;

namespace DnfAutoUp;

/// <summary>把 help-images/query.svg 里的路径直接栅格化为 GraphicsPath，供帮助徽标绘制。</summary>
internal static class SvgHelpIcon
{
    private const float ViewBox = 1024f;
    private static readonly Dictionary<Size, GraphicsPath?> Cache = new();

    public static GraphicsPath? PathFor(Size size)
    {
        if (Cache.TryGetValue(size, out var cached)) return cached;
        var path = Build();
        if (path != null && size.Width > 0 && size.Height > 0)
        {
            using var matrix = new Matrix(size.Width / ViewBox, 0, 0, size.Height / ViewBox, 0, 0);
            path.Transform(matrix);
        }
        Cache[size] = path;
        return path;
    }

    private static GraphicsPath? Build()
    {
        string? d = LoadPathData();
        if (string.IsNullOrWhiteSpace(d)) return null;
        var tokens = Regex.Matches(d, @"[MmLlQqTtCcZz]|[-+]?\d*\.?\d+(?:[eE][-+]?\d+)?")
            .Select(m => m.Value).ToList();
        var path = new GraphicsPath(FillMode.Alternate);
        PointF cur = PointF.Empty, control = PointF.Empty;
        bool hasControl = false;
        char cmd = '\0';
        int i = 0;

        float Num() => float.Parse(tokens[i++], CultureInfo.InvariantCulture);
        bool IsCmd(string s) => s.Length == 1 && char.IsLetter(s[0]);

        while (i < tokens.Count)
        {
            if (IsCmd(tokens[i]))
            {
                cmd = tokens[i++][0];
                if (cmd is 'Z' or 'z')
                {
                    path.CloseFigure();
                    cmd = '\0';
                    continue;
                }
            }
            if (cmd == '\0') break;

            switch (cmd)
            {
                case 'M':
                case 'm':
                {
                    float x = Num(), y = Num();
                    if (cmd == 'm') { x += cur.X; y += cur.Y; }
                    cur = new PointF(x, y);
                    control = cur;
                    hasControl = false;
                    cmd = cmd == 'M' ? 'L' : 'l';
                    break;
                }
                case 'L':
                case 'l':
                {
                    float x = Num(), y = Num();
                    if (cmd == 'l') { x += cur.X; y += cur.Y; }
                    var end = new PointF(x, y);
                    path.AddLine(cur, end);
                    cur = end;
                    control = cur;
                    hasControl = false;
                    break;
                }
                case 'Q':
                case 'q':
                {
                    float x1 = Num(), y1 = Num(), x = Num(), y = Num();
                    if (cmd == 'q') { x1 += cur.X; y1 += cur.Y; x += cur.X; y += cur.Y; }
                    var c = new PointF(x1, y1);
                    var end = new PointF(x, y);
                    AddQuadratic(path, cur, c, end);
                    cur = end;
                    control = c;
                    hasControl = true;
                    break;
                }
                case 'T':
                case 't':
                {
                    float x = Num(), y = Num();
                    if (cmd == 't') { x += cur.X; y += cur.Y; }
                    var c = hasControl
                        ? new PointF(2 * cur.X - control.X, 2 * cur.Y - control.Y)
                        : cur;
                    var end = new PointF(x, y);
                    AddQuadratic(path, cur, c, end);
                    cur = end;
                    control = c;
                    hasControl = true;
                    break;
                }
                case 'C':
                case 'c':
                {
                    float x1 = Num(), y1 = Num(), x2 = Num(), y2 = Num(), x = Num(), y = Num();
                    if (cmd == 'c')
                    {
                        x1 += cur.X; y1 += cur.Y; x2 += cur.X; y2 += cur.Y; x += cur.X; y += cur.Y;
                    }
                    var c1 = new PointF(x1, y1);
                    var c2 = new PointF(x2, y2);
                    var end = new PointF(x, y);
                    path.AddBezier(cur, c1, c2, end);
                    cur = end;
                    control = c2;
                    hasControl = true;
                    break;
                }
                default:
                    // 不认识的指令：跳过它的参数，避免死循环
                    while (i < tokens.Count && !IsCmd(tokens[i])) i++;
                    break;
            }
        }
        return path;
    }

    private static void AddQuadratic(GraphicsPath path, PointF start, PointF control, PointF end)
    {
        float k = 2f / 3f;
        path.AddBezier(start,
            new PointF(start.X + (control.X - start.X) * k, start.Y + (control.Y - start.Y) * k),
            new PointF(end.X + (control.X - end.X) * k, end.Y + (control.Y - end.Y) * k),
            end);
    }

    private static string? LoadPathData()
    {
        try
        {
            var asm = typeof(SvgHelpIcon).Assembly;
            string? resource = asm.GetManifestResourceNames()
                .FirstOrDefault(n => n.EndsWith("query.svg", StringComparison.OrdinalIgnoreCase));
            if (resource == null) return null;
            using var stream = asm.GetManifestResourceStream(resource);
            if (stream == null) return null;
            using var reader = new StreamReader(stream);
            string svg = reader.ReadToEnd();
            var match = Regex.Match(svg, @"<path[^>]*\bd=""([^""]+)""", RegexOptions.IgnoreCase);
            return match.Success ? match.Groups[1].Value : null;
        }
        catch (Exception ex)
        {
            Logger.Error("LoadSvgHelpIcon", ex);
            return null;
        }
    }
}

/// <summary>Ant Design v5 设计变量（常用色值 / 圆角 / 字体），与「键鼠工厂」保持同一套视觉。</summary>
internal static class AntStyle
{
    public const string FontName = "Microsoft YaHei UI";

    private static readonly Dictionary<(float Size, FontStyle Style), Font> FontCache = new();

    /// <summary>按字号 + 字形缓存 Font，避免每处 new 一个 GDI 对象。</summary>
    public static Font GetFont(float size, FontStyle style = FontStyle.Regular)
    {
        var key = (size, style);
        if (FontCache.TryGetValue(key, out var font)) return font;
        font = new Font(FontName, size, style);
        FontCache[key] = font;
        return font;
    }

    // 主色取自图标：琥珀 #D08010 略压深，白字和浅底文字都看得清。悬停回到图标上的亮金色。
    public static readonly Color Primary = Color.FromArgb(181, 110, 12);       // #B56E0C
    public static readonly Color PrimaryHover = Color.FromArgb(208, 128, 16);  // #D08010
    public static readonly Color PrimaryBg = Color.FromArgb(255, 243, 214);    // #FFF3D6
    public static readonly Color Danger = Color.FromArgb(255, 77, 79);         // #FF4D4F
    public static readonly Color DangerHover = Color.FromArgb(255, 120, 117);  // #FF7875
    public static readonly Color DangerBg = Color.FromArgb(255, 235, 235);
    public static readonly Color Border = Color.FromArgb(217, 217, 217);       // #D9D9D9
    public static readonly Color Split = Color.FromArgb(240, 240, 240);        // #F0F0F0
    public static readonly Color SplitStrong = Color.FromArgb(214, 198, 180);
    public static readonly Color TextPri = Color.FromArgb(38, 38, 38);
    public static readonly Color TextSec = Color.FromArgb(89, 89, 89);
    public static readonly Color TextTertiary = Color.FromArgb(140, 140, 140);
    public static readonly Color TextDisabled = Color.FromArgb(191, 191, 191);
    public static readonly Color BgLayout = Color.FromArgb(245, 245, 245);
    public static readonly Color Success = Color.FromArgb(61, 140, 74);        // #3D8C4A

    /// <summary>圆角矩形填充：中央矩形 + 四段小扇形（大 FillPath 在 WM_PRINT 下会形变）。</summary>
    public static void FillRounded(Graphics g, Color color, Rectangle r, int radius)
    {
        using var b = new SolidBrush(color);
        int rad = Math.Min(radius, Math.Min(r.Width, r.Height) / 2);
        if (rad <= 0) { g.FillRectangle(b, r); return; }
        g.FillRectangle(b, r.X + rad, r.Y, r.Width - 2 * rad, r.Height);
        g.FillRectangle(b, r.X, r.Y + rad, r.Width, r.Height - 2 * rad);
        int d = rad * 2;
        g.FillPie(b, r.X, r.Y, d, d, 180, 90);
        g.FillPie(b, r.Right - d, r.Y, d, d, 270, 90);
        g.FillPie(b, r.Right - d, r.Bottom - d, d, d, 0, 90);
        g.FillPie(b, r.X, r.Bottom - d, d, d, 90, 90);
    }

    /// <summary>圆角矩形描边：四条直线 + 四段小圆弧。</summary>
    public static void DrawRounded(Graphics g, Color color, Rectangle r, int radius, float width = 1f)
    {
        using var p = new Pen(color, width);
        int rad = Math.Min(radius, Math.Min(r.Width, r.Height) / 2);
        if (rad <= 0) { g.DrawRectangle(p, r); return; }
        int d = rad * 2;
        g.DrawLine(p, r.X + rad, r.Y, r.Right - rad, r.Y);
        g.DrawLine(p, r.X + rad, r.Bottom, r.Right - rad, r.Bottom);
        g.DrawLine(p, r.X, r.Y + rad, r.X, r.Bottom - rad);
        g.DrawLine(p, r.Right, r.Y + rad, r.Right, r.Bottom - rad);
        g.DrawArc(p, r.X, r.Y, d, d, 180, 90);
        g.DrawArc(p, r.Right - d, r.Y, d, d, 270, 90);
        g.DrawArc(p, r.Right - d, r.Bottom - d, d, d, 0, 90);
        g.DrawArc(p, r.X, r.Bottom - d, d, d, 90, 90);
    }
}

/// <summary>AntD 按钮：Primary / Default / Text，Danger=true 时主色换成红色。</summary>
internal sealed class AntButton : Control
{
    public enum AntKind { Primary, Default, Text }

    public AntKind Kind { get; set; } = AntKind.Primary;

    /// <summary>文字靠控件右缘绘制，用来和右上角版本号对齐。</summary>
    public bool AlignRight { get; set; }

    private bool _danger;
    public bool Danger
    {
        get => _danger;
        set { if (_danger == value) return; _danger = value; Invalidate(); }
    }

    private bool _hover;

    public AntButton()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                 ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor, true);
        BackColor = Color.Transparent;
        Cursor = Cursors.Hand;
        TabStop = false;
    }

    protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); _hover = true; Invalidate(); }
    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); _hover = false; Invalidate(); }
    protected override void OnTextChanged(EventArgs e) { base.OnTextChanged(e); Invalidate(); }
    protected override void OnEnabledChanged(EventArgs e)
    {
        base.OnEnabledChanged(e);
        Cursor = Enabled ? Cursors.Hand : Cursors.No;
        _hover = false;
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Color bg = Color.White, text = AntStyle.TextPri;
        Color? border = null;

        if (!Enabled)
        {
            if (Kind == AntKind.Primary) { bg = AntStyle.TextDisabled; text = Color.White; }
            else
            {
                text = AntStyle.TextDisabled;
                if (Kind == AntKind.Default) border = AntStyle.Border;
            }
        }
        else if (Kind == AntKind.Primary)
        {
            bg = Danger ? AntStyle.Danger : AntStyle.Primary;
            text = Color.White;
            if (_hover) bg = Danger ? AntStyle.DangerHover : AntStyle.PrimaryHover;
        }
        else if (Kind == AntKind.Default)
        {
            border = AntStyle.Border;
            if (_hover) { border = AntStyle.Primary; text = AntStyle.Primary; }
        }
        else
        {
            text = Danger ? AntStyle.Danger : AntStyle.Primary;
            if (_hover) bg = Danger ? AntStyle.DangerBg : AntStyle.PrimaryBg;
        }

        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        if (!(Kind == AntKind.Text && bg == Color.White))
            AntStyle.FillRounded(e.Graphics, bg, new Rectangle(0, 0, Width, Height), 6);
        if (border.HasValue)
            AntStyle.DrawRounded(e.Graphics, border.Value, new Rectangle(0, 0, Width - 1, Height - 1), 6);
        var flags = TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine
            | (AlignRight
                ? TextFormatFlags.Right | TextFormatFlags.NoPadding
                : TextFormatFlags.HorizontalCenter);
        TextRenderer.DrawText(e.Graphics, Text, Font, new Rectangle(0, 0, Width, Height), text, flags);
    }
}

/// <summary>采集项标题前的「?」帮助标记：点击弹出对应示例图预览。</summary>
internal sealed class HelpBadge : Control
{
    private bool _hover;
    private bool _pressed;

    public HelpBadge()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                 ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor, true);
        BackColor = Color.Transparent;
        Cursor = Cursors.Hand;
        TabStop = false;
        Size = new Size(16, 16);
    }

    protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); _hover = true; Invalidate(); }
    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); _hover = false; _pressed = false; Invalidate(); }
    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button == MouseButtons.Left) { _pressed = true; Invalidate(); }
    }
    protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); _pressed = false; Invalidate(); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        Color color = _pressed ? AntStyle.PrimaryHover : _hover ? AntStyle.Primary : AntStyle.TextDisabled;
        using var brush = new SolidBrush(color);
        var path = SvgHelpIcon.PathFor(new Size(Width, Height));
        if (path != null)
        {
            // SVG 里的问号是镂空子路径，Alternate 填充后直接透出底色
            g.FillPath(brush, path);
            return;
        }

        // 资源缺失时回退到原来的圆形问号
        var r = new Rectangle(0, 0, Width - 1, Height - 1);
        g.FillEllipse(brush, r);
        var font = AntStyle.GetFont(9f, FontStyle.Bold);
        using var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
        g.DrawString("?", font, Brushes.White, new RectangleF(0, 0, Width, Height), sf);
    }
}

/// <summary>AntD 复选框：16px 圆角方框，选中后主色底、白勾。</summary>
internal sealed class AntCheckBox : Control
{
    private bool _checked;
    private bool _hover;

    public bool Checked
    {
        get => _checked;
        set
        {
            if (_checked == value) return;
            _checked = value;
            Invalidate();
            CheckedChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public event EventHandler? CheckedChanged;

    public AntCheckBox()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                 ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw |
                 ControlStyles.SupportsTransparentBackColor, true);
        Cursor = Cursors.Hand;
        TabStop = false;
        Size = new Size(120, 28);
        BackColor = Color.Transparent;
    }

    protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); _hover = true; Invalidate(); }
    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); _hover = false; Invalidate(); }
    protected override void OnMouseClick(MouseEventArgs e)
    {
        base.OnMouseClick(e);
        if (Enabled && e.Button == MouseButtons.Left) Checked = !Checked;
    }
    protected override void OnEnabledChanged(EventArgs e)
    {
        base.OnEnabledChanged(e);
        Cursor = Enabled ? Cursors.Hand : Cursors.No;
        _hover = false;
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var box = new Rectangle(1, (Height - 16) / 2, 16, 16);
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        if (_checked)
        {
            using var brush = new SolidBrush(Enabled ? (_hover ? AntStyle.PrimaryHover : AntStyle.Primary)
                                                     : AntStyle.TextDisabled);
            AntStyle.FillRounded(e.Graphics, brush.Color, box, 3);
            using var checkPen = new Pen(Color.White, 1.8f)
            {
                StartCap = LineCap.Round,
                EndCap = LineCap.Round
            };
            e.Graphics.DrawLines(checkPen, new[]
            {
                new Point(box.X + 4, box.Y + 8),
                new Point(box.X + 7, box.Y + 11),
                new Point(box.X + 12, box.Y + 5)
            });
        }
        else
        {
            AntStyle.FillRounded(e.Graphics, Color.White, box, 3);
            AntStyle.DrawRounded(e.Graphics,
                !Enabled ? AntStyle.TextDisabled : _hover ? AntStyle.Primary : AntStyle.Border, box, 3);
        }
        TextRenderer.DrawText(e.Graphics, Text, Font, new Rectangle(24, 0, Width - 24, Height),
            Enabled ? AntStyle.TextPri : AntStyle.TextDisabled,
            TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
    }
}

/// <summary>普通容器：不铺底色，并在鼠标停在禁用子控件上时补「禁止」光标。</summary>
internal class AntPanel : Panel
{
    private const int WM_SETCURSOR = 0x0020;
    private const int HTCLIENT = 1;

    public AntPanel() => SetStyle(ControlStyles.SupportsTransparentBackColor, true);

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WM_SETCURSOR && ((long)m.LParam & 0xFFFF) == HTCLIENT && HasDisabledChildAt(this))
        {
            Cursor.Current = Cursors.No;
            m.Result = (IntPtr)1;
            return;
        }
        base.WndProc(ref m);
    }

    internal static bool HasDisabledChildAt(Control root)
    {
        var hit = DeepestControlAt(root, root.PointToClient(Cursor.Position));
        for (Control? cur = hit; cur != null; cur = cur.Parent)
        {
            if (!cur.Enabled) return true;
        }
        return false;
    }

    private static Control? DeepestControlAt(Control parent, Point p)
    {
        var child = parent.GetChildAtPoint(p, GetChildAtPointSkip.Invisible);
        if (child == null) return null;
        return DeepestControlAt(child, child.PointToClient(parent.PointToScreen(p))) ?? child;
    }
}

/// <summary>AntD 输入框：白底 + 描边，聚焦变蓝并带浅蓝光晕。</summary>
internal class AntInput : AntPanel
{
    public readonly TextBox Inner = new() { BorderStyle = BorderStyle.None };
    private bool _focused;

    public AntInput()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                 ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        BackColor = Color.White;
        Height = 30;
        Controls.Add(Inner);
        Inner.GotFocus += (_, _) => { _focused = true; Invalidate(); };
        Inner.LostFocus += (_, _) => { _focused = false; Invalidate(); };
        Resize += (_, _) => LayoutInner();
        LayoutInner();
    }

#pragma warning disable CS8765
    public override string Text
    {
        get => Inner.Text;
        set => Inner.Text = value ?? "";
    }
#pragma warning restore CS8765

    protected virtual int RightInset => 0;

    private void LayoutInner()
    {
        Inner.Location = new Point(1, Math.Max(1, (Height - Inner.Height) / 2));
        Inner.Width = Math.Max(8, Width - 2 - RightInset);
    }

    protected override void OnEnabledChanged(EventArgs e)
    {
        base.OnEnabledChanged(e);
        Inner.BackColor = Enabled ? Color.White : AntStyle.BgLayout;
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        var rect = new Rectangle(0, 0, Width - 1, Height - 1);
        if (_focused)
            AntStyle.DrawRounded(e.Graphics, Color.FromArgb(56, 181, 110, 12), rect, 6, 3f);
        AntStyle.DrawRounded(e.Graphics, _focused ? AntStyle.Primary : AntStyle.Border, rect, 6);
    }
}

/// <summary>AntD 数字输入框：右侧上/下步进按钮，支持键盘 ↑/↓ 与范围钳制。</summary>
internal sealed class AntNumber : AntInput
{
    public int Step { get; set; } = 1;
    public int Min { get; set; } = 10;
    public int Max { get; set; } = 30;

    public event EventHandler? ValueChanged;

    protected override int RightInset => 22;

    public AntNumber()
    {
        Inner.TextAlign = HorizontalAlignment.Center;
        Inner.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Up) { Nudge(1); e.SuppressKeyPress = true; }
            else if (e.KeyCode == Keys.Down) { Nudge(-1); e.SuppressKeyPress = true; }
        };
    }

    /// <summary>界面值：非法输入时回落到下限（保存时会再校验一次）。</summary>
    public int Value => int.TryParse(Inner.Text, out int v) ? v : Min;

    public void SetValue(int v)
    {
        Inner.Text = Math.Clamp(v, Min, Max).ToString();
        Invalidate();
        ValueChanged?.Invoke(this, EventArgs.Empty);
    }

    private void Nudge(int direction) => SetValue(Value + direction * Step);

    private bool OnButtons(int x) => x >= Width - RightInset;
    private bool CanStep(int dir) => dir > 0 ? Value < Max : Value > Min;

    protected override void OnMouseClick(MouseEventArgs e)
    {
        base.OnMouseClick(e);
        if (!Enabled || !OnButtons(e.X)) return;
        Nudge(e.Y < Height / 2 ? 1 : -1);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (!OnButtons(e.X)) { Cursor = Cursors.Default; return; }
        if (!Enabled) { Cursor = Cursors.No; return; }
        int dir = e.Y < Height / 2 ? 1 : -1;
        Cursor = CanStep(dir) ? Cursors.Hand : Cursors.No;
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        Cursor = Cursors.Default;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        var g = e.Graphics;
        int x = Width - RightInset;
        int midY = Height / 2;
        using (var pen = new Pen(AntStyle.Split))
        {
            g.DrawLine(pen, x, 5, x, Height - 5);
            g.DrawLine(pen, x, midY, Width - 2, midY);
        }
        var upColor = Enabled && Value < Max ? AntStyle.TextSec : AntStyle.TextDisabled;
        var downColor = Enabled && Value > Min ? AntStyle.TextSec : AntStyle.TextDisabled;
        int cx = x + RightInset / 2;
        using (var b = new SolidBrush(upColor))
            g.FillPolygon(b, new[] { new Point(cx - 5, midY / 2 + 2), new Point(cx + 5, midY / 2 + 2), new Point(cx, midY / 2 - 3) });
        int cy = midY + (Height - midY) / 2;
        using (var b = new SolidBrush(downColor))
            g.FillPolygon(b, new[] { new Point(cx - 5, cy - 2), new Point(cx + 5, cy - 2), new Point(cx, cy + 3) });
    }
}

/// <summary>AntD 选择器：自绘圆角框 + 自绘下拉项（F1~F12 热键选择）。</summary>
internal sealed class AntSelect : AntPanel
{
    public readonly ComboBox Inner;
    private readonly Control _face;
    private readonly HashSet<string> _blocked = new(StringComparer.OrdinalIgnoreCase);
    private bool _hover;
    private bool _dropped;

    public AntSelect()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                 ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        BackColor = Color.White;
        Cursor = Cursors.Hand;

        _face = new Control { Enabled = false };
        _face.Paint += Face_Paint;

        Inner = new ComboBox
        {
            DropDownStyle = ComboBoxStyle.DropDownList,
            FlatStyle = FlatStyle.Flat,
            BackColor = Color.White,
            DrawMode = DrawMode.OwnerDrawFixed,
            ItemHeight = 20,
            Cursor = Cursors.Hand
        };
        Inner.DrawItem += Inner_DrawItem;
        Inner.SelectedIndexChanged += (_, _) =>
        {
            _face.Invalidate();
            SelectedIndexChanged?.Invoke(this, EventArgs.Empty);
        };
        Inner.MouseEnter += (_, _) => { _hover = true; _face.Invalidate(); };
        Inner.MouseLeave += (_, _) => { _hover = false; _face.Invalidate(); };
        Inner.DropDown += (_, _) => { _dropped = true; _face.Invalidate(); };
        Inner.DropDownClosed += (_, _) => { _dropped = false; _face.Invalidate(); };

        Controls.Add(_face);
        Controls.Add(Inner);
        Resize += (_, _) => LayoutInner();
        LayoutInner();
    }

    private void LayoutInner()
    {
        Inner.SetBounds(0, 0, Width + 20, Inner.Height);
        _face.SetBounds(0, 0, Width, Height);
        if (Height != Inner.Height) Height = Inner.Height;
    }

    /// <summary>别的槽位占用了的键：列表里置灰，选中时宿主再兜底回退。</summary>
    public void SetBlockedItems(IEnumerable<string> items)
    {
        _blocked.Clear();
        foreach (var s in items)
            if (!string.IsNullOrWhiteSpace(s)) _blocked.Add(s.Trim());
        _face.Invalidate();
        Inner.Invalidate();
    }

    public event EventHandler? SelectedIndexChanged;

    public int SelectedIndex
    {
        get => Inner.SelectedIndex;
        set => Inner.SelectedIndex = value;
    }

#pragma warning disable CS8765
    public override string Text
    {
        get => Inner.Text;
        set => Inner.Text = value ?? "";
    }
#pragma warning restore CS8765

    protected override void OnEnabledChanged(EventArgs e)
    {
        base.OnEnabledChanged(e);
        Inner.Enabled = Enabled;
        _face.Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        using var brush = new SolidBrush(BackColor);
        e.Graphics.FillRectangle(brush, ClientRectangle);
    }

    private void Inner_DrawItem(object? sender, DrawItemEventArgs e)
    {
        if (e.Index < 0 || e.Index >= Inner.Items.Count) return;
        string item = Inner.Items[e.Index]?.ToString() ?? "";
        bool disabled = (e.State & DrawItemState.Disabled) != 0 || _blocked.Contains(item);
        bool selected = (e.State & DrawItemState.Selected) != 0;
        using var bg = new SolidBrush(disabled ? AntStyle.BgLayout : selected ? AntStyle.PrimaryBg : Color.White);
        e.Graphics.FillRectangle(bg, e.Bounds);
        TextRenderer.DrawText(e.Graphics, item, Font,
            new Rectangle(e.Bounds.X + 6, e.Bounds.Y, e.Bounds.Width - 6, e.Bounds.Height),
            disabled ? AntStyle.TextDisabled : selected ? AntStyle.Primary : AntStyle.TextPri,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
    }

    private void Face_Paint(object? sender, PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using (var bg = new SolidBrush(Enabled ? Color.White : AntStyle.BgLayout))
            g.FillRectangle(bg, 0, 0, Width, Height);
        var border = !Enabled ? AntStyle.Border
            : (_hover || _dropped) ? AntStyle.PrimaryHover : AntStyle.Border;
        AntStyle.DrawRounded(g, border, new Rectangle(0, 0, Width - 1, Height - 1), 6);

        TextRenderer.DrawText(g, Inner.Text, Font, new Rectangle(11, 0, Width - 32, Height),
            Enabled ? AntStyle.TextPri : AntStyle.TextDisabled,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);

        var arrowColor = !Enabled ? AntStyle.TextDisabled
            : (_hover || _dropped) ? AntStyle.Primary : AntStyle.TextSec;
        using (var pen = new Pen(arrowColor, 1.6f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
        {
            int cx = Width - 12, cy = Height / 2;
            g.DrawLines(pen, new[] { new Point(cx - 4, cy - 2), new Point(cx, cy + 2), new Point(cx + 4, cy - 2) });
        }
    }
}
