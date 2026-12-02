using System.Drawing;
using System.Drawing.Imaging;
using Xunit;

namespace DnfAutoUp.Tests;

[CollectionDefinition("flow", DisableParallelization = true)]
public sealed class FlowCollection;

[Collection("flow")]
public sealed class FlowTests
{
    [Fact]
    public void Captured_button_spot_moves_with_the_game_window()
    {
        var spot = new CapturedSpot
        {
            X = 812, Y = 537, W = 88, H = 42,
            HasWindow = true, OriginX = 258, OriginY = 69
        };
        var moved = spot.ExpectedCenter(new Rectangle(300, 80, 1280, 800));
        Assert.Equal(300 + (856 - 258), moved.X);
        Assert.Equal(80 + (558 - 69), moved.Y);
        Assert.True(CapturedSpot.Within(new Point(857, 593), new Point(856, 558), 120));
        Assert.False(CapturedSpot.Within(new Point(1788, 98), new Point(856, 558), 240));
    }

    [Fact]
    public void Truncated_success_level_keeps_the_tens_digit()
    {
        Assert.Equal(13, AutomationEngine.AdjustTruncatedLevel(12, 3));
        Assert.Equal(12, AutomationEngine.AdjustTruncatedLevel(13, 2));
        Assert.Equal(13, AutomationEngine.AdjustTruncatedLevel(13, 3));
        Assert.Equal(12, AutomationEngine.AdjustTruncatedLevel(12, 2));
        Assert.Equal(11, AutomationEngine.AdjustTruncatedLevel(12, 1));
        Assert.Equal(11, AutomationEngine.AdjustTruncatedLevel(12, 11));
        Assert.Equal(10, AutomationEngine.AdjustTruncatedLevel(11, 10));
        Assert.Equal(9, AutomationEngine.AdjustTruncatedLevel(10, 9));
        Assert.Equal(3, AutomationEngine.AdjustTruncatedLevel(4, 3));
        Assert.Null(AutomationEngine.AdjustTruncatedLevel(13, 5));
    }

    [Fact]
    public void Parse_reads_plus_level_before_other_numbers()
    {
        Assert.Equal(12, LevelReader.Parse("+12 XXX武器"));
        Assert.Equal(10, LevelReader.Parse("增幅 +10 传说"));
        Assert.Equal(11, LevelReader.Parse("11"));
        Assert.Null(LevelReader.Parse("没有数字"));
        Assert.Null(LevelReader.Parse(""));
    }

    [Fact]
    public void Notice_rejects_previous_result_and_accepts_this_one()
    {
        Assert.True(AutomationEngine.ReadLastVerdict("装备增幅+13XXX成功", 13));
        Assert.False(AutomationEngine.ReadLastVerdict("装备增幅+13XXX尖败", 13));
        Assert.Null(AutomationEngine.ReadLastVerdict("装备增幅+12XXX成功", 13));
        Assert.Null(AutomationEngine.ReadLastVerdict("公告里没有成败", 13));
    }

    [Fact]
    public void Templates_are_found_only_at_their_own_spot()
    {
        using var sim = new Sim();
        foreach (var (key, rect) in sim.Game.Widgets())
        {
            sim.Game.ShowOnly(key);
            using var screen = sim.Game.RenderStill();
            var found = TemplateMatcher.Find(screen, sim.Game.Pattern(key), 0.85);
            Assert.True(found.HasValue, key + " 没有匹配到，最佳 " + TemplateMatcher.LastBestScore.ToString("P0"));
            Assert.InRange(found.Value.Center.X, rect.Left, rect.Right);
            Assert.InRange(found.Value.Center.Y, rect.Top, rect.Bottom);
        }
    }

    [Fact]
    public async Task Town_with_decoy_icon_still_presses_amplifier_first()
    {
        using var sim = new Sim();
        sim.Game.DecoyEquip = true;
        await sim.RunUntil(() => sim.Game.Count("key5") >= 1);
        Assert.Equal("key5", sim.Game.Actions[0]);
        Assert.False(sim.Game.SystemMenu);
    }

