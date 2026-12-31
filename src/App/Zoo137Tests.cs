namespace TsScheduler;
internal static class Zoo137Tests
{
    internal static void Run(string root)
    {
        Directory.CreateDirectory(root);
        void Check(bool ok,string label){if(!ok)throw new Exception("Zoo137: "+label);}
        var biweekly=new KeywordPatternRule("biweekly","",0,"2026-12-28");
        Check(biweekly.Matches(new DateTimeOffset(2026,12,28,20,0,0,TimeSpan.FromHours(9))),"biweekly anchor");
        Check(!biweekly.Matches(new DateTimeOffset(2027,1,4,20,0,0,TimeSpan.FromHours(9))),"biweekly off week");
        Check(biweekly.Matches(new DateTimeOffset(2027,1,11,20,0,0,TimeSpan.FromHours(9))),"biweekly next");
        var nth=new KeywordPatternRule("weekOfMonth","2",0,"");
        Check(nth.Matches(new DateTimeOffset(2027,1,12,20,0,0,TimeSpan.FromHours(9))),"second Tuesday");
        Check(!nth.Matches(new DateTimeOffset(2027,1,5,20,0,0,TimeSpan.FromHours(9))),"first Tuesday excluded");
        var every=new KeywordPatternRule("everyNDays","",5,"2026-12-24");
        Check(every.Matches(new DateTimeOffset(2026,12,29,20,0,0,TimeSpan.FromHours(9))),"every 5 days");
        Check(!every.Matches(new DateTimeOffset(2026,12,30,20,0,0,TimeSpan.FromHours(9))),"every 5 days off");
        Check(KeywordPatternRule.None.Matches(DateTimeOffset.Now),"none always");
        // Dummy TS: pid 0x100 cc 0,1,3 (one discontinuity), one null, one TEI.
        string ts=Path.Combine(root,"dummy.ts");
        using(var stream=File.Create(ts))
        {
            void Packet(int pid,int cc,bool tei=false){var b=new byte[188];b[0]=0x47;b[1]=(byte)(((tei?0x80:0)|((pid>>8)&0x1F)));b[2]=(byte)(pid&0xFF);b[3]=(byte)(0x10|(cc&0x0F));stream.Write(b,0,188);}
            Packet(0x100,0);Packet(0x100,1);Packet(0x100,3);Packet(0x1FFF,0);Packet(0x101,0,true);
        }
        var result=TsInspectLog.Inspect(ts);
        Check(result.Packets==5&&result.NullPackets==1&&result.Tei==1&&result.CcDiscontinuities==1&&result.SyncErrors==0,"ts inspect counts");
        string log=TsInspectLog.WriteLog(ts,"");
        Check(log==Path.Combine(root,"inspect-logs","dummy.ts.inspect.log")&&File.ReadAllText(log).Contains("cc_discontinuities=1"),"inspect log default subfolder");
        string other=Path.Combine(root,"logs");
        Check(TsInspectLog.WriteLog(ts,other)==Path.Combine(other,"dummy.ts.inspect.log"),"inspect log folder");
        Console.WriteLine("PASS Zoo 1.3.7 pattern + inspect log");
    }
}
