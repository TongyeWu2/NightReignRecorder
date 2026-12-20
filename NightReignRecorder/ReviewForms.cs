using NightReignRecorder.Core;

namespace NightReignRecorder;

internal sealed class ReviewPromptForm : Form
{
    public event Action? ReviewRequested;
    public event Action? SkipRequested;
    protected override bool ShowWithoutActivation => true;
    protected override CreateParams CreateParams { get { var p = base.CreateParams; p.ExStyle |= 0x08000000 | 0x80 | 0x8; return p; } }
    public ReviewPromptForm(Encounter encounter)
    {
        Text = "本局队友评价"; ShowInTaskbar = false; FormBorderStyle = FormBorderStyle.FixedToolWindow;
        StartPosition = FormStartPosition.Manual; Font = new Font("Microsoft YaHei UI", 10); ClientSize = new Size(450, 168);
        BackColor = Color.FromArgb(242, 246, 251);
        Controls.Add(new Label { Text = "联机已结束，这一局的队友表现如何？", AutoSize = true, Location = new Point(16, 13), Font = new Font(Font, FontStyle.Bold) });
        Controls.Add(new Label { Text = string.Join("、", encounter.Players.Select(p => p.Name)), Location = new Point(16, 45), Size = new Size(418, 25), AutoEllipsis = true });
        Controls.Add(new Label { Text = encounter.EndReason, AutoSize = true, Location = new Point(16, 77), ForeColor = Color.DimGray });
        var review = new Button { Text = "填写评价", Location = new Point(16, 118), Size = new Size(125, 34) };
        var later = new Button { Text = "稍后提醒", Location = new Point(158, 118), Size = new Size(125, 34) };
        var skip = new Button { Text = "跳过本局", Location = new Point(300, 118), Size = new Size(125, 34) };
        review.Click += (_, _) => { Hide(); ReviewRequested?.Invoke(); Close(); };
        later.Click += (_, _) => Close(); skip.Click += (_, _) => { SkipRequested?.Invoke(); Close(); };
        Controls.AddRange([review, later, skip]);
        var area = Screen.PrimaryScreen!.WorkingArea; Location = new Point(area.Right - Width - 20, area.Bottom - Height - 25);
    }
}

internal sealed class ReviewForm : Form
{
    readonly List<(EncounterPlayer Player, ComboBox Rating, TextBox Comment, ComboBox Ce, NumericUpDown Hours)> editors = [];
    public ReviewEvent[] Reviews { get; private set; } = [];
    public ReviewForm(Encounter encounter, ArchiveStore archive, string author)
    {
        Text = "本局队友评价"; ClientSize = new Size(780, 140 + encounter.Players.Count * 238); MinimumSize = new Size(660, 460);
        StartPosition = FormStartPosition.CenterParent; Font = new Font("Microsoft YaHei UI", 10);
        var root = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 3, ColumnCount = 1, Padding = new Padding(14) };
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 52)); root.RowStyles.Add(new RowStyle(SizeType.Percent, 100)); root.RowStyles.Add(new RowStyle(SizeType.Absolute, 60));
        root.Controls.Add(new Label { Text = "评价先保存在本机；开启腾讯同步后每局追加到“野排记录”，保留历史。\n流派和 CE 为手动备注，不代表自动检测结果。", AutoSize = true }, 0, 0);
        var body = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true };
        foreach (var p in encounter.Players)
        {
            var old = archive.History(p.SteamId, name: p.Name).Local;
            var group = new GroupBox { Text = p.Name + "  " + p.SteamId, Size = new Size(730, 225), Padding = new Padding(10) };
            var rating = new ComboBox { DropDownStyle = ComboBoxStyle.DropDown, Location = new Point(110, 26), Width = 385, MaxLength = 300 };
            rating.Items.AddRange(["配合很好", "表现不错", "一般", "配合欠佳"]); rating.Text = p.Build;
            var ce = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Location = new Point(65, 67), Width = 430 };
            ce.Items.AddRange(["未标注", "手动备注：未见异常", "手动备注：疑似异常，待核实"]); ce.SelectedIndex = Math.Max(0, ce.Items.IndexOf(old?.CeNote ?? "未标注"));
            var hours = new NumericUpDown { Location = new Point(575, 26), Width = 120, Minimum = 0, Maximum = 999999, DecimalPlaces = 1, Value = (decimal)Math.Clamp(p.Hours ?? old?.Hours ?? 0, 0, 999999) };
            var comment = new TextBox { Multiline = true, Text = "", MaxLength = 2000, Location = new Point(65, 110), Size = new Size(630, 80), ScrollBars = ScrollBars.Vertical, PlaceholderText = old == null ? "本局评价和备注" : "上次：" + old.Rating + " " + old.Comment };
            foreach (var (label, point) in new[] { ("评价 / 流派", new Point(15, 30)), ("时长 h", new Point(512, 30)), ("CE备注", new Point(10, 71)), ("备注", new Point(15, 114)) }) group.Controls.Add(new Label { Text = label, Location = point, AutoSize = true });
            group.Controls.AddRange([rating, ce, hours, comment]); body.Controls.Add(group);
            editors.Add((p, rating, comment, ce, hours));
        }
        root.Controls.Add(body, 0, 1);
        var buttons = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(4, 9, 4, 4) };
        var save = new Button { Text = "保存评价", AutoSize = true, Height = 35 };
        var later = new Button { Text = "稍后再评", AutoSize = true, Height = 35, DialogResult = DialogResult.Cancel };
        save.Click += (_, _) =>
        {
            if (editors.All(e => e.Rating.Text.Trim() == "" && e.Comment.Text.Trim() == "" && e.Ce.SelectedIndex == 0))
            { MessageBox.Show(this, "请至少为一位队友填写评价 / 流派或备注，也可以稍后再评。"); return; }
            Reviews = editors.Select(e => new ReviewEvent(Guid.NewGuid().ToString("N"), encounter.Id, e.Player.SteamId, e.Player.Name,
                e.Rating.Text.Trim().Length == 0 ? "未评价" : e.Rating.Text.Trim(), e.Comment.Text.Trim(), "", (string)e.Ce.SelectedItem!, e.Hours.Value == 0 ? null : (double)e.Hours.Value,
                archive.AuthorId, author, DateTime.UtcNow)).ToArray(); DialogResult = DialogResult.OK;
        };
        buttons.Controls.AddRange([save, later]); root.Controls.Add(buttons, 0, 2); Controls.Add(root); CancelButton = later;
    }
}