    [Fact]
    public async Task Level_14_success_reaches_target_with_one_confirm()
    {
        using var sim = new Sim { Level = 14, Target = 15, LevelAfterResult = 15 };
        var done = await sim.RunUntilFinished();
        Assert.True(done.Ok, done.Message + " | " + sim.Game.Trace());
        Assert.Equal(1, sim.Game.AmplifyClicks);
        Assert.Equal(1, sim.Game.ConfirmClicks);
        Assert.Equal(0, sim.Game.EscCount);
        Assert.False(sim.Game.SystemMenu);
        sim.Game.AssertOrder("key5", "click-select", "click-equip", "click-amplify", "click-confirm");
        string log = File.ReadAllText(AppPaths.LogPath);
        Assert.Contains("等级已变化", log);
        Assert.DoesNotContain("失败文字检测 6/6", log);
    }

    [Fact]
    public async Task Level_15_already_at_target_does_not_amplify()
    {
        using var sim = new Sim { Level = 15, Target = 15 };
        var done = await sim.RunUntilFinished();
        Assert.True(done.Ok, done.Message + " | " + sim.Game.Trace());
        Assert.Equal(0, sim.Game.AmplifyClicks);
        Assert.Equal(0, sim.Game.EscCount);
        Assert.False(sim.Game.SystemMenu);
        sim.Game.AssertOrder("key5", "click-select", "click-equip");
    }

    [Fact]
    public async Task Level_11_still_amplifies()
    {
        using var sim = new Sim { Level = 11, Target = 12, LevelAfterResult = 12 };
        var done = await sim.RunUntilFinished();
        Assert.True(done.Ok, done.Message + " | " + sim.Game.Trace());
        Assert.Equal(1, sim.Game.AmplifyClicks);
        Assert.DoesNotContain("key4", sim.Game.Actions);
        Assert.Equal(0, sim.Game.EscCount);
    }

    [Fact]
    public async Task Level_10_uses_coupon_then_returns_to_amplifier()
    {
        using var sim = new Sim { Level = 10, Target = 15, LevelOnCoupon = 12 };
        await sim.RunUntil(() => sim.Game.Count("key5") >= 2 && sim.Game.CouponConfirmClicks >= 2);
        Assert.False(sim.Game.SystemMenu, sim.Game.Trace());
        Assert.Equal(0, sim.Game.AmplifyClicks);
        Assert.Equal(2, sim.Game.CouponConfirmClicks);
        Assert.Equal(2, sim.Game.EscCount);
        sim.Game.AssertOrder("key5", "click-select", "click-equip", "esc", "key4",
            "click-equip", "click-coupon", "click-coupon", "esc", "key5");
    }

    [Fact]
    public async Task Fail_below_11_presses_escape_once_then_coupon()
    {
        using var sim = new Sim { Level = 11, Target = 15, LevelAfterResult = 10 };
        await sim.RunUntil(() => sim.Game.Count("key4") >= 1);
        Assert.False(sim.Game.SystemMenu, sim.Game.Trace());
        Assert.Equal(1, sim.Game.EscCount);
        sim.Game.AssertOrder("click-amplify", "click-confirm", "esc", "key4");
    }

    [Fact]
    public async Task Fail_that_stays_at_12_amplifies_again()
    {
        using var sim = new Sim { Level = 13, Target = 15, LevelAfterResult = 12 };
        await sim.RunUntil(() => sim.Game.AmplifyClicks >= 2);
        Assert.False(sim.Game.SystemMenu, sim.Game.Trace());
        Assert.Equal(0, sim.Game.EscCount);
        Assert.DoesNotContain("key4", sim.Game.Actions);
        Assert.Equal(2, sim.Game.AmplifyClicks);
    }

