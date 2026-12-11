using System.Drawing.Drawing2D;
namespace TsScheduler;

internal sealed class ModernButton : Button
{
    internal bool Primary;
    bool hover, pressed;
    internal ModernButton()
    {
        FlatStyle = FlatStyle.Flat;
        FlatAppearance.BorderSize = 0;
        AutoSize = true;
        Cursor = Cursors.Hand;
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
    }
    public override Size GetPreferredSize(Size proposedSize)
    {
        var text = TextRenderer.MeasureText(Text, Font, Size.Empty, TextFormatFlags.SingleLine);
        int padX = (int)Math.Round(text.Height * 1.0);
        int padY = (int)Math.Round(text.Height * 0.42);
        return new Size(text.Width + padX * 2, text.Height + padY * 2 + 2);
    }
    protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { hover = false; pressed = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnMouseDown(MouseEventArgs e) { pressed = true; Invalidate(); base.OnMouseDown(e); }
    protected override void OnMouseUp(MouseEventArgs e) { pressed = false; Invalidate(); base.OnMouseUp(e); }
    protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
    protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }
    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using (var bg = new SolidBrush(Parent?.BackColor ?? BackColor)) g.FillRectangle(bg, ClientRectangle);
        var rect = new RectangleF(0.5f, 0.5f, Width - 1f, Height - 1f);
        float radius = Math.Min(Height * 0.30f, Height / 2f);
        Color fill = Primary
            ? (pressed ? Color.FromArgb(31, 84, 196) : hover ? Color.FromArgb(58, 116, 240) : Color.FromArgb(47, 104, 232))
            : (pressed ? Color.FromArgb(226, 232, 242) : hover ? Color.FromArgb(238, 242, 248) : Color.White);
        using var path = RoundedPath(rect, radius);
        using (var brush = new SolidBrush(fill)) g.FillPath(brush, path);
        if (!Primary) using (var pen = new Pen(Color.FromArgb(205, 214, 226))) g.DrawPath(pen, path);
        if (Focused && ShowFocusCues)
        {
            var inner = RectangleF.Inflate(rect, -2.5f, -2.5f);
            using var innerPath = RoundedPath(inner, Math.Max(radius - 2.5f, 1f));
            using var pen = new Pen(Primary ? Color.FromArgb(170, 198, 255) : Color.FromArgb(120, 155, 215));
            g.DrawPath(pen, innerPath);
        }
        TextRenderer.DrawText(g, Text, Font, ClientRectangle,
            Primary ? Color.White : Color.FromArgb(31, 42, 55),
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
    }
    static GraphicsPath RoundedPath(RectangleF bounds, float radius)
    {
        var path = new GraphicsPath();
        float d = Math.Min(radius * 2, Math.Min(bounds.Width, bounds.Height));
        if (d <= 0) { path.AddRectangle(bounds); return path; }
        path.AddArc(bounds.Left, bounds.Top, d, d, 180, 90);
        path.AddArc(bounds.Right - d, bounds.Top, d, d, 270, 90);
        path.AddArc(bounds.Right - d, bounds.Bottom - d, d, d, 0, 90);
        path.AddArc(bounds.Left, bounds.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }
}

internal sealed class SetupDialog : Form
{
    readonly TextBox folder = new() { Dock = DockStyle.Fill, BorderStyle = BorderStyle.FixedSingle };
    readonly TextBox address = new() { Dock = DockStyle.Fill, BorderStyle = BorderStyle.FixedSingle };
    readonly Label detectionStatus = new() { AutoSize = true, Dock = DockStyle.Fill, ForeColor = Color.FromArgb(47, 104, 232) };
    internal SetupDialog(Func<bool>? canSave=null)
    {
        Text = "TVRock Zoo — 接続設定";
        Font = new Font("Meiryo UI", 10);
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(720, 430);
        StartPosition = FormStartPosition.CenterScreen;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false; MinimizeBox = false;
        BackColor = Color.FromArgb(247, 249, 252);
        var config = ReadForSetup().Active;
        folder.Text = config.Folder; address.Text = config.Url;
        if (folder.Text.Length == 0) {
            foreach (var process in System.Diagnostics.Process.GetProcessesByName("TVRock"))
                using (process) try {
                    var candidate = Path.GetDirectoryName(process.MainModule?.FileName);
                    if (candidate != null && File.Exists(Path.Combine(candidate,"tvrock.sch"))) { folder.Text = candidate; break; }
                } catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) { }
        }
        var detect = new ModernButton { Text = "TvRock設定を読み込む" };
        void ReadTvRockSettings(bool showMissing)
        {
            var found = TvRockSetupDiscovery.Detect(folder.Text);
            if (found is null)
            {
                detectionStatus.Text = showMissing ? "TvRockの設定を検出できません。フォルダーと起動状態を確認してください。" : "";
                return;
            }
            if (folder.Text.Length == 0) folder.Text = found.Folder;
            if (found.Url is not null)
            {
                address.Text = found.Url;
                detectionStatus.Text = found.Message;
            }
            else detectionStatus.Text = found.Message;
        }
        detect.Click += (_, _) => ReadTvRockSettings(showMissing: true);
        bool savedAddressIsLocal = Uri.TryCreate(address.Text, UriKind.Absolute, out var savedUrl) && savedUrl.IsLoopback;
        bool savedAddressIsMissing = !Uri.TryCreate(address.Text, UriKind.Absolute, out _);
        if (savedAddressIsLocal || folder.Text.Length == 0 && savedAddressIsMissing)
            ReadTvRockSettings(showMissing: false);
        var browse = new ModernButton { Text = "参照" };
        browse.Click += (_, _) => { using var picker = new FolderBrowserDialog(); if (picker.ShowDialog(this) == DialogResult.OK) folder.Text = picker.SelectedPath; };
        var save = new ModernButton { Text = "保存して続ける", Primary = true };
        save.Click += (_, _) => {
                        TsRecommend.ConnectionProfiles profiles;TsRecommend.ConnectionProfile updated;
            try{if(canSave!=null&&!canSave())throw new InvalidOperationException("予約処理が終了してから設定を保存してください。");profiles=ReadForSetup();updated=UpdateProfile(profiles,folder.Text.Trim(),address.Text);}catch(Exception error){MessageBox.Show(this,error.Message,"接続設定");return;}
            try{updated.Validate();}catch(Exception error){MessageBox.Show(this,error.Message,"接続設定");return;}
            try { if(File.Exists(TsRecommend.ConnectionProfiles.FilePath))File.Copy(TsRecommend.ConnectionProfiles.FilePath,TsRecommend.ConnectionProfiles.FilePath+".before-setup",true);profiles.Save(); DialogResult = DialogResult.OK; Close(); } catch (Exception e) { MessageBox.Show(this, e.Message); }
        };
        var cancel = new ModernButton { Text = "キャンセル", DialogResult = DialogResult.Cancel };

