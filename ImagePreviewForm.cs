namespace DnfAutoUp;

/// <summary>采集示例图预览：图嵌入 EXE 内置资源，只读展示，使用者无法更改。</summary>
internal sealed class ImagePreviewForm : Form
{
    private const int WinW = 588;
    private const int WinH = 500;

    private readonly string _fileName;
    private readonly string _title;

    private PictureBox? _picture;
    private MemoryStream? _imageStream;

    public ImagePreviewForm(string key, string displayName)
    {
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
        // MSBuild 会把目录名 help-images 规范化为 help_images；
        // 资源名如 DnfAutoUp.help_images.amplify.png，这里只按 key 文件名后缀匹配。
        string suffix = "." + _fileName;
        var asm = typeof(ImagePreviewForm).Assembly;
        string? resource = asm.GetManifestResourceNames()
            .FirstOrDefault(n => n.EndsWith(suffix, StringComparison.OrdinalIgnoreCase));

        if (resource == null)
        {
            MarkMissing();
            return;
        }

        try
        {
            using var stream = asm.GetManifestResourceStream(resource);
            if (stream == null) { MarkMissing(); return; }
            _imageStream = new MemoryStream();
            stream.CopyTo(_imageStream);
            _imageStream.Position = 0;
            _picture!.Image = Image.FromStream(_imageStream);
        }
        catch (Exception)
        {
            MarkMissing();
        }
    }

    private void MarkMissing()
    {
        _picture!.Visible = false;
        var tip = new Label
        {
            Text = "暂无示例图",
            AutoSize = true,
            Font = AntStyle.GetFont(10f),
            ForeColor = AntStyle.TextSec,
            Location = new Point(24, 200)
        };
        Controls.Add(tip);
    }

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
