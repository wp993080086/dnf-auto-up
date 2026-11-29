using System.Drawing.Imaging;

namespace DnfAutoUp;

/// <summary>
/// 自动化循环：点增幅按钮 → 点二次确认 → 等结果 → 读等级 → 未达目标继续。
/// 结果等级 ≤ 设定阈值时执行重置到 +12 的子流程，然后回到增幅循环。
/// 所有回调都在工作线程触发，宿主负责切回 UI 线程。
/// </summary>
internal sealed class AutomationEngine
{
    private const int UnknownLimit = 3;

    private readonly Dictionary<string, Bitmap> _templates = new(StringComparer.OrdinalIgnoreCase);
    private CancellationTokenSource? _cts;
    private Task? _task;

    /// <summary>运行步骤（"正在点击增幅…"等）。</summary>
    public event Action<string>? State;
    /// <summary>第 N 轮、结果文字、当前等级。</summary>
    public event Action<int, string, int>? Progress;
    /// <summary>结束通知：是否达到目标、说明文字。</summary>
    public event Action<bool, string>? Finished;

    public bool Running => _task != null && !_task.IsCompleted;

    public void Start(AppConfig config)
    {
        if (Running) return;
        var missing = TemplateKeys.Required.Where(k => !TemplateKeys.Exists(k)).ToList();
        if (missing.Count > 0)
        {
            Finished?.Invoke(false,
                "请先采集必需模板：" + string.Join("、", missing.Select(TemplateKeys.NameOf)));
            return;
        }

        LoadTemplates();
        _cts = new CancellationTokenSource();
        var token = _cts.Token;
        var cfg = config.Clone();
        _task = Task.Run(() => RunAsync(cfg, token));
    }

    public void Stop()
    {
        try { _cts?.Cancel(); }
        catch (Exception ex) { Logger.Error("StopEngine", ex); }
    }

    private void LoadTemplates()
    {
        foreach (var key in TemplateKeys.All.Select(t => t.Key))
        {
            string path = TemplateKeys.PathOf(key);
            if (!File.Exists(path)) continue;
            try
            {
                using var img = Image.FromFile(path);
                // 统一转成 32bppArgb：灰度化时 LockBits 要求固定像素格式，PNG 可能是 24bpp
                var normalized = new Bitmap(img.Width, img.Height, PixelFormat.Format32bppArgb);
                using (var g = Graphics.FromImage(normalized))
                    g.DrawImage(img, 0, 0, img.Width, img.Height);
                _templates[key] = normalized;
            }
            catch (Exception ex) { Logger.Error("LoadTemplate_" + key, ex); }
        }
    }