        Label Caption(string text) => new() { Text = text, AutoSize = true, Font = new Font("Meiryo UI", 10, FontStyle.Bold), ForeColor = Color.FromArgb(31, 42, 55), Margin = new Padding(0, 0, 0, 4) };
        TableLayoutPanel FieldRow(Control field, Control button)
        {
            var row = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = new Padding(0, 0, 0, 14) };
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            row.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            field.Margin = new Padding(0, 0, 8, 0);
            button.Margin = new Padding(0);
            row.Controls.Add(field, 0, 0);
            row.Controls.Add(button, 1, 0);
            return row;
        }
        var note = new Label { AutoSize = true, Dock = DockStyle.Fill, ForeColor = Color.FromArgb(90, 107, 124), Margin = new Padding(0, 6, 0, 0), Text = "①TVRockフォルダーを選びます（起動中なら自動検出）。\n②「TvRock設定を読み込む」でアカウントとポートからURLを入力できます。別PCの録画サーバーはそのPCのURLを指定してください。\n③URLを確認して「保存して続ける」。設定のやり直しでも、録画ファイルとTVRockの予約は変更しません。\nZooの設定保存先：%LOCALAPPDATA%\\TVRockZoo" };
        var buttonBar = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft, WrapContents = false, Margin = new Padding(0, 16, 0, 0), AutoSize = true };
        save.Margin = new Padding(0);
        cancel.Margin = new Padding(0, 0, 8, 0);
        buttonBar.Controls.Add(save);
        buttonBar.Controls.Add(cancel);

        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(24, 20, 24, 20), ColumnCount = 1, RowCount = 7 };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        for (int i = 0; i < 7; i++) layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.Controls.Add(Caption("TVRockフォルダー"), 0, 0);
        layout.Controls.Add(FieldRow(folder, browse), 0, 1);
        layout.Controls.Add(Caption("TVRock Web URL"), 0, 2);
        layout.Controls.Add(FieldRow(address, detect), 0, 3);
        layout.Controls.Add(detectionStatus, 0, 4);
        layout.Controls.Add(note, 0, 5);
        layout.Controls.Add(buttonBar, 0, 6);
        Controls.Add(layout);
        AcceptButton = save;
        CancelButton = cancel;
    }
        internal static TsRecommend.ConnectionProfiles ReadForSetup(){try{return TsRecommend.ConnectionProfiles.Read();}catch(Exception e)when(e is System.Text.Json.JsonException or InvalidDataException or IOException or UnauthorizedAccessException){return new();}}
    internal static TsRecommend.ConnectionProfile UpdateProfile(TsRecommend.ConnectionProfiles profiles,string folder,string address)
    {
        var previous=profiles.Active;var updated=new TsRecommend.ConnectionProfile{Id=previous.Id,Name=previous.Name,Folder=folder,Url=TsRecommend.ConnectionProfile.Normalize(address)};updated.Validate();
        if(previous.Folder.Length>0&&!previous.Folder.Equals(updated.Folder,StringComparison.OrdinalIgnoreCase)){updated.Id=Guid.NewGuid().ToString("N");profiles.Profiles.Add(updated);}else profiles.Profiles[profiles.Profiles.FindIndex(p=>p.Id==previous.Id)]=updated;profiles.ActiveId=updated.Id;return updated;
    }
    internal static bool EnsureConfigured(bool force=false)
    {
        if(!force)try{TsRecommend.ConnectionProfiles.Current.Active.Validate();return true;}catch(Exception error) when(error is System.Text.Json.JsonException or InvalidDataException or IOException or UnauthorizedAccessException or UriFormatException){}
        using var dialog = new SetupDialog();
        if (dialog.ShowDialog() != DialogResult.OK) return false;
        // Reload the saved configuration before creating the main window.
        Application.Restart();
        return false;
    }
}
