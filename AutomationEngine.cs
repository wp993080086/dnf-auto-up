using System.Drawing.Imaging;

namespace DnfAutoUp;

/// <summary>
/// 观察驱动状态机：每轮截图判断屏幕当前处于哪一环，再执行该环的一个原子动作。
/// 场景链：增幅器使用（按5→选装备）→ 增幅场景（读级分支）→ 增幅券场景（按4→选装备→3弹窗）→ 回到增幅器。
/// 任意时刻介入都能接续；掉级走券属正常流程，不记为失败。
/// 所有回调都在工作线程触发，宿主负责切回 UI 线程。
/// </summary>
internal sealed class AutomationEngine
{
    private readonly Dictionary<string, Bitmap> _templates = new(StringComparer.OrdinalIgnoreCase);
    private CancellationTokenSource? _cts;
    private Task? _task;
    private double _equipBright;
    private double _equipSaturation;

    /// <summary>运行步骤描述。</summary>
    public event Action<string>? State;
    /// <summary>进度：件号、总数、结果、当前等级。</summary>
    public event Action<int, int, string, int>? Progress;
    /// <summary>结束通知：是否全部完成、说明文字。</summary>
    public event Action<bool, string>? Finished;

    public bool Running => _task != null && !_task.IsCompleted;

    private enum Step
    {
        Boot,
        KeyAmplifier,
        SelectEquip,
        PickAmplify,
        KeyCoupon,
        PickCoupon,
        CouponDialog,
        AmplifyScene
    }

