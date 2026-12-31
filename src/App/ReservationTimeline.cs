using TsRecommend;
namespace TsScheduler;
// Hermes 0.1.265-0.1.313 Satlite diagram, adapted to what TVRock data can
// actually show: one line per tuner device, programme names inside the
// segment when they fit, a past 24/48-hour window, a collapsible full-width
// band and a one-line summary in the header. This draws reservation
// intervals from tvrock.sch only; it is not a record of successful
// recordings, and nothing is drawn when the file holds no booking in the
// window (the nearest booking date is shown instead). Display only:
// reservations are never read back into a write.
internal sealed record TimelineSegment(Booking Booking,DateTimeOffset From,DateTimeOffset To,bool Ongoing);
internal sealed record TimelineModel(DateTimeOffset WindowStart,DateTimeOffset Now,int Hours,List<TimelineSegment> Segments,int[] Devices,int OngoingCount,int FinishedInWindow,DateTimeOffset? NextStart,DateTimeOffset? Nearest)
{
    internal static TimelineModel Build(IEnumerable<Booking> bookings,DateTimeOffset now,int hours)
    {
        hours=hours==48?48:24;
        var start=now.AddHours(-hours);
        var all=bookings.Where(b=>b.Enabled).ToList();
        var segments=all.Where(b=>b.End>start&&b.Start<now)
            .Select(b=>new TimelineSegment(b,b.Start<start?start:b.Start,b.End>now?now:b.End,b.Start<=now&&b.End>now))
            .OrderBy(s=>s.Booking.Device).ThenBy(s=>s.From).ToList();
        int ongoing=all.Count(b=>b.Start<=now&&b.End>now);
        int finished=all.Count(b=>b.End<=now&&b.End>start);
        DateTimeOffset? next=all.Where(b=>b.Start>now).Select(b=>(DateTimeOffset?)b.Start).Min();
        DateTimeOffset? nearest=null;
        if(segments.Count==0&&all.Count>0)
        {
            var past=all.Where(b=>b.End<=start).Select(b=>(DateTimeOffset?)b.End).Max();
            nearest=past??next;
        }
        return new(start,now,hours,segments,segments.Select(s=>s.Booking.Device).Distinct().OrderBy(d=>d).ToArray(),ongoing,finished,next,nearest);
    }
    internal string Summary()
    {
        string next=NextStart is {} n?$"次の予約は {n.LocalDateTime:MM/dd HH:mm} から":"次の予約はありません";
        return $"予約の流れ（過去{Hours}時間）　録画時間帯 {OngoingCount}件・ファイルに残っている終了分 {FinishedInWindow}件・{next}";
    }
}
internal sealed partial class MainForm
{
    readonly Panel _timelineBox=new(){Dock=DockStyle.Top,BackColor=Color.White,AccessibleName="予約の流れ。過去の予約区間をチューナーごとに表示します"};
    readonly Label _timelineSummary=new(){AutoSize=true,Padding=new Padding(8,8,4,8),ForeColor=Ink};
    readonly Button _timeline24=new(){Text="24時間",AutoSize=true,MinimumSize=new Size(0,36),Padding=new Padding(9,5,9,7)};
    readonly Button _timeline48=new(){Text="48時間",AutoSize=true,MinimumSize=new Size(0,36),Padding=new Padding(9,5,9,7)};
    readonly Button _timelineFold=new(){Text="閉じる",AutoSize=true,MinimumSize=new Size(0,36),Padding=new Padding(9,5,9,7)};
    readonly Panel _timelineCanvas=new(){Dock=DockStyle.Top,BackColor=Color.White};
    readonly ToolTip _timelineTip=new();
    TimelineModel? _timeline;
    readonly List<(Rectangle Rect,Booking Booking)> _timelineHits=[];
    string _timelineHover="";
    long _timelineMinute=-1;
    void InitializeReservationTimeline(TabPage page)
    {
        var header=new FlowLayoutPanel{Dock=DockStyle.Top,AutoSize=true,WrapContents=false,BackColor=Color.FromArgb(237,242,248),Padding=new Padding(4,2,4,4)};
        var legend=new Label{Text="予約区間の表示です",AutoSize=true,Padding=new Padding(4,8,8,8),ForeColor=Color.FromArgb(90,104,120)};
        header.Controls.AddRange([_timelineSummary,legend,_timeline24,_timeline48,_timelineFold]);
        _timelineBox.Controls.Add(_timelineCanvas);
        _timelineBox.Controls.Add(header);
        page.Controls.Add(_timelineBox);
        _timelineCanvas.Paint+=PaintReservationTimeline;
        _timelineCanvas.Resize+=(_,_)=>_timelineCanvas.Invalidate();
        _timelineCanvas.MouseMove+=(_,e)=>{
            var hit=_timelineHits.FirstOrDefault(h=>h.Rect.Contains(e.Location));
            string text=hit.Booking==null?"":$"{hit.Booking.Station}　{hit.Booking.Start.LocalDateTime:MM/dd HH:mm}〜{hit.Booking.End.LocalDateTime:HH:mm}\n{hit.Booking.Title}";
            if(text!=_timelineHover){_timelineHover=text;_timelineTip.SetToolTip(_timelineCanvas,text.Length==0?null:text);}
        };
        _timeline24.Click+=(_,_)=>SetTimelineHours(24);
        _timeline48.Click+=(_,_)=>SetTimelineHours(48);
        _timelineFold.Click+=(_,_)=>{
            DisplayOptions.Current.TimelineCollapsed=!DisplayOptions.Current.TimelineCollapsed;
            try{DisplayOptions.Current.Save();}catch{/* display setting only */}
            ApplyTimelineFold();
        };
        ApplyTimelineFold();
        RefreshReservationTimeline(true);
    }
    void SetTimelineHours(int hours)
    {
        DisplayOptions.Current.TimelineHours=hours;
        try{DisplayOptions.Current.Save();}catch{/* display setting only */}
        RefreshReservationTimeline(true);
    }
    void ApplyTimelineFold()
    {
        bool collapsed=DisplayOptions.Current.TimelineCollapsed;
        _timelineCanvas.Visible=!collapsed;
        _timelineFold.Text=collapsed?"開く":"閉じる";
        _timelineBox.Height=_timelineBox.Controls.OfType<FlowLayoutPanel>().First().Height+(collapsed?0:_timelineCanvas.Height);
    }
    internal void RefreshReservationTimeline(bool force=false)
    {
        if(_timelineBox.Parent==null)return;
        var now=DateTimeOffset.Now;
        long minute=now.ToUnixTimeSeconds()/60;
        if(!force&&minute==_timelineMinute)return;
        _timelineMinute=minute;
        _timeline=TimelineModel.Build(_nativeBookings,now,DisplayOptions.Current.TimelineHours);
        _timelineSummary.Text=_timeline.Summary();
        _timeline24.BackColor=_timeline.Hours==24?Color.FromArgb(207,231,235):Color.FromArgb(231,238,247);
        _timeline48.BackColor=_timeline.Hours==48?Color.FromArgb(207,231,235):Color.FromArgb(231,238,247);
        int lines=Math.Max(1,Math.Min(_timeline.Devices.Length,10));
        _timelineCanvas.Height=30+lines*32+14;
        ApplyTimelineFold();
        _timelineCanvas.Invalidate();
    }
    void PaintReservationTimeline(object? sender,PaintEventArgs e)
    {
        var model=_timeline;if(model==null)return;
        var g=e.Graphics;g.Clear(Color.White);
        int width=_timelineCanvas.ClientSize.Width;if(width<240)return;
        const int left=104,right=18,top=30,lineHeight=32;
        int track=Math.Max(40,width-left-right);
        double X(DateTimeOffset t)=>left+track*(t-model.WindowStart).TotalSeconds/(model.Now-model.WindowStart).TotalSeconds;
        using var axisFont=new Font("Meiryo UI",8.5f);
        using var nameFont=new Font("Meiryo UI",9.5f);
        using var gridPen=new Pen(Color.FromArgb(226,232,240));
        using var axisBrush=new SolidBrush(Color.FromArgb(90,104,120));
        int step=model.Hours==48?12:6;
        for(int h=0;h<=model.Hours;h+=step)
        {
            var t=model.WindowStart.AddHours(h);float x=(float)X(t);
            g.DrawLine(gridPen,x,top-6,x,top+Math.Max(1,model.Devices.Length)*lineHeight);
            string label=h==model.Hours?"現在":t.LocalDateTime.ToString(h==0?"MM/dd HH時":"HH時");
            var size=TextRenderer.MeasureText(label,axisFont);
            TextRenderer.DrawText(g,label,axisFont,new Rectangle((int)Math.Clamp(x-size.Width/2,2,width-size.Width-2),4,size.Width,20),Color.FromArgb(90,104,120),TextFormatFlags.Left|TextFormatFlags.VerticalCenter|TextFormatFlags.NoPadding);
        }
        _timelineHits.Clear();
        if(model.Segments.Count==0)
        {
            string note=model.Nearest is {} near?$"この期間の予約はありません。直近の予約は {near.LocalDateTime:yyyy/MM/dd HH:mm} です。":"この期間の予約はありません。";
            TextRenderer.DrawText(g,note,nameFont,new Rectangle(left,top,track,lineHeight),Ink,TextFormatFlags.Left|TextFormatFlags.VerticalCenter|TextFormatFlags.EndEllipsis|TextFormatFlags.NoPadding);
            return;
        }
        for(int i=0;i<model.Devices.Length&&i<10;i++)
        {
            int device=model.Devices[i];int y=top+i*lineHeight;
            TextRenderer.DrawText(g,$"チューナー{device}",nameFont,new Rectangle(8,y,left-14,lineHeight),Ink,TextFormatFlags.Left|TextFormatFlags.VerticalCenter|TextFormatFlags.EndEllipsis|TextFormatFlags.NoPadding);
            g.DrawLine(gridPen,left,y+lineHeight/2,left+track,y+lineHeight/2);
            foreach(var segment in model.Segments.Where(s=>s.Booking.Device==device))
            {
                int x1=(int)Math.Round(X(segment.From)),x2=(int)Math.Round(X(segment.To));
                var rect=new Rectangle(x1,y+5,Math.Max(3,x2-x1),lineHeight-10);
                var ink=StationColor(segment.Booking.Station);
                using var fill=new SolidBrush(Color.FromArgb(segment.Ongoing?110:64,ink));
                using var border=new Pen(Color.FromArgb(segment.Ongoing?255:180,ink),segment.Ongoing?1.6f:1f);
                g.FillRectangle(fill,rect);g.DrawRectangle(border,rect);
                _timelineHits.Add((rect,segment.Booking));
                if(rect.Width>=56)
                    TextRenderer.DrawText(g,segment.Booking.Title,nameFont,Rectangle.Inflate(rect,-5,-1),Ink,TextFormatFlags.Left|TextFormatFlags.VerticalCenter|TextFormatFlags.SingleLine|TextFormatFlags.EndEllipsis|TextFormatFlags.NoPadding);
            }
        }
        using var nowPen=new Pen(Color.FromArgb(207,62,70),1.6f);
        float nowX=(float)X(model.Now);
        g.DrawLine(nowPen,nowX,top-6,nowX,top+Math.Min(model.Devices.Length,10)*lineHeight);
    }
}
