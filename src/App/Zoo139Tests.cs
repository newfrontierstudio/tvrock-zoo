namespace TsScheduler;
internal static class Zoo139Tests
{
    internal static void Run(string root)
    {
        Directory.CreateDirectory(root);
        void Check(bool ok,string label){if(!ok)throw new Exception("Zoo139: "+label);}
        var now=new DateTimeOffset(2027,1,1,20,0,0,TimeSpan.FromHours(9));
        TsRecommend.Booking B(string id,int device,DateTimeOffset s,DateTimeOffset e,bool enabled=true)=>new(id,"番組"+id,"TBS1",0,0,s,e,device,false,enabled,false,[]);
        var bookings=new List<TsRecommend.Booking>{
            B("old",1,now.AddHours(-30),now.AddHours(-29)),            // outside 24h, inside 48h
            B("edge",1,now.AddHours(-25),now.AddHours(-24)),           // ends exactly at window start: excluded
            B("clip",1,now.AddHours(-26),now.AddHours(-23)),           // clipped at window start
            B("done",2,now.AddHours(-3),now.AddHours(-2)),
            B("live",2,now.AddHours(-1),now.AddHours(1)),              // ongoing, clipped at now
            B("off",2,now.AddHours(-2),now.AddHours(-1),false),        // disabled: excluded
            B("next",1,now.AddHours(2),now.AddHours(3)),               // future: summary only
        };
        var day=TimelineModel.Build(bookings,now,24);
        Check(day.Segments.Select(s=>s.Booking.Id).SequenceEqual(["clip","done","live"]),"24h segments");
        Check(day.Segments[0].From==now.AddHours(-24),"clip at window start");
        Check(day.Segments[^1].To==now&&day.Segments[^1].Ongoing,"ongoing clipped at now");
        Check(day.Devices.SequenceEqual([1,2]),"one line per device");
        Check(day.OngoingCount==1&&day.FinishedInWindow==2,"summary counts");
        Check(day.NextStart==now.AddHours(2),"next start");
        Check(day.Summary().Contains("ファイルに残っている終了分 2件"),"summary wording");
        var two=TimelineModel.Build(bookings,now,48);
        Check(two.Segments.Any(s=>s.Booking.Id=="old"),"48h includes 30h ago");
        Check(TimelineModel.Build(bookings,now,7).Hours==24,"unknown hours fall back to 24");
        var empty=TimelineModel.Build([B("past",1,now.AddDays(-40),now.AddDays(-40).AddHours(1))],now,24);
        Check(empty.Segments.Count==0&&empty.Nearest==now.AddDays(-40).AddHours(1),"empty window nearest past");
        var futureOnly=TimelineModel.Build([B("next",1,now.AddHours(5),now.AddHours(6))],now,24);
        Check(futureOnly.Segments.Count==0&&futureOnly.Nearest==now.AddHours(5),"empty window nearest future");
        Check(TimelineModel.Build([],now,24).Nearest==null,"no bookings at all");
        Console.WriteLine("PASS Zoo 1.3.9 reservation timeline 24/48h");
    }
}
