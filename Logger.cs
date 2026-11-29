using System.Text;

namespace DnfAutoUp;

/// <summary>轻量日志：写 data 目录下的 error.log，保留最近 200 行。</summary>
internal static class Logger
{
    private const int MaxEntries = 200;
    private static readonly object Sync = new();

    public static void Hook()
    {
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, e) => Error("UI", e.Exception);
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            Error("AppDomain", e.ExceptionObject as Exception);
    }

    public static void Info(string message) =>
        Write($"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] [Info] {message}");

    public static void Error(string context, Exception? ex)
    {
        var sb = new StringBuilder();
        sb.Append('[').Append(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"))
          .Append("] [").Append(context).Append("] ");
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
                Directory.CreateDirectory(AppPaths.DataDir);
                int lines = File.Exists(AppPaths.LogPath)
                    ? File.ReadAllLines(AppPaths.LogPath).Length : 0;
                File.AppendAllText(AppPaths.LogPath, entry + Environment.NewLine);
                if (lines + 1 > MaxEntries)
                {
                    var all = File.ReadAllLines(AppPaths.LogPath).ToList();
                    File.WriteAllLines(AppPaths.LogPath, all.Skip(all.Count - MaxEntries));
                }
            }
        }
        catch { /* 日志失败不能影响主流程 */ }
    }
}
