using System.Drawing.Imaging;
using System.Text.RegularExpressions;

namespace DnfAutoUp;

/// <summary>
/// 观察驱动状态机：每轮截图判断屏幕当前处于哪一环，再执行该环的一个原子动作。
/// 场景链：增幅器使用（按5→选装备）→ 增幅场景（读级分支）→ 增幅券场景（按4→选装备→两张叠着的确定）→ 回到增幅器。
/// 启动后第一步固定按增幅器。掉级走券属正常流程，不记为失败。
/// 所有回调都在工作线程触发，宿主负责切回 UI 线程。
/// </summary>
internal sealed class AutomationEngine
{
    // 点确定后先纯等待这么久（增幅动画期）。动画里数字还没刷新，这期间的 OCR 不拿来判定。
    private const int ResultGraceMs = 4000;

    // 失败文字只闪现约 2 秒。等级和公告都还没更新时，每 500ms 看一次，最多 6 次。
    // 成功不会干等这 6 次：4 秒后等级变了，或公告已是本次成功，立刻结束。
    private const int MaxFailChecks = 6;
    private const int FailCheckIntervalMs = 500;

    // 看门狗：太久没有任何有效推进（点击/按键/状态切换）说明卡在某个静默分支，
    // 按一次 ESC 回到增幅器重来；连续多次仍无进展才真正停止。
    private const int WatchdogMs = 40000;
    private const int MaxRecoveries = 3;

    // 券场景里不可选择的装备图标会变黑，NCC 分数下降；放宽匹配后再靠亮度/彩度过滤。
    // 0.80：日志里点对的图标是 98% 以上，66%～67% 的是误匹配，不能拿去点。
    private const double CouponEquipThreshold = 0.80;

    // 采集位置附近才认这颗按钮。增幅确定、第一颗券确定用 120；叠上来的第二颗在旁边，放宽到 240。
    // 靠近采集位置时 80% 就够，用来接住第二颗确定那种 84%～85% 的匹配。
    private const int SpotRadius = 120;
    private const int StackRadius = 240;
    private const double SpotMinScore = 0.80;

