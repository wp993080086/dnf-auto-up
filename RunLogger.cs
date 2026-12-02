using System.Globalization;
using System.Text;

namespace DnfAutoUp;

/// <summary>
/// 运行日志：在 EXE 同目录 auto-up-logs 下按启动时间建 txt（如 2026-12-2-0-11.txt）。
/// 首行是设备/环境摘要，之后每行含时间、步骤、轮次、状态、装备进度与等级。
/// 文件名即启动时间；结束时在末尾另写一行结束时间。
/// 与同一目录下的 Logger（error.log，排错用）相互独立。
/// </summary>
internal static class RunLogger
{
    private static readonly object Sync = new();
    private static string? _path;

    // 运行上下文缓存：让每一行都带上完整信息
    private static string _state = "就绪";
    private static string _runStatus = "未启动";
    private static string _step = "-";
    private static int _round, _index, _total, _level, _target;
    private static DateTime _lastWriteAt = DateTime.Now;

    /// <summary>日志目录：EXE 同目录 auto-up-logs（无写权限时随 DataDir 回退）。</summary>
    public static string LogDir => AppPaths.LogDir;

    /// <summary>当前引擎步骤/轮次，供诊断日志每行的上下文使用。</summary>
    public static string Step { get { lock (Sync) return _step; } }
    public static int Round { get { lock (Sync) return _round; } }

    /// <summary>引擎每轮调用，只更新上下文，不额外写行。</summary>
    public static void SetContext(string step, int round)
    {
        lock (Sync) { _step = step; _round = round; }
    }

    /// <summary>每次启动新建一个日志文件，文件名 = 启动日期时间。</summary>
    public static void Start(int target, int equipTotal)
    {
        lock (Sync)
        {
            try
            {
                Directory.CreateDirectory(LogDir);
                string name = DateTime.Now.ToString("yyyy-M-d-H-mm");
                _path = Path.Combine(LogDir, name + ".txt");
                _target = target;
                _total = equipTotal;
                _index = 0;
                _level = 0;
                _step = "-";
                _round = 0;
                _state = "开始运行";
                _runStatus = "运行中";
                _lastWriteAt = DateTime.Now;

                string env;
                try { env = RuntimeInfo.Line(); }
                catch (Exception ex) { env = "环境信息读取失败：" + ex.Message; }
                bool existed = File.Exists(_path);
                File.AppendAllText(_path,
                    (existed ? Environment.NewLine : "") + "[环境] " + env + Environment.NewLine,
                    Encoding.UTF8);

                Write("启动", $"目标 +{target}，共 {equipTotal} 件");
            }
            catch { /* 日志失败不能影响主流程 */ }
        }
    }

    /// <summary>引擎状态/操作变化。</summary>
    public static void State(string text)
    {
        _state = text;
        Write("操作", text);
    }

    /// <summary>一件装备的结果与当前等级。</summary>
    public static void Progress(int index, int total, string result, int level)
    {
        _index = index;
        _total = total;
        _level = level;
        Write("进度", $"第 {index}/{total} 件 · {result} · 当前 +{level}");
    }

    /// <summary>用户手动停止。</summary>
    public static void Stop()
    {
        _runStatus = "已停止";
        Write("停止", "手动停止");
    }

    /// <summary>运行结束（达标或异常停止）。</summary>
    public static void Finish(bool success, string message)
    {
        _runStatus = success ? "已完成" : "已停止";
        Write(success ? "完成" : "结束", message);
        WriteEndMark();
    }

    /// <summary>运行日志末尾记结束时间。启动时间在文件名里，中间行不再写已运行时长。</summary>
    private static void WriteEndMark()
    {
        string? path = _path;
        if (path == null) return;
        try
        {
            lock (Sync)
            {
                string line = "已结束，当前时间 " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")
                    + Environment.NewLine;
                File.AppendAllText(path, line, Encoding.UTF8);
            }
        }
        catch { /* 日志失败不能影响主流程 */ }
    }

    private static void Write(string action, string detail)
    {
        string? path = _path;
        if (path == null) return;
        try
        {
            lock (Sync)
            {
                var now = DateTime.Now;
                var sb = new StringBuilder();
                sb.Append('[').Append(now.ToString("yyyy-MM-dd HH:mm:ss.fff")).Append("] ");
                sb.Append(action).Append(" | 步骤=").Append(_step);
                sb.Append(" | 轮次=").Append(_round);
                sb.Append(" | 状态=").Append(_runStatus);
                sb.Append(" | 操作=").Append(_state);
                sb.Append(" | 装备=").Append(_index).Append('/').Append(_total);
                sb.Append(" | 等级=+").Append(_level).Append("/目标+").Append(_target);
                sb.Append(" | 距上条=")
                  .Append((now - _lastWriteAt).TotalMilliseconds.ToString("F0", CultureInfo.InvariantCulture))
                  .Append("ms");
                sb.Append(" | ").Append(detail);
                sb.Append(Environment.NewLine);

                File.AppendAllText(path, sb.ToString(), Encoding.UTF8);
                _lastWriteAt = now;
            }
        }
        catch { /* 日志失败不能影响主流程 */ }
    }
}
