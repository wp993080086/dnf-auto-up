namespace DnfAutoUp;

/// <summary>采集示例图预览：只读展示，图片不存在时给出配置提示。</summary>
internal sealed class ImagePreviewForm : Form
{
    private const int WinW = 588;
    private const int WinH = 500;

    private readonly string _dir;
    private readonly string _fileName;
    private readonly string _title;

    private PictureBox? _picture;
    private Label? _message;
    private Label? _fileNameLabel;
#if DEBUG
    private Button? _openDir;
#endif
    private MemoryStream? _imageStream;

    public ImagePreviewForm(string key, string displayName, string dir)
    {
        _dir = dir;
        _fileName = key + ".png";
        _title = displayName + " · 采集示例";

        Text = _title;
        Font = AntStyle.GetFont(9f);
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = false;
        BackColor = Color.White;

        BuildUi();
        LoadImage();
    }

    private void BuildUi()
    {
        var head = new Label
        {
            Text = _title,
            AutoSize = true,
            Font = AntStyle.GetFont(11f, FontStyle.Bold),
            ForeColor = AntStyle.TextPri,
            BackColor = Color.Transparent,
            Location = new Point(14, 12)
        };
        Controls.Add(head);

        _picture = new PictureBox
        {
            Location = new Point(14, 40),
            Size = new Size(560, 360),
            SizeMode = PictureBoxSizeMode.Zoom,
            BackColor = Color.FromArgb(250, 250, 250),
            BorderStyle = BorderStyle.FixedSingle
        };
        Controls.Add(_picture);

        _message = new Label
        {
            Location = new Point(14, 408),
            Size = new Size(560, 18),
            Font = Font,
            ForeColor = AntStyle.TextTertiary,
            BackColor = Color.Transparent
        };
        Controls.Add(_message);

        _fileNameLabel = new Label
        {
            Location = new Point(14, 430),
            Size = new Size(560, 18),
            Font = AntStyle.GetFont(9f, FontStyle.Bold),
            ForeColor = AntStyle.Primary,
            BackColor = Color.Transparent
        };
        Controls.Add(_fileNameLabel);

#if DEBUG
        _openDir = new Button
        {
            Text = "打开图片目录",
            Location = new Point(14, 458),
            Size = new Size(120, 28),
            FlatStyle = FlatStyle.Flat,
            BackColor = Color.White,
            ForeColor = AntStyle.Primary,
            Cursor = Cursors.Hand
        };
        _openDir.FlatAppearance.BorderColor = AntStyle.Border;
        _openDir.Click += (_, _) => OpenFolder();
        Controls.Add(_openDir);
        var dirTip = new ToolTip();
        dirTip.SetToolTip(_openDir, _dir);
#endif

        var close = new Button
        {
            Text = "关闭",
            Location = new Point(454, 458),
            Size = new Size(120, 28),
            FlatStyle = FlatStyle.Flat,
            BackColor = AntStyle.Primary,
            ForeColor = Color.White,
            Cursor = Cursors.Hand
        };
        close.FlatAppearance.BorderSize = 0;
        close.Click += (_, _) => Close();
        Controls.Add(close);

        ClientSize = new Size(WinW, WinH);
    }

    private void LoadImage()
    {
        string path = Path.Combine(_dir, _fileName);
        if (!File.Exists(path))
        {
            ShowMissing("未找到示例图，请按下面的文件名把图片放进 help-images 目录：");
            return;
        }

        try
        {
            // 用副本加载，避免锁定文件导致用户无法替换图片；流需与 Image 同生命周期
            _imageStream = new MemoryStream(File.ReadAllBytes(path));
            _picture!.Image = Image.FromStream(_imageStream);
            _message!.Text = "替换图片后，重新点「?」即可刷新。";
            _fileNameLabel!.Text = _fileName;
#if DEBUG
            _openDir!.Visible = false;
#endif
        }
        catch (Exception ex)
        {
            ShowMissing("图片读取失败，请换一张图片重试：" + ex.Message);
        }
    }

    private void ShowMissing(string message)
    {
        _picture!.Visible = false;
        _message!.Text = message;
        _fileNameLabel!.Text = _fileName;
#if DEBUG
        _openDir!.Visible = true;
#endif
    }

#if DEBUG
    private void OpenFolder()
    {
        try
        {
            Directory.CreateDirectory(_dir);
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = "explorer.exe",
                Arguments = "\"" + _dir + "\"",
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "无法打开目录：" + ex.Message, _title, MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }
#endif

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _picture?.Image?.Dispose();
            _imageStream?.Dispose();
        }
        base.Dispose(disposing);
    }
}
