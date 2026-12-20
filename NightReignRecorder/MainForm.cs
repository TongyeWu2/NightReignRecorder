using System.Diagnostics;
using Microsoft.Win32;
using NightReignRecorder.Core;

namespace NightReignRecorder;

public sealed partial class MainForm : Form
{
    readonly string data;
    readonly AppConfig config;
    readonly Blacklist blacklist;
    readonly SteamProfiles profiles;
    readonly SessionEngine engine = new();
    SteamLogReader reader;
    readonly NotifyIcon tray = new();
    readonly ToolStripMenuItem trayStatus = new("准备就绪") { Enabled = false };
    readonly System.Windows.Forms.Timer timer = new() { Interval = 1000 };
    readonly CancellationTokenSource stop = new();
    readonly Label toolStatus = Label(), connection = Label(), fileLabel = Label(), hotkeyLabel = Label(), result = Label();
    readonly DataGridView grid = new();
    readonly Button record = Button("提醒评价当前对局");
    readonly Dictionary<string, string> names = [];
    readonly Dictionary<string, DateTime> attempts = [];
    readonly HashSet<string> resolving = [];
    SessionSnapshot snapshot = new("", [], false, "等待读取");
    string selfId = "", signature = "";
    bool exiting, hotkeyRegistered;
    long lastTrigger;
    readonly bool minimized, smoke;
    public MainForm(string data, bool minimized, bool smoke)
    {
        this.data = data; this.minimized = minimized; this.smoke = smoke;
        config = JsonStore.Read(Path.Combine(data, "config.json"), () => new AppConfig { SteamPath = DetectSteam() });
        if (smoke) { config.Hotkey = (int)Keys.F24; config.Modifiers = 7; config.EnableSteamIpcOnStart = false; }
        if (!File.Exists(Path.Combine(data, "config.json"))) SaveConfig();
        blacklist = new(Path.Combine(data, "blacklist.json"));
        profiles = new(Path.Combine(data, "profile-cache.json"));
        reader = new(Path.Combine(config.SteamPath, "logs", "ipc_SteamClient.log"), engine);
        InitializeArchive();
        Build();
        timer.Tick += (_, _) => Poll();
        tray.Icon = SystemIcons.Application; tray.Text = "黑夜君临队友记录"; tray.Visible = true;
        var menu = new ContextMenuStrip();
        menu.Items.Add(trayStatus); menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("显示主窗口", null, (_, _) => Restore());
        menu.Items.Add("提醒评价当前对局", null, async (_, _) => await Record());
        menu.Items.Add("管理黑名单", null, (_, _) => ManageBlacklist());
        menu.Items.Add("标记为新一局", null, (_, _) => ResetSession());
        menu.Items.Add("悬浮窗预览/隐藏", null, (_, _) => ToggleOverlayPreview());
        menu.Items.Add("切换悬浮窗鼠标穿透", null, (_, _) => ToggleOverlayInput());
        menu.Items.Add("调整悬浮窗透明度", null, (_, _) => ChangeOverlayOpacity());
        menu.Items.Add("评价与历史", null, (_, _) => OpenHistory());
        menu.Items.Add("退出程序", null, (_, _) => Exit()); tray.ContextMenuStrip = menu;
        tray.DoubleClick += (_, _) => Restore();
        Shown += async (_, _) =>
        {
            SetHotkey(config.Hotkey, config.Modifiers);
            if (!smoke && config.EnableSteamIpcOnStart) EnableSteamLog();
            if (!smoke) { StartArchiveFeatures(); Poll(); timer.Start(); }
            if (minimized) Hide();
            if (smoke) await SmokeTest();
        };
        Resize += (_, _) => { if (WindowState == FormWindowState.Minimized) Hide(); };
        FormClosing += (_, e) => { if (!exiting) { e.Cancel = true; Hide(); Notify("已最小化到系统托盘，快捷键继续生效。"); } };
    }
    static Label Label() => new() { AutoSize = true, Margin = new Padding(8, 6, 8, 6) };
    static Button Button(string text) => new() { Text = text, AutoSize = true, MinimumSize = new Size(130, 36), Margin = new Padding(5), FlatStyle = FlatStyle.System };
    void Build()
    {
        Text = "黑夜君临队友档案（腾讯同步）"; Font = new Font("Microsoft YaHei UI", 10); StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(1220, 790); MinimumSize = new Size(960, 690); Icon = SystemIcons.Application;
        BackColor = Color.FromArgb(246, 248, 251);
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 7, Padding = new Padding(18) };
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 80));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 75));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 62));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 150));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 62));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 38));
        var header = new Panel { Dock = DockStyle.Fill, BackColor = Color.FromArgb(30, 43, 61) };
        header.Controls.Add(new Label { Text = "NIGHTREIGN  /  队友档案", ForeColor = Color.White, Font = new Font(Font.FontFamily, 20, FontStyle.Bold), AutoSize = true, Location = new Point(16, 8) });
        header.Controls.Add(new Label { Text = "再次遇见，记得上一次配合 · 评价同步腾讯 · 按 \\ 提醒评价", ForeColor = Color.FromArgb(204, 217, 232), AutoSize = true, Location = new Point(18, 47) });
        layout.Controls.Add(header, 0, 0);
        var status = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false };
        status.Controls.Add(toolStatus); status.Controls.Add(connection); layout.Controls.Add(status, 0, 1);
        var info = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = false };
        info.Controls.Add(fileLabel); info.Controls.Add(hotkeyLabel); layout.Controls.Add(info, 0, 2);
        grid.Dock = DockStyle.Fill; grid.ReadOnly = true; grid.AllowUserToAddRows = false; grid.AllowUserToDeleteRows = false;
        grid.MultiSelect = false; grid.SelectionMode = DataGridViewSelectionMode.FullRowSelect; grid.RowHeadersVisible = false;
        grid.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.None; grid.BackgroundColor = Color.White; grid.BorderStyle = BorderStyle.None;
        grid.RowTemplate.Height = 64; grid.ColumnHeadersHeight = 38; grid.EnableHeadersVisualStyles = false;
        grid.ColumnHeadersDefaultCellStyle.BackColor = Color.FromArgb(225, 232, 240);
        foreach (var title in new[] { "Steam 昵称", "SteamID64", "Steam 主页链接", "黑名单", "本局待评", "一起玩过", "评价 / 流派", "延迟", "游玩时长", "流派备注", "CE手动标注", "成分 / 提示", "Steam 好友" }) grid.Columns.Add(title, title);
        int[] widths = [130, 175, 340, 70, 90, 190, 300, 85, 85, 120, 170, 280, 90];
        for (int i = 0; i < widths.Length; i++) grid.Columns[i].Width = widths[i];
        int[] order = [0, 12, 5, 6, 11, 7, 8, 9, 10, 1, 2, 3, 4]; for (int i = 0; i < order.Length; i++) grid.Columns[order[i]].DisplayIndex = i;
        grid.Columns[9].Visible = false; grid.Columns[6].DefaultCellStyle.WrapMode = DataGridViewTriState.True;
        grid.CellPainting += PaintHints;
        grid.CellDoubleClick += (_, e) => { if (e.RowIndex >= 0) Open(SteamIds.Url((string)grid.Rows[e.RowIndex].Cells[1].Value)); };
        layout.Controls.Add(grid, 0, 3);
        var actions = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoScroll = true, Padding = new Padding(0, 7, 0, 0) };
        record.BackColor = Color.LightSteelBlue; record.Click += async (_, _) => await Record(); actions.Controls.Add(record);
        Add(actions, "启动 SteamP2PInfo", StartTool);
        Add(actions, "管理黑名单", ManageBlacklist); Add(actions, "将选中队友加入黑名单", BlacklistSelected);
        Add(actions, "修改快捷键", ChangeHotkey);
        Add(actions, "刷新队友列表", Poll); Add(actions, "标记为新一局", ResetSession);
        Add(actions, "设置", Settings); AddArchiveButtons(actions); Add(actions, "退出程序", Exit); layout.Controls.Add(actions, 0, 4);
        result.Text = "准备就绪。读取腾讯指定三表；本局评价按设置追加到“野排记录”。"; result.MaximumSize = new Size(1100, 58);
        result.ForeColor = Color.FromArgb(30, 71, 107); layout.Controls.Add(result, 0, 5);
        layout.Controls.Add(new Label { Text = "悬浮窗支持无边框/窗口化；延迟和时长读取 SteamP2PInfo 可访问的界面，读不到时显示 —。", AutoSize = true, ForeColor = Color.DimGray, Margin = new Padding(8) }, 0, 6);
        Controls.Add(layout); UpdateInfo();
    }
    static void Add(FlowLayoutPanel panel, string title, Action action)
    {
        var b = Button(title); b.Click += (_, _) => action(); panel.Controls.Add(b);
    }
    void UpdateInfo()
    {
        int pending = archive.Snapshot.TencentUploads.Count(u => u.State is "pending" or "uncertain");
        fileLabel.Text = $"腾讯：野排记录 / 红黑榜 / 社区被挂的人  |  待同步评价 {pending} 条";
        hotkeyLabel.Text = "快捷键：" + NativeHotkey.Display(config.Hotkey, config.Modifiers) + (hotkeyRegistered ? "（已注册）" : "（未注册，请重新设置）");
    }
    static string DetectSteam()
    {
        using var key = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam");
        return (key?.GetValue("SteamPath") as string ?? @"C:\Program Files (x86)\Steam").Replace('/', '\\');
    }
    string DetectSelf()
    {
        if (SteamIds.Valid(config.SelfId)) return config.SelfId;
        using var k = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam\ActiveProcess");
        var raw = k?.GetValue("ActiveUser");
        if (raw == null) return "";
        uint id = unchecked((uint)Convert.ToInt64(raw)); return id == 0 ? "" : SteamIds.FromAccount(id);
    }
    static bool IsRunning(string name)
    {
        var all = Process.GetProcessesByName(name);
        try { return all.Length > 0; } finally { foreach (var p in all) p.Dispose(); }
    }
    void Poll()
    {
        if (exiting) return;
        try
        {
            toolStatus.Text = (IsRunning("SteamP2PInfo") ? P2PTelemetryAdapter.LastStatus : "SteamP2PInfo 未启动，延迟未知") + "；" + SteamFriendQuery.LastStatus;
            selfId = DetectSelf(); engine.SelfId = selfId;
            var processes = Process.GetProcessesByName("nightreign"); string identity = ""; DateTime? start = null;
            try
            {
                if (processes.Length > 0)
                {
                    var p = processes[0]; identity = p.Id.ToString();
                    try { start = p.StartTime.ToUniversalTime(); identity += "-" + start.Value.Ticks; } catch (System.ComponentModel.Win32Exception) { }
                }
            }
            finally { foreach (var p in processes) p.Dispose(); }
            int.TryParse(identity.Split('-')[0], out gamePid);
            Volatile.Write(ref snapshot, reader.Poll(identity, start));
            connection.Text = snapshot.Status + (selfId == "" ? "" : "；本人：" + selfId);
            trayStatus.Text = snapshot.Status;
            connection.ForeColor = snapshot.Ready ? Color.FromArgb(38, 104, 75) : Color.FromArgb(140, 87, 20);
            UpdateGrid();
            UpdateArchiveFeatures(identity != "");
            foreach (var id in snapshot.Ids)
                if (!resolving.Contains(id) && (!attempts.TryGetValue(id, out var last) || DateTime.UtcNow - last > TimeSpan.FromMinutes(15) || !names.ContainsKey(id) && DateTime.UtcNow - last > TimeSpan.FromSeconds(30))) _ = LoadName(id);
        }
        catch (Exception ex) { Volatile.Write(ref snapshot, new("", [], false, "无法读取队友信息：" + ex.Message)); connection.Text = snapshot.Status; Log(ex); }
    }
    async Task LoadName(string id)
    {
        resolving.Add(id); attempts[id] = DateTime.UtcNow;
        try { var p = await profiles.Resolve(id, stop.Token); if (!exiting) names[id] = p.Name; }
        catch (Exception ex) when (!exiting) { Log(ex); }
        finally { resolving.Remove(id); if (!exiting) UpdateGrid(); }
    }
    void UpdateGrid()
    {
        var s = Volatile.Read(ref snapshot);
        var rows = s.Ids.Where(id => id != selfId).Select(id => BuildPeerRow(id)).ToArray();
        var sig = string.Join("\n", rows.Select(row => string.Join("\t", row)));
        if (sig == signature) return; signature = sig;
        grid.Columns[11].Visible = rows.Any(row => row[11].Length != 0);
        var selected = grid.SelectedRows.Count > 0 ? (string?)grid.SelectedRows[0].Cells[1].Value : null;
        grid.Rows.Clear(); foreach (var row in rows) grid.Rows.Add(row);
        foreach (DataGridViewRow row in grid.Rows) if ((string?)row.Cells[1].Value == selected) row.Selected = true;
    }
    Task Record(bool refresh = true)
    {
        if (refresh) Poll();
        var encounter = rounds.FinishNow(DateTime.UtcNow) ?? archive.NextPending();
        if (encounter == null) Notify("当前没有可评价的队友；联机结束后会主动提醒。");
        else ShowReviewPrompt(encounter);
        return Task.CompletedTask;
    }
    void Notify(string text)
    {
        if (exiting) return;
        result.Text = DateTime.Now.ToString("HH:mm:ss") + "  " + text;
        tray.ShowBalloonTip(4000, "黑夜君临队友记录", text.Length <= 250 ? text : text[..250], ToolTipIcon.Info);
        try
        {
            Directory.CreateDirectory(Path.Combine(data, "logs"));
            File.AppendAllText(Path.Combine(data, "logs", "activity-" + DateTime.Now.ToString("yyyy-MM") + ".log"), DateTime.Now.ToString("O") + " " + text + Environment.NewLine);
        }
        catch (Exception ex) { Log(ex); }
    }
    void Log(Exception ex)
    {
        try { Directory.CreateDirectory(Path.Combine(data, "logs")); File.AppendAllText(Path.Combine(data, "logs", "errors.log"), DateTime.Now.ToString("O") + " " + ex + Environment.NewLine); } catch { }
    }
    void StartTool()
    {
        if (IsRunning("SteamP2PInfo")) { Notify("SteamP2PInfo 已经运行。请在原工具中确认已附加游戏。"); return; }
        try { Process.Start(new ProcessStartInfo(config.ToolPath) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(config.ToolPath)!, Verb = "runas" }); }
        catch (Exception ex) { Notify("无法启动 SteamP2PInfo：" + ex.Message); }
    }
    void Open(string target)
    {
        try { Process.Start(new ProcessStartInfo(target) { UseShellExecute = true }); }
        catch (Exception ex) { Notify("无法打开：" + ex.Message); }
    }
    void SaveConfig() => JsonStore.Write(Path.Combine(data, "config.json"), config);
    void ManageBlacklist() { using var f = new BlacklistForm(blacklist, profiles); f.ShowDialog(this); UpdateGrid(); }
    void BlacklistSelected()
    {
        if (grid.SelectedRows.Count == 0) { Notify("请先选中一位当前队友。"); return; }
        var row = grid.SelectedRows[0]; string id = (string)row.Cells[1].Value;
        var note = Prompt.Ask(this, "将队友加入黑名单", "备注（可留空）：", ""); if (note == null) return;
        try { blacklist.Add(id, names.GetValueOrDefault(id) ?? "", note); UpdateGrid(); Notify("已将该队友加入本地黑名单。"); }
        catch (Exception ex) { Notify("保存黑名单失败：" + ex.Message); }
    }
    void ResetSession()
    {
        if (snapshot.Key == "") { Notify("当前没有可重置的联机会话。"); return; }
        try { archive.StartNewRound(snapshot.Key); Poll(); Notify("已标记为新一局，上一局可在历史中评价。"); }
        catch (Exception ex) { Notify("标记新局未完成：" + ex.Message); }
    }
    bool SetHotkey(int key, uint modifiers)
    {
        if (hotkeyRegistered && config.Hotkey == key && config.Modifiers == modifiers) return true;
        int oldKey = config.Hotkey; uint oldModifiers = config.Modifiers;
        if (hotkeyRegistered) NativeHotkey.UnregisterHotKey(Handle, NativeHotkey.Id);
        hotkeyRegistered = NativeHotkey.RegisterHotKey(Handle, NativeHotkey.Id, modifiers | NativeHotkey.NoRepeat, (uint)key);
        if (!hotkeyRegistered)
        {
            hotkeyRegistered = NativeHotkey.RegisterHotKey(Handle, NativeHotkey.Id, oldModifiers | NativeHotkey.NoRepeat, (uint)oldKey);
            Notify("快捷键注册失败，可能被其他程序占用。已尝试恢复原快捷键。"); UpdateInfo(); return false;
        }
        config.Hotkey = key; config.Modifiers = modifiers; SaveConfig(); UpdateInfo(); return true;
    }
    void ChangeHotkey()
    {
        using var f = new HotkeyForm(); if (f.ShowDialog(this) == DialogResult.OK) SetHotkey(f.SelectedKey, f.Modifiers);
    }
    void Settings()
    {
        using var f = new SettingsForm(config); if (f.ShowDialog(this) != DialogResult.OK) return;
        SaveConfig(); reader = new(Path.Combine(config.SteamPath, "logs", "ipc_SteamClient.log"), engine); Poll();
    }
    protected override void WndProc(ref Message m)
    {
        if (m.Msg == NativeHotkey.Message && (int)m.WParam == NativeHotkey.Id)
        {
            long tick = Environment.TickCount64;
            if (tick - lastTrigger >= 1200) { lastTrigger = tick; _ = Record(); }
        }
        base.WndProc(ref m);
    }
    void Restore() { Show(); WindowState = FormWindowState.Normal; Activate(); }
    void Exit()
    {
        exiting = true; timer.Stop(); stop.Cancel(); tray.Visible = false;
        CloseArchiveWindows();
        if (hotkeyRegistered) NativeHotkey.UnregisterHotKey(Handle, NativeHotkey.Id);
        Close();
    }
    protected override void Dispose(bool disposing)
    {
        if (disposing) { timer.Dispose(); tray.Dispose(); stop.Cancel(); }
        base.Dispose(disposing);
    }
    async Task SmokeTest()
    {
        try
        {
            if (!hotkeyRegistered) throw new Exception("全局快捷键未注册");
            if (grid.Columns.Count != 13 || !tray.Visible) throw new Exception("主界面或托盘初始化失败");
            Volatile.Write(ref snapshot, new("", [], false, "当前没有检测到队友。"));
            await Record(false);
            if (!result.Text.Contains("游戏未运行") && !result.Text.Contains("当前没有") && !result.Text.Contains("IPC")) throw new Exception("无队友提示未显示：" + result.Text);
            var testA = SteamIds.FromAccount(10001); var testB = SteamIds.FromAccount(10002);
            names[testA] = "示例队友 A"; names[testB] = "示例队友 B";
            blacklist.Add(testB, names[testB], "GUI 测试好友");
            telemetry[testA] = new(testA, 45, 123.5, ReadUtc: DateTime.UtcNow, IsFriend: true);
            telemetry[testB] = new(testB, ReadUtc: DateTime.UtcNow);
            Volatile.Write(ref snapshot, new("gui-test-session", [testA, testB], true, "测试连接"));
            archive.ReplaceDocumentEntries([
                new TencentSheetEntry("smoke-red", testA, "示例", "不显示的红黑榜其他列", "红黑榜", "https://docs.qq.com/sheet/DEMO", 2)
                    { Compositions = ["惊人的老人👴", "神人😵", "⚠卡比", "不懂事萌新👶", "CE😈"] },
                new("smoke-community", testA, "示例", "社区详情不展开", "社区被挂的人", "https://docs.qq.com/sheet/DEMO", 3),
                new("smoke-name-only", "", names[testA], "老队友评价", "野排记录", "https://docs.qq.com/sheet/DEMO", 10)
                    { ReviewText = "老队友评价", RoundKey = "smoke-1" }
            ]);
            UpdateGrid();
            if (HintLabels(archive.History(testA)).Length != 6 || HintLabels(archive.History(testB)).Length != 0) throw new Exception("条件成分或社区标签错误");
            if (!((string)grid.Rows[0].Cells[5].Value).Contains("野排 1 局（昵称）") || (string)grid.Rows[0].Cells[6].Value != "老队友评价") throw new Exception("昵称后备匹配未接入实际队友界面");
            if (grid.Rows.Count != 2 || (string)grid.Rows[1].Cells[3].Value != "是" || (string)grid.Rows[0].Cells[12].Value != "Steam 好友" || (string)grid.Rows[1].Cells[12].Value != "未确认" || (string)grid.Rows[0].Cells[7].Value != "45 ms") throw new Exception("队友列表或黑名单状态显示失败");
            connection.Text = "GUI 隔离测试：2 位示例队友（未连接游戏、未写入工作簿）";
            using var bitmap = new Bitmap(Width, Height); DrawToBitmap(bitmap, new Rectangle(0, 0, Width, Height)); bitmap.Save(Path.Combine(data, "gui-smoke.png"));
            Close(); // The close button must hide, not exit.
            if (Visible || exiting) throw new Exception("关闭窗口未正确最小化到托盘");
            Restore(); if (!Visible) throw new Exception("托盘恢复失败");
            using var black = new BlacklistForm(blacklist, profiles);
            using var hotkeys = new HotkeyForm(); using var settings = new SettingsForm(config);
            SmokeArchive(testA, testB);
            File.WriteAllText(Path.Combine(data, "gui-smoke-result.txt"), "PASS: GUI, two-player table, blacklist indicator, tray, hotkey registration, empty-session notification, close-to-tray, restore, history, pending review, overlay/review/prompt/Tencent forms, DPAPI credentials round-trip. No workbook written; no cloud requests.");
        }
        catch (Exception ex) { File.WriteAllText(Path.Combine(data, "gui-smoke-result.txt"), "FAIL: " + ex); Environment.ExitCode = 1; }
        finally { Exit(); }
    }
}
