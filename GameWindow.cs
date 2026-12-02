using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text;

namespace DnfAutoUp;

/// <summary>
/// 地下城与勇士的客户区。模板只在这块里匹配，桌面和其他程序不参与。
/// 优先认进程 DNF.exe；没有时再认标题里带「地下城与勇士」的可见窗口。
/// </summary>
internal static class GameWindow
{
    private const int MinWidth = 320;
    private const int MinHeight = 240;

    private readonly record struct Seen(Rectangle Bounds, string Title);

    private static readonly object Gate = new();
    private static long _cachedAt;
    private static Seen? _cached;
    private static bool _runLocked;

    /// <summary>F6 开始时找一次窗口，这次运行都用这块区域，中途不再枚举窗口。</summary>
    public static void LockForRun()
    {
        if (TestHooks.Enabled) return;
        var found = Locate();
        lock (Gate)
        {
            _runLocked = true;
            _cached = found;
            _cachedAt = Environment.TickCount64;
        }
        Log(found, locked: true);
    }

    /// <summary>运行结束，下次按 F6 再重新定区域。</summary>
    public static void Unlock()
    {
        lock (Gate)
        {
            _runLocked = false;
            _cached = null;
            _cachedAt = 0;
        }
    }

    /// <summary>客户区在虚拟桌面上的矩形。没开、最小化或对不上时返回 null。</summary>
    public static Rectangle? ClientArea()
    {
        if (TestHooks.Enabled)
        {
            if (TestHooks.GameWindowOverride is Rectangle forced)
                return forced.Width > 0 && forced.Height > 0 ? forced : null;
            return TestHooks.BoundsOverride is Rectangle bounds && bounds.Width > 0 && bounds.Height > 0
                ? bounds
                : null;
        }

        long now = Environment.TickCount64;
        lock (Gate)
        {
            if (_runLocked) return _cached?.Bounds;
            if (_cachedAt != 0 && now - _cachedAt < 250) return _cached?.Bounds;
        }

        var found = Locate();
        lock (Gate)
        {
            if (_runLocked) return _cached?.Bounds;
            bool changed = _cachedAt == 0 || !Same(_cached, found);
            _cached = found;
            _cachedAt = Environment.TickCount64;
            if (changed) Log(found, locked: false);
        }
        return found?.Bounds;
    }

    private static bool Same(Seen? a, Seen? b) =>
        a is Seen x && b is Seen y ? x.Bounds == y.Bounds && x.Title == y.Title : a is null && b is null;

    private static void Log(Seen? found, bool locked)
    {
        if (found is Seen s)
        {
            var r = s.Bounds;
            string title = string.IsNullOrWhiteSpace(s.Title) ? "无标题" : s.Title;
            string scope = locked ? "本次运行锁定这块区域" : "模板只在这里匹配";
            Logger.Info($"游戏窗口客户区 ({r.X},{r.Y}) {r.Width}x{r.Height} 「{title}」，{scope}");
        }
        else if (locked)
            Logger.Info("启动时没找到地下城与勇士窗口，本次运行不在桌面上匹配");
        else
            Logger.Info("没找到地下城与勇士窗口，不在桌面上匹配");
    }

    private static Seen? Locate()
    {
        var byProcess = new List<Candidate>();
        var byTitle = new List<Candidate>();
        var names = new Dictionary<uint, string>();
        EnumWindows((hwnd, _) =>
        {
            if (!IsWindowVisible(hwnd) || IsIconic(hwnd)) return true;
            GetWindowThreadProcessId(hwnd, out uint pid);
            if (pid == 0 || pid == (uint)Environment.ProcessId) return true;
            if (!names.TryGetValue(pid, out string? exe))
            {
                exe = ExeName(pid);
                names[pid] = exe;
            }
            if (!TryClient(hwnd, out var rect)) return true;
            string title = TitleOf(hwnd);
            bool dnf = exe.Equals("DNF.exe", StringComparison.OrdinalIgnoreCase);
            if (dnf) byProcess.Add(new Candidate(rect, title));
            else if (TitleIsGame(title)) byTitle.Add(new Candidate(rect, title));
            return true;
        }, IntPtr.Zero);

        var pool = byProcess.Count > 0 ? byProcess : byTitle;
        if (pool.Count == 0) return null;
        Candidate best = pool[0];
        foreach (var c in pool)
        {
            if (c.Rect.Width * c.Rect.Height > best.Rect.Width * best.Rect.Height)
                best = c;
        }
        return new Seen(best.Rect, best.Title);
    }

