using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using TsRecommend;
namespace TsScheduler;

// Recording destinations, in priority order. recording-destinations.json
// in the connection's home holds the whole ordered list:
//   [ { "path": "...", "filter": { "rules": [], "words": [], "minFreeGB": 0 } }, ... ]
// Row 1 is the primary destination; it is mirrored into recorded-folder.txt
// so the older single-folder readers keep working. The list is created on
// first load from the existing settings: the recorded folder first, then
// the RECPATH folders from TVRock's dtv.ini in file order.
//
// In Zoo the recording itself is done by TVRock, and TVRock decides the
// folder per tuner (dtv.ini RECPATH); a TVRock booking carries no folder.
// The list therefore drives what Zoo can decide: which folders the
// recorded tab aggregates, and which folder is primary. Route() keeps the
// same routing rule as Hermes for callers that do choose a folder.
internal sealed record RecordingDestinationFilter(
    [property: JsonPropertyName("rules")] List<string> Rules,
    [property: JsonPropertyName("words")] List<string> Words,
    [property: JsonPropertyName("minFreeGB")] double MinFreeGB)
{
    internal static RecordingDestinationFilter Empty => new([], [], 0);
}

internal sealed record RecordingDestination(
    [property: JsonPropertyName("path")] string Path,
    [property: JsonPropertyName("filter")] RecordingDestinationFilter Filter);

internal static class RecordingDestinations
{
    static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    internal static string? TestHome;
    internal static string Home => TestHome ?? ConnectionProfiles.Current.Active.Home;
    internal static string StorePath => Path.Combine(Home, "recording-destinations.json");

    // The format written by Hermes before 0.1.14: additional destinations
    // only. Supported so a store written by either app migrates cleanly.
    sealed record LegacyDestination(string Folder, List<string>? Filters, double MinFreeGB);

    static RecordingDestination Normalize(RecordingDestination d) => new(
        Path.GetFullPath(d.Path),
        new RecordingDestinationFilter(
            (d.Filter?.Rules ?? []).Where(r => !string.IsNullOrWhiteSpace(r)).Select(r => r.Trim()).ToList(),
            (d.Filter?.Words ?? []).Where(w => !string.IsNullOrWhiteSpace(w)).Select(w => w.Trim()).ToList(),
            Math.Max(0, d.Filter?.MinFreeGB ?? 0)));

    static bool SameFolder(string a, string b) => string.Equals(a.TrimEnd('\\'), b.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);

    static List<string> MigrationFolders()
    {
        var folders = new List<string>();
        void Add(string? folder)
        {
            if (string.IsNullOrWhiteSpace(folder)) return;
            string full;
            try { full = Path.GetFullPath(folder.Trim()); } catch { return; }
            if (!folders.Any(f => SameFolder(f, full))) folders.Add(full);
        }
        string recorded = Path.Combine(Home, "recorded-folder.txt");
        if (File.Exists(recorded)) Add(File.ReadAllText(recorded));
        if (TestHome == null)
        {
            try
            {
                string rock = ConnectionProfiles.Current.Active.Folder;
                string ini = Path.Combine(rock, "dtv.ini");
                if (rock.Length > 0 && File.Exists(ini))
                    foreach (Match m in Regex.Matches(File.ReadAllText(ini, Data.Cp932), @"(?mi)^RECPATH=([^\r\n]+)"))
                    {
                        string value = m.Groups[1].Value.Trim().Trim('"');
                        if (value.Length > 0) Add(Path.IsPathFullyQualified(value) ? value : Path.Combine(rock, value));
                    }
            }
            catch { }
        }
        if (folders.Count == 0) Add(Environment.GetFolderPath(Environment.SpecialFolder.MyVideos));
        return folders;
    }

    static List<RecordingDestination> Migrate(IReadOnlyList<LegacyDestination> legacy)
    {
        var folders = MigrationFolders();
        var result = folders.Select(f => new RecordingDestination(f, RecordingDestinationFilter.Empty)).ToList();
        foreach (var d in legacy)
        {
            if (string.IsNullOrWhiteSpace(d.Folder)) continue;
            string folder = Path.GetFullPath(d.Folder);
            if (result.Any(x => SameFolder(x.Path, folder))) continue;
            result.Add(new RecordingDestination(folder, new RecordingDestinationFilter([], (d.Filters ?? []).Where(f => !string.IsNullOrWhiteSpace(f)).Select(f => f.Trim()).ToList(), Math.Max(0, d.MinFreeGB))));
        }
        return result;
    }

