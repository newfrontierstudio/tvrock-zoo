using System.Diagnostics;
using System.IO.Compression;
using System.Net.Http;
using System.Text.Json;
using Microsoft.Win32;
namespace TsScheduler;

// The Suite tab lists the Zoo suite products. A product that is already
// installed gets a 起動 button; one that is not gets インストール, which
// downloads the latest GitHub release (the Setup exe, or the portable zip
// for Aster) and starts it. The hosting product itself is shown as
// このアプリ.
internal sealed partial class MainForm
{
    static readonly Color SuiteBack=Color.FromArgb(185,228,221);
    static readonly Color SuiteButtonBack=Color.FromArgb(205,234,230);
    static readonly Color SuiteTextDark=Color.FromArgb(39,75,82);
    static readonly Color SuiteTextGray=Color.FromArgb(128,128,128);

    sealed record SuiteProduct(string Key,string Name,string Description,string Repo,string Icon,string Keyword,string[] Candidates,bool ZipInstall);
    sealed class SuiteRow
    {
        internal required SuiteProduct Product;
        internal required Button Button;
        internal required Label Version;
        internal string? Exe;
    }
    readonly List<SuiteRow> _suiteRows=[];
    FlowLayoutPanel? _suiteBody;

    static SuiteProduct[] SuiteCatalog=>
    [
        new("zoo","ZOOstudio","番組表、録画予約、おすすめ。","zoostudio","zoo.png","ZOOstudio",[@"ZOOstudioPre\ZOOstudio.exe",@"ZOOstudio\ZOOstudio.exe"],false),
        new("tvrock","TVRock Zoo","このアプリです。TVRock の番組表と予約を扱います。","tvrock-zoo","tvrock.png","TVRock",[@"TVRockZoo\TVRockZoo.exe",@"TVRock Zoo\TVRockZoo.exe",@"TVRockZoo\TsScheduler.exe"],false),
        new("inferno","Inferno Studio","映像編集。マルチトラックと、クリップ単位のカラコレ。","inferno-studio","inferno.png","Inferno",[@"Inferno\Inferno.exe",@"Inferno Studio\Inferno.exe",@"Inferno\inferno.exe"],false),
        new("stone","stone","映像素材に特化した高速のブラウザ。","stone","stone.png","stone",[@"stone\stone.exe",@"Stone\stone.exe"],false),
        new("aster","Aster","VST ホスト。VST プラグインを読み込んで使います。","aster","aster.png","Aster",[@"AsterHost\Aster Host.exe",@"AsterHost\AsterHost.exe",@"AsterHost\Aster.exe",@"Aster\Aster.exe"],true),
    ];

#if TVROCK_ZOO
    string SuiteSelfKey=>"tvrock";
#else
    string SuiteSelfKey=>StudioBackend!=null?"zoo":"tvrock";
#endif

    void InitializeSuiteTab()
    {
        var page=new TabPage("Suite"){BackColor=SuiteBack};
        _tabs.TabPages.Insert(3,page);
        var body=new FlowLayoutPanel{Dock=DockStyle.Fill,FlowDirection=FlowDirection.TopDown,WrapContents=false,AutoScroll=true,Padding=new Padding(0),BackColor=SuiteBack};
        page.Controls.Add(body);
        InitializeSuite(page,body);
    }

