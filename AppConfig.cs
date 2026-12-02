using System.Text.Encodings.Web;
using System.Text.Json;

namespace DnfAutoUp;

/// <summary>界面与配置共用的取值范围，加载配置时按同一套上下限校验。</summary>
internal static class Limits
{
    public const int TargetMin = 10;
    public const int TargetMax = 30;
    public const int TargetDefault = 15;

    public const int LevelMax = 35;

    public const double ThresholdMin = 0.60;
    public const double ThresholdMax = 0.99;
    public const double ThresholdDefault = 0.85;

    /// <summary>券确定和失败文字用的更宽阈值。券弹窗按钮和主界面按钮状态不完全一样。</summary>
    public const double ResetThresholdMin = 0.50;
    public const double ResetThresholdMax = 0.99;
    public const double ResetThresholdDefault = 0.70;

    public const int ClickDelayMin = 30;
    public const int ClickDelayMax = 2000;

    public const int ResultTimeoutMin = 1000;
    public const int ResultTimeoutMax = 60000;
    public const int ResultTimeoutDefault = 20000;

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
    public const string CouponConfirm = "coupon_confirm";
    public const string Level = "level";
    public const string Equip = "equip";
    public const string SelectEquip = "select_equip";
    public const string AmplifyFail = "amplify_fail";
    public const string Notice = "notice";

    public static readonly (string Key, string Name, string Hint)[] All =
    {
        (Equip,          "装备图标",     "装备栏里目标装备的图标"),
        (Amplify,        "增幅按钮",     "增幅界面上的「增幅（Space）」按钮"),
        (AmplifyConfirm, "增幅确定",     "点增幅后弹出的「确定」按钮"),
        (CouponConfirm,  "券确定按钮",   "使用增幅券并选好装备后弹出的「确定」按钮"),
        (SelectEquip,    "选择装备按钮", "增幅界面上的「选择装备」按钮"),
        (Level,          "等级区域",     "增幅界面顶部装备增幅等级全名，比如：+12 XXX武器"),
        (AmplifyFail,    "增幅失败文字", "增幅界面装备名字下的“增幅失败”文案"),
        (Notice,         "公告栏区域",   "右上角公告栏，含最新一条增幅结果文字，用于兜底判断成功/失败")
    };

    public static readonly string[] Required =
        { Amplify, AmplifyConfirm, CouponConfirm, SelectEquip, Equip };

    public static string PathOf(string key) => Path.Combine(AppPaths.TemplateDir, key + ".png");

    public static bool Exists(string key) => File.Exists(PathOf(key));

    public static string NameOf(string key) =>
        All.FirstOrDefault(t => t.Key == key).Name ?? key;
}

/// <summary>采集按钮时的屏幕位置。运行时按游戏窗口的移动量平移，只在这块附近认这颗按钮。</summary>
internal sealed class CapturedSpot
{
    public int X { get; set; }
    public int Y { get; set; }
    public int W { get; set; }
    public int H { get; set; }
    public bool HasWindow { get; set; }
    public int OriginX { get; set; }
    public int OriginY { get; set; }

    /// <summary>采集时的按钮中心。窗口还在时，跟着窗口客户区一起挪。</summary>
    public Point ExpectedCenter(Rectangle? window)
    {
        int cx = X + W / 2;
        int cy = Y + H / 2;
        if (HasWindow && window is Rectangle area)
            return new Point(area.X + (cx - OriginX), area.Y + (cy - OriginY));
        return new Point(cx, cy);
    }

    public static bool Within(Point a, Point b, int radius)
    {
        long dx = a.X - b.X;
        long dy = a.Y - b.Y;
        long r = radius;
        return dx * dx + dy * dy <= r * r;
    }
}

internal class AppConfig
{
    public string? ConfigVersion { get; set; }

    /// <summary>目标增幅等级，界面允许 10~30。</summary>
    public int TargetLevel { get; set; } = Limits.TargetDefault;

    public string StartHotkey { get; set; } = "F6";
    public string StopHotkey { get; set; } = "F7";

    /// <summary>始终用 Windows OCR 读取「等级区域」判成败；恒为 true，界面不再提供开关。加载时强制纠正。</summary>
    public bool UseOcr { get; set; } = true;

