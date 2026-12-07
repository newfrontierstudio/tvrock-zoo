namespace TsScheduler;

// Filter editor for one recording destination row: which bookings belong
// to this destination. A booking matches when it was created by one of
// the checked auto-search rules, or when its programme title contains one
// of the words. The destination is not used while its drive's free space
// is below the minimum.
//
// Layout note (Hermes 0.1.15 fix list, applied here from the start): the
// dialog is resizable and the rule list fills the available space, so
// nothing clips at high DPI; the list is filled under BeginUpdate and is
// not nested inside a second scrolling panel, which keeps scrolling and
// checking responsive.
internal sealed class RecordingDestinationFilterDialog : Form
{
    readonly CheckedListBox rules = new() { Dock = DockStyle.Fill, CheckOnClick = true, IntegralHeight = false };
    readonly List<string> ruleIds = [];
    readonly TextBox words = new() { Dock = DockStyle.Fill };
    readonly NumericUpDown minFree = new() { Minimum = 0, Maximum = 1000000, DecimalPlaces = 1, Increment = 10, Width = 120 };
    internal RecordingDestinationFilter Result { get; private set; }

    internal RecordingDestinationFilterDialog(RecordingDestinationFilter current, IReadOnlyList<MainForm.KeywordEntry> available)
    {
        Result = current;
        Text = "録画先フィルタ";
        StartPosition = FormStartPosition.CenterParent;
        Font = new Font("Meiryo UI", 10);
        FormBorderStyle = FormBorderStyle.Sizable;
        MaximizeBox = false;
        MinimizeBox = false;
        MinimumSize = new Size(480, 440);
        ClientSize = new Size(520, 500);

        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 5, Padding = new Padding(16, 12, 16, 8) };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        layout.Controls.Add(new Label { Text = "自動検索予約のルール（一致する予約がこの行き先になります）", AutoSize = true, Margin = new Padding(0, 0, 0, 4) }, 0, 0);
        rules.BeginUpdate();
        try
        {
            foreach (var rule in available)
            {
                string id = rule.Id;
                if (ruleIds.Any(x => string.Equals(x, id, StringComparison.OrdinalIgnoreCase))) continue;
                ruleIds.Add(id);
                int index = rules.Items.Add(string.IsNullOrWhiteSpace(rule.Title) ? id : rule.Title);
                if (current.Rules.Any(r => string.Equals(r, id, StringComparison.OrdinalIgnoreCase))) rules.SetItemChecked(index, true);
            }
            foreach (string id in current.Rules)
            {
                if (ruleIds.Any(x => string.Equals(x, id, StringComparison.OrdinalIgnoreCase))) continue;
                ruleIds.Add(id);
                int index = rules.Items.Add(id + "（現在のルール一覧にありません）");
                rules.SetItemChecked(index, true);
            }
            if (rules.Items.Count == 0) rules.Items.Add("（自動検索予約のルールがありません）");
        }
        finally { rules.EndUpdate(); }
        layout.Controls.Add(rules, 0, 1);

        var wordsLabel = new Label { Text = "番組名に含む文字列（カンマ区切り）", AutoSize = true, Margin = new Padding(0, 12, 0, 4) };
        layout.Controls.Add(wordsLabel, 0, 2);
        words.Text = string.Join(", ", current.Words);
        layout.Controls.Add(words, 0, 3);

        var minPanel = new TableLayoutPanel { ColumnCount = 1, RowCount = 2, AutoSize = true, Margin = new Padding(0) };
        minPanel.Controls.Add(new Label { Text = "最低空き容量（これを下回るドライブは使いません）", AutoSize = true, Margin = new Padding(0, 12, 0, 4) }, 0, 0);
        var minRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0) };
        minFree.Value = Math.Clamp((decimal)current.MinFreeGB, minFree.Minimum, minFree.Maximum);
        minRow.Controls.Add(minFree);
        minRow.Controls.Add(new Label { Text = "GB", AutoSize = true, Margin = new Padding(6, 4, 0, 0) });
        minPanel.Controls.Add(minRow, 0, 1);
        layout.Controls.Add(minPanel, 0, 4);

        var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(10, 6, 10, 10) };
        var ok = new Button { Text = "保存", AutoSize = true, Padding = new Padding(14, 4, 14, 4) };
        var cancel = new Button { Text = "キャンセル", AutoSize = true, Padding = new Padding(14, 4, 14, 4), DialogResult = DialogResult.Cancel };
        ok.Click += (_, _) => { Save(); DialogResult = DialogResult.OK; Close(); };
        buttons.Controls.AddRange([ok, cancel]);
        Controls.Add(layout);
        Controls.Add(buttons);
        AcceptButton = ok;
        CancelButton = cancel;
    }

    void Save()
    {
        var selectedRules = new List<string>();
        foreach (int index in rules.CheckedIndices)
            if (index < ruleIds.Count) selectedRules.Add(ruleIds[index]);
        var wordList = words.Text.Split([',', '、', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        Result = new RecordingDestinationFilter(selectedRules, wordList, (double)minFree.Value);
    }
}
