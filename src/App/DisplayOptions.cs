using System.Text.Json;
using TsRecommend;
namespace TsScheduler;
internal sealed class DisplayOptions
{
    public bool Zebra {get;set;}
    public bool GuideDetailsPopup {get;set;}=true;
    public bool ReservationDetailsPopup {get;set;}=true;
    public bool UpdateNotifications {get;set;}
    public bool BroadcastSymbols {get;set;}
    public bool ManualTunerSelection {get;set;}
    public bool InspectLogEnabled {get;set;}
    public int TimelineHours {get;set;}=24;
    public bool TimelineCollapsed {get;set;}
    public string? InspectLogFolder {get;set;}
    public int PaletteRevision {get;set;}
    public Dictionary<string,string> StationNames {get;set;}=[];
    public Dictionary<string,int> StationColumnWidths {get;set;}=[];
    public Dictionary<string,int> StationColors {get;set;}=[];
    public HashSet<string> ExactStationColors {get;set;}=[];
    internal static string? TestPath;
    static string? storageHome;internal static void UseHome(string home){storageHome=home;} static string PathName=>TestPath??Path.Combine(storageHome??ConnectionProfiles.Current.Active.Home,"display-options.json");
    internal static string NamesPath=>Path.Combine(Path.GetDirectoryName(PathName)!,"station-local-names.json"); internal static void SaveStationName(string key,string value,Func<string,string> normalize){LocalStationNameStore.Set(NamesPath,key,value,Current.StationNames,normalize);Current.StationNames=LocalStationNameStore.Read(NamesPath,Current.StationNames);} static DisplayOptions? current;static string? loadedPath;
    internal static DisplayOptions Current {get{if(current==null||loadedPath!=PathName){current=Read();loadedPath=PathName;current.StationNames=LocalStationNameStore.Read(NamesPath,current.StationNames);}return current;}}
    static DisplayOptions Read(){try{var value=ZooStorage.DurableJson.ReadOptional(PathName) is {} PathNameJson?JsonSerializer.Deserialize<DisplayOptions>(PathNameJson)??new():new();value.StationNames??=[];value.StationNames??=[];value.StationColumnWidths??=[];value.StationColors??=[];value.ExactStationColors??=[];if(value.PaletteRevision<1){if(value.StationColors.TryGetValue("日本テレビ",out int old)){var c=Color.FromArgb(old);if(c.R>c.G&&c.R>c.B)value.StationColors.Remove("日本テレビ");}value.PaletteRevision=1;}return value;}catch(Exception error) when(error is not ZooStorage.DurableJsonRecoveryException){return new();}}
    internal void Save(){StationNames=LocalStationNameStore.Read(NamesPath,StationNames);Directory.CreateDirectory(Path.GetDirectoryName(PathName)!);ZooStorage.DurableJson.Write(PathName,JsonSerializer.Serialize(this));}
}
internal sealed partial class MainForm
{
    void ApplyDisplayOptions()
    {
        foreach(var grid in new[]{_nativeReservations,_disabledReservations,_nativeGuide,_nativeKeywords,_consultResults}){
            grid.AlternatingRowsDefaultCellStyle.BackColor=DisplayOptions.Current.Zebra?Color.FromArgb(245,248,252):Color.White;
            if(grid==_nativeReservations||grid==_disabledReservations)grid.CellBorderStyle=DataGridViewCellBorderStyle.None;
            grid.Invalidate();
        }_schedule.Invalidate();
    }
    void InitializeDisplayOptions()
    {
        _detailLanding.AutoScroll=true;var body=_detailLanding.Controls.OfType<FlowLayoutPanel>().First();body.AutoSize=true;body.WrapContents=false;
        if(detailIndex==null){detailIndex=new FlowLayoutPanel{AutoSize=true,WrapContents=true,Margin=new Padding(0,4,0,16)};body.Controls.Add(detailIndex);body.Controls.SetChildIndex(detailIndex,2);}
        var guide=DetailSection(body,"番組表・詳細表示","番組表の取得と録画はTVRockが担当します。");InitializeGuidePopupOptions(guide);InitializeBroadcastSymbols(guide);
        var names=DetailSection(body,"放送局","このPCで表示する局名を変更します。TVRockの局設定・録画ファイル名は変更しません。");
        IEnumerable<string> stations=[];try{stations=Data.Tuners(Path.Combine(RockFolder,"dtv.ini")).Stations.Values;}catch(IOException){}catch(UnauthorizedAccessException){}
        names.Controls.Add(StationLocalNames.CreateEditor(stations,ApplyDisplayOptions));
        var appearance=DetailSection(body,"画面・操作","一覧と局の表示、マウス操作を設定します。");
        var zebra=new CheckBox{Text="予約一覧のゼブラ背景",AutoSize=false,Width=300,Height=36,TextAlign=ContentAlignment.MiddleLeft,CheckAlign=ContentAlignment.MiddleLeft,Padding=Padding.Empty,Margin=new Padding(0,10,0,10),Checked=DisplayOptions.Current.Zebra};appearance.Controls.Add(zebra);
        zebra.CheckedChanged+=(_,_)=>{try{DisplayOptions.Current.Zebra=zebra.Checked;DisplayOptions.Current.Save();ApplyDisplayOptions();}catch(Exception e){MessageBox.Show(this,e.Message,"表示設定を保存できません");}};

        var booking=DetailSection(body,"予約の操作","空きチューナーを自動選択します。既存予約の再配置には確認を表示します。");var manual=new CheckBox{Text="予約時にチューナーを手動選択",AutoSize=true,Checked=DisplayOptions.Current.ManualTunerSelection};booking.Controls.Add(manual);manual.CheckedChanged+=(_,_)=>{DisplayOptions.Current.ManualTunerSelection=manual.Checked;DisplayOptions.Current.Save();};
        InitializeKeywordFilenameOptions(DetailSection(body,"録画ファイル名","TVRockの録画ファイル名に付ける検索ワードを設定します。"));
        InitializeRecordingDestinations(DetailSection(body,"録画先","録画済み一覧で表示するフォルダーを、優先順位つきで管理します。録画そのものの保存先は、TVRockのチューナー設定（RECPATH）で決まります。"));
        InitializeRecommendationSettings(DetailSection(body,"Satlite","上限は次回の選定から適用します。既存の予約は減らしません。"));
        InitializeTsRenameSupport(DetailSection(body,"TsRename連携","録画後のファイル名変更に使う外部ツールの設定を確認します。"));
        InitializeInspectLogSettings(DetailSection(body,"検査ログ","録画済みTSのパケット検査結果を出します。初期値はOFFです。"));
        InitializeDiagnosticLogging(DetailSection(body,"診断","問題を調べるためのログ設定です。"));
        InitializeStationColorEditor(appearance);InitializeGestureOptions(appearance);InitializeUpdateNotifications(DetailSection(body,"アップデート","更新通知は初期OFFです。"));StyleControls(body);_detailLanding.SizeChanged+=(_,_)=>FitDetailIndex();FitDetailIndex();BuildModernDetails(body);
        ApplyDisplayOptions();
    }
}