    /// <summary>采集「等级区域」时记下的虚拟桌面矩形，运行时直接按坐标截图读级。</summary>
    public int LevelX { get; set; }
    public int LevelY { get; set; }
    public int LevelW { get; set; }
    public int LevelH { get; set; }

    /// <summary>等级区域中心相对「增幅按钮」匹配中心的偏移，按采集时按钮宽度归一化。</summary>
    public double LevelAnchorDx { get; set; }
    public double LevelAnchorDy { get; set; }

    /// <summary>采集锚点时增幅按钮模板的宽度；0 表示没有锚点，回退到绝对坐标。</summary>
    public int LevelAnchorButtonWidth { get; set; }

    public Rectangle GetLevelRect() => new(LevelX, LevelY, LevelW, LevelH);

    public void SetLevelRect(Rectangle r)
    {
        LevelX = r.X; LevelY = r.Y; LevelW = r.Width; LevelH = r.Height;
    }

    public bool HasLevelAnchor => LevelAnchorButtonWidth > 0 && LevelW >= 8 && LevelH >= 8;

    /// <summary>采集等级区域时，用同屏匹配到的增幅按钮建立锚点。</summary>
    public void SetLevelAnchor(Rectangle levelRect, Point amplifyCenter, int buttonWidth)
    {
        if (buttonWidth <= 0) return;
        SetLevelRect(levelRect);
        double cx = levelRect.X + levelRect.Width / 2.0;
        double cy = levelRect.Y + levelRect.Height / 2.0;
        LevelAnchorDx = (cx - amplifyCenter.X) / buttonWidth;
        LevelAnchorDy = (cy - amplifyCenter.Y) / buttonWidth;
        LevelAnchorButtonWidth = buttonWidth;
    }

    public void ClearLevelAnchor()
    {
        LevelAnchorDx = 0;
        LevelAnchorDy = 0;
        LevelAnchorButtonWidth = 0;
    }

    /// <summary>公告栏区域的虚拟桌面矩形，运行时 OCR 最后一行判断增幅结果。</summary>
    public int NoticeX { get; set; }
    public int NoticeY { get; set; }
    public int NoticeW { get; set; }
    public int NoticeH { get; set; }

    public double NoticeAnchorDx { get; set; }
    public double NoticeAnchorDy { get; set; }
    public int NoticeAnchorButtonWidth { get; set; }

    public Rectangle GetNoticeRect() => new(NoticeX, NoticeY, NoticeW, NoticeH);

    public void SetNoticeRect(Rectangle r)
    {
        NoticeX = r.X; NoticeY = r.Y; NoticeW = r.Width; NoticeH = r.Height;
    }

    public bool HasNoticeAnchor => NoticeAnchorButtonWidth > 0 && NoticeW >= 8 && NoticeH >= 8;

    public void SetNoticeAnchor(Rectangle noticeRect, Point amplifyCenter, int buttonWidth)
    {
        if (buttonWidth <= 0) return;
        SetNoticeRect(noticeRect);
        double cx = noticeRect.X + noticeRect.Width / 2.0;
        double cy = noticeRect.Y + noticeRect.Height / 2.0;
        NoticeAnchorDx = (cx - amplifyCenter.X) / buttonWidth;
        NoticeAnchorDy = (cy - amplifyCenter.Y) / buttonWidth;
        NoticeAnchorButtonWidth = buttonWidth;
    }

    public void ClearNoticeAnchor()
    {
        NoticeAnchorDx = 0;
        NoticeAnchorDy = 0;
        NoticeAnchorButtonWidth = 0;
    }

    public Rectangle GetNoticeRect(Point amplifyCenter, int currentButtonWidth)
    {
        if (!HasNoticeAnchor || currentButtonWidth <= 0) return GetNoticeRect();
        double scale = currentButtonWidth / (double)NoticeAnchorButtonWidth;
        int w = Math.Max(8, (int)Math.Round(NoticeW * scale));
        int h = Math.Max(8, (int)Math.Round(NoticeH * scale));
        int cx = amplifyCenter.X + (int)Math.Round(NoticeAnchorDx * currentButtonWidth);
        int cy = amplifyCenter.Y + (int)Math.Round(NoticeAnchorDy * currentButtonWidth);
        return new Rectangle(cx - w / 2, cy - h / 2, w, h);
    }

