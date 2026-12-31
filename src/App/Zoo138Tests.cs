namespace TsScheduler;
internal static class Zoo138Tests
{
    internal static void Run(string root)
    {
        Directory.CreateDirectory(root);
        void Check(bool ok,string label){if(!ok)throw new Exception("Zoo138: "+label);}
        // Variant search: case, fullwidth, reading dictionary both ways.
        Check(SearchVariant.Matches("ミュージックステーション","MUSIC"),"music to katakana");
        Check(SearchVariant.Matches("Music Station","ミュージック"),"katakana to music");
        Check(SearchVariant.Matches("music","ＭＵＳＩＣ"),"fullwidth");
        Check(!SearchVariant.Matches("ニュース","MUSIC"),"variant miss");
        Check(!SearchVariant.Matches("テレビ","t"),"short token stays regex-only");
        // Station label: 全局 forms.
        Check(SearchVariant.StationLabel("",["NHK総合1"],8)=="全局","no station limit");
        Check(SearchVariant.StationLabel("a / b",["a","b"],2)=="全局","all known");
        Check(SearchVariant.StationLabel("x",["NHK総合1・東京","NHK Eテレ東京","日テレ1","テレ朝1","TBS1","テレ東1","フジテレビ"],8)=="全局","seven major");
        Check(SearchVariant.StationLabel("x",["MX1"],8)=="MX1","single station");
        Check(SearchVariant.StationLabel("x",["MX1","MX2"],8)=="2局","two stations");
        // Inspect log default folder.
        string ts=Path.Combine(root,"dummy.ts");File.WriteAllBytes(ts,[0x47]);
        Check(TsInspectLog.LogPath(ts,"")==Path.Combine(root,"inspect-logs","dummy.ts.inspect.log"),"inspect default subfolder");
        Check(TsInspectLog.LogPath(ts,root)==Path.Combine(root,"dummy.ts.inspect.log"),"inspect explicit folder");
        // Cancelled broadcast judgement boundaries.
        var start=new DateTimeOffset(2027,1,1,20,0,0,TimeSpan.FromHours(9));
        var record=new CancelledBroadcastRecord("1","TBS1",start,start.AddHours(1));
        TsRecommend.Booking Booking(string id,string station,DateTimeOffset s,DateTimeOffset e)=>new(id,"title",station,0,0,s,e,0,false,true,false,[]);
        Check(record.MatchesRecreated(Booking("2","TBS1",start.AddMinutes(5),start.AddHours(1).AddMinutes(5))),"start diff exactly 5min");
        Check(!record.MatchesRecreated(Booking("2","TBS1",start.AddMinutes(5).AddSeconds(1),start.AddHours(2))),"start diff 5min+1s");
        Check(!record.MatchesRecreated(Booking("1","TBS1",start,start.AddHours(1))),"same id manual re-enable");
        Check(!record.MatchesRecreated(Booking("2","MX1",start,start.AddHours(1))),"different station");
        var edge=new CancelledBroadcastRecord("1","TBS1",start,start.AddMinutes(4));
        Check(!edge.MatchesRecreated(Booking("2","TBS1",start.AddMinutes(4),start.AddHours(1))),"touching end is not overlap");
        Console.WriteLine("PASS Zoo 1.3.8 variant + station label + inspect folder + cancelled broadcast");
    }
}