    internal static List<RecordingDestination> Load()
    {
        try
        {
            if (ZooStorage.DurableJson.ReadOptional(StorePath) is {} text)
            {

                using var doc = JsonDocument.Parse(text);
                if (doc.RootElement.ValueKind == JsonValueKind.Array && doc.RootElement.GetArrayLength() > 0)
                {
                    var first = doc.RootElement[0];
                    if (first.ValueKind == JsonValueKind.Object && first.TryGetProperty("path", out _))
                    {
                        var items = JsonSerializer.Deserialize<List<RecordingDestination>>(text) ?? [];
                        var normalized = items.Where(d => !string.IsNullOrWhiteSpace(d.Path)).Select(Normalize).ToList();
                        if (normalized.Count > 0) return normalized;
                    }
                    if (first.ValueKind == JsonValueKind.Object && first.TryGetProperty("Folder", out _))
                    {
                        var legacy = JsonSerializer.Deserialize<List<LegacyDestination>>(text) ?? [];
                        var migrated = Migrate(legacy);
                        try { Save(migrated); } catch { }
                        return migrated;
                    }
                }
            }
            var initial = Migrate([]);
            try { Save(initial); } catch { }
            return initial;
        }
        catch (Exception error) when (error is not ZooStorage.DurableJsonRecoveryException) { return MigrationFolders().Select(f => new RecordingDestination(f, RecordingDestinationFilter.Empty)).ToList(); }
    }

    internal static void Save(List<RecordingDestination> items)
    {
        var normalized = items.Where(d => !string.IsNullOrWhiteSpace(d.Path)).Select(Normalize).ToList();
        Directory.CreateDirectory(Home);
        ZooStorage.DurableJson.Write(StorePath, JsonSerializer.Serialize(normalized, JsonOptions));
        // Keep the single-folder readers (recorded tab default) pointed at
        // row 1, the same file the recorded tab has always used.
        if (normalized.Count > 0)
            File.WriteAllText(Path.Combine(Home, "recorded-folder.txt"), normalized[0].Path);
    }

    internal static List<string> Folders() => Load().Select(d => d.Path).ToList();

    internal static void SetPrimary(string folder)
    {
        var items = Load();
        string full = Path.GetFullPath(folder);
        items.RemoveAll(d => SameFolder(d.Path, full));
        items.Insert(0, new RecordingDestination(full, RecordingDestinationFilter.Empty));
        Save(items);
    }

    static long? FreeBytes(string folder)
    {
        try
        {
            string? root = Path.GetPathRoot(Path.GetFullPath(folder));
            if (root == null) return null;
            var drive = new DriveInfo(root);
            return drive.IsReady ? drive.AvailableFreeSpace : null;
        }
        catch { return null; }
    }

    static bool FilterMatches(RecordingDestinationFilter filter, string title, string searchRuleId)
    {
        if (searchRuleId.Length > 0 && filter.Rules.Any(r => string.Equals(r, searchRuleId, StringComparison.OrdinalIgnoreCase))) return true;
        return filter.Words.Any(w => w.Length > 0 && title.Contains(w, StringComparison.OrdinalIgnoreCase));
    }

    // Returns the folder a new booking should record into, under the same
    // rule as Hermes: the first row whose filter matches and whose drive
    // is at or above its threshold, otherwise the largest free space.
    internal static string Route(string requestedFolder, string title, string searchRuleId = "")
    {
        try
        {
            var destinations = Load();
            if (destinations.Count == 0) return requestedFolder;
            if (!SameFolder(requestedFolder, destinations[0].Path)) return requestedFolder;
            foreach (var d in destinations)
            {
                if (!FilterMatches(d.Filter, title, searchRuleId)) continue;
                long? free = FreeBytes(d.Path);
                if (free is null || free.Value >= d.Filter.MinFreeGB * 1024 * 1024 * 1024) return d.Path;
            }
            string best = destinations[0].Path;
            long bestFree = FreeBytes(best) ?? -1;
            foreach (var d in destinations.Skip(1))
            {
                long free = FreeBytes(d.Path) ?? -1;
                if (free > bestFree + 1024 * 1024) { best = d.Path; bestFree = free; }
            }
            return best;
        }
        catch { return requestedFolder; }
    }
}

