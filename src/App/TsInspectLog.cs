namespace TsScheduler;

// Hermes 0.1.164 inspect log, ported for TVRock Zoo 1.3.7.
// Read-only TS packet check: null / TEI / continuity counter.
internal static class TsInspectLog
{
    internal sealed record Result(long Packets,long NullPackets,long Tei,long CcDiscontinuities,long SyncErrors,long Bytes);
    internal static Result Inspect(string path)
    {
        long packets=0,nulls=0,tei=0,cc=0,sync=0;
        var lastCc=new Dictionary<int,int>();
        using var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite);
        var buffer=new byte[188*4096];int carry=0;
        int read;
        while((read=stream.Read(buffer,carry,buffer.Length-carry))>0)
        {
            int total=carry+read;int offset=0;
            while(total-offset>=188)
            {
                if(buffer[offset]!=0x47){sync++;offset++;continue;}
                int pid=((buffer[offset+1]&0x1F)<<8)|buffer[offset+2];
                if((buffer[offset+1]&0x80)!=0)tei++;
                if(pid==0x1FFF)nulls++;
                int afc=(buffer[offset+3]>>4)&3;
                int counter=buffer[offset+3]&0x0F;
                if(afc is 1 or 3)
                {
                    if(lastCc.TryGetValue(pid,out int last)&&counter!=last&&counter!=((last+1)&0x0F))cc++;
                    lastCc[pid]=counter;
                }
                packets++;offset+=188;
            }
            carry=total-offset;
            if(carry>0)Array.Copy(buffer,offset,buffer,0,carry);
        }
        return new(packets,nulls,tei,cc,sync,new FileInfo(path).Length);
    }
    internal static string LogPath(string tsPath,string folder)
    {
        string dir=string.IsNullOrWhiteSpace(folder)?Path.Combine(Path.GetDirectoryName(Path.GetFullPath(tsPath))!,"inspect-logs"):folder;
        return Path.Combine(dir,Path.GetFileName(tsPath)+".inspect.log");
    }
    internal static string WriteLog(string tsPath,string folder)
    {
        var result=Inspect(tsPath);
        string log=LogPath(tsPath,folder);
        Directory.CreateDirectory(Path.GetDirectoryName(log)!);
        double nullRatio=result.Packets>0?(double)result.NullPackets/result.Packets:0;
        File.WriteAllText(log,string.Join(Environment.NewLine,[
            "file="+Path.GetFileName(tsPath),
            "bytes="+result.Bytes,
            "packets="+result.Packets,
            "null="+result.NullPackets,
            "null_ratio="+nullRatio.ToString("F6",System.Globalization.CultureInfo.InvariantCulture),
            "tei="+result.Tei,
            "cc_discontinuities="+result.CcDiscontinuities,
            "sync_errors="+result.SyncErrors,
            "checked_at="+DateTimeOffset.Now.ToString("yyyy-MM-ddTHH:mm:sszzz"),""]));
        return log;
    }
    internal static string InspectFiles(IReadOnlyCollection<string> paths)
    {
        var targets=paths.Where(p=>p.EndsWith(".ts",StringComparison.OrdinalIgnoreCase)&&File.Exists(p)).ToArray();
        if(targets.Length==0)return "TSファイルを選択してください。";
        string folder=DisplayOptions.Current.InspectLogFolder??"";
        foreach(string path in targets)WriteLog(path,folder);
        return $"検査ログを出しました {targets.Length}件";
    }
}

internal sealed partial class MainForm
{
    void InitializeInspectLogSettings(FlowLayoutPanel body)
    {
        var toggle=new CheckBox{Text="検査ログを出す（録画済みTSを自動検査）",AutoSize=true,Checked=DisplayOptions.Current.InspectLogEnabled,Margin=new Padding(0,10,0,4)};
        body.Controls.Add(toggle);
        var row=new FlowLayoutPanel{AutoSize=true,WrapContents=true,Margin=new Padding(0,0,0,4)};
        var folder=new TextBox{Text=DisplayOptions.Current.InspectLogFolder??"",Width=420};
        var browse=new Button{Text="フォルダーを選ぶ",AutoSize=true};
        row.Controls.AddRange([new Label{Text="置き場所",AutoSize=true,Margin=new Padding(0,6,6,0)},folder,browse]);
        body.Controls.Add(row);
        body.Controls.Add(new Label{Text="空欄なら録画フォルダー内のinspect-logsフォルダーに出します。録画済み一覧の「選択ファイルを検査」でも出せます。",AutoSize=true,MaximumSize=new Size(650,0),Margin=new Padding(0,0,0,8)});
        void Save(){try{DisplayOptions.Current.InspectLogEnabled=toggle.Checked;DisplayOptions.Current.InspectLogFolder=folder.Text.Trim();DisplayOptions.Current.Save();}catch(Exception e){MessageBox.Show(this,e.Message,"検査ログ設定を保存できません");}}
        toggle.CheckedChanged+=(_,_)=>Save();
        folder.Leave+=(_,_)=>Save();
        browse.Click+=(_,_)=>{using var dialog=new FolderBrowserDialog{InitialDirectory=Directory.Exists(folder.Text)?folder.Text:""};if(dialog.ShowDialog(this)==DialogResult.OK){folder.Text=dialog.SelectedPath;Save();}};
        if(DisplayOptions.Current.InspectLogEnabled)_=Task.Run(AutoInspectRecent);
    }
    static void AutoInspectRecent()
    {
        try{
            string folder=DisplayOptions.Current.InspectLogFolder??"";
            int done=0;
            foreach(string dir in RecordingDestinations.Folders())
            {
                if(done>=5||!Directory.Exists(dir))continue;
                foreach(string path in Directory.EnumerateFiles(dir,"*.ts").OrderByDescending(File.GetLastWriteTime))
                {
                    if(done>=5)break;
                    var mtime=File.GetLastWriteTime(path);
                    if(mtime<DateTime.Now.AddHours(-48)||mtime>DateTime.Now.AddMinutes(-5))continue;
                    if(File.Exists(TsInspectLog.LogPath(path,folder)))continue;
                    try{TsInspectLog.WriteLog(path,folder);done++;}catch(IOException){}
                }
            }
        }catch(Exception e) when(e is IOException or UnauthorizedAccessException){}
    }
}
