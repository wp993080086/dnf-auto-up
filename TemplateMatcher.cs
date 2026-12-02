using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace DnfAutoUp;

internal readonly record struct MatchResult(double Score, Point Center);

internal sealed class GrayImage
{
    public readonly int W;
    public readonly int H;
    public readonly byte[] Data;

    public GrayImage(int w, int h, byte[] data)
    {
        W = w; H = h; Data = data;
    }
}

internal static class ImageUtil
{
    /// <summary>ARGB → 灰度（Rec.601 权重），用 LockBits 一次性读出行像素。</summary>
    public static GrayImage Gray(Bitmap bmp) => Extract(bmp, -1);

    /// <summary>取单一颜色通道：0=R 1=G 2=B；-1=灰度。用 LockBits 一次读行。</summary>
    public static GrayImage Channel(Bitmap bmp, int channel) => Extract(bmp, channel);

    private static GrayImage Extract(Bitmap bmp, int channel)
    {
        int w = bmp.Width, h = bmp.Height;
        var rect = new Rectangle(0, 0, w, h);
        var data = bmp.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            int stride = data.Stride;
            var buffer = new byte[stride * h];
            Marshal.Copy(data.Scan0, buffer, 0, buffer.Length);
            var gray = new byte[w * h];
            for (int y = 0; y < h; y++)
            {
                int row = y * stride;
                int dst = y * w;
                for (int x = 0; x < w; x++)
                {
                    int i = row + x * 4;
                    gray[dst + x] = channel switch
                    {
                        0 => buffer[i + 2],
                        1 => buffer[i + 1],
                        2 => buffer[i],
                        _ => (byte)((buffer[i + 2] * 77 + buffer[i + 1] * 150 + buffer[i] * 29) >> 8)
                    };
                }
            }
            return new GrayImage(w, h, gray);
        }
        finally { bmp.UnlockBits(data); }
    }

    /// <summary>区域的平均亮度与平均彩度（0~255）。彩度 = max(R,G,B)-min(R,G,B)，灰图标彩度趋近 0。</summary>
    public static (double Bright, double Saturation) RegionStats(Bitmap bmp, Rectangle rect)
    {
        int x0 = Math.Clamp(rect.X, 0, bmp.Width - 1);
        int y0 = Math.Clamp(rect.Y, 0, bmp.Height - 1);
        int x1 = Math.Clamp(rect.Right, x0 + 1, bmp.Width);
        int y1 = Math.Clamp(rect.Bottom, y0 + 1, bmp.Height);
        long bright = 0, sat = 0;
        int count = 0;
        for (int y = y0; y < y1; y++)
        {
            for (int x = x0; x < x1; x++)
            {
                var c = bmp.GetPixel(x, y);
                int mx = Math.Max(c.R, Math.Max(c.G, c.B));
                int mn = Math.Min(c.R, Math.Min(c.G, c.B));
                bright += (c.R * 77 + c.G * 150 + c.B * 29) >> 8;
                sat += mx - mn;
                count++;
            }
        }
        return count == 0 ? (0, 0) : ((double)bright / count, (double)sat / count);
    }

    /// <summary>均值降采样：对目标几像素的偏移不敏感，scale=1 时直接返回原图。</summary>
    public static GrayImage Downsample(GrayImage src, int scale)
    {
        if (scale <= 1) return src;
        int w = src.W / scale, h = src.H / scale;
        var data = new byte[w * h];
        int area = scale * scale;
        for (int y = 0; y < h; y++)
        {
            int dy = y * w;
            for (int x = 0; x < w; x++)
            {
                int sum = 0;
                for (int sy = 0; sy < scale; sy++)
                {
                    int row = (y * scale + sy) * src.W + x * scale;
                    for (int sx = 0; sx < scale; sx++) sum += src.Data[row + sx];
                }
                data[dy + x] = (byte)(sum / area);
            }
        }
        return new GrayImage(w, h, data);
    }
}

/// <summary>
/// 归一化互相关（NCC）模板匹配：先在 1/2~1/4 缩略图上粗定位，再在原图邻域精修。
/// 纯 GDI+ 实现，无 OpenCV 依赖；整屏 1920x1080 上匹配 24x24 模板约几十毫秒。
/// 模板几乎纯色（方差≈0）时 NCC 无定义，自动改用归一化均方误差，避免纯色按钮匹配不到。
/// </summary>
internal static class TemplateMatcher
{
    private readonly record struct TemplateStats(double Mean, double Var, double Count, double Sq);

    /// <summary>最近一次匹配的最高分（即使未达阈值也记录），用于诊断采集质量。</summary>
    public static double LastBestScore { get; private set; } = -1;