    [Fact]
    public async Task Fail_text_without_level_change_does_not_use_coupon()
    {
        using var sim = new Sim
        {
            Level = 12,
            Target = 15,
            ShowFailText = true,
            ResultTimeoutMs = 9000,
            MaxMissStreak = 1
        };
        var done = await sim.RunUntilFinished();
        Assert.False(done.Ok, sim.Game.Trace());
        Assert.Contains("等待增幅结果", done.Message);
        Assert.DoesNotContain("key4", sim.Game.Actions);
        Assert.Equal(0, sim.Game.EscCount);
        Assert.False(sim.Game.SystemMenu);
        Assert.Contains("失败文字检测 6/6", File.ReadAllText(AppPaths.LogPath));
    }

    [Fact]
    public async Task Confirm_dialog_is_clicked_once_even_if_it_stays()
    {
        using var sim = new Sim { Level = 14, Target = 15, LevelAfterResult = 15, KeepConfirmVisible = true };
        var done = await sim.RunUntilFinished();
        Assert.True(done.Ok, done.Message + " | " + sim.Game.Trace());
        Assert.Equal(1, sim.Game.ConfirmClicks);
    }

    [Fact]
    public async Task Missing_confirm_stops_without_escape()
    {
        using var sim = new Sim { Level = 12, Target = 20, NeverShowConfirm = true, MaxMissStreak = 1 };
        var done = await sim.RunUntilFinished();
        Assert.False(done.Ok, sim.Game.Trace());
        Assert.Contains("增幅确定", done.Message);
        Assert.Equal(0, sim.Game.EscCount);
        Assert.False(sim.Game.SystemMenu);
    }

    [Fact]
    public async Task Select_button_can_appear_a_few_frames_late()
    {
        using var sim = new Sim { Level = 15, Target = 15, SelectDelayCaptures = 3 };
        var done = await sim.RunUntilFinished();
        Assert.True(done.Ok, done.Message + " | " + sim.Game.Trace());
        sim.Game.AssertOrder("key5", "click-select", "click-equip");
        Assert.False(sim.Game.SystemMenu);
    }

    [Fact]
    public async Task Coupon_confirm_that_stays_is_not_counted_as_the_second_click()
    {
        using var sim = new Sim { Level = 10, Target = 15, KeepCouponConfirm = true };
        DateTime? firstClick = null;
        await sim.RunUntil(() =>
        {
            if (sim.Game.CouponConfirmClicks >= 1 && firstClick == null)
                firstClick = TestHooks.UtcNow;
            return firstClick != null && TestHooks.UtcNow - firstClick.Value >= TimeSpan.FromSeconds(8);
        });
        Assert.Equal(1, sim.Game.CouponConfirmClicks);
        Assert.Equal(1, sim.Game.EscCount);
        Assert.False(sim.Game.SystemMenu, sim.Game.Trace());
    }

    [Fact]
    public async Task Select_button_outside_the_game_window_is_not_clicked()
    {
        using var sim = new Sim { Level = 12, Target = 15, MaxMissStreak = 1, GameWindow = new Rectangle(0, 0, 16, 16) };
        var done = await sim.RunUntilFinished();
        Assert.False(done.Ok, sim.Game.Trace());
        Assert.Contains("选择装备按钮", done.Message);
        Assert.Equal(0, sim.Game.Count("click-select"));
        Assert.False(sim.Game.SystemMenu);
    }

    [Fact]
    public async Task Button_inside_a_shifted_window_is_clicked_and_outside_decoy_is_not()
    {
        // 选择装备在 (40,180)，装备图标在 (360,70)。窗口不从原点开始，左上角另放一颗同款按钮。
        using var sim = new Sim
        {
            Level = 15,
            Target = 15,
            GameWindow = new Rectangle(30, 40, 450, 220)
        };
        sim.Game.SelectDecoyAtOrigin = true;
        var done = await sim.RunUntilFinished();
        Assert.True(done.Ok, done.Message + " | " + sim.Game.Trace());
        Assert.DoesNotContain(sim.Game.Actions, a => a.StartsWith("click-unknown", StringComparison.Ordinal));
        sim.Game.AssertOrder("key5", "click-select", "click-equip");
    }
}

