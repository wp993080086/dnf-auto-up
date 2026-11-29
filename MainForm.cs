namespace DnfAutoUp;

public partial class MainForm : Form
{
    private const int HotkeyStartId = 1;
    private const int HotkeyStopId = 2;

    private AppConfig _config = AppConfig.Default();
    private readonly AutomationEngine _engine = new();
    private readonly System.Windows.Forms.Timer _saveTimer;
    private readonly NotifyIcon _tray;
    private StatusOverlay? _overlay;
    private Bitmap? _background;

    private AntNumber numTarget = null!, numStart = null!;
    private AntButton btnStart = null!, btnStop = null!;
    private AntSelect cboStartHotkey = null!, cboStopHotkey = null!;
    private Label lblState = null!, lblStatus = null!, lblDetail = null!;

    private bool _loading = true;
    private bool _exiting;
    private bool _syncingHotkey;
    private AppConfig? _pendingSave;

    public MainForm()
    {
        Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath) ?? SystemIcons.Application;
        BuildUi();

        _saveTimer = new System.Windows.Forms.Timer { Interval = 400 };
        _saveTimer.Tick += (_, _) => FlushConfig();

        _engine.State += Engine_State;
        _engine.Progress += Engine_Progress;
        _engine.Finished += Engine_Finished;

        _tray = BuildTray();

        numTarget.ValueChanged += (_, _) => { if (!_loading) SaveConfig(); };
        numStart.ValueChanged += (_, _) => { if (!_loading) SaveConfig(); };
        cboStartHotkey.SelectedIndexChanged += (_, _) => HotkeyChanged("start");
        cboStopHotkey.SelectedIndexChanged += (_, _) => HotkeyChanged("stop");

        btnStart.Click += (_, _) => StartEngine();
        btnStop.Click += (_, _) => StopEngine();
        foreach (var row in _templateRows.Values)
        {
            string key = row.Key;
            row.Collect.Click += (_, _) => CollectTemplate(key);
            row.Clear.Click += (_, _) => ClearTemplate(key);
        }

        _config = ConfigManager.Load();
        LoadConfigToUi();
        _loading = false;