    private static bool TitleIsGame(string title)
    {
        if (title.Length == 0 || !title.Contains("地下城与勇士", StringComparison.Ordinal)) return false;
        return !title.Contains("登录", StringComparison.Ordinal)
            && !title.Contains("启动", StringComparison.Ordinal)
            && !title.Contains("WeGame", StringComparison.OrdinalIgnoreCase)
            && !title.Contains("安全", StringComparison.Ordinal);
    }

    private static bool TryClient(IntPtr hwnd, out Rectangle rect)
    {
        rect = Rectangle.Empty;
        if (!GetClientRect(hwnd, out RECT rc)) return false;
        int w = rc.Right - rc.Left;
        int h = rc.Bottom - rc.Top;
        if (w < MinWidth || h < MinHeight) return false;
        var origin = new NativeMethods.POINT { X = 0, Y = 0 };
        if (!ClientToScreen(hwnd, ref origin)) return false;
        rect = new Rectangle(origin.X, origin.Y, w, h);
        return true;
    }

    private static string TitleOf(IntPtr hwnd)
    {
        var sb = new StringBuilder(512);
        _ = GetWindowText(hwnd, sb, sb.Capacity);
        return sb.ToString();
    }

    private static string ExeName(uint pid)
    {
        IntPtr handle = OpenProcess(0x1000, false, pid);
        if (handle == IntPtr.Zero) return "";
        try
        {
            var sb = new StringBuilder(1024);
            int size = sb.Capacity;
            if (!QueryFullProcessImageName(handle, 0, sb, ref size)) return "";
            return Path.GetFileName(sb.ToString());
        }
        catch { return ""; }
        finally { CloseHandle(handle); }
    }

    private readonly record struct Candidate(Rectangle Rect, string Title);

    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool IsIconic(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(IntPtr hWnd, StringBuilder lpString, int nMaxCount);

    [DllImport("user32.dll")]
    private static extern bool GetClientRect(IntPtr hWnd, out RECT lpRect);

    [DllImport("user32.dll")]
    private static extern bool ClientToScreen(IntPtr hWnd, ref NativeMethods.POINT lpPoint);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr handle);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool QueryFullProcessImageName(IntPtr hProcess, int flags, StringBuilder exeName, ref int size);
}

/// <summary>
/// 从整张虚拟桌面截图里裁出游戏客户区再匹配。
/// 匹配点会加回裁剪原点，点下去的坐标仍是整张截图里的位置。
/// </summary>
internal sealed class MatchScope : IDisposable
{
    public Bitmap? Image { get; }
    private readonly int _ox;
    private readonly int _oy;
    private readonly bool _own;

    private MatchScope(Bitmap? image, int ox, int oy, bool own)
    {
        Image = image;
        _ox = ox;
        _oy = oy;
        _own = own;
    }

    public static MatchScope Open(Bitmap full)
    {
        var game = GameWindow.ClientArea();
        if (game is not Rectangle area) return new MatchScope(null, 0, 0, false);
        var v = ScreenCapture.Bounds;
        var local = Rectangle.Intersect(
            new Rectangle(area.X - v.X, area.Y - v.Y, area.Width, area.Height),
            new Rectangle(0, 0, full.Width, full.Height));
        if (local.Width < 4 || local.Height < 4) return new MatchScope(null, 0, 0, false);
        if (local.X == 0 && local.Y == 0 && local.Width == full.Width && local.Height == full.Height)
            return new MatchScope(full, 0, 0, false);
        try
        {
            var crop = full.Clone(local, PixelFormat.Format32bppArgb);
            return new MatchScope(crop, local.X, local.Y, true);
        }
        catch
        {
            return new MatchScope(null, 0, 0, false);
        }
    }

    public MatchResult? Map(MatchResult? hit) =>
        hit == null
            ? null
            : new MatchResult(hit.Value.Score, new Point(hit.Value.Center.X + _ox, hit.Value.Center.Y + _oy));

    public List<MatchResult> Map(List<MatchResult> hits)
    {
        if (_ox == 0 && _oy == 0) return hits;
        var list = new List<MatchResult>(hits.Count);
        foreach (var hit in hits)
            list.Add(new MatchResult(hit.Score, new Point(hit.Center.X + _ox, hit.Center.Y + _oy)));
        return list;
    }

    public void Dispose()
    {
        if (_own) Image?.Dispose();
    }
}