    private async Task RunAsync(AppConfig cfg, CancellationToken token)
    {
        int level = Math.Clamp(cfg.StartLevel, 0, Limits.LevelMax);
        int unknownStreak = 0;
        try
        {
            State?.Invoke("开始运行，正在读取当前等级…");

            // 先读一次屏幕等级作为起点，避免「起始等级」填错导致首轮误判
            if (CanOcr(cfg)) level = await ReadLevelAsync(cfg, level);
            State?.Invoke($"当前 +{level}，开始点击增幅…");

            for (int attempt = 1; attempt <= cfg.MaxAttempts; attempt++)
            {
                token.ThrowIfCancellationRequested();
                Progress?.Invoke(attempt, "点击增幅中", level);

                using (var screen = ScreenCapture.Capture())
                {
                    var v = ScreenCapture.Bounds;
                    State?.Invoke("正在点击增幅…");
                    if (!await ClickTemplateAsync(screen, TemplateKeys.Amplify, false, cfg, v, token))
                    {
                        double score = TemplateMatcher.LastBestScore;
                        string diag = score >= 0 ? $"（最佳匹配 {score:P0}，阈值 {cfg.MatchThreshold:P0}）" : "";
                        await SkipAsync(cfg.LoopDelayMs, "未找到增幅按钮" + diag, token);
                        continue;
                    }
                }

                // 点增幅后会弹二次确认，等它出现再点
                State?.Invoke("等待二次确认…");
                var (confirmOk, confirmScore) = await ClickWhenAppearsAsync(
                    TemplateKeys.AmplifyConfirm, cfg.ConfirmTimeoutMs, cfg, token);
                if (!confirmOk)
                {
                    string diag = confirmScore >= 0
                        ? $"（最佳匹配 {confirmScore:P0}，阈值 {cfg.MatchThreshold:P0}）"
                        : "";
                    await SkipAsync(cfg.LoopDelayMs, "未找到增幅确认按钮" + diag, token);
                    continue;
                }

                State?.Invoke("等待增幅结果，最多等待10秒…");
                var (result, nextLevel, resolved) = await WaitResultAsync(cfg, level, token);
                level = nextLevel;
                unknownStreak = resolved ? 0 : unknownStreak + 1;

                Progress?.Invoke(attempt, result, level);
                State?.Invoke($"第 {attempt} 轮 · {result} · 当前 +{level}");
                Logger.Info($"第 {attempt} 轮：{result}，当前等级 +{level}");

                if (resolved && level >= cfg.TargetLevel)
                {
                    Finished?.Invoke(true, $"已达到 +{level}，目标 +{cfg.TargetLevel}，共 {attempt} 轮");
                    return;
                }

                if (unknownStreak >= UnknownLimit)
                {
                    Finished?.Invoke(false,
                        $"连续 {UnknownLimit} 轮未识别到增幅结果，已停止；请检查等级区域是否采集正确、OCR 读级是否可用");
                    return;
                }

                // 掉到阈值以下：重置装备到 +12，再继续
                if (cfg.ResetAtLevel > 0 && resolved && level <= cfg.ResetAtLevel)
                {
                    var (ok, err) = await RunResetAsync(cfg, token);
                    if (!ok)
                    {
                        Finished?.Invoke(false, "重置到 +12 失败，已停止；" + err);
                        return;
                    }
                    level = cfg.ResetTargetLevel;
                    Progress?.Invoke(attempt, $"重置至 +{level}", level);
                    State?.Invoke($"已重置至 +{level}，继续增幅…");
                }

                await Task.Delay(cfg.LoopDelayMs, token);
            }

            Finished?.Invoke(false, $"已尝试 {cfg.MaxAttempts} 轮仍未达到 +{cfg.TargetLevel}，请检查模板或阈值");
        }
        catch (OperationCanceledException)
        {
            Finished?.Invoke(false, "已手动停止");
        }
        catch (Exception ex)
        {
            Logger.Error("Automation", ex);
            Finished?.Invoke(false, "运行出错：" + ex.Message);
        }
        finally
        {
            foreach (var bmp in _templates.Values) bmp.Dispose();
            _templates.Clear();
        }
    }

    /// <summary>点完增幅后轮询结果：OCR 读级为主，右上角成功公告兜底。</summary>
    private async Task<(string Result, int Level, bool Resolved)> WaitResultAsync(
        AppConfig cfg, int level, CancellationToken token)
    {
        bool canOcr = CanOcr(cfg);
        bool hasSuccess = _templates.ContainsKey(TemplateKeys.Success);
        bool successSeen = false;

        var deadline = DateTime.UtcNow.AddMilliseconds(cfg.ResultTimeoutMs);
        while (DateTime.UtcNow < deadline)
        {
            token.ThrowIfCancellationRequested();
            await Task.Delay(200, token);

            using var screen = ScreenCapture.Capture();
            var v = ScreenCapture.Bounds;

            int? read = null;
            if (canOcr)
            {
                using var crop = CropVirtual(screen, v, cfg.GetLevelRect());
                if (crop != null) read = await LevelReader.ReadAsync(crop);
            }

            // 以屏幕实际读数为准：变大是成功，变小是失败（含掉级幅度）
            if (read.HasValue && read.Value != level)
                return (read.Value > level ? "成功" : "失败", read.Value, true);

            // 右上角增幅成功公告：记录出现，OCR 读不到时用它兜底（成功 +1）
            if (hasSuccess && Find(screen, TemplateKeys.Success, cfg) != null)
            {
                if (!canOcr) return ("成功", Estimate("成功", level, cfg), true);
                successSeen = true;
            }
        }

        // OCR 开着但一直没读到变化：成功公告出现过就按成功估算
        if (successSeen) return ("成功（估算）", Estimate("成功", level, cfg), true);
        return ("结果未识别", level, false);
    }

    private bool CanOcr(AppConfig cfg) => cfg.UseOcr && cfg.LevelW >= 8 && LevelReader.Available;

