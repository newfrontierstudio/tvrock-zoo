using System.Text.RegularExpressions;
namespace TsScheduler;

// Hermes 0.1.200/0.1.201 variant search, ported for TVRock Zoo 1.3.8.
// Normalisation: FormKC (fullwidth/halfwidth) + lowercase, then English
// tokens in the reading dictionary become katakana (music -> ミュージック).
// Used as an additional match in guide search and keyword candidates;
// TVRock's own automatic reservation matching is unchanged.
internal static class SearchVariant
{
    static readonly Dictionary<string,string> Reading=new(){
        ["music"]="ミュージック",["musical"]="ミュージカル",["news"]="ニュース",["sport"]="スポーツ",["sports"]="スポーツ",
        ["drama"]="ドラマ",["movie"]="ムービー",["live"]="ライブ",["concert"]="コンサート",["festival"]="フェスティバル",
        ["anime"]="アニメ",["game"]="ゲーム",["soccer"]="サッカー",["baseball"]="ベースボール",["tennis"]="テニス",
        ["golf"]="ゴルフ",["documentary"]="ドキュメンタリー",["variety"]="バラエティ",["comedy"]="コメディ",
        ["horror"]="ホラー",["action"]="アクション",["love"]="ラブ",["song"]="ソング",["dance"]="ダンス",["rock"]="ロック",
        ["jazz"]="ジャズ",["classic"]="クラシック",["classical"]="クラシック",["opera"]="オペラ",["star"]="スター",
        ["special"]="スペシャル",["premium"]="プレミアム",["world"]="ワールド",["japan"]="ジャパン",["tokyo"]="トーキョー",
        ["kids"]="キッズ",["family"]="ファミリー",["cooking"]="クッキング",["gourmet"]="グルメ",["travel"]="トラベル",
        ["nature"]="ネイチャー",["science"]="サイエンス",["history"]="ヒストリー",["culture"]="カルチャー",["art"]="アート",
        ["cinema"]="シネマ",["tv"]="テレビ",["radio"]="ラジオ",["fes"]="フェス",["stage"]="ステージ",["show"]="ショー",
    };
    internal static string Normalize(string value)
    {
        string folded=(value??"").Normalize(System.Text.NormalizationForm.FormKC).ToLowerInvariant();
        return Regex.Replace(folded,"[a-z]+",m=>Reading.GetValueOrDefault(m.Value,m.Value));
    }
    // Additional match only: short tokens stay on the regex path so the
    // candidate list does not explode (DeepSeek review condition).
    internal static bool Matches(string text,string query)
    {
        string q=Normalize(query).Trim();
        if(q.Length<2)return false;
        return Normalize(text).Contains(q);
    }
    // Hermes 0.1.200: station column shows 全局 for no station limit,
    // all known stations, or all seven major stations.
    internal static string StationLabel(string stations,string[] targets,int knownCount)
    {
        if(string.IsNullOrWhiteSpace(stations))return "全局";
        if(knownCount>0&&targets.Length>=knownCount)return "全局";
        string[][] major=[["NHK総合"],["Eテレ"],["日テレ","日本テレビ"],["テレ朝","テレビ朝日"],["TBS"],["テレ東","テレビ東京"],["フジ","フジテレビ"]];
        if(major.All(group=>targets.Any(t=>group.Any(g=>t.Contains(g)))))return "全局";
        return targets.Length==1?targets[0]:targets.Length+"局";
    }
}
