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

    private AntNumber numTarget = null!, numEquip = null!;
    private AntButton btnStart = null!, btnStop = null!, btnLogs = null!;
    private AntSelect cboStartHotkey = null!, cboStopHotkey = null!;
    private Label lblState = null!, lblStatus = null!, lblDetail = null!, lblHotkeyHint = null!;

    private bool _loading = true;
    private bool _exiting;
    private bool _syncingHotkey;
    private AppConfig? _pendingSave;
    private readonly Control _focusSink = new FocusSink();

    public MainForm()
    {
        Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath) ?? SystemIcons.Application;
        BuildUi();
        Controls.Add(_focusSink);
        BindFocusRelease(this);

        _saveTimer = new System.Windows.Forms.Timer { Interval = 400 };
        _saveTimer.Tick += (_, _) => FlushConfig();

        _engine.State += Engine_State;
        _engine.Progress += Engine_Progress;
        _engine.Finished += Engine_Finished;

        _tray = BuildTray();

        numTarget.ValueChanged += (_, _) => { if (!_loading) SaveConfig(); };
        numEquip.ValueChanged += (_, _) => { if (!_loading) SaveConfig(); };
        cboStartHotkey.SelectedIndexChanged += (_, _) => HotkeyChanged("start");
        cboStopHotkey.SelectedIndexChanged += (_, _) => HotkeyChanged("stop");

        btnStart.Click += (_, _) => StartEngine();
        btnStop.Click += (_, _) => StopEngine();
        btnLogs.Click += (_, _) => OpenLogsFolder();
        foreach (var row in _templateRows.Values)
        {
            string key = row.Key;
            row.Collect.Click += (_, _) => CollectTemplate(key);
            row.Clear.Click += (_, _) => ClearTemplate(key);
        }

        _config = ConfigManager.Load();
        LoadConfigToUi();
        _loading = false;

        Shown += (_, _) =>
        {
            RegisterHotkeys();
            _focusSink.Focus();
        };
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
        numEquip.SetValue(_config.EquipmentCount);
        SelectHotkey(cboStartHotkey, _config.StartHotkey);
        SelectHotkey(cboStopHotkey, _config.StopHotkey);
        UpdateTemplateStatus();
        UpdateHotkeyAvailability();
        RefreshRunUi(false);
        UpdateStatus("先采集模板，再点开始。");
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
        _config.EquipmentCount = numEquip.Value;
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
        if (key == TemplateKeys.Level)
        {
            _config.SetLevelRect(rect);
            TryAnchorRegion(rect, "等级区域", true);
        }
        else if (key == TemplateKeys.Notice)
        {
            _config.SetNoticeRect(rect);
            TryAnchorRegion(rect, "公告栏区域", false);
        }
        else if (key is TemplateKeys.AmplifyConfirm or TemplateKeys.CouponConfirm)
        {
            var window = GameWindow.ClientArea();
            _config.RememberSpot(key, rect, window);
            int cx = rect.X + rect.Width / 2;
            int cy = rect.Y + rect.Height / 2;
            Logger.Info($"记下「{TemplateKeys.NameOf(key)}」中心 ({cx},{cy})" +
                (window is Rectangle win ? $"，相对窗口 ({win.X},{win.Y})" : "，采集时没找到游戏窗口，用绝对坐标"));
        }
        UpdateTemplateStatus();
        SaveConfig();
        bool area = key is TemplateKeys.Level or TemplateKeys.Notice;
        bool anchored = key == TemplateKeys.Level ? _config.HasLevelAnchor : _config.HasNoticeAnchor;
        string where = key is TemplateKeys.AmplifyConfirm or TemplateKeys.CouponConfirm
            ? $"，位置 ({rect.X + rect.Width / 2},{rect.Y + rect.Height / 2})"
            : "";
        UpdateStatus($"已采集「{TemplateKeys.NameOf(key)}」" +
            (area
                ? $"，区域 {rect.Width}x{rect.Height}" + (anchored ? "，已锚定增幅按钮" : "，未锚定（用绝对坐标）")
                : where));
    }

    /// <summary>采集区域时在同一屏找增幅按钮，记录相对偏移；失败则保留绝对坐标。</summary>
    private bool TryAnchorRegion(Rectangle rect, string label, bool level)
    {
        try
        {
            string path = TemplateKeys.PathOf(TemplateKeys.Amplify);
            if (!File.Exists(path))
            {
                Logger.Info($"锚定{label}：未采集增幅按钮，暂用绝对坐标");
                return false;
            }
            using var tpl = new Bitmap(path);
            var v = ScreenCapture.Bounds;
            using var screen = ScreenCapture.Capture();
            using var scope = MatchScope.Open(screen);
            if (scope.Image == null)
            {
                Logger.Info($"锚定{label}：没找到游戏窗口，暂用绝对坐标");
                return false;
            }
            var match = scope.Map(TemplateMatcher.Find(scope.Image, tpl, _config.MatchThreshold));
            if (match == null)
            {
                Logger.Info($"锚定{label}：未匹配到增幅按钮（最佳 {TemplateMatcher.LastBestScore:P0}），暂用绝对坐标");
                return false;
            }
            var center = new Point(match.Value.Center.X + v.X, match.Value.Center.Y + v.Y);
            if (level)
            {
                _config.SetLevelAnchor(rect, center, tpl.Width);
                Logger.Info($"锚定{label}：偏移 {_config.LevelAnchorDx:F3}/{_config.LevelAnchorDy:F3} × 按钮宽 {tpl.Width}");
            }
            else
            {
                _config.SetNoticeAnchor(rect, center, tpl.Width);
                Logger.Info($"锚定{label}：偏移 {_config.NoticeAnchorDx:F3}/{_config.NoticeAnchorDy:F3} × 按钮宽 {tpl.Width}");
            }
            return true;
        }
        catch (Exception ex)
        {
            Logger.Error("AnchorRegion_" + label, ex);
            return false;
        }
    }

    private void ClearTemplate(string key)
    {
        if (_engine.Running) return;
        try
        {
            string path = TemplateKeys.PathOf(key);
            if (File.Exists(path)) File.Delete(path);
            if (key == TemplateKeys.Level)
            {
                _config.SetLevelRect(Rectangle.Empty);
                _config.ClearLevelAnchor();
            }
            if (key == TemplateKeys.Notice)
            {
                _config.SetNoticeRect(Rectangle.Empty);
                _config.ClearNoticeAnchor();
            }
            if (key == TemplateKeys.Amplify)
            {
                _config.ClearLevelAnchor();
                _config.ClearNoticeAnchor();
            }
            _config.ForgetSpot(key);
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
            UpdateStatus("请先采集：" + names);
            MessageBox.Show("请先采集：" + names, "无法开始", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        bool canReadLevel = _config.UseOcr && _config.LevelW >= 8 && LevelReader.Available;
        if (!canReadLevel)
        {
            const string levelTip = "请采集「等级区域」，并确保系统识别功能可用。";
            UpdateStatus(levelTip);
            MessageBox.Show(levelTip, "无法读取等级", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        string runDetail = $"目标 +{_config.TargetLevel}，共 {_config.EquipmentCount} 件。";
        UpdateStatus("运行中，正在识别屏幕…", runDetail);
        RunLogger.Start(_config.TargetLevel, _config.EquipmentCount);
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
        RunLogger.Stop();
        UpdateStatus("正在停止…");
        lblState.Text = "运行中 · 正在停止";
        _overlay?.UpdateText("自动增幅 · 正在停止", false);
    }

    private void Engine_State(string text)
    {
        RunLogger.State(text);
        InvokeUiSync(() =>
        {
            lblState.Text = "运行中 · " + text;
            lblStatus.Text = text;
            _overlay?.UpdateText("自动增幅 · " + text, true);
        });
    }

    private void Engine_Progress(int index, int total, string result, int level)
    {
        RunLogger.Progress(index, total, result, level);
        InvokeUiSync(() =>
        {
            lblDetail.Text = $"第 {index}/{total} 件 · {result} · 当前 +{level} / 目标 +{_config.TargetLevel}";
            _overlay?.UpdateText($"自动增幅 · 第 {index}/{total} 件 · +{level}", true);
        });
    }

    private void Engine_Finished(bool success, string message)
    {
        RunLogger.Finish(success, message);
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
        lblHotkeyHint.Text = $"按 {_config.StartHotkey} 开始 / {_config.StopHotkey} 停止，随时可暂停。";
        numTarget.Enabled = numEquip.Enabled = !running;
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

    /// <summary>
    /// 状态栏同步刷新：用同步 Invoke 强制 UI 立即处理，避免 BeginInvoke 排队导致
    /// 「界面上已点完，状态栏才慢慢跟上」。工作线程短阻塞到 UI 处理完，换来状态与动作同步。
    /// </summary>
    private void InvokeUiSync(Action action)
    {
        if (IsDisposed || !IsHandleCreated) return;
        try { Invoke(action); }
        catch (Exception ex) { Logger.Error("InvokeUiSync", ex); }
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

    /// <summary>点采集项前的 ?，预览该项的示例图（图嵌入 EXE，文件名 = 模板 key.png）。</summary>
    private void ShowHelpImage(string key, string displayName)
    {
        using var form = new ImagePreviewForm(key, displayName);
        form.ShowDialog(this);
    }

    /// <summary>打开日志目录（不存在则创建），供查看运行日志与 error.log。</summary>
    private void OpenLogsFolder()
    {
        try
        {
            string dir = RunLogger.LogDir;
            Directory.CreateDirectory(dir);
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = "explorer.exe",
                Arguments = "\"" + dir + "\"",
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            MessageBox.Show("无法打开日志目录：" + ex.Message, "查看日志",
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    /// <summary>点输入框以外的任何地方，都把焦点收走，避免蓝框一直亮着。</summary>
    private void BindFocusRelease(Control root)
    {
        foreach (Control child in root.Controls)
        {
            if (child is AntInput || child is AntSelect || child == _focusSink) continue;
            child.MouseDown += (_, _) =>
            {
                if (ActiveControl is AntInput || ActiveControl is TextBox) _focusSink.Focus();
            };
            BindFocusRelease(child);
        }
    }

    /// <summary>不可见的焦点接收器，用于让输入控件失焦。</summary>
    private sealed class FocusSink : Control
    {
        public FocusSink()
        {
            SetStyle(ControlStyles.Selectable, true);
            TabStop = false;
            Size = new Size(1, 1);
            Location = new Point(-100, -100);
        }

        protected override void OnPaint(PaintEventArgs e) { }
    }
}
