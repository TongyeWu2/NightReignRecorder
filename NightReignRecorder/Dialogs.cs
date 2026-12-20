using NightReignRecorder.Core;

namespace NightReignRecorder;

internal static class Prompt
{
    public static string? Ask(IWin32Window owner, string title, string label, string value)
    {
        using var f = new Form { Text = title, ClientSize = new Size(560, 165), StartPosition = FormStartPosition.CenterParent, Font = new Font("Microsoft YaHei UI", 10), FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false };
        f.Controls.Add(new Label { Text = label, AutoSize = true, Location = new Point(16, 15) });
        var text = new TextBox { Text = value, Location = new Point(16, 48), Width = 525 }; f.Controls.Add(text);
        var ok = new Button { Text = "确定", DialogResult = DialogResult.OK, Location = new Point(345, 110), Size = new Size(90, 32) };
        var cancel = new Button { Text = "取消", DialogResult = DialogResult.Cancel, Location = new Point(450, 110), Size = new Size(90, 32) };
        f.Controls.Add(ok); f.Controls.Add(cancel); f.AcceptButton = ok; f.CancelButton = cancel;
        return f.ShowDialog(owner) == DialogResult.OK ? text.Text : null;
    }
}

internal sealed class BlacklistForm : Form
{
    readonly Blacklist blacklist;
    readonly SteamProfiles profiles;
    readonly TextBox search = new() { Dock = DockStyle.Top, PlaceholderText = "搜索 SteamID、昵称或备注" };
    readonly DataGridView grid = new() { Dock = DockStyle.Fill, ReadOnly = true, AllowUserToAddRows = false, AllowUserToDeleteRows = false, MultiSelect = false, SelectionMode = DataGridViewSelectionMode.FullRowSelect, RowHeadersVisible = false, AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill };
    readonly Label status = new() { Dock = DockStyle.Bottom, Height = 38 };
    bool busy;
    public BlacklistForm(Blacklist blacklist, SteamProfiles profiles)
    {
        this.blacklist = blacklist; this.profiles = profiles;
        Text = "本地黑名单"; Font = new Font("Microsoft YaHei UI", 10); ClientSize = new Size(850, 480); StartPosition = FormStartPosition.CenterParent;
        foreach (var title in new[] { "SteamID64", "Steam 昵称", "备注" }) grid.Columns.Add(title, title);
        grid.RowTemplate.Height = 32;
        var actions = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 48 };
        var add = new Button { Text = "添加玩家", AutoSize = true, Height = 34 }; add.Click += async (_, _) => await Add();
        var remove = new Button { Text = "删除选中玩家", AutoSize = true, Height = 34 }; remove.Click += (_, _) => Remove();
        var note = new Button { Text = "修改备注", AutoSize = true, Height = 34 }; note.Click += (_, _) => EditNote();
        actions.Controls.AddRange([add, remove, note]);
        Controls.Add(grid); Controls.Add(search); Controls.Add(actions); Controls.Add(status);
        search.TextChanged += (_, _) => RefreshRows();
        FormClosing += (_, e) => { if (busy) { e.Cancel = true; status.Text = "正在解析 Steam 主页，请稍候。"; } };
        RefreshRows();
    }
    void RefreshRows()
    {
        var term = search.Text.Trim(); grid.Rows.Clear();
        foreach (var p in blacklist.Entries.Values.OrderBy(p => p.AddedUtc))
            if ((p.SteamId + " " + p.Name + " " + p.Note).Contains(term, StringComparison.OrdinalIgnoreCase)) grid.Rows.Add(p.SteamId, p.Name, p.Note);
        status.Text = $"共 {blacklist.Entries.Count} 位黑名单玩家，当前显示 {grid.Rows.Count} 位。只用于本地记录过滤。";
    }
    string? Selected() => grid.SelectedRows.Count == 0 ? null : grid.SelectedRows[0].Cells[0].Value as string;
    async Task Add()
    {
        if (busy) return;
        var input = Prompt.Ask(this, "添加黑名单", "SteamID64 或 Steam 主页链接：", ""); if (input == null) return;
        var note = Prompt.Ask(this, "玩家备注", "备注（可留空）：", ""); if (note == null) return;
        busy = true; status.Text = "正在解析 Steam 主页…";
        try
        {
            string? id = SteamIds.Direct(input); string name = "";
            if (id == null) { var p = await profiles.Resolve(input); id = p.SteamId; name = p.Name; }
            else { name = profiles.CachedName(id) ?? ""; }
            blacklist.Add(id, name, note); RefreshRows();
        }
        catch (Exception ex) { status.Text = "添加失败：" + ex.Message; }
        finally { busy = false; }
    }
    void Remove()
    {
        if (busy || Selected() is not { } id) return;
        try { blacklist.Remove(id); RefreshRows(); } catch (Exception ex) { status.Text = ex.Message; }
    }
    void EditNote()
    {
        if (busy || Selected() is not { } id) return;
        var p = blacklist.Entries[id]; var note = Prompt.Ask(this, "修改备注", "备注：", p.Note); if (note == null) return;
        try { blacklist.Add(id, p.Name, note); RefreshRows(); } catch (Exception ex) { status.Text = ex.Message; }
    }
}