    private static int Estimate(string result, int level, AppConfig cfg) =>
        result == "成功"
            ? Math.Min(Limits.LevelMax, level + 1)
            : Math.Max(0, level - cfg.FailDropEstimate);

    private async Task<int> ReadLevelAsync(AppConfig cfg, int fallback)
    {
        try
        {
            using var screen = ScreenCapture.Capture();
            using var crop = CropVirtual(screen, ScreenCapture.Bounds, cfg.GetLevelRect());
            if (crop == null) return fallback;
            return await LevelReader.ReadAsync(crop) ?? fallback;
        }
        catch (Exception ex) { Logger.Error("ReadInitialLevel", ex); return fallback; }
    }

    /// <summary>
    /// 重置流程：ESC 关窗 → 数字键用券 → 点装备 → 三次确定 → 数字键开增幅 →
    /// 点「选择装备」→ 点装备。任一步失败返回 false。
    /// </summary>
    private async Task<(bool Ok, string Error)> RunResetAsync(AppConfig cfg, CancellationToken token)
    {
        var missing = TemplateKeys.ResetRequired.Where(k => !_templates.ContainsKey(k)).ToList();
        if (missing.Count > 0)
        {
            string err = "缺少模板：" + string.Join("、", missing.Select(TemplateKeys.NameOf));
            Logger.Error("ResetMissing", new Exception(err));
            return (false, err);
        }
        if (!_templates.ContainsKey(TemplateKeys.AmplifyConfirm))
            return (false, "缺少「增幅确认」模板");
        if (!_templates.ContainsKey(TemplateKeys.ResetConfirm))
            return (false, "缺少「增幅券完成确认」模板（增幅券用完后第三个「确认」弹窗）");

        int step = cfg.ResetStepDelayMs;
        var v = ScreenCapture.Bounds;

        State?.Invoke("重置：按 ESC 关闭窗口");
        if (!NativeInput.Key(NativeMethods.VK_ESCAPE)) Logger.Info("ESC 注入失败");
        await Task.Delay(step, token);

        State?.Invoke($"重置：按数字 {cfg.CouponKey} 使用 +12 券");
        if (!NativeInput.Digit(cfg.CouponKey[0])) Logger.Info("券按键注入失败");
        await Task.Delay(step, token);

        State?.Invoke("重置：单击装备");
        using (var screen = ScreenCapture.Capture())
        {
            if (!await ClickTemplateAsync(screen, TemplateKeys.Equip, false, cfg, v, token))
                return (false, "找不到「装备图标」，请检查该模板是否已采集且当前屏幕可见");
        }
        await Task.Delay(step, token);

        // 用券后的三次确认：前两次是「确定」弹窗，第三次是「确认」弹窗（按钮样式不同）
        for (int i = 1; i <= 3; i++)
        {
            bool third = i == 3;
            string key = third ? TemplateKeys.ResetConfirm : TemplateKeys.AmplifyConfirm;
            string label = third ? "增幅券完成确认" : "第 " + i + " 次确定";
            State?.Invoke($"重置：点{label}…");
            var (ok, score) = await ClickConfirmWithDiagAsync(
                key, cfg.ResetTimeoutMs, cfg, token, i, cfg.ResetMatchThreshold, waitSwitch: true);
            if (!ok)
            {
                string diag = score >= 0
                    ? $"「{label}」找不到（最佳匹配 {score:P0}，重置阈值 {cfg.ResetMatchThreshold:P0}）"
                    : $"「{label}」找不到（未采到对应模板）";
                Logger.Info("ResetFail: " + diag);
                return (false, diag + (third ? "；请检查「增幅券完成确认」模板是否采集正确" : ""));
            }
            await Task.Delay(step, token);
        }

        State?.Invoke($"重置：按数字 {cfg.AmplifierKey} 使用增幅器");
        if (!NativeInput.Digit(cfg.AmplifierKey[0])) Logger.Info("增幅器按键注入失败");
        await Task.Delay(Math.Max(step, 1200), token); // 增幅窗口打开稍慢

        State?.Invoke("重置：点「选择装备」");
        using (var screen = ScreenCapture.Capture())
        {
            if (!await ClickTemplateAsync(screen, TemplateKeys.SelectEquip, false, cfg, v, token))
                return (false, "找不到「选择装备按钮」，请检查该模板");
        }
        await Task.Delay(step, token);

        State?.Invoke("重置：单击装备（增幅窗口内）");
        using (var screen = ScreenCapture.Capture())
        {
            if (!await ClickTemplateAsync(screen, TemplateKeys.Equip, false, cfg, v, token))
                return (false, "增幅窗口内找不到「装备图标」");
        }

        Logger.Info("重置到 +12 流程完成");
        return (true, "");
    }