    // 券确定采集在对话框上。0.70 会把屏幕顶部的相似图案当成按钮（日志里 85% @1788,98）。
    private const double CouponConfirmMinScore = 0.87;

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
        public bool ConfirmClicked;
        public DateTime ConfirmWaitUntil;
        public int LevelBefore;
        public DateTime ResultDeadline;
        public bool CouponEscSent;
        public bool NeedDialogGap;
        public DateTime DialogGapSince;
        public Point? LastCouponConfirm;
        public bool CouponGapLogged;
        public DateTime? CouponWaitSince;
        public Point? LastAmplifyCenter;
        public string MissAction = "";
        public int MissStreak;
        public DateTime CooldownUntil;
        public int Round;
        public int PickWait;
        public DateTime? LevelWaitSince;
        public DateTime? LastNoticeRead;
        public DateTime? AmplificationStartedAt; // 点「确定」的时刻：等 ResultGraceMs 后才采集等级
        public bool ResultOcrFresh;              // 已丢掉动画期的等级读数，之后的连续两次才算数
        public int FailChecksDone;               // 本轮已检测「增幅失败」文字的次数
        public DateTime LastFailCheckAt;         // 上次检测失败文字的时刻
        public DateTime LastProgressAt;          // 上次有效推进（点击/按键/状态切换）时刻，看门狗用
        public int Recoveries;                   // 看门狗已执行的自恢复次数
        public Step LastLoggedStep = Step.Boot;
        public bool Done;
    }

    public void Start(AppConfig config)
    {
        if (Running) return;
        var missing = TemplateKeys.Required.Where(k => !TemplateKeys.Exists(k)).ToList();
        if (missing.Count > 0)
        {
            Finished?.Invoke(false,
                "请先采集：" + string.Join("、", missing.Select(TemplateKeys.NameOf)));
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

    /// <summary>正式运行用真实时间；测试打开 TestHooks 后改为虚拟时钟，避免空等。</summary>
    private static DateTime Now => TestHooks.Enabled ? TestHooks.UtcNow : DateTime.UtcNow;

    private static Task Wait(int ms, CancellationToken token) =>
        TestHooks.Enabled ? TestHooks.DelayAsync(ms, token) : Task.Delay(Math.Max(0, ms), token);

    private async Task RunAsync(AppConfig cfg, CancellationToken token)
    {
        var ctx = new RunContext
        {
            LastLevel = 0,
            EquipTotal = cfg.EquipmentCount,
            LastProgressAt = Now
        };
        try
        {
            State?.Invoke("开始运行，正在识别屏幕…");
            GameWindow.LockForRun();
            Logger.Info($"启动：装备 {ctx.EquipTotal} 件，目标 +{cfg.TargetLevel}，等级区域" +
                (cfg.HasLevelAnchor ? "已锚定到增幅按钮" : "未锚定（绝对坐标）"));

            while (!ctx.Done)
            {
                token.ThrowIfCancellationRequested();
                ctx.Round++;
                await Tick(cfg, ctx, token);
                if (ctx.Done) break;
                await Wait(cfg.LoopDelayMs, token);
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
            GameWindow.Unlock();
            foreach (var bmp in _templates.Values) bmp.Dispose();
            _templates.Clear();
        }
    }

    /// <summary>一轮：看门狗 → 截图一次 → 检测元素 → 按优先级执行一个原子动作。</summary>
    private async Task Tick(AppConfig cfg, RunContext ctx, CancellationToken token)
    {
        // 让运行日志/诊断日志每行都带上当前步骤和轮次
        RunLogger.SetContext(ctx.Step.ToString(), ctx.Round);

        // 看门狗：太久没有任何成功推进，说明卡在某个静默分支或两个动作互相打架。
        // 按一次 ESC 关掉可能残留的弹窗，回到增幅器重新识别；连续多次仍无进展才停止。
        if ((Now - ctx.LastProgressAt).TotalMilliseconds >= WatchdogMs)
        {
            ctx.Recoveries++;
            Logger.Info($"看门狗：{WatchdogMs / 1000}s 无有效推进，第 {ctx.Recoveries}/{MaxRecoveries} 次自恢复（步骤 {ctx.Step}）");
            if (ctx.Recoveries >= MaxRecoveries)
            {
                ctx.Done = true;
                string msg = $"已自恢复 {MaxRecoveries} 次仍无进展，已停止。当前步骤 {ctx.Step}，已完成 {ctx.ProcessedCount}/{ctx.EquipTotal} 件；请检查游戏界面与采集的模板。";
                Logger.Error("WatchdogStop", new Exception(msg));
                Finished?.Invoke(false, msg);
                return;
            }
            State?.Invoke($"卡住，正在自恢复（{ctx.Recoveries}/{MaxRecoveries}）…");
            await PressEscapeAsync(300, token);
            await Wait(cfg.ResetStepDelayMs, token);
            // 清空本轮临时状态，从增幅器主界面重新走流程
            ctx.Step = Step.KeyAmplifier;
            ctx.AwaitingResult = false;
            ctx.ConfirmClicked = false;
            ctx.DialogStep = 0;
            ctx.NeedDialogGap = false;
            ctx.CouponWaitSince = null;
            ctx.CouponEscSent = false;
            ctx.MissStreak = 0;
            ctx.MissAction = "";
            ctx.PickWait = 0;
            ctx.LevelWaitSince = null;
            ctx.CooldownUntil = DateTime.MinValue;
            ctx.FailChecksDone = 0;
            ctx.ResultOcrFresh = false;
            ctx.LastProgressAt = Now;
            return;
        }

        // 启动后的第一步只能是按增幅器。主界面上的装备图标、选择装备按钮
        // 会偶发达到阈值，若先拿去判断，就会跳过按键直接进入选装备。
        if (ctx.Step == Step.Boot)
        {
            Hit(ctx);
            State?.Invoke("使用增幅器");
            Logger.Info("启动第一步：按增幅器");
            NativeInput.Digit(cfg.AmplifierKey[0]);
            await Wait(Math.Max(cfg.ResetStepDelayMs, 1200), token);
            ctx.Step = Step.SelectEquip;
            return;
        }

        using var screen = ScreenCapture.Capture();
        var v = ScreenCapture.Bounds;

        bool pickingEquip = ctx.Step == Step.PickAmplify || ctx.Step == Step.PickCoupon;
        bool couponPick = ctx.Step == Step.PickCoupon;

        var amplifyConfirm = FindNearSpot(screen, TemplateKeys.AmplifyConfirm, cfg, v, SpotRadius, SpotMinScore);
        var amplifyMatch = Find(screen, TemplateKeys.Amplify, cfg);
        bool hasAmplify = amplifyMatch != null;
        bool hasSelectEquip = Find(screen, TemplateKeys.SelectEquip, cfg) != null;
        if (amplifyMatch != null) ctx.LastAmplifyCenter = amplifyMatch.Value.Center;
        // 动画期间增幅按钮会消失。结果判定沿用上一帧按钮位置读等级和公告，避免两条 OCR 一起失效。
        MatchResult? levelAnchor = amplifyMatch;
        if (levelAnchor == null && ctx.AwaitingResult && ctx.LastAmplifyCenter is Point cachedCenter)
            levelAnchor = new MatchResult(1, cachedCenter);
        // 券场景图标变黑会拉低匹配分数，放宽阈值先找到位置，再用 IsGray 判断是否可选
        double equipThreshold = couponPick ? CouponEquipThreshold : cfg.MatchThreshold;
        var equips = FindAllSafe(screen, TemplateKeys.Equip, cfg, equipThreshold);
        int? level = await ReadStableLevelAsync(cfg, ctx, screen, v, levelAnchor);
        bool cooling = Now < ctx.CooldownUntil;

        // 诊断：步骤变化或每 20 轮记录一次当前识别状态，便于定位静默循环
        if (ctx.Step != ctx.LastLoggedStep || ctx.Round % 20 == 0)
        {
            ctx.LastLoggedStep = ctx.Step;
            Logger.Info($"诊断 步骤={ctx.Step} 增幅={hasAmplify} 选择装备={hasSelectEquip} " +
                $"装备图标={equips.Count} 确定弹={amplifyConfirm != null} " +
                $"等级={level?.ToString() ?? "无"} 锚定={cfg.HasLevelAnchor} 轮={ctx.Round}");
        }

        // 选装备阶段必须独占：点完「选择装备」按钮后，下一步就是把鼠标移到装备图标上单击。
        // 这一步期间绝不能让「增幅」按钮/确定弹等模板抢先——「选择装备」与「增幅」按钮采集
        // 位置几乎重合，一旦被抢先就会读级 +0 走券流程，永远漏掉点装备这一步。
        if (pickingEquip)
        {
            if (cooling) return;
            if (equips.Count == 0)
            {
                // 装备图标弹出需要时间，给几轮宽限；券场景下图标全黑时按「无可用券」跳过，避免卡死
                ctx.PickWait++;
                if (ctx.PickWait >= 10)
                {
                    Logger.Info($"选装备阶段未识别到装备图标，最佳匹配 {TemplateMatcher.LastBestScore:P0}");
                    ctx.PickWait = 0;
                    if (couponPick)
                    {
                        Logger.Info("券场景未识别到任何装备图标，判定无可用券，跳过本件");
                        await FinishEquip(cfg, ctx, false, ctx.LastLevel, token);
                    }
                    else Miss(ctx, "识别装备图标", cfg, ctx.LastLevel);
                }
                else State?.Invoke("正在识别装备图标…");
                return;
            }
            ctx.PickWait = 0;
            bool coupon = couponPick;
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
            State?.Invoke("单击装备图标");
            Logger.Info($"单击装备图标，匹配 {chosen.Value.Score:P0}");
            await ClickMatchAsync(chosen.Value, cfg, v, ctx, token);
            // 光标停在装备上会浮现装备信息窗，挡住增幅按钮；移到角落让它消失
            MoveOffTarget(v, chosen.Value.Center);
            ctx.CurrentPosition = chosen.Value.Center;
            if (coupon)
            {
                // 券流程：游戏里回车不等于点确定，改为程序点两次「确定」按钮。
                // 这里只负责选好装备并转入弹窗阶段，等弹窗出现后由 CouponDialog 分支点击。
                await Wait(700, token);
                Hit(ctx);
                ctx.DialogStep = 0;
                ctx.NeedDialogGap = false;
                ctx.CouponWaitSince = null;
                ctx.Step = Step.CouponDialog;
                Logger.Info("券流程：已选装备，等待确定弹窗");
            }
            else
            {
                await Wait(cfg.ResetStepDelayMs, token);
                ctx.Step = Step.AmplifyScene;
            }
            return;
        }

        // 按 5 后的「选择装备」阶段必须独占：只点「选择装备」按钮。
        // 诊断证实此阶段「确定弹」模板会误命中（起始界面本不该有弹窗），
        // 若让弹窗分支抢先，程序会反复去点一个根本不存在的弹窗而静默卡死。
        if (ctx.Step == Step.SelectEquip)
        {
            if (cooling) return;
            if (!hasSelectEquip)
            {
                // 按 5 之后按钮还在弹出，头几轮先等，不要一闪就记失败。
                ctx.PickWait++;
                if (ctx.PickWait < 6)
                {
                    State?.Invoke("等待选择装备按钮…");
                    return;
                }
                ctx.PickWait = 0;
                Miss(ctx, "选择装备按钮", cfg, ctx.LastLevel);
                return;
            }
            var match = Find(screen, TemplateKeys.SelectEquip, cfg);
            if (match == null) { Miss(ctx, "选择装备按钮", cfg, ctx.LastLevel); return; }
            Hit(ctx);
            ctx.PickWait = 0;
            State?.Invoke("点「选择装备」");
            Logger.Info("点「选择装备」，转入单击装备图标");
            await ClickMatchAsync(match.Value, cfg, v, ctx, token);
            await Wait(cfg.ResetStepDelayMs, token);
            ctx.Step = Step.PickAmplify;
            return;
        }

        // 券流程确定弹窗：两次都是「确定」按钮，必须点满 2 次才允许 ESC。
        // 第二个弹窗叠在第一个上面，第一颗确定还在。只点新位置，不重复点原来那颗。
        // 必须用专用模板 coupon_confirm——增幅弹窗的确定模板在券弹窗里会误命中「取消」。
        // 点完立刻移开光标，避免第二次弹窗按钮 hover 高亮导致匹配不到。
        if (ctx.Step == Step.CouponDialog)
        {
            if (cooling) return;
            var found = FindAllSafe(screen, TemplateKeys.CouponConfirm, cfg, cfg.ResetMatchThreshold);
            bool oldStillThere = ctx.LastCouponConfirm is Point prev &&
                found.Any(m => SameConfirm(prev, m.Center));
            bool hasSpot = cfg.TryExpectedCenter(TemplateKeys.CouponConfirm, GameWindow.ClientArea(), out var couponAt);
            var confirms = found
                .Where(m => CouponConfirmAccepted(cfg, ctx, v, m, hasSpot, couponAt))
                .ToList();
            // 已经点过的那颗还在时排除掉。叠上来的新确定在另一处，取消也不在这个列表里。
            var next = ctx.NeedDialogGap
                ? confirms.Where(m => ctx.LastCouponConfirm is not Point prevBtn || !SameConfirm(prevBtn, m.Center)).ToList()
                : confirms;
            if (ctx.NeedDialogGap && next.Count == 0 && oldStillThere)
            {
                double gap = (Now - ctx.DialogGapSince).TotalMilliseconds;
                if (gap >= cfg.ResetTimeoutMs && !ctx.CouponGapLogged)
                {
                    ctx.CouponGapLogged = true;
                    Logger.Info($"上一次券确定还在 @{ctx.LastCouponConfirm?.X},{ctx.LastCouponConfirm?.Y}，新的确定还没出现，先不重复点，也不按 ESC");
                }
                if (gap >= cfg.ResetTimeoutMs * 3)
                {
                    ctx.DialogGapSince = Now;
                    Miss(ctx, "券确定切换", cfg, ctx.LastLevel);
                    return;
                }
                State?.Invoke("等待叠加上来的券确定…");
                return;
            }
            if (next.Count == 0)
            {
                ctx.CouponWaitSince ??= Now;
                if ((Now - ctx.CouponWaitSince.Value).TotalMilliseconds >= cfg.ResetTimeoutMs)
                {
                    ctx.CouponWaitSince = null;
                    Miss(ctx, "券确定按钮", cfg, ctx.LastLevel);
                }
                else State?.Invoke(ctx.DialogStep == 0 ? "等待券确定弹窗…" : "等待下一次券确定…");
                return;
            }
            var confirm = next.OrderByDescending(m => m.Score).First();
            ctx.CouponWaitSince = null;
            Logger.Info($"券弹窗第 {ctx.DialogStep + 1} 次，券确定匹配 {confirm.Score:P0} @{confirm.Center.X},{confirm.Center.Y}");
            await ClickMatchAsync(confirm, cfg, v, ctx, token);
            MoveOffTarget(v, confirm.Center);
            await Wait(cfg.ResetStepDelayMs, token);
            Hit(ctx);
            ctx.LastCouponConfirm = confirm.Center;
            ctx.DialogStep++;
            ctx.NeedDialogGap = ctx.DialogStep < 2;
            ctx.DialogGapSince = Now;
            ctx.CouponGapLogged = false;
            State?.Invoke($"使用增幅券，点第 {ctx.DialogStep} 次「确定」");
            Logger.Info($"券弹窗 {ctx.DialogStep}/2 已点");
            if (ctx.DialogStep >= 2)
            {
                State?.Invoke("券确定已点完，按 ESC 关闭");
                await PressEscapeAsync(500, token);
                await Wait(cfg.ResetStepDelayMs, token);
                ctx.DialogStep = 0;
                ctx.NeedDialogGap = false;
                ctx.LastCouponConfirm = null;
                Logger.Info("券确定已点完，按一次 ESC 关闭完成弹窗，回到增幅器场景");
                ctx.Step = Step.KeyAmplifier;
            }
            return;
        }

        // 增幅确定只在「已经点过增幅、还没点确定」时点一次。
        // 动画计时从这一下开始，不从点增幅按钮开始，也不连点同一个弹窗。
        if (ctx.AwaitingResult && !ctx.ConfirmClicked)
        {
            if (cooling) return;
            if (amplifyConfirm != null)
            {
                await ClickMatchAsync(amplifyConfirm.Value, cfg, v, ctx, token);
                await Wait(cfg.ResetStepDelayMs, token);
                Hit(ctx);
                ctx.ConfirmClicked = true;
                Logger.Info($"增幅确定匹配 {amplifyConfirm.Value.Score:P0} @{v.X + amplifyConfirm.Value.Center.X},{v.Y + amplifyConfirm.Value.Center.Y}");
                ctx.AmplificationStartedAt = Now;
                ctx.FailChecksDone = 0;
                ctx.ResultOcrFresh = false;
                ctx.LastFailCheckAt = DateTime.MinValue;
                ctx.ResultDeadline = Now.AddMilliseconds(cfg.ResultTimeoutMs);
                State?.Invoke("点「确定」继续增幅");
                Logger.Info($"已点增幅确定，从这一刻等待结果（基准 +{ctx.LevelBefore}）");
                return;
            }
            if (ctx.ConfirmWaitUntil != DateTime.MinValue && Now >= ctx.ConfirmWaitUntil)
            {
                ctx.AwaitingResult = false;
                Miss(ctx, "增幅确定", cfg, ctx.LastLevel);
                return;
            }
            State?.Invoke("等待增幅确定弹窗…");
            return;
        }

        // 等待增幅结果：独立于按钮识别。点确定后进入增幅动画，增幅按钮会短暂消失，
        // 若放在 hasAmplify 分支内，动画期间会整段跳过并落到 default 判「等待界面切换」而停止。
        if (ctx.AwaitingResult)
        {
            if (cooling) return;
            if (ctx.AmplificationStartedAt == null) ctx.AmplificationStartedAt = Now;
            double waited = (Now - ctx.AmplificationStartedAt.Value).TotalMilliseconds;

            // 动画期纯等待。这期间的等级读数留在 PendingLevel 里，过了 4 秒先清掉再采信。
                if (waited < ResultGraceMs)
                {
                    State?.Invoke("增幅中，等待动画完成…");
                    return;
                }

                if (!ctx.ResultOcrFresh)
                {
                    ctx.ResultOcrFresh = true;
                    ctx.PendingLevel = null;
                    ctx.PendingCount = 0;
                    level = await ReadStableLevelAsync(cfg, ctx, screen, v, levelAnchor);
                }

                // 等级已经相对基准变了就结束。成功不用再把失败文字的 6 次轮询走完。
                // 这里的 level 必须是 4 秒之后连续两次相同的读数。
                if (level != null)
                {
                    int? shown = AdjustTruncatedLevel(ctx.LevelBefore, level.Value);
                    if (shown is int value && value != ctx.LevelBefore)
                    {
                        Logger.Info($"等级已变化 +{ctx.LevelBefore}→+{value}，不再等待失败文字");
                        await ApplyResultAsync(cfg, ctx, value > ctx.LevelBefore,
                            value, "等级判定", token);
                        return;
                    }
                }

                // 公告先出「成功」也可以结束。失败不在这里收，掉级级数要以等级为准，
                // 公告失败只能估计掉 1 级，用早了会把该去用券的装备误判成还能继续增幅。
                bool? notice = await ReadNoticeVerdictAsync(cfg, ctx, v);
                if (notice == true)
                {
                    Logger.Info("公告栏已是本次成功，不再等待失败文字");
                    await ApplyResultAsync(cfg, ctx, true, ctx.LevelBefore + 1, "公告栏", token);
                    return;
                }

                // 等级和公告都还没有：失败文字只闪大约 2 秒，每 500ms 看一次，最多 6 次。
                if (ctx.FailChecksDone < MaxFailChecks)
                {
                    if (Now - ctx.LastFailCheckAt >= TimeSpan.FromMilliseconds(FailCheckIntervalMs))
                    {
                        ctx.LastFailCheckAt = Now;
                        ctx.FailChecksDone++;
                        var fail = _templates.ContainsKey(TemplateKeys.AmplifyFail)
                            ? Find(screen, TemplateKeys.AmplifyFail, cfg.ResetMatchThreshold)
                            : null;
                        Logger.Info($"失败文字检测 {ctx.FailChecksDone}/{MaxFailChecks}：{(fail != null ? "命中" : "无")}");
                        if (fail != null)
                        {
                            // 失败文字只作提示。等级没变或读不到时不当成失败，避免动画帧误命中后去按券。
                            await Wait(200, token);
                            int? realNow = await ReadLevelOnce(cfg, ctx, v);
                            Logger.Info($"失败文字命中，等级复核：真实OCR={realNow?.ToString() ?? "无"}，基准=+{ctx.LevelBefore}");
                            int? shown = realNow.HasValue
                                ? AdjustTruncatedLevel(ctx.LevelBefore, realNow.Value)
                                : null;
                            if (!shown.HasValue || shown.Value == ctx.LevelBefore)
                            {
                                Logger.Info("失败文字命中但等级未变化，继续等待");
                            }
                            else
                            {
                                ctx.LastLevel = shown.Value;
                                ctx.PendingLevel = shown.Value;
                                ctx.PendingCount = 2;
                                bool success = shown.Value > ctx.LevelBefore;
                                await ApplyResultAsync(cfg, ctx, success, shown.Value, "失败文字", token);
                                return;
                            }
                        }
                    }
                    State?.Invoke($"增幅中，检测失败文字 {ctx.FailChecksDone}/{MaxFailChecks}…");
                    return;
                }

                // 6 次都没命中，公告若已明确是失败，按估计掉级收尾。
                if (notice == false)
                {
                    await ApplyResultAsync(cfg, ctx, false,
                        Math.Max(0, ctx.LevelBefore - cfg.FailDropEstimate),
                        "公告栏兜底", token);
                    return;
                }
                if (Now >= ctx.ResultDeadline)
                {
                    ctx.AwaitingResult = false;
                    ctx.ConfirmClicked = false;
                    ctx.AmplificationStartedAt = null;
                    Miss(ctx, "等待增幅结果", cfg, ctx.LastLevel);
                }
                return;
            }

            // 选中装备后光标被移到角落，增幅按钮不再高亮，正式阈值经常匹配不到。
            // 先取最佳候选，把鼠标移回去，高亮后再按正常阈值确认。
            if (ctx.Step == Step.AmplifyScene && amplifyMatch == null)
            {
                if (cooling) return;
                var hovered = await HoverFindAmplifyAsync(screen, cfg, v, token);
                if (hovered != null)
                {
                    amplifyMatch = hovered;
                    hasAmplify = true;
                    using var fresh = ScreenCapture.Capture();
                    level = await ReadStableLevelAsync(cfg, ctx, fresh, v, hovered);
                }
            }

            // 等待判定期间界面按钮可能消失，不能落到下面的 default 判「等待界面切换」
            if (hasAmplify)
            {
            if (level == null)
            {
                // 按钮刚变成「增幅」时等级文字可能还没稳定，短暂重试。
                // 这里还没点增幅，不能当成强化动画去干等。
                if (ctx.LevelWaitSince == null) ctx.LevelWaitSince = Now;
                double waited = (Now - ctx.LevelWaitSince.Value).TotalMilliseconds;
                if (waited < 4000)
                {
                    State?.Invoke("正在读取等级…");
                    return;
                }
                Miss(ctx, "读取等级", cfg, ctx.LastLevel);
                return;
            }
            ctx.LevelWaitSince = null; // 读到等级，清除宽限计时

            ctx.Step = Step.AmplifyScene;
            if (level.Value >= cfg.TargetLevel)
            {
                await FinishEquip(cfg, ctx, true, level.Value, token);
                return;
            }

            if (level.Value < cfg.CouponThresholdLevel)
            {
                State?.Invoke($"当前 +{level.Value}，等级偏低，改用增幅券");
                if (!ctx.CouponEscSent)
                {
                    ctx.CouponEscSent = true;
                    await PressEscapeAsync(500, token);
                    await Wait(cfg.ResetStepDelayMs, token);
                    Logger.Info("等级偏低，已按一次 ESC");
                }
                else State?.Invoke("等待增幅界面关闭…");
                ctx.Step = Step.KeyCoupon;
                ctx.AwaitingResult = false;
                ctx.ConfirmClicked = false;
                return;
            }

            // 达到用券阈值但未达标：点增幅（复用本轮已匹配结果）
            if (amplifyMatch == null) { Miss(ctx, "增幅按钮", cfg, level.Value); return; }
            Hit(ctx);
            ctx.LevelBefore = level.Value;
            ctx.AwaitingResult = true;
            ctx.ConfirmClicked = false;
            ctx.AmplificationStartedAt = null;
            ctx.ConfirmWaitUntil = Now.AddMilliseconds(cfg.ConfirmTimeoutMs);
            ctx.FailChecksDone = 0;
            ctx.ResultOcrFresh = false;
            ctx.CouponEscSent = false;
            State?.Invoke($"当前 +{level.Value}，点增幅");
            await ClickMatchAsync(amplifyMatch.Value, cfg, v, ctx, token);
            return;
        }

        // 空白界面：按当前意图主动按键。
        // 「选择装备」只在 SelectEquip 阶段点，避免增幅按钮和它长得像时被点回去。
        if (cooling) return;
        switch (ctx.Step)
        {
            case Step.KeyCoupon:
                ctx.CouponEscSent = false;
                Hit(ctx);
                State?.Invoke("使用 +12 增幅券");
                NativeInput.Digit(cfg.CouponKey[0]);
                await Wait(Math.Max(cfg.ResetStepDelayMs, 800), token);
                ctx.Step = Step.PickCoupon;
                return;

            case Step.KeyAmplifier:
            case Step.Boot:
                Hit(ctx);
                State?.Invoke("使用增幅器");
                NativeInput.Digit(cfg.AmplifierKey[0]);
                await Wait(Math.Max(cfg.ResetStepDelayMs, 1200), token);
                ctx.Step = Step.SelectEquip;
                return;

            default:
                Miss(ctx, ctx.Step == Step.AmplifyScene ? "增幅按钮" : "等待界面切换", cfg, ctx.LastLevel);
                return;
        }
    }

    /// <summary>
    /// 增幅按钮未高亮时分数会掉到正式阈值以下。移到最佳候选上，等按钮高亮后再确认。
    /// </summary>
    private async Task<MatchResult?> HoverFindAmplifyAsync(Bitmap screen, AppConfig cfg, Rectangle v,
        CancellationToken token)
    {
        if (!_templates.TryGetValue(TemplateKeys.Amplify, out var tpl)) return null;
        using var scope = MatchScope.Open(screen);
        if (scope.Image == null) return null;
        var rough = scope.Map(TemplateMatcher.FindBest(scope.Image, tpl));
        if (rough == null || rough.Value.Score < 0.55)
        {
            Logger.Info($"增幅按钮未达悬停线，最佳 {TemplateMatcher.LastBestScore:P0}");
            return null;
        }

        Logger.Info($"增幅按钮分数 {rough.Value.Score:P0}，移到按钮上等待高亮");
        NativeInput.MoveTo(v.X + rough.Value.Center.X, v.Y + rough.Value.Center.Y, v);
        await Wait(280, token);
        using var again = ScreenCapture.Capture();
        var confirmed = Find(again, TemplateKeys.Amplify, cfg);
        if (confirmed != null)
        {
            Logger.Info($"悬停后增幅按钮匹配 {confirmed.Value.Score:P0}");
            return confirmed;
        }

        // 高亮后颜色通道仍可能差一点。位置已经对上时，用宽松分数放行。
        using var retryScope = MatchScope.Open(again);
        var retry = retryScope.Image == null
            ? null
            : retryScope.Map(TemplateMatcher.FindBest(retryScope.Image, tpl));
        if (retry != null && retry.Value.Score >= 0.72)
        {
            Logger.Info($"悬停后以宽松分数 {retry.Value.Score:P0} 确认增幅按钮");
            return retry;
        }

        Logger.Info($"悬停后仍未达阈值，最佳 {TemplateMatcher.LastBestScore:P0}");
        return null;
    }

    /// <summary>把光标挪到点击所在屏幕的角落，关掉装备提示，又不跑到另一块屏幕上。</summary>
    private static void MoveOffTarget(Rectangle virtualScreen, Point localCenter)
    {
        var at = new Point(virtualScreen.X + localCenter.X, virtualScreen.Y + localCenter.Y);
        var scr = Screen.FromPoint(at);
        int x = Math.Clamp(scr.Bounds.Left + 12, virtualScreen.Left, Math.Max(virtualScreen.Left, virtualScreen.Right - 2));
        int y = Math.Clamp(scr.Bounds.Top + 12, virtualScreen.Top, Math.Max(virtualScreen.Top, virtualScreen.Bottom - 2));
        NativeInput.MoveTo(x, y, virtualScreen);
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
        // 券场景里直接换下一件时，选择窗口可能还开着，先按 ESC 关掉再回增幅器
        if (ctx.Step is Step.PickCoupon or Step.CouponDialog)
        {
            NativeInput.Key(NativeMethods.VK_ESCAPE);
            await Wait(cfg.ResetStepDelayMs, token);
        }
        if (ctx.CurrentPosition.HasValue) ctx.HandledPositions.Add(ctx.CurrentPosition.Value);
        ctx.ProcessedCount++;
        Progress?.Invoke(ctx.ProcessedCount, ctx.EquipTotal, success ? "完成" : "跳过", level);
        State?.Invoke($"第 {ctx.ProcessedCount}/{ctx.EquipTotal} 件" +
            (success ? "已完成" : "无可用券") + "，换下一件");
        Logger.Info($"第 {ctx.ProcessedCount}/{ctx.EquipTotal} 件{(success ? "达标" : "券不可用")}，位置已记录");

        ctx.CurrentPosition = null;
        ctx.AwaitingResult = false;
        ctx.ConfirmClicked = false;
        ctx.CouponEscSent = false;
        ctx.NeedDialogGap = false;
        ctx.DialogStep = 0;

        if (ctx.ProcessedCount >= ctx.EquipTotal)
        {
            ctx.Done = true;
            string msg = $"全部 {ctx.EquipTotal} 件处理完成";
            Finished?.Invoke(true, msg);
            Logger.Info(msg);
            await Wait(1, token);
        }
        else ctx.Step = Step.KeyAmplifier;
    }

    /// <summary>统一处理一次增幅结果：达标收尾、掉级转券。</summary>
    private async Task ApplyResultAsync(AppConfig cfg, RunContext ctx, bool success,
        int levelAfter, string source, CancellationToken token)
    {
        ctx.AwaitingResult = false;
        ctx.ConfirmClicked = false;
        ctx.AmplificationStartedAt = null;
        ctx.LevelWaitSince = null;
        Hit(ctx);
        string result = success ? "成功" : "失败";
        Progress?.Invoke(ctx.ProcessedCount + 1, ctx.EquipTotal, result, levelAfter);
        State?.Invoke($"增幅{result}，当前 +{levelAfter}");
        Logger.Info($"增幅结果（{source}）：{result}，+{ctx.LevelBefore} → +{levelAfter}");
        if (success && levelAfter >= cfg.TargetLevel)
        {
            Logger.Info($"已达目标 +{cfg.TargetLevel}（{source} +{levelAfter}），本件完成");
            await FinishEquip(cfg, ctx, true, levelAfter, token);
            return;
        }
        if (levelAfter < cfg.CouponThresholdLevel)
        {
            State?.Invoke($"当前 +{levelAfter}，等级偏低，改用增幅券");
            if (!ctx.CouponEscSent)
            {
                ctx.CouponEscSent = true;
                await PressEscapeAsync(500, token);
                await Wait(cfg.ResetStepDelayMs, token);
                Logger.Info("结果偏低，已按一次 ESC");
            }
            ctx.Step = Step.KeyCoupon;
        }
    }

    /// <summary>关闭弹窗的 ESC：先等界面稳定再按一次。连按两次会弹出游戏系统菜单，禁止。</summary>
    private static async Task PressEscapeAsync(int settleMs, CancellationToken token)
    {
        await Wait(settleMs, token);
        NativeInput.Key(NativeMethods.VK_ESCAPE);
    }

    private void Hit(RunContext ctx)
    {
        ctx.MissAction = "";
        ctx.MissStreak = 0;
        // 只有成功动作才算推进：Miss 不打时间戳，避免两个动作交替 Miss 导致看门狗永远不触发。
        ctx.LastProgressAt = Now;
        ctx.Recoveries = 0; // 有实质进展后重新计次
    }

    private void Miss(RunContext ctx, string action, AppConfig cfg, int level)
    {
        if (ctx.MissAction == action) ctx.MissStreak++;
        else { ctx.MissAction = action; ctx.MissStreak = 1; }
        Logger.Info($"未识别：{action}（连续 {ctx.MissStreak}/{cfg.MaxMissStreak}，当前 +{level}，最佳匹配 {TemplateMatcher.LastBestScore:P0}）");
        State?.Invoke($"未识别到「{action}」，正在重试（{ctx.MissStreak}/{cfg.MaxMissStreak}）");
        if (ctx.MissStreak >= cfg.MaxMissStreak)
        {
            ctx.Done = true;
            string msg = $"连续 {cfg.MaxMissStreak} 次未识别到「{action}」，已停止。" +
                $"当前 +{level}，已完成 {ctx.ProcessedCount}/{ctx.EquipTotal} 件；请检查采集的模板是否清晰。";
            Logger.Error("Stalled", new Exception(msg));
            Finished?.Invoke(false, msg);
        }
    }

    private bool CanOcr(AppConfig cfg) => cfg.UseOcr && cfg.LevelW >= 8 && LevelReader.Available;

    /// <summary>有锚点时按增幅按钮当前位置推算等级区域，否则回退到采集时的绝对坐标。</summary>
    private Rectangle LevelRectFor(AppConfig cfg, MatchResult? amplifyMatch, Rectangle v)
    {
        if (cfg.HasLevelAnchor && amplifyMatch != null &&
            _templates.TryGetValue(TemplateKeys.Amplify, out var tpl))
        {
            // 模板匹配返回的是截图内坐标，等级区域用的是虚拟桌面坐标
            var center = new Point(amplifyMatch.Value.Center.X + v.X,
                amplifyMatch.Value.Center.Y + v.Y);
            return cfg.GetLevelRect(center, tpl.Width);
        }
        return cfg.GetLevelRect();
    }

    private Rectangle NoticeRectFor(AppConfig cfg, MatchResult? amplifyMatch, Rectangle v)
    {
        if (cfg.HasNoticeAnchor && amplifyMatch != null &&
            _templates.TryGetValue(TemplateKeys.Amplify, out var tpl))
        {
            var center = new Point(amplifyMatch.Value.Center.X + v.X,
                amplifyMatch.Value.Center.Y + v.Y);
            return cfg.GetNoticeRect(center, tpl.Width);
        }
        return cfg.GetNoticeRect();
    }

    /// <summary>
    /// 从已去空白的公告文本里取最后一条结果的成败。
    /// OCR 常把「失败」误识为「尖败/失赕/失畋/失败」，把「成功」误识为「成攻/成功」；
    /// 用关键词正则匹配全部出现位置，取位置最靠后的那条作为最新结果。
    /// 关键：公告里的「+N」是本次尝试的目标等级（=基准+1）。若 N 与本次基准不符，
    /// 说明还是上一轮残留的公告，必须拒绝，否则刚点完增幅就会被旧结果误判并关窗。
    /// </summary>
    /// <summary>
    /// 十位被 OCR 吃掉时，+12 会变成 2，+13 会变成 3。
    /// 一次增幅只可能升 1、保持、或掉 1，个位能对上这三档里的两位数时就补回十位。
    /// 对不上就返回 null，调用方这次不采用，避免把 +2 当成真实掉级去按券。
    /// 读到的完整数字（+11、+12）原样返回。基准还在个位数时也不改。
    /// </summary>
    internal static int? AdjustTruncatedLevel(int levelBefore, int read)
    {
        if (read >= 10 || levelBefore < 9) return read;
        int up = levelBefore + 1;
        int down = levelBefore - 1;
        int? repaired = null;
        if (up <= Limits.LevelMax && read == up % 10) repaired = up;
        else if (read == levelBefore % 10) repaired = levelBefore;
        else if (down >= 0 && read == down % 10 && (down >= 10 || read == down)) repaired = down;
        if (repaired == null)
        {
            Logger.Info($"OCR +{read} 对不上基准 +{levelBefore} 附近的等级，这次不采用");
            return null;
        }
        if (repaired.Value != read)
            Logger.Info($"OCR +{read} 是 +{repaired.Value} 丢掉了十位，按 +{repaired.Value} 采用");
        return repaired;
    }

    internal static bool? ReadLastVerdict(string compact, int? expectedLevel = null)
    {
        if (string.IsNullOrEmpty(compact)) return null;
        // 失败特征：以 失/尖/光 开头且后跟 败/赕/畋/贩/财 等形近字；成功特征：成+功/攻。
        var fail = Regex.Matches(compact, "[失尖光][败赕畋贩财]");
        var ok = Regex.Matches(compact, "成[功攻]");
        Match? last = null;
        bool isFail = false;
        if (fail.Count > 0 && (last == null || fail[^1].Index > last.Index)) { last = fail[^1]; isFail = true; }
        if (ok.Count > 0 && (last == null || ok[^1].Index > last.Index)) { last = ok[^1]; isFail = false; }
        if (last == null) return null;

        // 取最后一条成败关键词之前最近的一个「+N」，即这条公告的尝试等级
        string before = last.Index > 0 ? compact[..last.Index] : "";
        var nums = Regex.Matches(before, @"\+\s*(\d{1,2})");
        int? announced = null;
        if (nums.Count > 0 && int.TryParse(nums[^1].Groups[1].Value, out int n)) announced = n;
        if (expectedLevel.HasValue && announced.HasValue && announced.Value != expectedLevel.Value)
        {
            Logger.Info($"公告栏最新一条 +{announced} 与本次预期 +{expectedLevel} 不符（上一条公告），不采信");
            return null;
        }
        Logger.Info($"公告栏判定：+{announced?.ToString() ?? "?"} → {(isFail ? "失败" : "成功")}（预期 +{expectedLevel?.ToString() ?? "?"}）");
        return !isFail;
    }

    /// <summary>读取公告栏最后一行，判断成功/失败；只有采集了公告栏区域才生效。</summary>
    private async Task<bool?> ReadNoticeVerdictAsync(AppConfig cfg, RunContext ctx, Rectangle v)
    {
        if (!cfg.UseOcr || cfg.NoticeW < 8 || cfg.NoticeH < 8 || !LevelReader.Available) return null;
        // 兜底判定最多每秒做一次，避免每轮 OCR 拖慢主流程
        if (Now - (ctx.LastNoticeRead ?? DateTime.MinValue) < TimeSpan.FromMilliseconds(900))
            return null;
        // 动画期内不读公告栏：此时它停留着上一轮的公告，极易误判
        if (ctx.AmplificationStartedAt != null &&
            Now - ctx.AmplificationStartedAt.Value < TimeSpan.FromMilliseconds(ResultGraceMs))
            return null;
        ctx.LastNoticeRead = Now;
        try
        {
            using var screen = ScreenCapture.Capture();
            var amplifyMatch = Find(screen, TemplateKeys.Amplify, cfg);
            if (amplifyMatch == null && ctx.AwaitingResult && ctx.LastAmplifyCenter is Point cached)
                amplifyMatch = new MatchResult(1, cached);
            if (cfg.HasNoticeAnchor && amplifyMatch == null) return null;
            using var crop = CropVirtual(screen, v, NoticeRectFor(cfg, amplifyMatch, v));
            if (crop == null) return null;
            string? text = await LevelReader.ReadTextAsync(crop);
            if (string.IsNullOrWhiteSpace(text)) return null;
            // Windows OCR 会把每字用空格分开，且中文形近字常误识（失败→尖败/失赕/失畋）。
            // 取最后一条结果：先去掉所有空白，再找最后一次出现的「成功/失败」类关键词。
            string compact = Regex.Replace(text, @"\s+", "");
            // 本次期望的目标等级：基准 +1。用它排除上一轮残留的公告。
            int? expected = ctx.AwaitingResult ? ctx.LevelBefore + 1 : null;
            bool? verdict = ReadLastVerdict(compact, expected);
            if (verdict.HasValue) return verdict.Value;
            Logger.Info($"公告栏最后一段未含本次结果：{compact[^Math.Min(compact.Length, 60)..]}");
            return null;
        }
        catch (Exception ex) { Logger.Error("NoticeVerdict", ex); return null; }
    }

    private async Task<int?> ReadStableLevelAsync(AppConfig cfg, RunContext ctx, Bitmap screen,
        Rectangle v, MatchResult? amplifyMatch)
    {
        int? read = await OcrLevelAsync(cfg, screen, v, amplifyMatch);
        if (read == null) return null;
        if (ctx.PendingLevel == read.Value)
        {
            if (ctx.PendingCount < 2) ctx.PendingCount++;
        }
        else
        {
            ctx.PendingLevel = read.Value;
            ctx.PendingCount = 1;
        }
        // 连续两次相同才采信。单次误读（+12 看成 2）会直接 ESC 去按券。
        if (ctx.PendingCount < 2) return null;
        int anchor = ctx.AwaitingResult ? ctx.LevelBefore : ctx.LastLevel;
        int adopted = read.Value;
        if (anchor >= 9)
        {
            int? repaired = AdjustTruncatedLevel(anchor, adopted);
            if (repaired == null)
            {
                ctx.PendingLevel = null;
                ctx.PendingCount = 0;
                return null;
            }
            adopted = repaired.Value;
        }
        ctx.LastLevel = adopted;
        return adopted;
    }

    /// <summary>立即读一次真实等级（单次 OCR，不走"连续 2 次确认"），用于失败后快速判定。</summary>
    private async Task<int?> ReadLevelOnce(AppConfig cfg, RunContext ctx, Rectangle v)
    {
        try
        {
            using var screen = ScreenCapture.Capture();
            var amplifyMatch = Find(screen, TemplateKeys.Amplify, cfg);
            if (amplifyMatch == null && ctx.LastAmplifyCenter is Point cached)
                amplifyMatch = new MatchResult(1, cached);
            return await OcrLevelAsync(cfg, screen, v, amplifyMatch);
        }
        catch (Exception ex) { Logger.Error("ReadLevelOnce", ex); return null; }
    }

    /// <summary>
    /// 先按增幅按钮锚点读等级。锚点这一帧失败时，再试采集时的绝对坐标。
    /// 按钮本身没出现时不读，避免主界面误读。
    /// </summary>
    private async Task<int?> OcrLevelAsync(AppConfig cfg, Bitmap screen, Rectangle v, MatchResult? amplifyMatch)
    {
        if (!CanOcr(cfg)) return null;
        if (cfg.HasLevelAnchor && amplifyMatch == null) return null;

        using (var crop = CropVirtual(screen, v, LevelRectFor(cfg, amplifyMatch, v)))
        {
            if (crop != null)
            {
                int? read = await LevelReader.ReadAsync(crop);
                if (read != null) return read;
            }
        }

        if (!cfg.HasLevelAnchor || amplifyMatch == null) return null;
        using var absolute = CropVirtual(screen, v, cfg.GetLevelRect());
        if (absolute == null) return null;
        return await LevelReader.ReadAsync(absolute);
    }

    private MatchResult? Find(Bitmap screen, string key, AppConfig cfg) =>
        Find(screen, key, cfg.MatchThreshold);

    private MatchResult? Find(Bitmap screen, string key, double threshold)
    {
        if (!_templates.TryGetValue(key, out var tpl)) return null;
        try
        {
            using var scope = MatchScope.Open(screen);
            if (scope.Image == null) return null;
            return scope.Map(TemplateMatcher.Find(scope.Image, tpl, threshold));
        }
        catch (Exception ex) { Logger.Error("Match_" + key, ex); return null; }
    }

    private List<MatchResult> FindAllSafe(Bitmap screen, string key, AppConfig cfg, double? threshold = null)
    {
        if (!_templates.TryGetValue(key, out var tpl)) return new List<MatchResult>();
        try
        {
            using var scope = MatchScope.Open(screen);
            if (scope.Image == null) return new List<MatchResult>();
            return scope.Map(TemplateMatcher.FindAll(scope.Image, tpl, threshold ?? cfg.MatchThreshold));
        }
        catch (Exception ex) { Logger.Error("FindAll_" + key, ex); return new List<MatchResult>(); }
    }

    private static bool SameConfirm(Point a, Point b) =>
        Math.Abs(a.X - b.X) < 48 && Math.Abs(a.Y - b.Y) < 48;

    /// <summary>
    /// 有采集位置时，只认那一块附近：第一颗在 120 像素内，叠上来的第二颗在 240 像素内，80% 即可。
    /// 没采集位置时仍要求 87%，并且离刚点的装备不要太远。
    /// </summary>
    private static bool CouponConfirmAccepted(AppConfig cfg, RunContext ctx, Rectangle v, MatchResult match,
        bool hasSpot, Point expected)
    {
        var abs = new Point(v.X + match.Center.X, v.Y + match.Center.Y);
        if (!hasSpot)
            return match.Score >= CouponConfirmMinScore && CouponConfirmNearEquip(ctx, match.Center);
        int radius = ctx.NeedDialogGap ? StackRadius : SpotRadius;
        return match.Score >= SpotMinScore && CapturedSpot.Within(abs, expected, radius);
    }

    /// <summary>只采纳采集位置附近、达到最低分的匹配。没有采集位置时退回原来的阈值。</summary>
    private MatchResult? FindNearSpot(Bitmap screen, string key, AppConfig cfg, Rectangle v, int radius, double minScore)
    {
        bool hasSpot = cfg.TryExpectedCenter(key, GameWindow.ClientArea(), out var expected);
        if (!hasSpot) return Find(screen, key, cfg);

        var found = FindAllSafe(screen, key, cfg, minScore);
        MatchResult? best = null;
        long bestDist = long.MaxValue;
        foreach (var match in found)
        {
            if (match.Score < minScore) continue;
            var abs = new Point(v.X + match.Center.X, v.Y + match.Center.Y);
            if (!CapturedSpot.Within(abs, expected, radius)) continue;
            long dx = abs.X - expected.X;
            long dy = abs.Y - expected.Y;
            long dist = dx * dx + dy * dy;
            if (best == null || dist < bestDist || (dist == bestDist && match.Score > best.Value.Score))
            {
                best = match;
                bestDist = dist;
            }
        }
        return best;
    }

    /// <summary>券确定应该在刚点过的装备附近。屏幕顶部、另一块显示器上的相似图案不算。</summary>
    private static bool CouponConfirmNearEquip(RunContext ctx, Point center)
    {
        if (ctx.CurrentPosition is not Point equip) return true;
        long dx = center.X - equip.X;
        long dy = center.Y - equip.Y;
        return dx * dx + dy * dy <= 800L * 800L;
    }

    private async Task ClickMatchAsync(MatchResult match, AppConfig cfg, Rectangle v,
        RunContext ctx, CancellationToken token)
    {
        int x = v.X + match.Center.X;
        int y = v.Y + match.Center.Y;
        if (!NativeInput.MoveTo(x, y, v)) Logger.Info("光标移动注入失败，请检查权限");
        await Wait(Math.Max(30, cfg.ClickDelayMs / 2), token);
        if (!NativeInput.Click(false)) Logger.Info("鼠标点击注入失败，请检查权限");
        await Wait(Math.Max(30, cfg.ClickDelayMs / 2), token);
        ctx.CooldownUntil = Now.AddMilliseconds(Math.Max(cfg.ClickDelayMs, 150));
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