/// <summary>按 docs/flow.md 搭的假界面。模板是可重复的色块，匹配走真实的 TemplateMatcher。</summary>
public sealed class Sim : IDisposable
{
    public FakeGame Game { get; }
    public int Level { get; init; } = 12;
    public int Target { get; init; } = 15;
    public int LevelAfterResult { get; init; } = -1;
    public int LevelOnCoupon { get; init; } = -1;
    public bool ShowFailText { get; init; }
    public bool KeepConfirmVisible { get; init; }
    public bool KeepCouponConfirm { get; init; }
    public bool NeverShowConfirm { get; init; }
    public int SelectDelayCaptures { get; init; }
    public Rectangle? GameWindow { get; init; }
    public int ResultTimeoutMs { get; init; } = 20000;
    public int MaxMissStreak { get; init; } = 3;

    private readonly string _dir;
    private readonly AutomationEngine _engine = new();
    private TaskCompletionSource<(bool Ok, string Message)>? _finished;

    public Sim()
    {
        _dir = Path.Combine(Path.GetTempPath(), "dnf-auto-up-tests", Guid.NewGuid().ToString("N"));
        AppPaths.UseDataDir(_dir);
        Directory.CreateDirectory(AppPaths.TemplateDir);
        Game = new FakeGame();
        Game.SaveTemplates();
    }

    public void Dispose()
    {
        try { _engine.Stop(); } catch { /* 测试收尾 */ }
        var until = Environment.TickCount64 + 2000;
        while (_engine.Running && Environment.TickCount64 < until) Thread.Sleep(20);
        TestHooks.Reset();
        Game.Dispose();
        try { Directory.Delete(_dir, true); } catch { /* 临时目录删不掉不影响结果 */ }
    }

    public async Task<(bool Ok, string Message)> RunUntilFinished()
    {
        Start();
        var done = await Task.WhenAny(_finished!.Task, Task.Delay(TimeSpan.FromSeconds(25)));
        if (done != _finished.Task)
        {
            _engine.Stop();
            throw new TimeoutException("流程没有结束：" + Game.Trace());
        }
        return await _finished.Task;
    }

    public async Task RunUntil(Func<bool> done)
    {
        Start();
        var finished = _finished ?? throw new InvalidOperationException("测试还没启动");
        var limit = Environment.TickCount64 + 25000;
        while (Environment.TickCount64 < limit)
        {
            if (finished.Task.IsCompleted) break;
            if (done()) break;
            await Task.Delay(20);
        }
        _engine.Stop();
        if (!done() && !finished.Task.IsCompleted)
            throw new TimeoutException("条件没达到：" + Game.Trace());
    }