    /// <summary>
    /// 多通道融合：灰度优先（快），分数达到 threshold+0.06 直接采信；
    /// 处于临界区或灰度失败时，要求颜色佐证（防误触），并用 R/G/B 三通道重试救回
    /// （带透明度按钮透出背景时，某一颜色通道往往仍稳定高分）。
    /// </summary>
    public static MatchResult? Find(Bitmap screen, Bitmap template, double threshold)
    {
        if (screen.Width <= 0 || screen.Height <= 0 || template.Width < 4 || template.Height < 4)
            return null;
        if (template.Width > screen.Width || template.Height > screen.Height)
            return null;

        var sg = ImageUtil.Gray(screen);
        var tg = ImageUtil.Gray(template);
        var primary = FindOnImage(sg, tg, threshold, out double primaryBest);
        double bestScore = Math.Max(primaryBest, primary?.Score ?? -1);

        if (primary != null && primary.Value.Score >= threshold + 0.06)
        {
            LastBestScore = bestScore;
            return primary; // 高分直接采信，走快路径
        }

        // 临界/失败：在候选位置做颜色一致性校验，至少 2 个颜色通道也要接近该分数
        bool consent = primary != null && ColorConsent(screen, template,
            primary.Value.Center.X - tg.W / 2, primary.Value.Center.Y - tg.H / 2,
            threshold * 0.85);
        if (primary != null && consent)
        {
            LastBestScore = bestScore;
            return primary;
        }

        // 灰度未过阈值、或过了但缺颜色佐证：用 R/G/B 通道重新搜索
        MatchResult? best = primary != null && primary.Value.Score >= threshold ? primary : null;
        for (int c = 0; c < 3; c++)
        {
            var cs = ImageUtil.Channel(screen, c);
            var ct = ImageUtil.Channel(template, c);
            var r = FindOnImage(cs, ct, threshold, out double cb);
            if (cb > bestScore) bestScore = cb;
            if (r != null && (best == null || r.Value.Score > best.Value.Score))
                best = r;
        }

        LastBestScore = bestScore;
        return best;
    }

    /// <summary>
    /// 返回灰度最佳位置，即使低于正式阈值。
    /// 按钮未高亮时正式匹配会失败，调用方可以把鼠标移过去再确认。
    /// </summary>
    public static MatchResult? FindBest(Bitmap screen, Bitmap template)
    {
        if (screen.Width <= 0 || screen.Height <= 0 || template.Width < 4 || template.Height < 4)
            return null;
        if (template.Width > screen.Width || template.Height > screen.Height)
            return null;

        var found = FindOnImage(ImageUtil.Gray(screen), ImageUtil.Gray(template), 0.55,
            out double best, keepBelowThreshold: true);
        LastBestScore = Math.Max(best, found?.Score ?? -1);
        return found;
    }

