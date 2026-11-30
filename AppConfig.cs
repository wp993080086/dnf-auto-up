using System.Text.Encodings.Web;
using System.Text.Json;

namespace DnfAutoUp;

/// <summary>界面与配置共用的取值范围，加载配置时按同一套上下限校验。</summary>
internal static class Limits
{
    public const int TargetMin = 10;
    public const int TargetMax = 30;
    public const int TargetDefault = 15;

    public const int LevelMin = 0;
    public const int LevelMax = 35;
    public const int LevelDefault = 10;

    public const double ThresholdMin = 0.60;
    public const double ThresholdMax = 0.99;
    public const double ThresholdDefault = 0.85;

    /// <summary>重置流程三次确定专用阈值：弹窗按钮状态与增幅确认略有差异，放宽避免卡住。</summary>
    public const double ResetThresholdMin = 0.50;
    public const double ResetThresholdMax = 0.99;
    public const double ResetThresholdDefault = 0.70;

    public const int ClickDelayMin = 30;
    public const int ClickDelayMax = 2000;

    public const int ResultTimeoutMin = 1000;
    public const int ResultTimeoutMax = 60000;

    public const int ConfirmTimeoutMin = 500;
    public const int ConfirmTimeoutMax = 30000;

    public const int LoopDelayMin = 0;
    public const int LoopDelayMax = 10000;

    public const int MaxAttemptsMin = 1;
    public const int MaxAttemptsMax = 10000;

    public const int ResetStepDelayMin = 100;
    public const int ResetStepDelayMax = 5000;

    public const int ResetTimeoutMin = 1000;
    public const int ResetTimeoutMax = 30000;

    public const int EquipmentMin = 1;
    public const int EquipmentMax = 20;
    public const int EquipmentDefault = 1;

    public const int CouponThresholdMin = 0;
    public const int CouponThresholdMax = LevelMax;
    public const int CouponThresholdDefault = 11;

    public const int MissStreakMin = 1;
    public const int MissStreakMax = 10;
    public const int MissStreakDefault = 3;

    /// <summary>灰图标判定：候选亮度低于模板此比例，或彩度低于此比例，视为不可选。</summary>
    public const double GrayBrightRatio = 0.78;
    public const double GraySaturationRatio = 0.55;
    public const double GrayMinSaturation = 12;
}

/// <summary>需要采集的屏幕模板。状态机必需项见 Required。</summary>
internal static class TemplateKeys
{
    public const string Amplify = "amplify";
    public const string AmplifyConfirm = "amplify_confirm";
    public const string Success = "success";
    public const string Level = "level";
    public const string Equip = "equip";
    public const string SelectEquip = "select_equip";
    public const string ResetConfirm = "reset_confirm";

    public static readonly (string Key, string Name, string Hint)[] All =
    {
        (Amplify,        "增幅按钮",     "增幅器界面上的增幅（Space）按钮（必需）"),
        (AmplifyConfirm, "增幅确认",     "点增幅后的二次确认「确定」，也是券流程前两次「确定」（必需）"),
        (SelectEquip,    "选择装备按钮", "按 5 后增幅界面上的「选择装备」按钮（必需）"),
        (Equip,          "装备图标",     "装备栏里单件装备的图标，用于从左到右找全部装备（必需）"),
        (ResetConfirm,   "增幅券完成确认", "券流程第三个「确认」弹窗，只框确认按钮（必需）"),
        (Level,          "等级区域",     "只框住显示增幅等级的数字，如 +12；OCR 读级判断分支用"),
        (Success,        "成功提示",     "增幅成功的公告提醒（右上角系统消息栏），OCR 读不到时兜底")
    };

    public static readonly string[] Required =
        { Amplify, AmplifyConfirm, SelectEquip, Equip, ResetConfirm };

    public static string PathOf(string key) => Path.Combine(AppPaths.TemplateDir, key + ".png");

    public static bool Exists(string key) => File.Exists(PathOf(key));

    public static string NameOf(string key) =>
        All.FirstOrDefault(t => t.Key == key).Name ?? key;
}

internal class AppConfig
{
    public string? ConfigVersion { get; set; }

    /// <summary>目标增幅等级，界面允许 10~30。</summary>
    public int TargetLevel { get; set; } = Limits.TargetDefault;

    /// <summary>运行前的参考等级；开始时会先按屏幕读数校正，OCR 不可用时才用它估算。</summary>
    public int StartLevel { get; set; } = Limits.LevelDefault;

    public string StartHotkey { get; set; } = "F6";
    public string StopHotkey { get; set; } = "F7";