    private void Start()
    {
        Game.Level = Level;
        Game.LevelAfterResult = LevelAfterResult;
        Game.LevelOnCoupon = LevelOnCoupon;
        Game.ShowFailText = ShowFailText;
        Game.KeepConfirmVisible = KeepConfirmVisible;
        Game.KeepCouponConfirm = KeepCouponConfirm;
        Game.NeverShowConfirm = NeverShowConfirm;
        Game.SelectDelayCaptures = SelectDelayCaptures;

        TestHooks.Reset();
        TestHooks.Enabled = true;
        TestHooks.OcrAvailable = true;
        TestHooks.UtcNow = new DateTime(2026, 12, 2, 0, 0, 0, DateTimeKind.Utc);
        TestHooks.BoundsOverride = new Rectangle(0, 0, FakeGame.Width, FakeGame.Height);
        TestHooks.GameWindowOverride = GameWindow;
        TestHooks.Capture = _ => Game.Capture();
        TestHooks.MoveTo = (x, y, _) => { Game.SetCursor(x, y); return true; };
        TestHooks.Click = _ => { Game.OnClick(); return true; };
        TestHooks.Digit = d => { Game.OnDigit(d); return true; };
        TestHooks.Key = vk => { Game.OnKey(vk); return true; };
        TestHooks.ReadLevel = _ => Task.FromResult<int?>(Game.Level);
        TestHooks.ReadText = _ => Task.FromResult<string?>(null);

        _finished = new TaskCompletionSource<(bool, string)>(TaskCreationOptions.RunContinuationsAsynchronously);
        _engine.Finished += (ok, msg) => _finished.TrySetResult((ok, msg));
        _engine.Start(new AppConfig
        {
            TargetLevel = Target,
            EquipmentCount = 1,
            CouponThresholdLevel = 11,
            LoopDelayMs = 200,
            ClickDelayMs = 40,
            ResetStepDelayMs = 100,
            ConfirmTimeoutMs = 2000,
            ResultTimeoutMs = ResultTimeoutMs,
            ResetTimeoutMs = 1500,
            MaxMissStreak = MaxMissStreak,
            MatchThreshold = 0.85,
            ResetMatchThreshold = 0.70,
            LevelX = 8,
            LevelY = 8,
            LevelW = 48,
            LevelH = 16,
            CouponKey = "4",
            AmplifierKey = "5",
            UseOcr = true
        });
    }
}

public sealed class FakeGame : IDisposable
{
    public const int Width = 480;
    public const int Height = 270;
    private const int Tw = 24;
    private const int Th = 16;

    private readonly Dictionary<string, Bitmap> _patterns = new();
    private readonly Dictionary<string, Rectangle> _rects = new();
    private readonly object _gate = new();
    private readonly List<string> _actions = new();
    private int _hideFrames;
    private bool _reshowCoupon;
    private int _couponStage;
    private bool _secondCoupon;
    private int _selectDelay;
    private bool _couponMode;
    private int _cursorX;
    private int _cursorY;

    public int Level { get; set; }
    public int LevelAfterResult { get; set; } = -1;
    public int LevelOnCoupon { get; set; } = -1;
    public bool ShowFailText { get; set; }
    public bool KeepConfirmVisible { get; set; }
    public bool KeepCouponConfirm { get; set; }
    public bool NeverShowConfirm { get; set; }
    public int SelectDelayCaptures { get; set; }
    public bool SelectDecoyAtOrigin { get; set; }

    public bool ShowSelect { get; set; }
    public bool ShowAmplify { get; set; }
    public bool InventoryOpen { get; set; }
    public bool DecoyEquip { get; set; }
    public bool ShowAmplifyConfirm { get; set; }
    public bool ShowCouponConfirm { get; set; }
    public bool ShowFail { get; set; }
    public bool ShowResultPopup { get; set; }
    public bool SystemMenu { get; private set; }
    public int EscCount { get; private set; }
    public int AmplifyClicks { get; private set; }
    public int ConfirmClicks { get; private set; }
    public int CouponConfirmClicks { get; private set; }
    public IReadOnlyList<string> Actions { get { lock (_gate) return _actions.ToArray(); } }

    public FakeGame()
    {
        Add(TemplateKeys.SelectEquip, 2101, new Rectangle(40, 180, Tw, Th));
        Add(TemplateKeys.Amplify, 2102, new Rectangle(40, 180, Tw, Th));
        Add(TemplateKeys.Equip, 2103, new Rectangle(360, 70, Tw, Th));
        Add(TemplateKeys.AmplifyConfirm, 2104, new Rectangle(200, 90, Tw, Th));
        Add(TemplateKeys.CouponConfirm, 2105, new Rectangle(200, 140, Tw, Th));
        Add(TemplateKeys.AmplifyFail, 2106, new Rectangle(40, 40, Tw, Th));
    }

    public Bitmap Pattern(string key) => _patterns[key];

    public IEnumerable<(string Key, Rectangle Rect)> Widgets() =>
        _rects.Select(p => (p.Key, p.Value));

    public int Count(string action)
    {
        lock (_gate) return _actions.Count(a => a == action);
    }