        Shown += (_, _) => RegisterHotkeys();
        FormClosed += (_, _) =>
        {
            FlushConfig();
            CloseOverlay();
            UnregisterHotkeys();
            _tray.Visible = false;
            _tray.Dispose();
            _saveTimer.Dispose();
            BackgroundImage = null;
            _background?.Dispose();
        };
    }

    // ---------- 配置 ----------

    private void LoadConfigToUi()
    {
        numTarget.SetValue(_config.TargetLevel);
        numStart.SetValue(_config.StartLevel);
        SelectHotkey(cboStartHotkey, _config.StartHotkey);
        SelectHotkey(cboStopHotkey, _config.StopHotkey);
        UpdateTemplateStatus();
        UpdateHotkeyAvailability();
        RefreshRunUi(false);
        UpdateStatus("请采集「增幅按钮 / 增幅确认」；另备「等级区域」用于读级判断成败。",
            "点增幅 → 点确定 → 等结果；掉到 +10 及以下自动重置到 +12 再继续。");
    }

    private static void SelectHotkey(AntSelect sel, string key)
    {
        int i = sel.Inner.Items.IndexOf(key);
        if (i >= 0) sel.SelectedIndex = i;
    }

    private void SaveConfig()
    {
        if (_loading) return;
        _config.TargetLevel = numTarget.Value;
        _config.StartLevel = numStart.Value;
        _config.StartHotkey = cboStartHotkey.Text;
        _config.StopHotkey = cboStopHotkey.Text;
        _pendingSave = _config.Clone();
        _saveTimer.Stop();
        _saveTimer.Start();
    }

    private void FlushConfig()
    {
        _saveTimer.Stop();
        var cfg = _pendingSave;
        if (cfg == null) return;
        try
        {
            ConfigManager.Save(cfg);
            _pendingSave = null;
        }
        catch (Exception ex) { Logger.Error("SaveConfig", ex); }
    }

    // ---------- 模板 ----------

    private void UpdateTemplateStatus()
    {
        foreach (var row in _templateRows.Values)
        {
            bool ok = TemplateKeys.Exists(row.Key);
            row.Status.Text = ok ? "已采集" : "未采集";
            row.Status.ForeColor = ok ? AntStyle.Primary : AntStyle.TextDisabled;
        }
    }

    private void CollectTemplate(string key)
    {
        if (_engine.Running) return;
        if (!CaptureOverlay.CaptureRegion(this, key, out var rect)) return;
        if (key == TemplateKeys.Level) _config.SetLevelRect(rect);
        UpdateTemplateStatus();
        SaveConfig();
        UpdateStatus($"已采集「{TemplateKeys.NameOf(key)}」" +
            (key == TemplateKeys.Level ? $"，读级区域 {rect.Width}x{rect.Height}" : ""));
    }

    private void ClearTemplate(string key)
    {
        if (_engine.Running) return;
        try
        {
            string path = TemplateKeys.PathOf(key);
            if (File.Exists(path)) File.Delete(path);
            if (key == TemplateKeys.Level) _config.SetLevelRect(Rectangle.Empty);
        }
        catch (Exception ex)
        {
            Logger.Error("ClearTemplate", ex);
            MessageBox.Show("删除失败：" + ex.Message, "错误", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return;
        }
        UpdateTemplateStatus();
        SaveConfig();
        UpdateStatus($"已清除「{TemplateKeys.NameOf(key)}」");
    }

    // ---------- 运行 ----------

    private void StartEngine()
    {
        if (_engine.Running) return;
        FlushConfig();
        var missing = TemplateKeys.Required.Where(k => !TemplateKeys.Exists(k)).ToList();
        if (missing.Count > 0)
        {
            string names = string.Join("、", missing.Select(TemplateKeys.NameOf));
            UpdateStatus("缺少必需模板：" + names);
            MessageBox.Show("请先采集必需模板：" + names, "无法开始", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        // 结果判断靠 OCR 读级（变大成功 / 变小失败），右上角成功公告仅在读不到时兜底
        bool canReadLevel = _config.UseOcr && _config.LevelW >= 8 && LevelReader.Available;
        if (!canReadLevel && !TemplateKeys.Exists(TemplateKeys.Success))
        {
            const string tip = "请采集「等级区域」用于 OCR 读级（推荐），或采集「成功提示」作为兜底；否则无法判断增幅结果。";
            UpdateStatus(tip);
            MessageBox.Show(tip, "无法判断结果", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        // 重置模板缺失时提示（不阻止启动：可能等级不会掉到阈值以下）
        var missingReset = TemplateKeys.ResetRequired.Where(k => !TemplateKeys.Exists(k)).ToList();
        string resetTip = missingReset.Count > 0
            ? $" 注意：未采集「{string.Join("、", missingReset.Select(TemplateKeys.NameOf))}」，掉到 +{_config.ResetAtLevel} 及以下时无法自动重置。"
            : "";

        UpdateStatus("运行中，正在识别屏幕…" + resetTip);
        _engine.Start(_config);
        RefreshRunUi(true);
        ShowOverlay($"自动增幅 · 目标 +{_config.TargetLevel}", true);
        Hide();
        _tray.ShowBalloonTip(1800, "DNF 自动增幅", $"已开始，按 {_config.StopHotkey} 可停止", ToolTipIcon.Info);
    }

    private void StopEngine()
    {
        if (!_engine.Running) return;
        _engine.Stop();
        UpdateStatus("正在停止…");
        lblState.Text = "运行中 · 正在停止";
        _overlay?.UpdateText("自动增幅 · 正在停止", false);
    }

    private void Engine_State(string text)
    {
        BeginInvokeUi(() =>
        {
            lblState.Text = "运行中 · " + text;
            lblStatus.Text = text;
            _overlay?.UpdateText("自动增幅 · " + text, true);
        });
    }

    private void Engine_Progress(int attempt, string result, int level)
    {
        BeginInvokeUi(() =>
        {
            lblDetail.Text = $"第 {attempt} 轮 · {result} · 当前 +{level} / 目标 +{_config.TargetLevel}";
            _overlay?.UpdateText($"自动增幅 · 第 {attempt} 轮 · +{level}", true);
        });
    }

    private void Engine_Finished(bool success, string message)
    {
        BeginInvokeUi(() =>
        {
            RefreshRunUi(false);
            CloseOverlay();
            ShowWindow();
            lblState.Text = success ? "已达到目标" : "已停止";
            lblState.ForeColor = success ? AntStyle.Success : AntStyle.Primary;
            lblStatus.Text = message;
            _tray.ShowBalloonTip(2600, success ? "增幅完成" : "已停止", message,
                success ? ToolTipIcon.Info : ToolTipIcon.Warning);
        });
    }

    private void RefreshRunUi(bool running)
    {
        btnStart.Enabled = !running;
        btnStop.Enabled = running;
        btnStart.Danger = false;
        btnStop.Danger = running;
        btnStart.Text = $"开始 · {_config.StartHotkey}";
        btnStop.Text = $"停止 · {_config.StopHotkey}";
        numTarget.Enabled = numStart.Enabled = !running;
        cboStartHotkey.Enabled = cboStopHotkey.Enabled = !running;
        foreach (var row in _templateRows.Values) row.Collect.Enabled = row.Clear.Enabled = !running;
        _tray.Text = running ? "DNF 自动增幅（运行中）" : "DNF 自动增幅";
        if (!running)
        {
            lblState.Text = "就绪 · 等待开始";
            lblState.ForeColor = AntStyle.Primary;
        }
    }

    private void ShowOverlay(string text, bool running)
    {
        CloseOverlay();
        try
        {
            _overlay = new StatusOverlay();
            _overlay.UpdateText(text, running);
            _overlay.Show();
        }
        catch (Exception ex) { Logger.Error("ShowOverlay", ex); }
    }

    private void CloseOverlay()
    {
        var overlay = _overlay;
        _overlay = null;
        try { overlay?.Close(); }
        catch (Exception ex) { Logger.Error("CloseOverlay", ex); }
    }

    private void UpdateStatus(string text, string? detail = null)
    {
        lblStatus.Text = text;
        if (detail != null) lblDetail.Text = detail;
    }

    private void BeginInvokeUi(Action action)
    {
        if (IsDisposed || !IsHandleCreated) return;
        try { BeginInvoke(action); }
        catch (Exception ex) { Logger.Error("BeginInvoke", ex); }
    }

    // ---------- 热键 ----------

    private void HotkeyChanged(string which)
    {
        if (_loading || _syncingHotkey) return;

        string start = cboStartHotkey.Text;
        string stop = cboStopHotkey.Text;
        if (start == stop)
        {
            string alt = Enumerable.Range(1, 12).Select(i => "F" + i).First(k => k != start);
            _syncingHotkey = true;
            if (which == "start") SelectHotkey(cboStopHotkey, alt);
            else SelectHotkey(cboStartHotkey, alt);
            _syncingHotkey = false;
            UpdateStatus($"提示：{start} 已被另一个操作占用，已改用 {alt}");
        }

        SaveConfig();
        RegisterHotkeys();
        UpdateHotkeyAvailability();
        RefreshRunUi(_engine.Running);
    }

    private void UpdateHotkeyAvailability()
    {
        cboStartHotkey.SetBlockedItems(new[] { _config.StopHotkey });
        cboStopHotkey.SetBlockedItems(new[] { _config.StartHotkey });
    }

    private void RegisterHotkeys()
    {
        UnregisterHotkeys();
        RegisterSlot(HotkeyStartId, _config.StartHotkey, HotkeyStopId);
        RegisterSlot(HotkeyStopId, _config.StopHotkey, HotkeyStartId);
    }

    private void RegisterSlot(int id, string key, int otherId)
    {
        var handle = Handle;
        if (NativeMethods.RegisterHotKey(handle, id, 0, (uint)NativeMethods.VkOfHotkey(key))) return;

        // 被别的程序占用：挑一个未被两个槽位使用的 F 键顶上
        string other = otherId == HotkeyStopId ? _config.StopHotkey : _config.StartHotkey;
        for (int i = 1; i <= 12; i++)
        {
            string alt = "F" + i;
            if (alt == other) continue;
            if (!NativeMethods.RegisterHotKey(handle, id, 0, (uint)NativeMethods.VkOfHotkey(alt))) continue;
            _syncingHotkey = true;
            if (id == HotkeyStartId) { _config.StartHotkey = alt; SelectHotkey(cboStartHotkey, alt); }
            else { _config.StopHotkey = alt; SelectHotkey(cboStopHotkey, alt); }
            _syncingHotkey = false;
            SaveConfig();
            RefreshRunUi(_engine.Running);
            UpdateStatus($"提示：{key} 被其他程序占用，已自动改用 {alt}");
            return;
        }
        UpdateStatus($"警告：热键 {key} 注册失败，请换一个 F 键");
    }

    private void UnregisterHotkeys()
    {
        if (!IsHandleCreated) return;
        NativeMethods.UnregisterHotKey(Handle, HotkeyStartId);
        NativeMethods.UnregisterHotKey(Handle, HotkeyStopId);
    }

    protected override void WndProc(ref Message m)
    {
        base.WndProc(ref m);
        if (m.Msg != NativeMethods.WM_HOTKEY) return;
        switch (m.WParam.ToInt32())
        {
            case HotkeyStartId:
                if (_engine.Running) StopEngine(); else StartEngine();
                break;
            case HotkeyStopId:
                StopEngine();
                break;
        }
    }

    // ---------- 托盘 / 生命周期 ----------

    private NotifyIcon BuildTray()
    {
        var menu = new ContextMenuStrip();
        menu.Items.Add("显示窗口", null, (_, _) => ShowWindow());
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("退出程序", null, (_, _) => ExitApp());

        var tray = new NotifyIcon
        {
            Icon = Icon,
            Text = "DNF 自动增幅",
            Visible = true,
            ContextMenuStrip = menu
        };
        tray.MouseDoubleClick += (_, _) => ShowWindow();
        return tray;
    }

    private void ShowWindow()
    {
        Show();
        WindowState = FormWindowState.Normal;
        Activate();
    }

    private void ExitApp()
    {
        _engine.Stop();
        _exiting = true;
        Close();
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        FlushConfig();
        if (!_exiting && e.CloseReason == CloseReason.UserClosing)
        {
            e.Cancel = true;
            Hide();
            _tray.ShowBalloonTip(1600, "DNF 自动增幅", "已收进托盘，双击图标可重新打开。", ToolTipIcon.Info);
            return;
        }
        base.OnFormClosing(e);
    }
}
