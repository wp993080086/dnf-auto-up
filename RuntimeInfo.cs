using System.Globalization;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;

namespace DnfAutoUp;

/// <summary>
/// 运行环境摘要：写入每份日志的首行，便于跨机器定位问题。
/// 每项单独兜底，任何一项读取失败都不影响日志本身。
/// </summary>
internal static class RuntimeInfo
{
    public static string Line()
    {
        var sb = new StringBuilder();
        Add(sb, "系统", OsName);
        Add(sb, "运行时", () => RuntimeInformation.FrameworkDescription);
        Add(sb, "架构", () =>
            $"{RuntimeInformation.ProcessArchitecture}，进程{(Environment.Is64BitProcess ? "64" : "32")}位/系统{(Environment.Is64BitOperatingSystem ? "64" : "32")}位");
        Add(sb, "CPU核数", () => Environment.ProcessorCount.ToString(CultureInfo.InvariantCulture));
        Add(sb, "程序版本", () => Assembly.GetExecutingAssembly().GetName().Version?.ToString() ?? "未知");
        Add(sb, "PID", () => Environment.ProcessId.ToString(CultureInfo.InvariantCulture));
        Add(sb, "屏幕", ScreenInfo);
        Add(sb, "虚拟桌面", () =>
        {
            var b = ScreenCapture.Bounds;
            return $"({b.X},{b.Y}) {b.Width}x{b.Height}";
        });
        Add(sb, "DPI", DpiInfo);
        Add(sb, "区域", LocaleInfo);
        Add(sb, "时区", () => TimeZoneInfo.Local.Id);
        Add(sb, "EXE", () => Environment.ProcessPath ?? Application.ExecutablePath);
        Add(sb, "数据目录", () => AppPaths.DataDir);
        Add(sb, "工作目录", () => Environment.CurrentDirectory);
        return sb.ToString();
    }

    private static void Add(StringBuilder sb, string key, Func<string> value)
    {
        if (sb.Length > 0) sb.Append(" | ");
        string text;
        try { text = value() ?? "未知"; }
        catch { text = "未知"; }
        sb.Append(key).Append('=').Append(text);
    }

    private static string OsName()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion");
            if (key != null)
            {
                string? name = key.GetValue("ProductName")?.ToString();
                string? display = key.GetValue("DisplayVersion")?.ToString();
                string? build = key.GetValue("CurrentBuild")?.ToString();
                if (!string.IsNullOrEmpty(name))
                {
                    string version = string.IsNullOrEmpty(display) ? "" : " " + display;
                    string buildText = string.IsNullOrEmpty(build)
                        ? Environment.OSVersion.Version.Build.ToString(CultureInfo.InvariantCulture)
                        : build;
                    return $"{name}{version} (build {buildText})";
                }
            }
        }
        catch { /* 注册表读取失败时用系统 API 兜底 */ }
        return Environment.OSVersion.VersionString;
    }

    private static string ScreenInfo()
    {
        var screens = Screen.AllScreens;
        var primary = Screen.PrimaryScreen?.Bounds ?? Rectangle.Empty;
        return $"{screens.Length} 屏，主屏 {primary.Width}x{primary.Height}";
    }

    private static string DpiInfo()
    {
        using var g = Graphics.FromHwnd(IntPtr.Zero);
        int dpi = (int)Math.Round(g.DpiX);
        return $"{dpi} DPI ({dpi * 100 / 96}%)";
    }

    private static string LocaleInfo()
    {
        using var key = Registry.CurrentUser.OpenSubKey(@"Control Panel\International");
        return key?.GetValue("LocaleName")?.ToString() ?? "未知";
    }
}