    void InitializeSuite(TabPage page,FlowLayoutPanel body)
    {
        body.BackColor=SuiteBack;
        _suiteBody=body;
        bool firstRow=true;
        foreach(var product in SuiteCatalog)
        {
            if(!firstRow)body.Controls.Add(new Panel{Height=1,Width=760,Margin=new Padding(0),BackColor=Color.FromArgb(167,216,207)});
            firstRow=false;
            var row=new Panel{Height=164,Width=760,Margin=new Padding(0),BackColor=SuiteBack};
            var picture=new PictureBox{Location=new Point(26,18),Size=new Size(128,128),SizeMode=PictureBoxSizeMode.Zoom,BackColor=Color.Transparent};
            var icon=SuiteIcon(product.Icon);
            if(icon!=null)picture.Image=icon;
            row.Controls.Add(picture);
            var name=new Label{Text=product.Name,AutoSize=true,Location=new Point(176,40),Font=new Font(Font.FontFamily,13,FontStyle.Bold),ForeColor=Color.White};
            row.Controls.Add(name);
            var version=new Label{AutoSize=true,Location=new Point(176,74),ForeColor=SuiteTextDark};
            row.Controls.Add(version);
            var description=new Label{Text=product.Description,AutoSize=true,Location=new Point(176,100),ForeColor=SuiteTextDark,MaximumSize=new Size(560,0)};
            row.Controls.Add(description);
            var buttonFont=new Font(Font.FontFamily,10.5f);
            var button=new Button{Text="インストール",FlatStyle=FlatStyle.Flat,BackColor=SuiteButtonBack,ForeColor=SuiteTextGray,Font=buttonFont,Anchor=AnchorStyles.Top|AnchorStyles.Right};
            button.FlatAppearance.BorderSize=0;
            SizeSuiteButton(button);
            button.Location=new Point(row.Width-button.Width-50,(row.Height-button.Height)/2);
            row.Controls.Add(button);
            var entry=new SuiteRow{Product=product,Button=button,Version=version};
            button.Click+=async(_,_)=>await SuiteButtonClicked(entry);
            _suiteRows.Add(entry);
            body.Controls.Add(row);
        }
        body.SizeChanged+=(_,_)=>{if(_suiteBody==null)return;foreach(Control c in _suiteBody.Controls)c.Width=Math.Max(420,_suiteBody.ClientSize.Width);};
        page.VisibleChanged+=(_,_)=>{if(page.Visible)RefreshSuiteRows();};
        RefreshSuiteRows();
    }

    void RefreshSuiteRows()
    {
        foreach(var row in _suiteRows)
        {
            if(row.Product.Key==SuiteSelfKey)
            {
                row.Exe=null;
                row.Version.Text=SuiteSelfVersion();
                row.Button.Text="このアプリ";
                SizeSuiteButton(row.Button);
                row.Button.Enabled=false;
                continue;
            }
            row.Exe=SuiteDetectExe(row.Product);
            row.Version.Text=row.Exe!=null?SuiteVersionOf(row.Exe):"";
            row.Button.Text=row.Exe!=null?"起動":"インストール";
            SizeSuiteButton(row.Button);
            row.Button.Enabled=true;
        }
    }

    // The Suite buttons carry their text at a fixed font, so size them from
    // the measured text instead of a fixed box: at 150% DPI the measured
    // text is in physical pixels, and a hard-coded width clipped
    // 「インストール」. Re-measured whenever the text changes.
    static void SizeSuiteButton(Button button)
    {
        using var graphics=button.CreateGraphics();
        var measured=TextRenderer.MeasureText(graphics,button.Text,button.Font,Size.Empty,TextFormatFlags.NoPadding);
        int width=Math.Max(128,measured.Width+44);
        int height=Math.Max(button.Height,measured.Height+24);
        button.Size=new Size(width,height);
        if(button.Parent!=null)button.Left=Math.Max(0,button.Parent.ClientSize.Width-width-50);
    }

    string SuiteSelfVersion()
    {
        try
        {
            string exe=Process.GetCurrentProcess().MainModule?.FileName??"";
            return exe.Length>0?SuiteVersionOf(exe):"";
        }
        catch{return "";}
    }

    static string SuiteVersionOf(string exe)
    {
        try
        {
            var info=FileVersionInfo.GetVersionInfo(exe);
            string s=(info.ProductVersion??info.FileVersion??"").Trim();
            int plus=s.IndexOf('+');
            if(plus>0)s=s[..plus];
            return s;
        }
        catch{return "";}
    }

    string? SuiteDetectExe(SuiteProduct product)
    {
        string programs=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Programs");
        foreach(string rel in product.Candidates)
        {
            string full=Path.Combine(programs,rel);
            if(File.Exists(full))return full;
        }
        return SuiteRegistryExe(product.Keyword);
    }

    // Whole-token match only: a plain substring search for "Aster" also
    // hits "Mastering" (TMPGEnc Video Mastering Works), which sent the
    // Suite row to the wrong product in 0.9.37.
    static bool SuiteKeywordHit(string text,string keyword)
    {
        int i=0;
        while(i<text.Length)
        {
            while(i<text.Length&&!(char.IsLetterOrDigit(text[i])||text[i]=='_'||text[i]=='.'))i++;
            int start=i;
            while(i<text.Length&&(char.IsLetterOrDigit(text[i])||text[i]=='_'||text[i]=='.'))i++;
            if(i>start&&string.Equals(text[start..i],keyword,StringComparison.OrdinalIgnoreCase))return true;
        }
        return false;
    }