    /// <summary>
    /// 找出模板在屏幕上的所有匹配（NMS 去重），按 X 升序、同列按 Y 升序返回。
    /// 用于从左到右定位多件装备；单通道灰度 NCC + 颜色佐证，避免把同一图标重复算作多件。
    /// </summary>
    public static List<MatchResult> FindAll(Bitmap screen, Bitmap template, double threshold, double suppression = 0.8)
    {
        var result = new List<MatchResult>();
        if (screen.Width <= 0 || screen.Height <= 0 || template.Width < 4 || template.Height < 4)
            return result;
        if (template.Width > screen.Width || template.Height > screen.Height)
            return result;

        var sg = ImageUtil.Gray(screen);
        var tg = ImageUtil.Gray(template);
        int scale = Math.Clamp(Math.Min(tg.W, tg.H) / 8, 1, 4);
        var ss = ImageUtil.Downsample(sg, scale);
        var ts = ImageUtil.Downsample(tg, scale);
        if (ts.W < 2 || ts.H < 2 || ss.W < ts.W || ss.H < ts.H) return result;

        var (sSum, sSq) = Integral(ss);
        var tStats = Stats(ts);
        double coarseThreshold = Math.Max(0.55, threshold - 0.08);

        var candidates = new List<MatchResult>();
        int maxX = ss.W - ts.W, maxY = ss.H - ts.H;
        for (int y = 0; y <= maxY; y++)
        {
            for (int x = 0; x <= maxX; x++)
            {
                double score = ScoreAt(ss, ts, sSum, sSq, x, y, tStats);
                if (score >= coarseThreshold)
                    candidates.Add(new MatchResult(score,
                        new Point(x * scale + tg.W / 2, y * scale + tg.H / 2)));
            }
        }

        // 高分优先，NMS 抑制同一图标上的重叠候选
        candidates.Sort((a, b) => b.Score.CompareTo(a.Score));
        int suppressX = Math.Max(4, (int)(tg.W * suppression));
        int suppressY = Math.Max(4, (int)(tg.H * suppression));
        var picked = new List<MatchResult>();
        foreach (var c in candidates)
        {
            bool overlapped = picked.Any(p =>
                Math.Abs(p.Center.X - c.Center.X) < suppressX &&
                Math.Abs(p.Center.Y - c.Center.Y) < suppressY);
            if (!overlapped) picked.Add(c);
        }

        // 原图精修：在每个候选附近的小邻域里找最高分
        var (fSum, fSq) = Integral(sg);
        var fullStats = Stats(tg);
        int pad = scale * 3;
        double bestAll = -1;
        foreach (var c in picked)
        {
            int fx = Math.Clamp(c.Center.X - tg.W / 2 - pad, 0, Math.Max(0, sg.W - tg.W));
            int fy = Math.Clamp(c.Center.Y - tg.H / 2 - pad, 0, Math.Max(0, sg.H - tg.H));
            int xEnd = Math.Min(sg.W - tg.W, c.Center.X - tg.W / 2 + pad + scale);
            int yEnd = Math.Min(sg.H - tg.H, c.Center.Y - tg.H / 2 + pad + scale);

            double fullBest = -2;
            int bx = fx, by = fy;
            for (int y = fy; y <= yEnd; y++)
            {
                for (int x = fx; x <= xEnd; x++)
                {
                    double score = ScoreAt(sg, tg, fSum, fSq, x, y, fullStats);
                    if (score > fullBest) { fullBest = score; bx = x; by = y; }
                }
            }
            if (fullBest > bestAll) bestAll = fullBest;
            if (fullBest < threshold) continue;

            var center = new Point(bx + tg.W / 2, by + tg.H / 2);
            bool consent = ColorConsent(screen, template, bx, by, threshold * 0.8);
            if (!consent) continue;
            result.Add(new MatchResult(fullBest, center));
        }

        LastBestScore = bestAll;
        return result
            .OrderBy(r => r.Center.X)
            .ThenBy(r => r.Center.Y)
            .ToList();
    }

    /// <summary>在指定左上角，检查 RGB 中至少几个通道的 NCC 达到 minScore。</summary>
    private static bool ColorConsent(Bitmap screen, Bitmap template, int x, int y, double minScore)
    {
        var sc = new GrayImage[3];
        var tc = new GrayImage[3];
        for (int c = 0; c < 3; c++)
        {
            sc[c] = ImageUtil.Channel(screen, c);
            tc[c] = ImageUtil.Channel(template, c);
        }
        int ok = 0;
        for (int c = 0; c < 3; c++)
        {
            if (WindowNcc(sc[c], tc[c], x, y) >= minScore) ok++;
        }
        return ok >= 2;
    }

    /// <summary>单个窗口的 NCC（免积分图，仅用于候选点一致性校验）。</summary>
    private static double WindowNcc(GrayImage s, GrayImage t, int x, int y)
    {
        if (x < 0 || y < 0 || x + t.W > s.W || y + t.H > s.H) return -1;
        double ss = 0, st = 0, sss = 0, ttt = 0, sst = 0;
        int n = t.W * t.H;
        for (int j = 0; j < t.H; j++)
        {
            int sr = (y + j) * s.W + x, tr = j * t.W;
            for (int i = 0; i < t.W; i++)
            {
                double a = s.Data[sr + i], b = t.Data[tr + i];
                ss += a; st += b; sss += a * a; ttt += b * b; sst += a * b;
            }
        }
        double vs = sss - ss * ss / n, vt = ttt - st * st / n;
        if (vs < 1e-6 || vt < 1e-6) return -1;
        return (sst - ss * st / n) / Math.Sqrt(vs * vt);
    }