    private sealed class RunContext
    {
        public Step Step = Step.Boot;
        public int DialogStep;
        public int LastLevel;
        public int? PendingLevel;
        public int PendingCount;
        public int ProcessedCount;
        public int EquipTotal;
        public Point? CurrentPosition;
        public readonly List<Point> HandledPositions = new();
        public bool AwaitingResult;
        public int LevelBefore;
        public DateTime ResultDeadline;
        public string MissAction = "";
        public int MissStreak;
        public DateTime CooldownUntil;
        public int Round;
        public bool Done;
    }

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
                var normalized = new Bitmap(img.Width, img.Height, PixelFormat.Format32bppArgb);
                using (var g = Graphics.FromImage(normalized))
                    g.DrawImage(img, 0, 0, img.Width, img.Height);
                _templates[key] = normalized;
                if (key == TemplateKeys.Equip)
                {
                    var (b, s) = ImageUtil.RegionStats(normalized,
                        new Rectangle(0, 0, normalized.Width, normalized.Height));
                    _equipBright = b;
                    _equipSaturation = s;
                }
            }
            catch (Exception ex) { Logger.Error("LoadTemplate_" + key, ex); }
        }
    }

    private async Task RunAsync(AppConfig cfg, CancellationToken token)
    {
        var ctx = new RunContext
        {
            LastLevel = Math.Clamp(cfg.StartLevel, 0, Limits.LevelMax),
            EquipTotal = cfg.EquipmentCount
        };
        try
        {
            State?.Invoke("开始运行，正在识别屏幕…");
            Logger.Info($"启动：装备 {ctx.EquipTotal} 件，目标 +{cfg.TargetLevel}，用券阈值 +{cfg.CouponThresholdLevel}");

            while (!ctx.Done)
            {
                token.ThrowIfCancellationRequested();
                ctx.Round++;
                await Tick(cfg, ctx, token);
                if (ctx.Done) break;
                await Task.Delay(cfg.LoopDelayMs, token);
            }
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

    /// <summary>一轮：截图一次 → 检测元素 → 按优先级执行一个原子动作。</summary>
    private async Task Tick(AppConfig cfg, RunContext ctx, CancellationToken token)
    {
        using var screen = ScreenCapture.Capture();
        var v = ScreenCapture.Bounds;

        var resetConfirm = Find(screen, TemplateKeys.ResetConfirm, cfg.ResetMatchThreshold);
        var amplifyConfirm = Find(screen, TemplateKeys.AmplifyConfirm, cfg);
        bool hasAmplify = Find(screen, TemplateKeys.Amplify, cfg) != null;
        bool hasSelectEquip = Find(screen, TemplateKeys.SelectEquip, cfg) != null;
        var equips = FindAllSafe(screen, TemplateKeys.Equip, cfg);
        int? level = await ReadStableLevelAsync(cfg, ctx, screen, v);
        bool cooling = DateTime.UtcNow < ctx.CooldownUntil;

        // 1. 券流程第三个「确认」弹窗（样式不同，最高优先级）
        if (resetConfirm != null)
        {
            if (cooling) return;
            Hit(ctx);
            State?.Invoke("券流程：点最后一个「确认」");
            await ClickMatchAsync(resetConfirm.Value, cfg, v, ctx, token);
            await WaitDialogSwitchAsync(resetConfirm.Value.Center, cfg, token);
            ctx.DialogStep = 0;
            Logger.Info("券流程完成，回到增幅器场景");
            ctx.Step = Step.KeyAmplifier;
            return;
        }

        // 2. 「确定」弹窗：券流程前两次是确定，其余是增幅二次确认
        if (amplifyConfirm != null)
        {
            if (cooling) return;
            Hit(ctx);
            if (ctx.Step == Step.CouponDialog)
            {
                ctx.DialogStep++;
                State?.Invoke($"券流程：点第 {ctx.DialogStep} 次「确定」");
                await ClickMatchAsync(amplifyConfirm.Value, cfg, v, ctx, token);
                await WaitDialogSwitchAsync(amplifyConfirm.Value.Center, cfg, token);
                Logger.Info($"券弹窗 {ctx.DialogStep}/2 已点");
                ctx.Step = Step.CouponDialog;
            }
            else
            {
                State?.Invoke("点增幅二次确认");
                await ClickMatchAsync(amplifyConfirm.Value, cfg, v, ctx, token);
                await WaitDialogSwitchAsync(amplifyConfirm.Value.Center, cfg, token);
                ctx.AwaitingResult = true;
                ctx.ResultDeadline = DateTime.UtcNow.AddMilliseconds(cfg.ResultTimeoutMs);
            }
            return;
        }

        // 3. 增幅界面：读级判断分支
        if (hasAmplify)
        {
            if (cooling) return;
            if (level == null)
            {
                Miss(ctx, "OCR 读级", cfg, ctx.LastLevel);
                return;
            }

            if (ctx.AwaitingResult)
            {
                if (level.Value != ctx.LevelBefore)
                {
                    ctx.AwaitingResult = false;
                    Hit(ctx);
                    string result = level.Value > ctx.LevelBefore ? "成功" : "失败";
                    Progress?.Invoke(ctx.ProcessedCount + 1, ctx.EquipTotal, result, level.Value);
                    State?.Invoke($"增幅{result}，当前 +{level.Value}");
                    Logger.Info($"增幅结果：{result}，+{ctx.LevelBefore} → +{level.Value}");
                }
                else if (DateTime.UtcNow >= ctx.ResultDeadline)
                {
                    ctx.AwaitingResult = false;
                    Miss(ctx, "等待增幅结果", cfg, level.Value);
                }
                return;
            }

            ctx.Step = Step.AmplifyScene;
            if (level.Value >= cfg.TargetLevel)
            {
                await FinishEquip(cfg, ctx, true, level.Value, token);
                return;
            }

            if (level.Value < cfg.CouponThresholdLevel)
            {
                State?.Invoke($"当前 +{level.Value} 低于 +{cfg.CouponThresholdLevel}，ESC 后用券");
                NativeInput.Key(NativeMethods.VK_ESCAPE);
                await Task.Delay(cfg.ResetStepDelayMs, token);
                ctx.Step = Step.KeyCoupon;
                ctx.AwaitingResult = false;
                return;
            }

            // 达到用券阈值但未达标：点增幅
            var amplify = Find(screen, TemplateKeys.Amplify, cfg);
            if (amplify == null) { Miss(ctx, "增幅按钮", cfg, level.Value); return; }
            Hit(ctx);
            ctx.LevelBefore = level.Value;
            ctx.AwaitingResult = true;
            ctx.ResultDeadline = DateTime.UtcNow.AddMilliseconds(cfg.ResultTimeoutMs);
            State?.Invoke($"当前 +{level.Value}，点增幅");
            await ClickMatchAsync(amplify.Value, cfg, v, ctx, token);
            return;
        }

        // 4. 按 5 后出现的「选择装备」按钮
        if (hasSelectEquip)
        {
            if (cooling) return;
            var match = Find(screen, TemplateKeys.SelectEquip, cfg);
            if (match == null) { Miss(ctx, "选择装备按钮", cfg, ctx.LastLevel); return; }
            Hit(ctx);
            State?.Invoke("点「选择装备」");
            await ClickMatchAsync(match.Value, cfg, v, ctx, token);
            await WaitDialogSwitchAsync(match.Value.Center, cfg, token);
            ctx.Step = Step.PickAmplify;
            return;
        }

        // 5. 装备栏选件
        if (equips.Count > 0)
        {
            if (ctx.Step != Step.PickAmplify && ctx.Step != Step.PickCoupon)
            {
                if (ctx.Step == Step.Boot) ctx.Step = Step.PickAmplify;
                else return;
            }
            if (cooling) return;
            bool coupon = ctx.Step == Step.PickCoupon;
            var chosen = ChooseEquip(screen, equips, ctx, coupon);
            if (chosen == null)
            {
                if (coupon)
                {
                    Logger.Info("券场景无可用装备，判定本件失败并换件");
                    await FinishEquip(cfg, ctx, false, ctx.LastLevel, token);
                }
                else Miss(ctx, "选择装备（无候选）", cfg, ctx.LastLevel);
                return;
            }
            Hit(ctx);
            State?.Invoke(coupon ? "券场景：选一件装备" : "选一件装备");
            await ClickMatchAsync(chosen.Value, cfg, v, ctx, token);
            await Task.Delay(cfg.ResetStepDelayMs, token);
            ctx.CurrentPosition = chosen.Value.Center;
            ctx.Step = coupon ? Step.CouponDialog : Step.AmplifyScene;
            return;
        }

        // 6. 空白界面：按当前意图主动按键
        if (cooling) return;
        switch (ctx.Step)
        {
            case Step.KeyCoupon:
                Hit(ctx);
                State?.Invoke($"按数字 {cfg.CouponKey} 使用 +12 券");
                NativeInput.Digit(cfg.CouponKey[0]);
                await Task.Delay(Math.Max(cfg.ResetStepDelayMs, 800), token);
                ctx.Step = Step.PickCoupon;
                return;

            case Step.KeyAmplifier:
            case Step.Boot:
                Hit(ctx);
                State?.Invoke($"按数字 {cfg.AmplifierKey} 使用增幅器");
                NativeInput.Digit(cfg.AmplifierKey[0]);
                await Task.Delay(Math.Max(cfg.ResetStepDelayMs, 1200), token);
                ctx.Step = Step.SelectEquip;
                return;

            default:
                Miss(ctx, "等待界面切换", cfg, ctx.LastLevel);
                return;
        }
    }

    /// <summary>选装备：优先当前件的位置，否则跳过已处理件取最左；券场景额外跳过灰图标。</summary>
    private MatchResult? ChooseEquip(Bitmap screen, List<MatchResult> equips, RunContext ctx, bool coupon)
    {
        int suppress = Math.Max(4, (int)(_templates[TemplateKeys.Equip].Width * 0.8));
        var candidates = equips
            .Where(m => !ctx.HandledPositions.Any(p =>
                Math.Abs(p.X - m.Center.X) < suppress && Math.Abs(p.Y - m.Center.Y) < suppress))
            .ToList();

        if (ctx.CurrentPosition.HasValue)
        {
            var same = candidates.FirstOrDefault(m =>
                Math.Abs(m.Center.X - ctx.CurrentPosition.Value.X) < suppress &&
                Math.Abs(m.Center.Y - ctx.CurrentPosition.Value.Y) < suppress &&
                !IsGray(screen, m.Center));
            if (same.Score > 0) return same;
        }

        foreach (var c in candidates)
        {
            if (coupon && IsGray(screen, c.Center)) continue;
            return c;
        }
        return null;
    }

    private bool IsGray(Bitmap screen, Point center)
    {
        if (!_templates.TryGetValue(TemplateKeys.Equip, out var tpl)) return false;
        var rect = new Rectangle(center.X - tpl.Width / 2, center.Y - tpl.Height / 2,
            tpl.Width, tpl.Height);
        var (b, s) = ImageUtil.RegionStats(screen, rect);
        bool dark = _equipBright > 0 && b < _equipBright * Limits.GrayBrightRatio;
        bool faded = _equipSaturation > Limits.GrayMinSaturation &&
                     s < _equipSaturation * Limits.GraySaturationRatio;
        return dark || faded;
    }

    private async Task FinishEquip(AppConfig cfg, RunContext ctx, bool success,
        int level, CancellationToken token)
    {
        if (ctx.CurrentPosition.HasValue) ctx.HandledPositions.Add(ctx.CurrentPosition.Value);
        ctx.ProcessedCount++;
        Progress?.Invoke(ctx.ProcessedCount, ctx.EquipTotal, success ? "完成" : "失败(换件)", level);
        State?.Invoke($"第 {ctx.ProcessedCount}/{ctx.EquipTotal} 件" +
            (success ? "达标" : "无可用券") + "，换下一件");
        Logger.Info($"第 {ctx.ProcessedCount}/{ctx.EquipTotal} 件{(success ? "达标" : "券不可用")}，位置已记录");

        ctx.CurrentPosition = null;
        ctx.AwaitingResult = false;
        ctx.DialogStep = 0;

        if (ctx.ProcessedCount >= ctx.EquipTotal)
        {
            ctx.Done = true;
            string msg = $"全部 {ctx.EquipTotal} 件处理完成";
            Finished?.Invoke(true, msg);
            Logger.Info(msg);
            await Task.Delay(1, token);
        }
        else ctx.Step = Step.KeyAmplifier;
    }

    private void Hit(RunContext ctx)
    {
        ctx.MissAction = "";
        ctx.MissStreak = 0;
    }

    private void Miss(RunContext ctx, string action, AppConfig cfg, int level)
    {
        if (ctx.MissAction == action) ctx.MissStreak++;
        else { ctx.MissAction = action; ctx.MissStreak = 1; }
        Logger.Info($"未命中：{action}（连续 {ctx.MissStreak}/{cfg.MaxMissStreak}，当前 +{level}，最佳匹配 {TemplateMatcher.LastBestScore:P0}）");
        State?.Invoke($"未命中：{action}（{ctx.MissStreak}/{cfg.MaxMissStreak}）");
        if (ctx.MissStreak >= cfg.MaxMissStreak)
        {
            ctx.Done = true;
            string msg = $"连续 {cfg.MaxMissStreak} 次「{action}」未命中，已停止。" +
                $"当前 +{level}，已完成 {ctx.ProcessedCount}/{ctx.EquipTotal} 件；请检查模板/OCR。";
            Logger.Error("Stalled", new Exception(msg));
            Finished?.Invoke(false, msg);
        }
    }

    private bool CanOcr(AppConfig cfg) => cfg.UseOcr && cfg.LevelW >= 8 && LevelReader.Available;

    private async Task<int?> ReadStableLevelAsync(AppConfig cfg, RunContext ctx, Bitmap screen, Rectangle v)
    {
        if (!CanOcr(cfg)) return null;
        using var crop = CropVirtual(screen, v, cfg.GetLevelRect());
        if (crop == null) return null;
        int? read = await LevelReader.ReadAsync(crop);
        if (read == null) return null;
        if (ctx.PendingLevel == read.Value)
        {
            ctx.PendingCount++;
            if (ctx.PendingCount >= 2)
            {
                ctx.LastLevel = read.Value;
                ctx.PendingLevel = null;
                ctx.PendingCount = 0;
            }
        }
        else
        {
            ctx.PendingLevel = read.Value;
            ctx.PendingCount = 1;
        }
        return ctx.LastLevel;
    }

    private MatchResult? Find(Bitmap screen, string key, AppConfig cfg) =>
        Find(screen, key, cfg.MatchThreshold);

    private MatchResult? Find(Bitmap screen, string key, double threshold)
    {
        if (!_templates.TryGetValue(key, out var tpl)) return null;
        try { return TemplateMatcher.Find(screen, tpl, threshold); }
        catch (Exception ex) { Logger.Error("Match_" + key, ex); return null; }
    }

    private List<MatchResult> FindAllSafe(Bitmap screen, string key, AppConfig cfg)
    {
        if (!_templates.TryGetValue(key, out var tpl)) return new List<MatchResult>();
        try { return TemplateMatcher.FindAll(screen, tpl, cfg.MatchThreshold); }
        catch (Exception ex) { Logger.Error("FindAll_" + key, ex); return new List<MatchResult>(); }
    }

    private async Task ClickMatchAsync(MatchResult match, AppConfig cfg, Rectangle v,
        RunContext ctx, CancellationToken token)
    {
        int x = v.X + match.Center.X;
        int y = v.Y + match.Center.Y;
        if (!NativeInput.MoveTo(x, y, v)) Logger.Info("光标移动注入失败，请检查权限");
        await Task.Delay(Math.Max(30, cfg.ClickDelayMs / 2), token);
        if (!NativeInput.Click(false)) Logger.Info("鼠标点击注入失败，请检查权限");
        await Task.Delay(Math.Max(30, cfg.ClickDelayMs / 2), token);
        ctx.CooldownUntil = DateTime.UtcNow.AddMilliseconds(Math.Max(cfg.ClickDelayMs, 150));
    }

    private async Task WaitDialogSwitchAsync(Point center, AppConfig cfg, CancellationToken token)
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
            if ((double)changed / baseline.Length > 0.15)
            {
                Logger.Info($"弹窗已切换，轮询={polls}");
                return;
            }
        }
        Logger.Info("弹窗切换等待超时，继续下一步");
    }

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