    static string? SuiteRegistryExe(string keyword)
    {
        try
        {
            foreach(var root in new[]{Registry.CurrentUser,Registry.LocalMachine})
            foreach(string sub in new[]{@"Software\Microsoft\Windows\CurrentVersion\Uninstall",@"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall"})
            {
                using var key=root.OpenSubKey(sub);
                if(key==null)continue;
                foreach(string name in key.GetSubKeyNames())
                {
                    using var item=key.OpenSubKey(name);
                    if(item==null)continue;
                    string display=item.GetValue("DisplayName") as string??"";
                    if(!SuiteKeywordHit(display,keyword))continue;
                    string icon=(item.GetValue("DisplayIcon") as string??"").Split(',')[0].Trim().Trim('"');
                    if(icon.EndsWith(".exe",StringComparison.OrdinalIgnoreCase)&&File.Exists(icon))return icon;
                    string location=item.GetValue("InstallLocation") as string??"";
                    if(location.Length>0&&Directory.Exists(location))
                    {
                        var exes=Directory.EnumerateFiles(location,"*.exe").ToList();
                        string? hit=exes.FirstOrDefault(e=>SuiteKeywordHit(Path.GetFileNameWithoutExtension(e),keyword))
                            ??exes.OrderByDescending(e=>new FileInfo(e).Length).FirstOrDefault();
                        if(hit!=null)return hit;
                    }
                }
            }
        }
        catch{}
        return null;
    }

    static Image? SuiteIcon(string name)
    {
        try
        {
            var assembly=typeof(MainForm).Assembly;
            string? resource=assembly.GetManifestResourceNames().FirstOrDefault(n=>n.EndsWith(".SuiteIcons."+name,StringComparison.OrdinalIgnoreCase));
            if(resource==null)return null;
            using var stream=assembly.GetManifestResourceStream(resource);
            if(stream==null)return null;
            using var image=Image.FromStream(stream);
            return new Bitmap(image);
        }
        catch{return null;}
    }

    async Task SuiteButtonClicked(SuiteRow row)
    {
        if(row.Exe!=null)
        {
            try{Process.Start(new ProcessStartInfo(row.Exe){UseShellExecute=true,WorkingDirectory=Path.GetDirectoryName(row.Exe)!});}
            catch(Exception e){MessageBox.Show(this,e.Message,row.Product.Name);}
            return;
        }
        row.Button.Enabled=false;
        row.Button.Text="取得中…";
        try
        {
            using var http=new HttpClient();
            http.DefaultRequestHeaders.UserAgent.ParseAdd("ZOOstudio-Suite");
            string json=await http.GetStringAsync($"https://api.github.com/repos/newfrontierstudio/{row.Product.Repo}/releases/latest");
            string? url=null,fileName=null;
            using(var doc=JsonDocument.Parse(json))
            {
                foreach(var asset in doc.RootElement.GetProperty("assets").EnumerateArray())
                {
                    string n=asset.GetProperty("name").GetString()??"";
                    bool hit=row.Product.ZipInstall
                        ? n.EndsWith("-win-x64.zip",StringComparison.OrdinalIgnoreCase)
                        : n.Contains("Setup",StringComparison.OrdinalIgnoreCase)&&n.EndsWith(".exe",StringComparison.OrdinalIgnoreCase);
                    if(hit){url=asset.GetProperty("browser_download_url").GetString();fileName=n;break;}
                }
            }
            if(url==null||fileName==null)throw new InvalidOperationException("配布ファイルが見つかりませんでした。");
            row.Button.Text="ダウンロード中…";
            string temp=Path.Combine(Path.GetTempPath(),fileName);
            await File.WriteAllBytesAsync(temp,await http.GetByteArrayAsync(url));
            if(row.Product.ZipInstall)
            {
                string dest=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Programs","AsterHost");
                Directory.CreateDirectory(dest);
                ZipFile.ExtractToDirectory(temp,dest,true);
            }
            else
            {
                Process.Start(new ProcessStartInfo(temp){UseShellExecute=true});
            }
        }
        catch(Exception e)
        {
            MessageBox.Show(this,e.Message,row.Product.Name);
        }
        finally
        {
            RefreshSuiteRows();
        }
    }
}