    public string Trace()
    {
        lock (_gate) return string.Join(" > ", _actions);
    }

    public void AssertOrder(params string[] expected)
    {
        var actions = Actions;
        int at = 0;
        foreach (var step in expected)
        {
            int found = -1;
            for (int i = at; i < actions.Count; i++)
            {
                if (actions[i] == step) { found = i; break; }
            }
            Assert.True(found >= 0, "缺少 " + step + "，实际：" + Trace());
            at = found + 1;
        }
    }

    public void SaveTemplates()
    {
        foreach (var (key, bmp) in _patterns)
            bmp.Save(TemplateKeys.PathOf(key), ImageFormat.Png);
    }

    public void SetCursor(int x, int y)
    {
        lock (_gate) { _cursorX = x; _cursorY = y; }
    }

    public void ShowOnly(string key)
    {
        lock (_gate)
        {
            ShowSelect = key == TemplateKeys.SelectEquip;
            ShowAmplify = key == TemplateKeys.Amplify;
            InventoryOpen = key == TemplateKeys.Equip;
            DecoyEquip = false;
            ShowAmplifyConfirm = key == TemplateKeys.AmplifyConfirm;
            ShowCouponConfirm = key == TemplateKeys.CouponConfirm;
            ShowFail = key == TemplateKeys.AmplifyFail;
            ShowResultPopup = false;
        }
    }

    public Bitmap RenderStill()
    {
        lock (_gate) return Draw();
    }

    public Bitmap Capture()
    {
        lock (_gate)
        {
            if (_hideFrames > 0)
            {
                _hideFrames--;
                ShowCouponConfirm = false;
            }
            else if (_reshowCoupon)
            {
                _reshowCoupon = false;
                ShowCouponConfirm = true;
            }
            if (_selectDelay > 0)
            {
                _selectDelay--;
                if (_selectDelay == 0) ShowSelect = true;
            }
            return Draw();
        }
    }

    public void OnDigit(char digit)
    {
        lock (_gate)
        {
            _actions.Add("key" + digit);
            if (digit == '5')
            {
                _couponMode = false;
                InventoryOpen = true;
                ShowAmplify = false;
                ShowAmplifyConfirm = false;
                ShowCouponConfirm = false;
                _secondCoupon = false;
                ShowResultPopup = false;
                ShowFail = false;
                if (SelectDelayCaptures > 0)
                {
                    ShowSelect = false;
                    _selectDelay = SelectDelayCaptures;
                }
                else ShowSelect = true;
            }
            else if (digit == '4')
            {
                _couponMode = true;
                _couponStage = 0;
                ShowSelect = false;
                ShowAmplify = false;
                ShowAmplifyConfirm = false;
                ShowFail = false;
                ShowResultPopup = false;
                _secondCoupon = false;
                InventoryOpen = true;
            }
        }
    }

    public void OnClick()
    {
        lock (_gate)
        {
            if (ShowSelect && Hit(TemplateKeys.SelectEquip))
            {
                _actions.Add("click-select");
                ShowSelect = false;
                return;
            }
            if ((InventoryOpen || DecoyEquip) && Hit(TemplateKeys.Equip) && !ShowSelect)
            {
                _actions.Add("click-equip");
                if (_couponMode && _couponStage == 0)
                {
                    _couponStage = 1;
                    ShowCouponConfirm = true;
                }
                else if (!_couponMode)
                {
                    ShowAmplify = true;
                    ShowSelect = false;
                }
                return;
            }
            if (ShowAmplify && Hit(TemplateKeys.Amplify) && !ShowAmplifyConfirm)
            {
                _actions.Add("click-amplify");
                AmplifyClicks++;
                if (!NeverShowConfirm) ShowAmplifyConfirm = true;
                return;
            }
            if (ShowAmplifyConfirm && Hit(TemplateKeys.AmplifyConfirm))
            {
                _actions.Add("click-confirm");
                ConfirmClicks++;
                if (!KeepConfirmVisible) ShowAmplifyConfirm = false;
                ShowFail = ShowFailText;
                if (LevelAfterResult >= 0) Level = LevelAfterResult;
                return;
            }
            if (_secondCoupon && HitRect(SecondCoupon))
            {
                _actions.Add("click-coupon");
                CouponConfirmClicks++;
                ShowCouponConfirm = false;
                _secondCoupon = false;
                _couponStage = 3;
                ShowResultPopup = true;
                return;
            }
            if (ShowCouponConfirm && Hit(TemplateKeys.CouponConfirm))
            {
                _actions.Add("click-coupon");
                CouponConfirmClicks++;
                if (KeepCouponConfirm) return;
                // 第二个确定叠在第一个上面，第一颗还留在画面上。
                if (_couponStage == 1)
                {
                    _couponStage = 2;
                    _secondCoupon = true;
                    return;
                }
                return;
            }
            _actions.Add($"click-unknown {_cursorX},{_cursorY}");
        }
    }