    /// <summary>等某个模板出现后点掉（增幅二次确认 / 增幅券完成确认通用）。返回是否成功 + 最佳匹配分数。</summary>
    private async Task<(bool Ok, double Score)> ClickWhenAppearsAsync(string key, int timeoutMs,
        AppConfig cfg, CancellationToken token)
    {
        return await ClickConfirmWithDiagAsync(key, timeoutMs, cfg, token, 0, cfg.MatchThreshold);
    }

    /// <summary>
    /// 带诊断的「等模板出现并点击」。每轮记录全场最佳匹配分数，超时后一并返回，
    /// 让调用方能显示「最佳匹配 xx%」以区分阈值问题与模板/弹窗不匹配。
    /// </summary>
    private async Task<(bool Ok, double Score)> ClickConfirmWithDiagAsync(string key, int timeoutMs,
        AppConfig cfg, CancellationToken token, int stepNo, double threshold, bool waitSwitch = false)
    {
        if (!_templates.ContainsKey(key)) return (false, -1);
        Logger.Info($"等待确定 key={key} step={stepNo} 阈值={threshold:P0} 超时={timeoutMs}ms");
        var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        double bestAll = -1;
        int polls = 0;
        while (DateTime.UtcNow < deadline)
        {
            token.ThrowIfCancellationRequested();
            using var screen = ScreenCapture.Capture();
            var match = Find(screen, key, threshold);
            double score = TemplateMatcher.LastBestScore;
            if (score > bestAll) bestAll = score;

            if (match != null)
            {
                Logger.Info($"点击确定 key={key} step={stepNo} 分数={score:P0} 位置={match.Value.Center}");
                await ClickTemplateAsync(screen, key, false, cfg, ScreenCapture.Bounds, token);
                if (waitSwitch) await WaitDialogSwitchAsync(match.Value.Center, key, cfg, token);
                return (true, bestAll);
            }

            // 两段式校正：模板采于鼠标 hover 的高亮态，运行时按钮不高亮会导致分数波动
            // （同一步实测 86% / 67%）。分数接近时用宽松阈值锁定候选位置，把鼠标移过去
            // 让按钮恢复高亮，再用正常阈值二次确认，避免靠降阈值碰运气。
            const double ProbeThreshold = 0.55;
            if (score >= ProbeThreshold && polls % 4 == 0)
            {
                var probe = Find(screen, key, ProbeThreshold);
                if (probe != null)
                {
                    var v = ScreenCapture.Bounds;
                    int px = v.X + probe.Value.Center.X;
                    int py = v.Y + probe.Value.Center.Y;
                    Logger.Info($"候选位置 key={key} step={stepNo} 分数={score:P0} 移鼠标校正 @ {probe.Value.Center}");
                    NativeInput.MoveTo(px, py, v);
                    await Task.Delay(260, token);
                    using var hoverShot = ScreenCapture.Capture();
                    var hovered = Find(hoverShot, key, threshold);
                    if (hovered != null)
                    {
                        Logger.Info($"hover 校正成功 key={key} step={stepNo} 分数={TemplateMatcher.LastBestScore:P0}");
                        await ClickTemplateAsync(hoverShot, key, false, cfg, v, token);
                        if (waitSwitch) await WaitDialogSwitchAsync(hovered.Value.Center, key, cfg, token);
                        return (true, bestAll);
                    }
                }
            }
            polls++;
            // 每 10 次轮询刷新一次状态，避免看起来像「卡住不动」
            if (polls % 10 == 0)
                State?.Invoke(stepNo > 0
                    ? $"重置：第 {stepNo} 次点确定…（寻找中，最佳 {bestAll:P0}）"
                    : $"等待二次确认…（寻找中，最佳 {bestAll:P0}）");
            await Task.Delay(150, token);
        }
        Logger.Info($"确定按钮超时 key={key} step={stepNo} 最佳={bestAll:P0} 阈值={threshold:P0} 轮询={polls}");
        return (false, bestAll);
    }

