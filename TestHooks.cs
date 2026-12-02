namespace DnfAutoUp;

/// <summary>
/// 测试用替身。Enabled 为 false 时，截图、键鼠、OCR 和时钟都走真实实现。
/// </summary>
internal static class TestHooks
{
    public static bool Enabled { get; set; }
    public static DateTime UtcNow { get; set; } = DateTime.UtcNow;
    public static bool OcrAvailable { get; set; } = true;
    public static Rectangle? BoundsOverride { get; set; }
    public static Func<Rectangle?, Bitmap>? Capture { get; set; }
    public static Func<int, int, Rectangle, bool>? MoveTo { get; set; }
    public static Func<bool, bool>? Click { get; set; }
    public static Func<char, bool>? Digit { get; set; }
    public static Func<ushort, bool>? Key { get; set; }
    public static Func<Bitmap, Task<int?>>? ReadLevel { get; set; }
    public static Func<Bitmap, Task<string?>>? ReadText { get; set; }

    public static async Task DelayAsync(int ms, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        UtcNow = UtcNow.AddMilliseconds(Math.Max(0, ms));
        await Task.Yield();
    }

    public static void Reset()
    {
        Enabled = false;
        OcrAvailable = true;
        BoundsOverride = null;
        Capture = null;
        MoveTo = null;
        Click = null;
        Digit = null;
        Key = null;
        ReadLevel = null;
        ReadText = null;
        UtcNow = DateTime.UtcNow;
    }
}
