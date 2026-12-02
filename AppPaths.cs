namespace DnfAutoUp;

/// <summary>数据目录：默认 EXE 同目录；无写权限时回退到 %APPDATA%\DnfAutoUp。</summary>
internal static class AppPaths
{
    private static readonly string Fallback = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "DnfAutoUp");

    private static string? _dir;

    /// <summary>测试把数据目录指到临时文件夹，避免碰到真实配置和模板。</summary>
    internal static void UseDataDir(string dir)
    {
        Directory.CreateDirectory(dir);
        _dir = dir;
    }

    public static string DataDir
    {
        get
        {
            if (_dir != null) return _dir;
            string exeDir = AppContext.BaseDirectory;
            _dir = CanWrite(exeDir) ? exeDir : Fallback;
            Directory.CreateDirectory(_dir);
            return _dir;
        }
    }

    public static string ConfigPath => Path.Combine(DataDir, "config.json");
    /// <summary>日志目录：运行日志 txt 与诊断日志 error.log 都放这里。</summary>
    public static string LogDir => Path.Combine(DataDir, "auto-up-logs");
    public static string LogPath => Path.Combine(LogDir, "error.log");
    public static string TemplateDir => Path.Combine(DataDir, "templates");

    /// <summary>采集示例图目录：每项一张，文件名 = 模板 key.png（如 amplify.png）。</summary>
    public static string HelpImageDir => Path.Combine(DataDir, "help-images");

    private static bool CanWrite(string dir)
    {
        try
        {
            string probe = Path.Combine(dir, ".write_probe_" + Guid.NewGuid().ToString("N"));
            File.WriteAllText(probe, "");
            File.Delete(probe);
            return true;
        }
        catch { return false; }
    }
}
