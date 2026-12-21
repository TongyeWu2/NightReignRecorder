using NightReignRecorder.Core;

namespace NightReignRecorder;

internal sealed class TencentWorksheetForm : Form
{
    readonly DataGridView sheets = new() { Dock = DockStyle.Fill, AllowUserToAddRows = false, AllowUserToDeleteRows = true,
        RowHeadersVisible = false, AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill, SelectionMode = DataGridViewSelectionMode.FullRowSelect, MultiSelect = false };
    readonly TextBox write = new() { Dock = DockStyle.Fill, MaxLength = 200 };
    readonly Label error = UiTheme.Label("表名与在线标签完全一致，含空格。清空读取列表可只上传评价。", UiTheme.Small, UiTheme.Muted);
    public List<TencentReadSheet> ReadSheets { get; private set; } = [];
    public string WriteSheetName { get; private set; } = "";
    public TencentWorksheetForm(IEnumerable<TencentReadSheet> selected, string writeSheet)
    {
        Text = "自定义腾讯工作表"; ClientSize = new(730, 570); MinimumSize = new(650, 480);
        StartPosition = FormStartPosition.CenterParent; Font = UiTheme.Body; BackColor = UiTheme.Background;
        AutoScaleMode = AutoScaleMode.Dpi;
        var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 6, Padding = new(22), BackColor = UiTheme.Background };
        root.RowStyles.Add(new(SizeType.Absolute, 38)); root.RowStyles.Add(new(SizeType.Absolute, 76));
        root.RowStyles.Add(new(SizeType.Percent, 100)); root.RowStyles.Add(new(SizeType.Absolute, 42));
        root.RowStyles.Add(new(SizeType.Absolute, 46)); root.RowStyles.Add(new(SizeType.Absolute, 48));
        root.Controls.Add(UiTheme.Label("读取工作表与评价写入目标", UiTheme.Heading), 0, 0);
        write.Text = writeSheet; write.Name = "write-sheet-name";
        var writeField=UiLayout.Field("评价写入工作表（仅向这个表追加新评价）", write);writeField.Dock=DockStyle.Fill;
        root.Controls.Add(writeField, 0, 1);
        sheets.Name = "read-worksheet-grid";
        sheets.Columns.Add(new DataGridViewTextBoxColumn { Name = "sheet-name", HeaderText = "读取工作表名称", FillWeight = 62, MaxInputLength = 200 });
        sheets.Columns.Add(new DataGridViewComboBoxColumn { Name = "sheet-role", HeaderText = "读取用途", FillWeight = 38,
            DataSource = new[] { TencentWorksheets.Reviews, TencentWorksheets.Compositions, TencentWorksheets.Community }
                .Select(role => new RoleOption(role, TencentWorksheets.Label(role))).ToArray(), DisplayMember = "Label", ValueMember = "Role" });
        sheets.DefaultValuesNeeded += (_, e) => e.Row.Cells[1].Value = TencentWorksheets.Reviews;
        sheets.DataError += (_, e) => { e.ThrowException = false; error.Text = "请选择有效的读取用途。"; };
        void SetRows(IEnumerable<TencentReadSheet> rows) { sheets.Rows.Clear(); foreach (var row in rows) sheets.Rows.Add(row.Name, row.Role); }
        SetRows(selected); root.Controls.Add(sheets, 0, 2);
        var tools = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, Padding = new(0, 5, 0, 0) };
        tools.Controls.AddRange([UiTheme.Button("添加工作表", () =>
            {
                if(sheets.Rows.Count>=20){error.Text="最多配置 20 个读取工作表。";return;}
                int row=sheets.Rows.Add("",TencentWorksheets.Reviews);sheets.CurrentCell=sheets.Rows[row].Cells[0];sheets.BeginEdit(true);
            }, "plus", quiet: true),UiTheme.Button("删除选中", () => { if (sheets.CurrentRow is { IsNewRow: false } row) sheets.Rows.Remove(row); }, "minus", quiet: true),
            UiTheme.Button("恢复默认", () => { SetRows(TencentWorksheets.Defaults()); write.Text = TencentWorksheets.DefaultWriteSheet; }, "refresh-cw", quiet: true)]);
        root.Controls.Add(tools, 0, 3); error.AutoSize = false; error.Dock = DockStyle.Fill; root.Controls.Add(error, 0, 4);
        var actions = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft, WrapContents = false, Padding = new(0, 8, 0, 0) };
        var apply = UiTheme.Button("应用工作表设置", () =>
        {
            try
            {
                sheets.EndEdit();
                var rows = sheets.Rows.Cast<DataGridViewRow>().Where(r => !r.IsNewRow)
                    .Select(r => new TencentReadSheet(r.Cells[0].Value as string ?? "", r.Cells[1].Value as string ?? "")).ToList();
                TencentWorksheets.Validate(new TencentSettings { ReadSheets = rows, WriteSheetName = write.Text });
                ReadSheets = rows; WriteSheetName = write.Text; DialogResult = DialogResult.OK;
            }
            catch (Exception ex) { error.Text = ex.Message; error.ForeColor = UiTheme.Warning; }
        }, "check", primary: true);
        var cancel = UiTheme.Button("取消", () => { DialogResult = DialogResult.Cancel; }, quiet: true);
        actions.Controls.AddRange([apply, cancel]); root.Controls.Add(actions, 0, 5); Controls.Add(root); CancelButton = cancel;
        UiTheme.Apply(this);
    }
    sealed record RoleOption(string Role, string Label);
}
