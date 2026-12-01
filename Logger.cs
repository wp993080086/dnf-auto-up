using System.Text;

namespace DnfAutoUp;

/// <summary>轻量诊断日志：写 auto-up-logs 目录下的 error.log，保留最近 200 行（首行环境摘要常驻）。</summary>
internal static class Logger
{
    private const int MaxEntries = 200;
    private static readonly object Sync = new();

    public static void Hook()
    {
        WriteEnvironment();
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, e) => Error("UI", e.Exception);
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            Error("AppDomain", e.ExceptionObject as Exception);
    }

    public static void Info(string message) =>
        Write($"[{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}] [Info] [步骤={RunLogger.Step} 轮={RunLogger.Round}] {message}");

    public static void Error(string context, Exception? ex)
    {
        var sb = new StringBuilder();
        sb.Append('[').Append(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff"))
          .Append("] [").Append(context).Append("] [步骤=").Append(RunLogger.Step)
          .Append(" 轮=").Append(RunLogger.Round).Append("] ");
        if (ex == null) sb.Append("(unknown error)");
        else
        {
            sb.Append(ex.GetType().Name).Append(": ").Append(ex.Message);
            if (!string.IsNullOrEmpty(ex.StackTrace)) sb.Append('\n').Append(ex.StackTrace);
            if (ex.InnerException != null)
                sb.Append("\n--> ").Append(ex.InnerException.GetType().Name)
                  .Append(": ").Append(ex.InnerException.Message);
        }
        Write(sb.ToString());
    }

    private static void Write(string entry)
    {
        try
        {
            lock (Sync)
            {
                Directory.CreateDirectory(AppPaths.LogDir);
                int lines = File.Exists(AppPaths.LogPath)
                    ? File.ReadAllLines(AppPaths.LogPath).Length : 0;
                File.AppendAllText(AppPaths.LogPath, entry + Environment.NewLine);
                if (lines + 1 > MaxEntries)
                {
                    var all = File.ReadAllLines(AppPaths.LogPath).ToList();
                    // 首行环境摘要常驻，不被 200 行上限裁掉
                    int keep = all.Count > 0 && all[0].Contains("[环境]") ? MaxEntries + 1 : MaxEntries;
                    File.WriteAllLines(AppPaths.LogPath, all.Skip(all.Count - keep));
                }
            }
        }
        catch { /* 日志失败不能影响主流程 */ }
    }

    /// <summary>每次启动把当前环境摘要写在日志第一行，历史内容保留。</summary>
    private static void WriteEnvironment()
    {
        try
        {
            Directory.CreateDirectory(AppPaths.LogDir);
            string path = AppPaths.LogPath;
            string env;
            try { env = RuntimeInfo.Line(); }
            catch (Exception ex) { env = "环境信息读取失败：" + ex.Message; }
            string line = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}] [环境] {env}";
            if (!File.Exists(path) || new FileInfo(path).Length == 0)
            {
                File.WriteAllText(path, line + Environment.NewLine);
                return;
            }
            var lines = File.ReadAllLines(path).ToList();
            if (lines.Count > 0 && lines[0].Contains("[环境]")) lines[0] = line;
            else lines.Insert(0, line);
            File.WriteAllLines(path, lines);
        }
        catch { /* 日志失败不能影响主流程 */ }
    }
}