internal sealed class HistoryForm : Form
{
    public event Action<Encounter>? ReviewRequested;
    public HistoryForm(ArchiveStore archive)
    {
        Text = "对局历史与待评价"; Font = new Font("Microsoft YaHei UI", 10); ClientSize = new Size(1000, 590); StartPosition = FormStartPosition.CenterParent;
        var search = new TextBox { Dock = DockStyle.Top, PlaceholderText = "搜索昵称、SteamID、评价或备注" };
        var grid = new DataGridView { Dock = DockStyle.Fill, ReadOnly = true, AllowUserToAddRows = false, RowHeadersVisible = false, MultiSelect = false, SelectionMode = DataGridViewSelectionMode.FullRowSelect, AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill };
        foreach (var s in new[] { "时间", "队友", "状态", "最近本局评价", "腾讯同步", "评价ID" }) grid.Columns.Add(s, s);
        var button = new Button { Text = "评价选中的对局", Dock = DockStyle.Bottom, Height = 40 };
        void RefreshRows()
        {
            var data = archive.Snapshot; grid.Rows.Clear();
            foreach (var e in data.Encounters.OrderBy(e => e.ReviewState == "pending" ? 0 : 1).ThenByDescending(e => e.StartedUtc))
            {
                var reviews = string.Join("；", data.Reviews.Where(r => r.MatchId == e.Id).Select(r => r.Rating + " " + r.Comment));
                string players = string.Join("、", e.Players.Select(p => p.Name + " " + p.SteamId));
                string reviewIds = string.Join("；", data.Reviews.Where(r => r.MatchId == e.Id).Select(r => r.Id));
                var uploads = data.TencentUploads.Where(u => u.Review.MatchId == e.Id).ToArray();
                string cloud = uploads.Length == 0 ? "仅本机/尚未入队" : $"{uploads.Count(u => u.State == "synced")}已上传 / {uploads.Count(u => u.State == "pending")}待同步 / {uploads.Count(u => u.State == "uncertain")}待核实 / {uploads.Count(u => u.State == "manual")}手工已记";
                if (!(players + reviews + reviewIds).Contains(search.Text.Trim(), StringComparison.OrdinalIgnoreCase)) continue;
                int index = grid.Rows.Add(e.StartedUtc == DateTime.MinValue ? "旧表导入" : e.StartedUtc.ToLocalTime().ToString("MM-dd HH:mm"), players,
                    e.ReviewState switch { "pending" => "待评价", "reviewed" => "已评价", "active" => "联机中", "skipped" => "已跳过", _ => "旧表导入" }, reviews, cloud, reviewIds);
                grid.Rows[index].Tag = e;
            }
        }
        button.Click += (_, _) => { if (grid.SelectedRows.Count > 0 && grid.SelectedRows[0].Tag is Encounter e) { ReviewRequested?.Invoke(e); RefreshRows(); } };
        search.TextChanged += (_, _) => RefreshRows(); Controls.Add(grid); Controls.Add(search); Controls.Add(button); RefreshRows();
    }
}
