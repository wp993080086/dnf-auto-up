using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

namespace DnfAutoUp;

/// <summary>
/// 全屏半透明遮罩：拖一个框采集模板图片 / 等级区域。
/// Esc 取消；松手时先隐藏遮罩再截图，避免把遮罩本身拍进去。
/// </summary>
internal sealed class CaptureOverlay : Form
{
    private readonly string _key;
    private readonly Rectangle _screen;
    private Point _start;
    private Point _current;
    private bool _dragging;
    private bool _done;

    private CaptureOverlay(string key)
    {
        _key = key;
        _screen = ScreenCapture.Bounds;
        Bounds = _screen;
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        TopMost = true;
        ShowInTaskbar = false;
        BackColor = Color.Black;
        Opacity = 0.35;
        Cursor = Cursors.Cross;
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                 ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        KeyPreview = true;
    }

    /// <summary>返回是否成功采集并落盘到 templates/&lt;key&gt;.png；rect 为虚拟桌面坐标。</summary>
    public static bool CaptureRegion(IWin32Window owner, string key, out Rectangle rect)
    {
        rect = Rectangle.Empty;
        using var overlay = new CaptureOverlay(key);
        if (overlay.ShowDialog(owner) != DialogResult.OK) return false;
        rect = overlay._lastRect;
        return File.Exists(TemplateKeys.PathOf(key));
    }

    private Rectangle _lastRect;

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button != MouseButtons.Left) return;
        _dragging = true;
        _start = _current = e.Location;
        Invalidate();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (!_dragging) return;
        _current = e.Location;
        Invalidate();
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (!_dragging || e.Button != MouseButtons.Left) return;
        _dragging = false;
        _current = e.Location;
        var rect = Selection();
        if (rect.Width < 4 || rect.Height < 4) { Invalidate(); return; }
        Finish(rect);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.KeyCode != Keys.Escape) return;
        _done = true;
        DialogResult = DialogResult.Cancel;
        Close();
    }

    /// <summary>遮罩客户区坐标 → 虚拟桌面坐标。</summary>
    private Rectangle Selection()
    {
        int x = Math.Min(_start.X, _current.X) + _screen.X;
        int y = Math.Min(_start.Y, _current.Y) + _screen.Y;
        int w = Math.Abs(_start.X - _current.X);
        int h = Math.Abs(_start.Y - _current.Y);
        return new Rectangle(x, y, w, h);
    }

    private void Finish(Rectangle rect)
    {
        _done = true;
        _lastRect = rect;
        Hide();
        Application.DoEvents();
        Thread.Sleep(120); // 等桌面重绘完成，避免截到遮罩残影

        try
        {
            Directory.CreateDirectory(AppPaths.TemplateDir);
            using var shot = ScreenCapture.Capture(rect);
            shot.Save(TemplateKeys.PathOf(_key), ImageFormat.Png);
            Logger.Info($"采集模板 {TemplateKeys.NameOf(_key)}：{rect.Width}x{rect.Height} @ ({rect.X},{rect.Y})");
            DialogResult = DialogResult.OK;
        }
        catch (Exception ex)
        {
            Logger.Error("CaptureTemplate", ex);
            MessageBox.Show("采集失败：" + ex.Message, "错误", MessageBoxButtons.OK, MessageBoxIcon.Error);
            DialogResult = DialogResult.Cancel;
        }
        Close();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        var g = e.Graphics;
        string tip = $"拖框采集「{TemplateKeys.NameOf(_key)}」 ·  esc 取消";
        using var font = new Font(AntStyle.FontName, 14f, FontStyle.Bold);
        var tipRect = new Rectangle(0, 30, Width, 34);
        TextRenderer.DrawText(g, tip, font, tipRect, Color.White,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);

        if (!_dragging) return;
        var r = Rectangle.FromLTRB(
            Math.Min(_start.X, _current.X), Math.Min(_start.Y, _current.Y),
            Math.Max(_start.X, _current.X), Math.Max(_start.Y, _current.Y));
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using (var fill = new SolidBrush(Color.FromArgb(70, 208, 140, 32)))
            g.FillRectangle(fill, r);
        using (var pen = new Pen(AntStyle.Primary, 2f) { DashStyle = DashStyle.Dash })
            g.DrawRectangle(pen, r);
        string size = $"{r.Width} x {r.Height}";
        TextRenderer.DrawText(g, size, font,
            new Rectangle(r.X, Math.Max(0, r.Y - 30), r.Width, 28), Color.White,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        // 上面 Finish / Esc 已经置位；系统关窗（Alt+F4）也按取消处理，不会误存图
        if (!_done) DialogResult = DialogResult.Cancel;
        base.OnFormClosing(e);
    }
}