    public void OnKey(ushort vk)
    {
        if (vk != NativeMethods.VK_ESCAPE) return;
        lock (_gate)
        {
            _actions.Add("esc");
            EscCount++;
            bool window = ShowSelect || ShowAmplify || InventoryOpen || ShowAmplifyConfirm
                || ShowCouponConfirm || ShowResultPopup || ShowFail;
            if (!window)
            {
                SystemMenu = true;
                return;
            }
            bool couponDone = ShowResultPopup;
            ShowSelect = ShowAmplify = InventoryOpen = ShowAmplifyConfirm = false;
            ShowCouponConfirm = ShowResultPopup = ShowFail = false;
            _secondCoupon = false;
            _couponMode = false;
            if (couponDone && LevelOnCoupon >= 0) Level = LevelOnCoupon;
        }
    }

    public void Dispose()
    {
        foreach (var bmp in _patterns.Values) bmp.Dispose();
    }

    private void Add(string key, int seed, Rectangle rect)
    {
        _patterns[key] = Noise(seed);
        _rects[key] = rect;
    }

    private Bitmap Draw()
    {
        var bmp = new Bitmap(Width, Height, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(bmp);
        g.Clear(Color.FromArgb(255, 18, 18, 22));
        if (ShowSelect)
        {
            Stamp(g, TemplateKeys.SelectEquip);
            if (SelectDecoyAtOrigin)
                g.DrawImage(_patterns[TemplateKeys.SelectEquip], 0, 0);
        }
        if (ShowAmplify) Stamp(g, TemplateKeys.Amplify);
        if (InventoryOpen || DecoyEquip) Stamp(g, TemplateKeys.Equip);
        if (ShowAmplifyConfirm) Stamp(g, TemplateKeys.AmplifyConfirm);
        if (ShowCouponConfirm) Stamp(g, TemplateKeys.CouponConfirm);
        if (_secondCoupon) g.DrawImage(_patterns[TemplateKeys.CouponConfirm], SecondCoupon.Location);
        if (ShowFail) Stamp(g, TemplateKeys.AmplifyFail);
        return bmp;
    }

    private void Stamp(Graphics g, string key) => g.DrawImage(_patterns[key], _rects[key].Location);

    private static readonly Rectangle SecondCoupon = new(80, 110, Tw, Th);

    private bool Hit(string key) => HitRect(_rects[key]);

    private bool HitRect(Rectangle rect)
    {
        rect.Inflate(6, 6);
        return rect.Contains(_cursorX, _cursorY);
    }

    private static Bitmap Noise(int seed)
    {
        var bmp = new Bitmap(Tw, Th, PixelFormat.Format32bppArgb);
        var rnd = new Random(seed);
        for (int y = 0; y < Th; y++)
        for (int x = 0; x < Tw; x++)
            bmp.SetPixel(x, y, Color.FromArgb(255, rnd.Next(30, 255), rnd.Next(30, 255), rnd.Next(30, 255)));
        return bmp;
    }
}
