using System.Runtime.InteropServices;

namespace DnfAutoUp;

internal static class NativeMethods
{
    public const int WM_HOTKEY = 0x0312;
    public const int WM_SYSCOMMAND = 0x0112;
    public const int SC_CLOSE = 0xF060;
    public const int WM_SETCURSOR = 0x0020;
    public const int HTCLIENT = 1;

    // 状态浮条：鼠标穿透 + 不进 Alt+Tab + 不抢焦点
    public const int WS_EX_TRANSPARENT = 0x00000020;
    public const int WS_EX_TOOLWINDOW = 0x00000080;
    public const int WS_EX_NOACTIVATE = 0x08000000;

    public const int VK_LBUTTON = 0x01;
    public const int VK_RBUTTON = 0x02;

    public const uint INPUT_KEYBOARD = 1;
    public const uint KEYEVENTF_KEYUP = 0x0002;

    public const byte VK_ESCAPE = 0x1B;
    public const byte VK_RETURN = 0x0D;  // 回车
    public const byte VK_0 = 0x30;   // 主键盘数字 0（1=0x31 … 9=0x39）

    public const uint INPUT_MOUSE = 0;
    public const uint MOUSEEVENTF_MOVE = 0x0001;
    public const uint MOUSEEVENTF_LEFTDOWN = 0x0002;
    public const uint MOUSEEVENTF_LEFTUP = 0x0004;
    public const uint MOUSEEVENTF_RIGHTDOWN = 0x0008;
    public const uint MOUSEEVENTF_RIGHTUP = 0x0010;
    public const uint MOUSEEVENTF_ABSOLUTE = 0x8000;
    public const uint MOUSEEVENTF_VIRTUALDESK = 0x4000;

    public const int SM_XVIRTUALSCREEN = 76;
    public const int SM_YVIRTUALSCREEN = 77;
    public const int SM_CXVIRTUALSCREEN = 78;
    public const int SM_CYVIRTUALSCREEN = 79;

    [StructLayout(LayoutKind.Sequential)]
    public struct POINT
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct MOUSEINPUT
    {
        public int dx;
        public int dy;
        public uint mouseData;
        public uint dwFlags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct HARDWAREINPUT
    {
        public uint uMsg;
        public ushort wParamL;
        public ushort wParamH;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct KEYBDINPUT
    {
        public ushort wVk;
        public ushort wScan;
        public uint dwFlags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Explicit)]
    public struct InputUnion
    {
        [FieldOffset(0)] public MOUSEINPUT mi;
        [FieldOffset(0)] public KEYBDINPUT ki;
        [FieldOffset(0)] public HARDWAREINPUT hi;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct INPUT
    {
        public uint type;
        public InputUnion U;
    }

    [DllImport("user32.dll", SetLastError = true)]
    public static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);

    [DllImport("user32.dll")]
    public static extern int GetSystemMetrics(int nIndex);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll")]
    public static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    public static int VkOfHotkey(string key)
    {
        string s = (key ?? "").Trim().ToUpperInvariant();
        return int.TryParse(s.Length >= 2 && s[0] == 'F' ? s[1..] : "0", out int n) && n is >= 1 and <= 12
            ? 0x6F + n   // VK_F1 = 0x70
            : 0;
    }
}

/// <summary>通过 SendInput 注入鼠标移动与点击（与「键鼠工厂」同一套实现）。</summary>
internal static class NativeInput
{
    private static readonly int InputSize = Marshal.SizeOf<NativeMethods.INPUT>();

    public static Rectangle VirtualScreen() => new(
        NativeMethods.GetSystemMetrics(NativeMethods.SM_XVIRTUALSCREEN),
        NativeMethods.GetSystemMetrics(NativeMethods.SM_YVIRTUALSCREEN),
        NativeMethods.GetSystemMetrics(NativeMethods.SM_CXVIRTUALSCREEN),
        NativeMethods.GetSystemMetrics(NativeMethods.SM_CYVIRTUALSCREEN));

    /// <summary>物理像素 → 虚拟桌面归一化坐标（0~65535），支持副屏负坐标。</summary>
    internal static (int X, int Y) NormalizePointer(int x, int y, Rectangle v)
    {
        int vw = Math.Max(2, v.Width), vh = Math.Max(2, v.Height);
        int nx = (int)Math.Round((x - v.X) * 65535.0 / (vw - 1));
        int ny = (int)Math.Round((y - v.Y) * 65535.0 / (vh - 1));
        return (Math.Clamp(nx, 0, 65535), Math.Clamp(ny, 0, 65535));
    }

    private static bool SendMouse(uint flags, int dx = 0, int dy = 0)
    {
        var input = new NativeMethods.INPUT { type = NativeMethods.INPUT_MOUSE };
        input.U.mi = new NativeMethods.MOUSEINPUT
        {
            dx = dx,
            dy = dy,
            mouseData = 0,
            dwFlags = flags,
            time = 0,
            dwExtraInfo = IntPtr.Zero
        };
        return NativeMethods.SendInput(1, new[] { input }, InputSize) == 1;
    }

    public static bool MoveTo(int x, int y, Rectangle virtualScreen)
    {
        if (TestHooks.Enabled && TestHooks.MoveTo != null)
            return TestHooks.MoveTo(x, y, virtualScreen);
        var (nx, ny) = NormalizePointer(x, y, virtualScreen);
        return SendMouse(NativeMethods.MOUSEEVENTF_MOVE | NativeMethods.MOUSEEVENTF_ABSOLUTE |
                         NativeMethods.MOUSEEVENTF_VIRTUALDESK, nx, ny);
    }

    /// <summary>在当前光标处按下并抬起鼠标键。right=false 为左键。</summary>
    public static bool Click(bool right)
    {
        if (TestHooks.Enabled && TestHooks.Click != null)
            return TestHooks.Click(right);
        uint down = right ? NativeMethods.MOUSEEVENTF_RIGHTDOWN : NativeMethods.MOUSEEVENTF_LEFTDOWN;
        uint up = right ? NativeMethods.MOUSEEVENTF_RIGHTUP : NativeMethods.MOUSEEVENTF_LEFTUP;
        bool ok = SendMouse(down);
        Thread.Sleep(45);
        return SendMouse(up) && ok;
    }

    private static bool SendKey(ushort vk, uint flags)
    {
        var input = new NativeMethods.INPUT { type = NativeMethods.INPUT_KEYBOARD };
        input.U.ki = new NativeMethods.KEYBDINPUT
        {
            wVk = vk,
            wScan = 0,
            dwFlags = flags,
            time = 0,
            dwExtraInfo = IntPtr.Zero
        };
        return NativeMethods.SendInput(1, new[] { input }, InputSize) == 1;
    }

    /// <summary>按下并抬起一个键。</summary>
    public static bool Key(ushort vk)
    {
        if (TestHooks.Enabled && TestHooks.Key != null)
            return TestHooks.Key(vk);
        bool ok = SendKey(vk, 0);
        Thread.Sleep(45);
        return SendKey(vk, NativeMethods.KEYEVENTF_KEYUP) && ok;
    }

    /// <summary>按主键盘数字键（'0'~'9'）。</summary>
    public static bool Digit(char digit)
    {
        if (TestHooks.Enabled && TestHooks.Digit != null)
            return TestHooks.Digit(digit);
        return digit is >= '0' and <= '9' && Key((ushort)(NativeMethods.VK_0 + (digit - '0')));
    }
}
