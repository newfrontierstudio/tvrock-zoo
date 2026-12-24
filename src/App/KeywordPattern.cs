using System.Text.Json;
using TsRecommend;
namespace TsScheduler;

// Hermes 0.1.147 pattern semantics, ported for TVRock Zoo 1.3.7.
// TVRock itself has no pattern concept: Zoo filters candidates and, while
// running, switches pattern-out bookings to "do not record".
internal sealed record KeywordPatternRule(string Kind,string Weeks,int NDays,string Anchor)
{
    internal static readonly KeywordPatternRule None=new("","",0,"");
    internal bool IsNone=>Kind.Length==0||Kind=="weekly";
    internal string Label=>Kind switch{
        "biweekly"=>"隔週",
        "weekOfMonth"=>"第"+Weeks+"週",
        "everyNDays"=>NDays+"日ごと",
        "weekly"=>"毎週",
        _=>"—"};
    internal bool Matches(DateTimeOffset start)
    {
        if(IsNone)return true;
        var date=start.ToOffset(TimeSpan.FromHours(9)).Date;
        if(Kind=="weekOfMonth")
        {
            var weeks=Weeks.Split(',',StringSplitOptions.TrimEntries|StringSplitOptions.RemoveEmptyEntries)
                .Select(w=>int.TryParse(w,out int n)?n:0).Where(n=>n!=0).ToArray();
            if(weeks.Length==0)return true;
            int nth=(date.Day-1)/7+1;
            bool last=date.AddDays(7).Month!=date.Month;
            return weeks.Contains(nth)||(last&&weeks.Contains(-1));
        }
        if(!DateTime.TryParseExact(Anchor,"yyyy-MM-dd",System.Globalization.CultureInfo.InvariantCulture,System.Globalization.DateTimeStyles.None,out var anchor))return true;
        long diff=(date-anchor.Date).Days;
        if(Kind=="biweekly")return ((diff%14)+14)%14==0;
        if(Kind=="everyNDays")return NDays<=0||((diff%NDays)+NDays)%NDays==0;
        return true;
    }
    internal static KeywordPatternRule FromFields(Dictionary<string,string>? fields)
    {
        if(fields==null)return None;
        int.TryParse(fields.GetValueOrDefault("PATTERNNDAYS"),out int n);
        return new(fields.GetValueOrDefault("PATTERNKIND",""),fields.GetValueOrDefault("PATTERNWEEKS",""),n,fields.GetValueOrDefault("PATTERNANCHOR",""));
    }
    internal void WriteTo(Dictionary<string,string> fields)
    {
        fields["PATTERNKIND"]=Kind;fields["PATTERNWEEKS"]=Weeks;
        fields["PATTERNNDAYS"]=NDays.ToString(System.Globalization.CultureInfo.InvariantCulture);
        fields["PATTERNANCHOR"]=Anchor;
    }
}

internal static class KeywordPatternStore
{
    static string PathName(string home)=>Path.Combine(home,"keyword-patterns.json");
    internal static Dictionary<string,KeywordPatternRule> Load(string home)
    {
        try{
            if(ZooStorage.DurableJson.ReadOptional(PathName(home)) is not {} text)return [];
            return JsonSerializer.Deserialize<Dictionary<string,KeywordPatternRule>>(text)??[];
        }catch(Exception e) when(e is IOException or JsonException){return [];}
    }
    internal static void Save(string home,Dictionary<string,KeywordPatternRule> rules)
    {
        Directory.CreateDirectory(home);
        ZooStorage.DurableJson.Write(PathName(home),JsonSerializer.Serialize(rules.Where(p=>!p.Value.IsNone).ToDictionary(p=>p.Key,p=>p.Value)));
    }
}