    /// <summary>单张灰度图的粗定位 + 原图精修，返回匹配结果与最高分。</summary>
    private static MatchResult? FindOnImage(GrayImage sg, GrayImage tg, double threshold, out double bestScore,
        bool keepBelowThreshold = false)
    {
        bestScore = -1;
        int scale = Math.Clamp(Math.Min(tg.W, tg.H) / 8, 1, 4);

        var ss = ImageUtil.Downsample(sg, scale);
        var ts = ImageUtil.Downsample(tg, scale);
        if (ts.W < 2 || ts.H < 2 || ss.W < ts.W || ss.H < ts.H) return null;

        var (sSum, sSq) = Integral(ss);
        var tStats = Stats(ts);

        double best = -2;
        int bestX = 0, bestY = 0;
        int maxX = ss.W - ts.W, maxY = ss.H - ts.H;
        for (int y = 0; y <= maxY; y++)
        {
            for (int x = 0; x <= maxX; x++)
            {
                double score = ScoreAt(ss, ts, sSum, sSq, x, y, tStats);
                if (score > best) { best = score; bestX = x; bestY = y; }
            }
        }
        bestScore = best;
        double coarseCut = keepBelowThreshold ? 0.40 : Math.Max(0.50, threshold - 0.12);
        if (best < coarseCut) return null;

        var (fSum, fSq) = Integral(sg);
        var fullStats = Stats(tg);

        double fullBest = -2;
        int fx = 0, fy = 0;
        int pad = scale * 3;
        int x0 = Math.Max(0, bestX * scale - pad);
        int x1 = Math.Min(sg.W - tg.W, bestX * scale + pad + scale);
        int y0 = Math.Max(0, bestY * scale - pad);
        int y1 = Math.Min(sg.H - tg.H, bestY * scale + pad + scale);
        for (int y = y0; y <= y1; y++)
        {
            for (int x = x0; x <= x1; x++)
            {
                double score = ScoreAt(sg, tg, fSum, fSq, x, y, fullStats);
                if (score > fullBest) { fullBest = score; fx = x; fy = y; }
            }
        }
        if (fullBest > bestScore) bestScore = fullBest;
        if (fullBest < -1) return null;
        if (!keepBelowThreshold && fullBest < threshold) return null;
        return new MatchResult(fullBest, new Point(fx + tg.W / 2, fy + tg.H / 2));
    }

    /// <summary>方差充足用 NCC（对亮度变化稳），纯色模板用归一化 MSE（对纯色块稳）。</summary>
    private static double ScoreAt(GrayImage img, GrayImage tpl, long[] sum, long[] sq,
        int x, int y, TemplateStats t)
    {
        if (!WindowStats(sum, sq, img.W, x, y, tpl.W, tpl.H,
                out double mean, out double variance, out double windowSq)) return -2;

        double cross = Cross(img, tpl, x, y);
        if (t.Var >= 1e-6 && variance >= 1e-6)
            return (cross - t.Count * mean * t.Mean) / Math.Sqrt(variance * t.Var);

        double mse = Math.Max(0, (windowSq - 2 * cross + t.Sq) / t.Count);
        return 1 - Math.Sqrt(mse) / 255.0;
    }

    /// <summary>整张灰度图的积分图 / 平方积分图，数组步长 = W+1。</summary>
    private static (long[] Sum, long[] Sq) Integral(GrayImage img)
    {
        int stride = img.W + 1;
        var sum = new long[stride * (img.H + 1)];
        var sq = new long[stride * (img.H + 1)];
        for (int y = 0; y < img.H; y++)
        {
            long rowSum = 0, rowSq = 0;
            int src = y * img.W;
            int dst = (y + 1) * stride;
            int prev = y * stride;
            for (int x = 0; x < img.W; x++)
            {
                byte v = img.Data[src + x];
                rowSum += v;
                rowSq += (long)v * v;
                sum[dst + x + 1] = sum[prev + x + 1] + rowSum;
                sq[dst + x + 1] = sq[prev + x + 1] + rowSq;
            }
        }
        return (sum, sq);
    }

    private static TemplateStats Stats(GrayImage t)
    {
        long sum = 0, sq = 0;
        foreach (byte v in t.Data) { sum += v; sq += (long)v * v; }
        double n = t.Data.Length;
        double mean = sum / n;
        return new TemplateStats(mean, sq - n * mean * mean, n, sq);
    }

    private static bool WindowStats(long[] sum, long[] sq, int w, int x, int y, int tw, int th,
        out double mean, out double variance, out double windowSq)
    {
        int stride = w + 1;
        long a = sum[y * stride + x];
        long b = sum[y * stride + x + tw];
        long c = sum[(y + th) * stride + x];
        long d = sum[(y + th) * stride + x + tw];
        long total = d - b - c + a;
        long sa = sq[y * stride + x];
        long sb = sq[y * stride + x + tw];
        long sc = sq[(y + th) * stride + x];
        long sd = sq[(y + th) * stride + x + tw];
        windowSq = sd - sb - sc + sa;
        double n = (double)tw * th;
        mean = total / n;
        double raw = windowSq - mean * total;
        variance = raw > 0 ? raw : 0;
        return true;
    }

    private static double Cross(GrayImage screen, GrayImage template, int x, int y)
    {
        double cross = 0;
        for (int j = 0; j < template.H; j++)
        {
            int sRow = (y + j) * screen.W + x;
            int tRow = j * template.W;
            for (int i = 0; i < template.W; i++)
                cross += screen.Data[sRow + i] * template.Data[tRow + i];
        }
        return cross;
    }
}