internal sealed class HotkeyForm : Form
{
    public int SelectedKey { get; private set; }
    public uint Modifiers { get; private set; }
    public HotkeyForm()
    {
        Text = "修改全局快捷键"; ClientSize = new Size(500, 170); StartPosition = FormStartPosition.CenterParent; KeyPreview = true;
        Font = new Font("Microsoft YaHei UI", 11);
        var label = new Label { Text = "请按新的快捷键（可包含 Ctrl / Alt / Shift）", AutoSize = true, Location = new Point(20, 25) }; Controls.Add(label);
        var ok = new Button { Text = "保存", Enabled = false, DialogResult = DialogResult.OK, Location = new Point(280, 110), Size = new Size(90, 34) };
        Controls.Add(ok); Controls.Add(new Button { Text = "取消", DialogResult = DialogResult.Cancel, Location = new Point(390, 110), Size = new Size(90, 34) });
        KeyDown += (_, e) =>
        {
            e.SuppressKeyPress = true;
            if (e.KeyCode is Keys.ControlKey or Keys.ShiftKey or Keys.Menu or Keys.LWin or Keys.RWin) return;
            SelectedKey = (int)e.KeyCode; Modifiers = (uint)((e.Control ? 2 : 0) | (e.Alt ? 1 : 0) | (e.Shift ? 4 : 0));
            label.Text = "新快捷键：" + NativeHotkey.Display(SelectedKey, Modifiers); ok.Enabled = true;
        };
    }
}

internal sealed class SettingsForm : Form
{
    public SettingsForm(AppConfig config)
    {
        Text = "设置"; Font = new Font("Microsoft YaHei UI", 10); ClientSize = new Size(720, 310); StartPosition = FormStartPosition.CenterParent;
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 5, Padding = new Padding(16) };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 160)); layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        TextBox Field(string label, string value, int row)
        {
            layout.Controls.Add(new Label { Text = label, AutoSize = true, Margin = new Padding(4, 10, 4, 4) }, 0, row);
            var t = new TextBox { Text = value, Dock = DockStyle.Fill, Margin = new Padding(4, 8, 4, 8) }; layout.Controls.Add(t, 1, row); return t;
        }
        var own = Field("本人 SteamID64", config.SelfId, 0); var steam = Field("Steam 目录", config.SteamPath, 1); var tool = Field("SteamP2PInfo 路径", config.ToolPath, 2);
        layout.Controls.Add(new Label { Text = "本人 ID 留空时自动读取当前 Steam 登录账号。\n若日志未完整记录换局，使用“重置当前对局记录状态”。", AutoSize = true, MaximumSize = new Size(500, 80) }, 1, 3);
        var save = new Button { Text = "保存设置", AutoSize = true, Height = 36, Anchor = AnchorStyles.Right }; layout.Controls.Add(save, 1, 4);
        save.Click += (_, _) =>
        {
            if (own.Text.Trim() != "" && !SteamIds.Valid(own.Text.Trim())) { MessageBox.Show(this, "本人 SteamID64 格式无效。"); return; }
            if (!Directory.Exists(steam.Text.Trim()) || !File.Exists(tool.Text.Trim())) { MessageBox.Show(this, "请填写存在的 Steam 目录和 SteamP2PInfo.exe 路径。"); return; }
            config.SelfId = own.Text.Trim(); config.SteamPath = steam.Text.Trim(); config.ToolPath = tool.Text.Trim(); DialogResult = DialogResult.OK;
        };
        Controls.Add(layout);
    }
}