    /// <summary>始终用 Windows OCR 读取「等级区域」判成败；恒为 true，界面不再提供开关。加载时强制纠正。</summary>
    public bool UseOcr { get; set; } = true;

    /// <summary>采集「等级区域」时记下的虚拟桌面矩形，运行时直接按坐标截图读级。</summary>
    public int LevelX { get; set; }
    public int LevelY { get; set; }
    public int LevelW { get; set; }
    public int LevelH { get; set; }

    public Rectangle GetLevelRect() => new(LevelX, LevelY, LevelW, LevelH);

    public void SetLevelRect(Rectangle r)
    {
        LevelX = r.X; LevelY = r.Y; LevelW = r.Width; LevelH = r.Height;
    }

    /// <summary>模板匹配置信度，越高越严格。</summary>
    public double MatchThreshold { get; set; } = Limits.ThresholdDefault;

    /// <summary>重置流程三次确定专用阈值（比主阈值宽松，避免弹窗按钮状态差异导致卡住）。</summary>
    public double ResetMatchThreshold { get; set; } = Limits.ResetThresholdDefault;

    /// <summary>两次注入之间的间隔，避免游戏没跟上。</summary>
    public int ClickDelayMs { get; set; } = 180;

    /// <summary>点「增幅」后等待二次确认弹窗的最长时间。</summary>
    public int ConfirmTimeoutMs { get; set; } = 3000;

    /// <summary>确认后等待增幅结果的最长时间（结果约 5 秒，10 秒上限；提前出结果会立即返回）。</summary>
    public int ResultTimeoutMs { get; set; } = 10000;

    /// <summary>每轮之间的等待。</summary>
    public int LoopDelayMs { get; set; } = 300;

    /// <summary>无法读取实际等级时，一次失败按掉几级估算（DNF 失败随机掉级，这里取保守值）。</summary>
    public int FailDropEstimate { get; set; } = 1;

    /// <summary>装备总数，从左到右依次处理。</summary>
    public int EquipmentCount { get; set; } = Limits.EquipmentDefault;

    /// <summary>等级低于此值时先用 +12 券，达到此值及以上走增幅器。</summary>
    public int CouponThresholdLevel { get; set; } = Limits.CouponThresholdDefault;

    /// <summary>同一动作连续无法命中多少次后停止。</summary>
    public int MaxMissStreak { get; set; } = Limits.MissStreakDefault;

    /// <summary>旧字段，保留兼容旧配置；新流程不再参与判断。</summary>
    public int MaxAttempts { get; set; } = 500;

    /// <summary>旧字段，保留兼容旧配置；新流程不再参与判断。</summary>
    public int ResetAtLevel { get; set; } = 10;

    /// <summary>旧字段，保留兼容旧配置；新流程不再参与判断。</summary>
    public int ResetTargetLevel { get; set; } = 12;

    /// <summary>+12 增幅券的数字快捷栏键（主键盘 0~9）。</summary>
    public string CouponKey { get; set; } = "4";

    /// <summary>增幅器的数字快捷栏键（主键盘 0~9）。</summary>
    public string AmplifierKey { get; set; } = "5";

    /// <summary>重置流程中每次按键 / 弹窗之后的等待。</summary>
    public int ResetStepDelayMs { get; set; } = 600;

    /// <summary>重置流程中等某个弹窗出现的最长时间。</summary>
    public int ResetTimeoutMs { get; set; } = 5000;

    public static AppConfig Default() => new();

    public AppConfig Clone() => (AppConfig)MemberwiseClone();
}