internal sealed partial class MainForm
{
    void InitializeRecordingDestinations(FlowLayoutPanel section)
    {
        var destinations = RecordingDestinations.Load();
        var rowsPanel = new FlowLayoutPanel { AutoSize = true, WrapContents = false, FlowDirection = FlowDirection.TopDown, Margin = new Padding(0) };
        var capacity = new Label { AutoSize = true, MaximumSize = new Size(820, 0), ForeColor = Color.DimGray, Margin = new Padding(0, 6, 0, 8) };
        void SaveDestinations() { try { RecordingDestinations.Save(destinations); if (destinations.Count > 0) capacity.Text = DescribeDestinationCapacity(destinations[0].Path); } catch (Exception error) { capacity.Text = "録画先を保存できません：" + error.Message; } }
        string FilterSummary(RecordingDestinationFilter f)
        {
            var parts = new List<string>();
            if (f.Rules.Count > 0) parts.Add("ルール " + f.Rules.Count + "件");
            if (f.Words.Count > 0) parts.Add("番組名「" + string.Join("、", f.Words) + "」");
            if (f.MinFreeGB > 0) parts.Add($"最低 {f.MinFreeGB:0.#} GB");
            return parts.Count > 0 ? string.Join("　", parts) : "フィルタなし";
        }
        void RebuildRows()
        {
            rowsPanel.SuspendLayout(); rowsPanel.Controls.Clear();
            for (int i = 0; i < destinations.Count; i++)
            {
                int index = i; var item = destinations[i];
                var row = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0, 0, 0, 4), AllowDrop = true };
                var number = new Label { Text = (index + 1).ToString(), AutoSize = true, Margin = new Padding(2, 6, 6, 0), Cursor = Cursors.Hand };
                number.MouseDown += (_, e) => { if (e.Button == MouseButtons.Left) row.DoDragDrop(index, DragDropEffects.Move); };
                var pathBox = new TextBox { Text = item.Path, ReadOnly = true, Width = 520, Margin = new Padding(0, 2, 0, 0) };
                var change = new Button { Text = "変更", AutoSize = true };
                change.Click += (_, _) => { string start = Directory.Exists(item.Path) ? item.Path : (Path.GetPathRoot(item.Path) ?? Environment.GetFolderPath(Environment.SpecialFolder.MyVideos)); using var dialog = new FolderBrowserDialog { InitialDirectory = start, Description = "録画済み一覧で表示するフォルダーを選んでください。" }; if (dialog.ShowDialog(this) != DialogResult.OK) return; destinations[index] = item with { Path = Path.GetFullPath(dialog.SelectedPath) }; SaveDestinations(); RebuildRows(); };
                var filter = new Button { Text = "フィルタ", AutoSize = true };
                filter.Click += (_, _) => { List<KeywordEntry> rules = []; try { rules = ReadKeywords(Path.Combine(RockFolder, "tvrock.key")); } catch { } using var dialog = new RecordingDestinationFilterDialog(item.Filter, rules); if (dialog.ShowDialog(this) != DialogResult.OK) return; destinations[index] = item with { Filter = dialog.Result }; SaveDestinations(); RebuildRows(); };
                var summary = new Label { Text = FilterSummary(item.Filter), AutoSize = true, ForeColor = Color.DimGray, Margin = new Padding(8, 6, 0, 0) };
                row.Controls.AddRange([number, pathBox, change, filter, summary]);
                if (destinations.Count > 1)
                {
                    var remove = new Button { Text = "×", AutoSize = true };
                    remove.Click += (_, _) => { destinations.RemoveAt(index); SaveDestinations(); RebuildRows(); };
                    row.Controls.Add(remove);
                }
                row.DragEnter += (_, e) => { if (e.Data?.GetDataPresent(typeof(int)) == true) e.Effect = DragDropEffects.Move; };
                row.DragOver += (_, e) => { if (e.Data?.GetDataPresent(typeof(int)) == true) e.Effect = DragDropEffects.Move; };
                row.DragDrop += (_, e) =>
                {
                    if (e.Data?.GetData(typeof(int)) is not int from || from == index) return;
                    var moved = destinations[from]; destinations.RemoveAt(from); destinations.Insert(index, moved);
                    SaveDestinations(); RebuildRows();
                };
                rowsPanel.Controls.Add(row);
            }
            rowsPanel.ResumeLayout();
        }
        RebuildRows();
        var addRow = new Button { Text = "+", AutoSize = true };
        addRow.Click += (_, _) => { string start = destinations.Count > 0 ? destinations[^1].Path : Environment.GetFolderPath(Environment.SpecialFolder.MyVideos); using var dialog = new FolderBrowserDialog { InitialDirectory = Directory.Exists(start) ? start : Environment.GetFolderPath(Environment.SpecialFolder.MyVideos), Description = "追加するフォルダーを選んでください。" }; if (dialog.ShowDialog(this) != DialogResult.OK) return; destinations.Add(new RecordingDestination(Path.GetFullPath(dialog.SelectedPath), RecordingDestinationFilter.Empty)); SaveDestinations(); RebuildRows(); };
        var refreshCapacity = new Button { Text = "残量を更新", AutoSize = true };
        refreshCapacity.Click += (_, _) => { if (destinations.Count > 0) capacity.Text = DescribeDestinationCapacity(destinations[0].Path); };
        if (destinations.Count > 0) capacity.Text = DescribeDestinationCapacity(destinations[0].Path);
        section.Controls.AddRange([rowsPanel, addRow, capacity, refreshCapacity, new Label { Text = "上から優先順位の順です。番号をドラッグすると並べ替えられます。録画済みタブは、登録した全フォルダーを合算して表示します。", AutoSize = true, MaximumSize = new Size(820, 0), ForeColor = Color.DimGray }]);
    }

    static string DescribeDestinationCapacity(string folder)
    {
        try
        {
            string? root = Path.GetPathRoot(Path.GetFullPath(folder));
            if (root == null) return folder;
            var drive = new DriveInfo(root);
            if (!drive.IsReady) return folder + "（ドライブの準備ができていません）";
            return $"{folder}：空き {drive.AvailableFreeSpace / 1073741824d:F1} GB / 全体 {drive.TotalSize / 1073741824d:F1} GB";
        }
        catch { return folder; }
    }
}