    /// <summary>优先按增幅按钮当前位置推算等级区域；没有锚点时回退到采集时的绝对坐标。</summary>
    public Rectangle GetLevelRect(Point amplifyCenter, int currentButtonWidth)
    {
        if (!HasLevelAnchor || currentButtonWidth <= 0) return GetLevelRect();
        double scale = currentButtonWidth / (double)LevelAnchorButtonWidth;
        int w = Math.Max(8, (int)Math.Round(LevelW * scale));
        int h = Math.Max(8, (int)Math.Round(LevelH * scale));
        int cx = amplifyCenter.X + (int)Math.Round(LevelAnchorDx * currentButtonWidth);
        int cy = amplifyCenter.Y + (int)Math.Round(LevelAnchorDy * currentButtonWidth);
        return new Rectangle(cx - w / 2, cy - h / 2, w, h);
    }

    /// <summary>模板匹配置信度，越高越严格。</summary>
    public double MatchThreshold { get; set; } = Limits.ThresholdDefault;

    /// <summary>券确定、失败文字用的更宽阈值（比主阈值宽松）。</summary>
    public double ResetMatchThreshold { get; set; } = Limits.ResetThresholdDefault;

    /// <summary>增幅确定、券确定采集时的屏幕位置。键是模板名。</summary>
    public Dictionary<string, CapturedSpot> ButtonSpots { get; set; } = new();

    public void RememberSpot(string key, Rectangle rect, Rectangle? window)
    {
        ButtonSpots ??= new();
        ButtonSpots[key] = new CapturedSpot
        {
            X = rect.X,
            Y = rect.Y,
            W = rect.Width,
            H = rect.Height,
            HasWindow = window.HasValue,
            OriginX = window?.X ?? 0,
            OriginY = window?.Y ?? 0
        };
    }

    public void ForgetSpot(string key) => ButtonSpots?.Remove(key);

    /// <summary>这颗按钮现在应该出现的中心。没采集过位置时返回 false。</summary>
    public bool TryExpectedCenter(string key, Rectangle? window, out Point center)
    {
        center = default;
        if (ButtonSpots == null || !ButtonSpots.TryGetValue(key, out var spot) || spot.W < 4 || spot.H < 4)
            return false;
        center = spot.ExpectedCenter(window);
        return true;
    }

    /// <summary>两次注入之间的间隔，避免游戏没跟上。</summary>
    public int ClickDelayMs { get; set; } = 180;

    /// <summary>点「增幅」后等待二次确认弹窗的最长时间。</summary>
    public int ConfirmTimeoutMs { get; set; } = 3000;

    /// <summary>点确定后等待结果的最长时间。默认 20 秒；约 4 秒后等级或公告已经能判定时会提前结束。</summary>
    public int ResultTimeoutMs { get; set; } = Limits.ResultTimeoutDefault;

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

    /// <summary>步骤之间的等待。用券、选装备、关弹窗都会用到。</summary>
    public int ResetStepDelayMs { get; set; } = 600;

    /// <summary>等券确定弹窗出现的最长时间。</summary>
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
        cfg.UseOcr = true; // 读级是判断成败（含掉级）的核心，始终开启，不允许关闭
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
        cfg.ResultTimeoutMs = Clamp(cfg.ResultTimeoutMs, Limits.ResultTimeoutMin, Limits.ResultTimeoutMax, Limits.ResultTimeoutDefault);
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
        cfg.ButtonSpots ??= new();
        if (cfg.LevelW < 8 || cfg.LevelH < 8 || cfg.LevelW > 2000 || cfg.LevelH > 2000)
        {
            cfg.LevelX = cfg.LevelY = cfg.LevelW = cfg.LevelH = 0;
            cfg.ClearLevelAnchor();
        }
        if (!double.IsFinite(cfg.LevelAnchorDx) || !double.IsFinite(cfg.LevelAnchorDy))
            cfg.ClearLevelAnchor();
        if (cfg.NoticeW < 8 || cfg.NoticeH < 8 || cfg.NoticeW > 2000 || cfg.NoticeH > 2000)
        {
            cfg.NoticeX = cfg.NoticeY = cfg.NoticeW = cfg.NoticeH = 0;
            cfg.ClearNoticeAnchor();
        }
        if (!double.IsFinite(cfg.NoticeAnchorDx) || !double.IsFinite(cfg.NoticeAnchorDy))
            cfg.ClearNoticeAnchor();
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
