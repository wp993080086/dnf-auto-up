using System.Drawing.Drawing2D;

namespace DnfAutoUp;

/// <summary>运行期间右下角只读状态条：鼠标穿透、不抢焦点，避免挡住游戏操作。</summary>
internal sealed class StatusOverlay : Form
{
    private string _line1 = "自动增幅";
    private string _line2 = "已启动";
    private bool _running;
    private const int WidthPx = 280;
    private const int HeightPx = 64;

    public StatusOverlay()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                 ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        TopMost = true;
        StartPosition = FormStartPosition.Manual;
        BackColor = Color.White;
        Size = new Size(WidthPx, HeightPx);
        using (var path = RoundedPath(new Rectangle(0, 0, WidthPx - 1, HeightPx - 1), 10))
            Region = new Region(path);
        Place();
    }

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= NativeMethods.WS_EX_TRANSPARENT |
                          NativeMethods.WS_EX_TOOLWINDOW |
                          NativeMethods.WS_EX_NOACTIVATE;
            return cp;
        }
    }

    private void Place()
    {
        var work = Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 1920, 1080);
        Location = new Point(work.Right - Width - 24, work.Bottom - Height - 24);
    }

    public void UpdateText(string text, bool running)
    {
        if (IsDisposed || !IsHandleCreated) return;
        try
        {
            if (InvokeRequired) { BeginInvoke(new Action(() => UpdateText(text, running))); return; }
        }
        catch { return; }
        string full = text ?? "";
        // 形如「自动增幅 · 第 3 轮 · 成功」：第一段作标题，其余拼成第二行
        var parts = full.Split(new[] { " · " }, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length <= 1)
        {
            _line1 = "自动增幅";
            _line2 = full;
        }
        else
        {
            _line1 = parts[0];
            _line2 = string.Join(" · ", parts, 1, parts.Length - 1);
        }
        _running = running;
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var rect = new Rectangle(0, 0, Width - 1, Height - 1);
        using (var path = RoundedPath(rect, 10))
        {
            using var brush = new SolidBrush(Color.White);
            g.FillPath(brush, path);
            using var pen = new Pen(AntStyle.Border);
            g.DrawPath(pen, path);
        }
        using (var dot = new SolidBrush(_running ? AntStyle.Success : AntStyle.TextDisabled))
            g.FillEllipse(dot, 13, 17, 8, 8);
        TextRenderer.DrawText(g, _line1, AntStyle.GetFont(9.5f, FontStyle.Bold),
            new Rectangle(28, 6, Width - 36, 24), AntStyle.TextPri,
            TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis);
        TextRenderer.DrawText(g, _line2, AntStyle.GetFont(9f),
            new Rectangle(28, 30, Width - 36, 26), AntStyle.TextSec,
            TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis);
    }

    private static GraphicsPath RoundedPath(Rectangle r, int radius)
    {
        int d = radius * 2;
        var path = new GraphicsPath();
        path.AddArc(r.X, r.Y, d, d, 180, 90);
        path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { var old = Region; Region = null; old?.Dispose(); }
        base.Dispose(disposing);
    }
}