internal sealed partial class MainForm
{
    bool _patternBusy,_patternFailed;DateTimeOffset _nextPatternCheck=DateTimeOffset.MinValue;
    void ApplyKeywordPatterns(List<KeywordEntry> keys)
    {
        var store=KeywordPatternStore.Load(RecommendationHome);
        foreach(var key in keys)
        {
            if(key.Fields==null)continue;
            if(store.TryGetValue(key.Id,out var rule))rule.WriteTo(key.Fields);
        }
    }
    async Task EnforceKeywordPattern()
    {
        if(_patternBusy||_patternFailed||_changingReservation||DateTimeOffset.Now<_nextPatternCheck)return;
        _nextPatternCheck=DateTimeOffset.Now.AddSeconds(60);
        var store=KeywordPatternStore.Load(RecommendationHome);
        if(store.Count==0)return;
        _patternBusy=true;
        try{
            var bookings=Data.Bookings(Path.Combine(RockFolder,"tvrock.sch"));
            int count=0;
            foreach(var booking in bookings.Where(b=>b.Enabled&&b.Start>DateTimeOffset.Now.AddMinutes(10)))
            {
                string id=booking.Fields.GetValueOrDefault("SEARCHID","");
                if(id.Length==0||!store.TryGetValue(id,out var rule)||rule.Matches(booking.Start))continue;
                await ChangeReservationEnabled(booking,false);count++;
            }
            if(count>0)_engineStatus.Text=$"パターン外の予約を録画しないにしました {count}件";
        }catch(Exception error){_patternFailed=true;Log("パターン適用を停止: "+error);_engineStatus.Text="パターン適用を停止しました。自動検索予約のパターンを確認してください。";}
        finally{_patternBusy=false;}
    }
    void ShowKeywordPattern(KeywordEntry key)
    {
        var store=KeywordPatternStore.Load(RecommendationHome);
        var current=store.TryGetValue(key.Id,out var saved)?saved:KeywordPatternRule.FromFields(key.Fields);
        using var dialog=new Form{Text="パターン予約",ClientSize=new Size(560,420),AutoScaleMode=AutoScaleMode.Dpi,Font=Font,StartPosition=FormStartPosition.CenterParent,FormBorderStyle=FormBorderStyle.FixedDialog,MaximizeBox=false,MinimizeBox=false};
        var panel=new TableLayoutPanel{Dock=DockStyle.Fill,Padding=new Padding(18,18,18,24),ColumnCount=2,RowCount=6};
        panel.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,150));panel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
        for(int row=0;row<6;row++)panel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        var title=new Label{Text=key.Title,AutoSize=true,MaximumSize=new Size(500,0),Margin=new Padding(0,0,0,12)};
        panel.Controls.Add(title,0,0);panel.SetColumnSpan(title,2);
        var kind=new ComboBox{DropDownStyle=ComboBoxStyle.DropDownList,Width=220};
        kind.Items.AddRange(["なし（毎回）","毎週","隔週","第n週","n日ごと"]);
        kind.SelectedIndex=current.Kind switch{"weekly"=>1,"biweekly"=>2,"weekOfMonth"=>3,"everyNDays"=>4,_=>0};
        panel.Controls.Add(new Label{Text="パターン",AutoSize=true},0,1);panel.Controls.Add(kind,1,1);
        var weeks=new TextBox{Text=current.Weeks,Width=220};
        panel.Controls.Add(new Label{Text="第n週（例 1,3 / -1）",AutoSize=true},0,2);panel.Controls.Add(weeks,1,2);
        var ndays=new NumericUpDown{Minimum=1,Maximum=365,Value=Math.Clamp(current.NDays,1,365),Width=120};
        panel.Controls.Add(new Label{Text="n日ごと",AutoSize=true},0,3);panel.Controls.Add(ndays,1,3);
        var anchor=new DateTimePicker{Format=DateTimePickerFormat.Short,Width=220};
        if(DateTime.TryParseExact(current.Anchor,"yyyy-MM-dd",System.Globalization.CultureInfo.InvariantCulture,System.Globalization.DateTimeStyles.None,out var anchorDate))anchor.Value=anchorDate;
        panel.Controls.Add(new Label{Text="基準日（隔週・n日）",AutoSize=true},0,4);panel.Controls.Add(anchor,1,4);
        var note=new Label{Text="候補表示に反映します。Zoo起動中は、パターン外の予約を「録画しない」にします。",AutoSize=true,MaximumSize=new Size(500,0),Margin=new Padding(0,10,0,0)};
        panel.Controls.Add(note,0,5);panel.SetColumnSpan(note,2);
        var buttons=new FlowLayoutPanel{Dock=DockStyle.Bottom,AutoSize=true,Padding=new Padding(18,8,18,18)};
        var apply=new Button{Text="保存",AutoSize=true};var cancel=new Button{Text="キャンセル",AutoSize=true,DialogResult=DialogResult.Cancel};
        buttons.Controls.AddRange([apply,cancel]);
        dialog.Controls.Add(panel);dialog.Controls.Add(buttons);dialog.CancelButton=cancel;
        void Sync(){weeks.Enabled=kind.SelectedIndex==3;ndays.Enabled=kind.SelectedIndex==4;anchor.Enabled=kind.SelectedIndex is 2 or 4;}
        kind.SelectedIndexChanged+=(_,_)=>Sync();Sync();StyleControls(dialog);
        apply.Click+=(_,_)=>{dialog.DialogResult=DialogResult.OK;dialog.Close();};
        if(dialog.ShowDialog(this)!=DialogResult.OK)return;
        string kindValue=kind.SelectedIndex switch{1=>"weekly",2=>"biweekly",3=>"weekOfMonth",4=>"everyNDays",_=>""};
        var rule=new KeywordPatternRule(kindValue,weeks.Text.Trim(),(int)ndays.Value,anchor.Value.ToString("yyyy-MM-dd"));
        try{
            if(rule.IsNone)store.Remove(key.Id);else store[key.Id]=rule;
            KeywordPatternStore.Save(RecommendationHome,store);_patternFailed=false;_nextPatternCheck=DateTimeOffset.MinValue;
            LoadNativeData();UpdateKeywordCandidates();
            _engineStatus.Text=rule.IsNone?"パターンを解除しました":"パターンを保存しました（"+rule.Label+"）";
        }catch(Exception error){MessageBox.Show(this,error.Message,"パターンを保存できません");}
    }
}