    /// <summary>
    /// 点击弹窗按钮后，等旧弹窗消失（画面变化）再进入下一步，避免下一次循环
    /// 在新弹窗尚未出现时误点到同一位置。最多等 cfg.ResetTimeoutMs，超时也放行。
    /// </summary>
    private async Task WaitDialogSwitchAsync(Point center, string key, AppConfig cfg, CancellationToken token)
    {
        var v = ScreenCapture.Bounds;
        int half = 60;
        int x0 = Math.Clamp(center.X - half, 0, v.Width - 1);
        int y0 = Math.Clamp(center.Y - half, 0, v.Height - 1);
        int w = Math.Min(half * 2, v.Width - x0);
        int h = Math.Min(half * 2, v.Height - y0);
        if (w < 8 || h < 8) return;

        using var before = ScreenCapture.Capture();
        var bGray = ImageUtil.Gray(before);
        var baseline = new byte[w * h];
        for (int y = 0; y < h; y++)
            Array.Copy(bGray.Data, (y0 + y) * bGray.W + x0, baseline, y * w, w);

        var deadline = DateTime.UtcNow.AddMilliseconds(Math.Min(cfg.ResetTimeoutMs, 2500));
        int polls = 0;
        while (DateTime.UtcNow < deadline)
        {
            token.ThrowIfCancellationRequested();
            await Task.Delay(120, token);
            using var after = ScreenCapture.Capture();
            var aGray = ImageUtil.Gray(after);
            int changed = 0;
            for (int y = 0; y < h; y++)
            {
                int src = (y0 + y) * aGray.W + x0, dst = y * w;
                for (int x = 0; x < w; x++)
                    if (Math.Abs(aGray.Data[src + x] - baseline[dst + x]) > 30) changed++;
            }
            polls++;
            double ratio = (double)changed / baseline.Length;
            if (ratio > 0.15)
            {
                Logger.Info($"弹窗已切换 key={key} 轮询={polls} 变化={ratio:P0}");
                return;
            }
        }
        Logger.Info($"弹窗切换等待超时 key={key}（画面未明显变化，继续下一步）");
    }

    private async Task SkipAsync(int delay, string message, CancellationToken token)
    {
        State?.Invoke(message);
        await Task.Delay(delay, token);
    }

    private MatchResult? Find(Bitmap screen, string key, AppConfig cfg) =>
        Find(screen, key, cfg.MatchThreshold);

    private MatchResult? Find(Bitmap screen, string key, double threshold)
    {
        if (!_templates.TryGetValue(key, out var tpl)) return null;
        try { return TemplateMatcher.Find(screen, tpl, threshold); }
        catch (Exception ex) { Logger.Error("Match_" + key, ex); return null; }
    }

    private async Task<bool> ClickTemplateAsync(Bitmap screen, string key, bool right,
        AppConfig cfg, Rectangle v, CancellationToken token)
    {
        var match = Find(screen, key, cfg);
        if (match == null) return false;

        int x = v.X + match.Value.Center.X;
        int y = v.Y + match.Value.Center.Y;
        if (!NativeInput.MoveTo(x, y, v)) Logger.Info("光标移动注入失败，请检查权限");
        await Task.Delay(Math.Max(30, cfg.ClickDelayMs / 2), token);
        if (!NativeInput.Click(right)) Logger.Info("鼠标点击注入失败，请检查权限");
        await Task.Delay(Math.Max(30, cfg.ClickDelayMs / 2), token);
        return true;
    }

    /// <summary>从整屏图中按虚拟桌面坐标裁出等级区域。</summary>
    private static Bitmap? CropVirtual(Bitmap full, Rectangle v, Rectangle rect)
    {
        var local = new Rectangle(rect.X - v.X, rect.Y - v.Y, rect.Width, rect.Height);
        if (local.X < 0 || local.Y < 0 || local.Right > full.Width || local.Bottom > full.Height) return null;
        var crop = new Bitmap(local.Width, local.Height, PixelFormat.Format32bppArgb);
        try
        {
            using var g = Graphics.FromImage(crop);
            g.DrawImage(full, new Rectangle(0, 0, local.Width, local.Height), local, GraphicsUnit.Pixel);
            return crop;
        }
        catch
        {
            crop.Dispose();
            return null;
        }
    }
}