internal static class ConfigManager
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public static string AppVersion =>
        typeof(AppConfig).Assembly.GetName().Version?.ToString(3) ?? "1.0.0";

    public static AppConfig Load()
    {
        try
        {
            if (!File.Exists(AppPaths.ConfigPath)) return AppConfig.Default();
            var cfg = JsonSerializer.Deserialize<AppConfig>(
                File.ReadAllText(AppPaths.ConfigPath), JsonOptions) ?? AppConfig.Default();
            Sanitize(cfg);
            return cfg;
        }
        catch (Exception ex)
        {
            Logger.Error("LoadConfig", ex);
            return AppConfig.Default();
        }
    }

    public static void Save(AppConfig cfg)
    {
        cfg.ConfigVersion = AppVersion;
        Directory.CreateDirectory(AppPaths.DataDir);
        File.WriteAllText(AppPaths.ConfigPath, JsonSerializer.Serialize(cfg, JsonOptions));
    }

    private static void Sanitize(AppConfig cfg)
    {
        cfg.TargetLevel = Clamp(cfg.TargetLevel, Limits.TargetMin, Limits.TargetMax, Limits.TargetDefault);
        cfg.StartLevel = Clamp(cfg.StartLevel, Limits.LevelMin, Limits.LevelMax, Limits.LevelDefault);
        cfg.UseOcr = true; // OCR 读级是判断成败（含掉级）的核心，始终开启，不允许关闭
        cfg.StartHotkey = HotkeyOr(cfg.StartHotkey, "F6");
        cfg.StopHotkey = HotkeyOr(cfg.StopHotkey, "F7");
        if (cfg.StartHotkey == cfg.StopHotkey) cfg.StopHotkey = cfg.StopHotkey == "F7" ? "F8" : "F7";
        cfg.MatchThreshold = double.IsFinite(cfg.MatchThreshold)
            ? Math.Clamp(cfg.MatchThreshold, Limits.ThresholdMin, Limits.ThresholdMax)
            : Limits.ThresholdDefault;
        cfg.ResetMatchThreshold = double.IsFinite(cfg.ResetMatchThreshold)
            ? Math.Clamp(cfg.ResetMatchThreshold, Limits.ResetThresholdMin, Limits.ResetThresholdMax)
            : Limits.ResetThresholdDefault;
        cfg.ClickDelayMs = Clamp(cfg.ClickDelayMs, Limits.ClickDelayMin, Limits.ClickDelayMax, 180);
        cfg.ConfirmTimeoutMs = Clamp(cfg.ConfirmTimeoutMs, Limits.ConfirmTimeoutMin, Limits.ConfirmTimeoutMax, 3000);
        cfg.ResultTimeoutMs = Clamp(cfg.ResultTimeoutMs, Limits.ResultTimeoutMin, Limits.ResultTimeoutMax, 10000);
        cfg.LoopDelayMs = Clamp(cfg.LoopDelayMs, Limits.LoopDelayMin, Limits.LoopDelayMax, 300);
        cfg.ResetAtLevel = Clamp(cfg.ResetAtLevel, 0, Limits.LevelMax, 10);
        cfg.ResetTargetLevel = Clamp(cfg.ResetTargetLevel, 1, Limits.LevelMax, 12);
        cfg.CouponKey = DigitOr(cfg.CouponKey, "4");
        cfg.AmplifierKey = DigitOr(cfg.AmplifierKey, "5");
        if (cfg.CouponKey == cfg.AmplifierKey) cfg.AmplifierKey = cfg.AmplifierKey == "5" ? "6" : "5";
        cfg.ResetStepDelayMs = Clamp(cfg.ResetStepDelayMs, Limits.ResetStepDelayMin, Limits.ResetStepDelayMax, 600);
        cfg.ResetTimeoutMs = Clamp(cfg.ResetTimeoutMs, Limits.ResetTimeoutMin, Limits.ResetTimeoutMax, 5000);
        cfg.FailDropEstimate = Clamp(cfg.FailDropEstimate, 1, 10, 1);
        cfg.MaxAttempts = Clamp(cfg.MaxAttempts, Limits.MaxAttemptsMin, Limits.MaxAttemptsMax, 500);
        cfg.EquipmentCount = Clamp(cfg.EquipmentCount, Limits.EquipmentMin, Limits.EquipmentMax, Limits.EquipmentDefault);
        cfg.CouponThresholdLevel = Clamp(cfg.CouponThresholdLevel,
            Limits.CouponThresholdMin, Limits.CouponThresholdMax, Limits.CouponThresholdDefault);
        cfg.MaxMissStreak = Clamp(cfg.MaxMissStreak, Limits.MissStreakMin, Limits.MissStreakMax, Limits.MissStreakDefault);
        if (cfg.LevelW < 8 || cfg.LevelH < 8 || cfg.LevelW > 2000 || cfg.LevelH > 2000)
        {
            cfg.LevelX = cfg.LevelY = cfg.LevelW = cfg.LevelH = 0;
        }
    }

    private static int Clamp(int value, int min, int max, int fallback) =>
        value >= min && value <= max ? value : fallback;

    private static string DigitOr(string? value, string fallback)
    {
        string s = (value ?? "").Trim();
        return s.Length == 1 && char.IsAsciiDigit(s[0]) ? s : fallback;
    }

    private static string HotkeyOr(string? value, string fallback)
    {
        string s = (value ?? "").Trim().ToUpperInvariant();
        return s.Length >= 2 && s[0] == 'F'
               && int.TryParse(s[1..], out int n) && n is >= 1 and <= 12
            ? "F" + n
            : fallback;
    }
}
