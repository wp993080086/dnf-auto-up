using System.Drawing.Imaging;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text.RegularExpressions;
using Windows.Globalization;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;

namespace DnfAutoUp;

/// <summary>
/// 用 Windows 自带 OCR 读取「等级区域」截图里的增幅等级。
/// 语言包缺失或识别失败时返回 null，由引擎回退到成功/失败模板判断 + 内部估算。
/// </summary>
internal static class LevelReader
{
    private static OcrEngine? _engine;
    private static bool _tried;

    private static OcrEngine? Engine
    {
        get
        {
            if (_tried) return _engine;
            _tried = true;
            try
            {
                _engine = OcrEngine.TryCreateFromLanguage(new Language("zh-CN"))
                          ?? OcrEngine.TryCreateFromUserProfileLanguages();
            }
            catch (Exception ex) { Logger.Error("OcrInit", ex); }
            return _engine;
        }
    }

    public static bool Available =>
        TestHooks.Enabled ? TestHooks.OcrAvailable : Engine != null;

    public static async Task<int?> ReadAsync(Bitmap region)
    {
        if (TestHooks.Enabled && TestHooks.ReadLevel != null)
            return await TestHooks.ReadLevel(region);
        string? text = await RecognizeAsync(region);
        if (text == null) return null;
        var parsed = Parse(text);
        Logger.Info($"OCR 文本=\"{text.Replace("\r", "").Replace("\n", " ")}\" → {parsed?.ToString() ?? "无"}");
        return parsed;
    }

    /// <summary>读取任意区域的原始 OCR 文本（公告栏用），失败返回 null。</summary>
    public static async Task<string?> ReadTextAsync(Bitmap region)
    {
        if (TestHooks.Enabled && TestHooks.ReadText != null)
            return await TestHooks.ReadText(region);
        string? text = await RecognizeAsync(region);
        if (text != null)
            Logger.Info($"公告 OCR 文本=\"{text.Replace("\r", "").Replace("\n", " ")}\"");
        return text;
    }

    private static async Task<string?> RecognizeAsync(Bitmap region)
    {
        var engine = Engine;
        if (engine == null) return null;
        try
        {
            // 小字放大 3 倍再识别，显著提高游戏内彩色/描边文字的识别率
            using var big = new Bitmap(region.Width * 3, region.Height * 3, PixelFormat.Format32bppArgb);
            using (var g = System.Drawing.Graphics.FromImage(big))
            {
                g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.HighQuality;
                g.DrawImage(region, 0, 0, big.Width, big.Height);
            }
            using var ms = new MemoryStream();
            big.Save(ms, ImageFormat.Png);
            ms.Position = 0;
            var decoder = await BitmapDecoder.CreateAsync(ms.AsRandomAccessStream());
            using var software = await decoder.GetSoftwareBitmapAsync();
            var result = await engine.RecognizeAsync(software);
            return result.Text;
        }
        catch (Exception ex)
        {
            Logger.Error("OcrRead", ex);
            return null;
        }
    }

    /// <summary>从 OCR 文本里取一个合理的等级数字（+12 / 增幅12 / 12 → 12）。</summary>
    internal static int? Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var candidates = new List<int>();
        foreach (Match m in Regex.Matches(text, @"\d+"))
        {
            if (int.TryParse(m.Value, out int v) && v is >= 0 and <= Limits.LevelMax)
                candidates.Add(v);
        }
        if (candidates.Count == 0) return null;
        // 带 + 号的数字优先，否则取最后一个（游戏里等级一般在文字末尾）
        foreach (Match m in Regex.Matches(text, @"\+\s*(\d{1,2})"))
            if (int.TryParse(m.Groups[1].Value, out int v) && v is >= 0 and <= Limits.LevelMax)
                return v;
        return candidates[^1];
    }
}
