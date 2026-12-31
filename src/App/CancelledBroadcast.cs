using System.Text.Json;
using TsRecommend;
namespace TsScheduler;

// Hermes chunk 5 cancelled_broadcast, ported for TVRock Zoo 1.3.8.
// A broadcast the user switched to "do not record" must not come back as a
// new automatic reservation. While Zoo runs, a re-created booking (different
// id, same station, start within 5 minutes, strictly overlapping) from an
// automatic search is switched back. Manually re-enabling the same booking
// clears the record (DeepSeek review condition); manual bookings without a
// search id are never touched.
internal sealed record CancelledBroadcastRecord(string Id,string Station,DateTimeOffset Start,DateTimeOffset End)
{
    internal bool MatchesRecreated(Booking booking)
    {
        if(booking.Id==Id)return false;
        if(!Data.SameStation(Station,booking.Station))return false;
        if(Math.Abs((booking.Start-Start).TotalMinutes)>5)return false;
        return booking.Start<End&&Start<booking.End;
    }
}

internal static class CancelledBroadcastStore
{
    static string PathName(string home)=>Path.Combine(home,"cancelled-broadcasts.json");
    internal static List<CancelledBroadcastRecord> Load(string home)
    {
        try{
            if(ZooStorage.DurableJson.ReadOptional(PathName(home)) is not {} text)return [];
            return JsonSerializer.Deserialize<List<CancelledBroadcastRecord>>(text)??[];
        }catch(Exception e) when(e is IOException or JsonException){return [];}
    }
    internal static void Save(string home,List<CancelledBroadcastRecord> records)
    {
        Directory.CreateDirectory(home);
        ZooStorage.DurableJson.Write(PathName(home),JsonSerializer.Serialize(records));
    }
}

internal sealed partial class MainForm
{
    bool _cancelledBusy,_cancelledFailed;DateTimeOffset _nextCancelledCheck=DateTimeOffset.MinValue;
    async Task EnforceCancelledBroadcast()
    {
        if(_cancelledBusy||_cancelledFailed||_changingReservation||DateTimeOffset.Now<_nextCancelledCheck)return;
        _nextCancelledCheck=DateTimeOffset.Now.AddSeconds(60);
        _cancelledBusy=true;
        try{
            var bookings=Data.Bookings(Path.Combine(RockFolder,"tvrock.sch"));
            var records=CancelledBroadcastStore.Load(RecommendationHome);
            bool changed=false;
            // Prune finished broadcasts.
            changed|=records.RemoveAll(r=>r.End<DateTimeOffset.Now.AddDays(-1))>0;
            foreach(var booking in bookings)
            {
                string searchId=booking.Fields.GetValueOrDefault("SEARCHID","");
                bool automatic=searchId.Length>0&&searchId!="0";
                if(booking.Enabled)
                {
                    // Manual re-enable of the same booking clears its record.
                    changed|=records.RemoveAll(r=>r.Id==booking.Id)>0;
                }
                else if(automatic&&booking.End>DateTimeOffset.Now&&records.All(r=>r.Id!=booking.Id))
                {
                    records.Add(new(booking.Id,booking.Station,booking.Start,booking.End));changed=true;
                }
            }
            int count=0;
            foreach(var booking in bookings.Where(b=>b.Enabled&&b.Start>DateTimeOffset.Now.AddMinutes(10)))
            {
                string searchId=booking.Fields.GetValueOrDefault("SEARCHID","");
                if(searchId.Length==0||searchId=="0")continue;
                if(!records.Any(r=>r.MatchesRecreated(booking)))continue;
                await ChangeReservationEnabled(booking,false);count++;
                Log($"キャンセル済み放送の自動再予約を録画しないに戻しました: {booking.Station} {booking.Start:MM/dd HH:mm} {booking.Title}");
            }
            if(count>0)_engineStatus.Text=$"キャンセル済み放送の自動再予約を録画しないに戻しました {count}件";
            if(changed)CancelledBroadcastStore.Save(RecommendationHome,records);
        }catch(Exception error){_cancelledFailed=true;Log("キャンセル済み再予約防止を停止: "+error);_engineStatus.Text="キャンセル済み再予約防止を停止しました。";}
        finally{_cancelledBusy=false;}
    }
}
