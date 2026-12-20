using System.Diagnostics;
using NightReignRecorder.Core;

namespace NightReignRecorder;

internal sealed class TencentForm : Form
{
    public TencentForm(AppConfig config, string secretFile, Action saveConfig, Func<Task<string>> sync, Func<string>? retryUnknown = null)
    {
        Text = "腾讯文档同步"; Font = new Font("Microsoft YaHei UI", 10); ClientSize = new Size(840, 590); StartPosition = FormStartPosition.CenterParent;
        var settings = config.Tencent; var credentials = SecretStore.Load(secretFile);
        TencentReviewLayout? reviewLayout = settings.ReviewLayout;
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 9, Padding = new Padding(18) };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 135)); layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        var intro = new Label { Text = "读取：野排记录、红黑榜、社区被挂的人。\n写入：将每局队友评价追加到“野排记录”，保留已有历史；其他表不写入。", AutoSize = true, MaximumSize = new Size(785, 70) };
        layout.Controls.Add(intro, 0, 0); layout.SetColumnSpan(intro, 2);
        TextBox Field(string name, string text, int row, bool secret = false)
        {
            layout.Controls.Add(new Label { Text = name, AutoSize = true, Margin = new Padding(4, 10, 4, 4) }, 0, row);
            var box = new TextBox { Text = text, Dock = DockStyle.Fill, UseSystemPasswordChar = secret, Margin = new Padding(4, 8, 4, 8) };
            layout.Controls.Add(box, 1, row); return box;
        }
        var url = Field("表格分享链接", settings.DocumentUrl, 1);
        var token = Field("个人 Token", credentials?.PersonalToken ?? "", 2, true);
        token.PlaceholderText = "推荐点击下方“浏览器授权”；也可在本机粘贴官方个人 Token";
        var start = new CheckBox { Text = "每次启动工具时立即读取指定三个表", Checked = settings.RefreshOnStart, AutoSize = true };
        var auto = new CheckBox { Text = "后台定期刷新", Checked = settings.AutoSync, AutoSize = true };
        var seconds = new NumericUpDown { Minimum = 30, Maximum = 3600, Increment = 30, Value = Math.Clamp(settings.RefreshSeconds, 30, 3600), Width = 85 };
        var interval = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill }; interval.Controls.AddRange([auto, seconds, new Label { Text = "秒", AutoSize = true, Padding = new Padding(0, 5, 0, 0) }]);
        var upload = new CheckBox { Text = "保存新评价后立即追加到“野排记录”", Checked = settings.UploadReviews, AutoSize = true };
        layout.Controls.Add(start, 1, 3); layout.Controls.Add(interval, 1, 4); layout.Controls.Add(upload, 1, 5);
        var authButtons = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill };
        var authorize = new Button { Text = "浏览器授权", AutoSize = true, Height = 34 };
        var complete = new Button { Text = "我已完成授权", AutoSize = true, Height = 34, Enabled = false };
        var doc = new Button { Text = "打开在线表格", AutoSize = true, Height = 34 };
        var columns = new Button { Text = "无表头列设置", AutoSize = true, Height = 34 };
        authButtons.Controls.AddRange([authorize, complete, doc, columns]); layout.Controls.Add(authButtons, 1, 6);
        var status = new Label { Text = "授权后点击“立即同步”。新评价先保存到本机，断网后可补传；旧历史不自动整批上传。\n无表头的“野排记录”可通过“无表头列设置”指定昵称、评价、Steam链接与对局序号列。其他列保持不动。", AutoSize = true, MaximumSize = new Size(785, 110), ForeColor = Color.DimGray };
        layout.Controls.Add(status, 0, 7); layout.SetColumnSpan(status, 2);
        var buttons = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill };
        var save = new Button { Text = "保存配置", AutoSize = true, Height = 34 };
        var run = new Button { Text = "立即同步", AutoSize = true, Height = 34 };
        var retry = new Button { Text = "核实后重试待确认评价", AutoSize = true, Height = 34, Enabled = retryUnknown != null };
        buttons.Controls.AddRange([save, run, retry]); layout.Controls.Add(buttons, 0, 8); layout.SetColumnSpan(buttons, 2);
        Controls.Add(layout);
        void Save()
        {
            TencentMcpClient.DocumentKey(url.Text);
            string value = token.Text.Trim();
            if (value.Length > 8192 || value.Any(c => c < 33 || c > 126)) throw new ArgumentException("个人 Token 格式无效，请勿包含空格或换行。");
            if (value != "") { credentials = new(PersonalToken: value); SecretStore.Save(secretFile, credentials); }
            config.Tencent = new()
            {
                DocumentUrl = url.Text.Trim(), AuthorName = settings.AuthorName, FileId = settings.FileId,
                AutoSync = auto.Checked, RefreshOnStart = start.Checked, RefreshSeconds = (int)seconds.Value,
                UploadReviews = upload.Checked, ReadOnly = !upload.Checked, ReviewLayout = reviewLayout
            };
            saveConfig();
        }
        bool busy = false; TencentBrowserAuth? flow = null;
        void Busy(bool value) { busy = value; buttons.Enabled = authButtons.Enabled = !value; }
        save.Click += (_, _) => { try { Save(); status.Text = "配置已保存。勾选自动同步后，启动与保存评价时会按设置同步。"; } catch (Exception ex) { status.Text = ex.Message; } };
        run.Click += async (_, _) =>
        {
            if (busy) return; Busy(true); status.Text = "正在读取三个表并同步待上传评价…";
            try { Save(); status.Text = await sync(); } catch (Exception ex) { status.Text = "同步未完成：" + ex.Message; }
            finally { Busy(false); }
        };
        authorize.Click += (_, _) =>
        {
            try
            {
                flow?.Dispose(); flow = new();
                Process.Start(new ProcessStartInfo(flow.Url) { UseShellExecute = true }); complete.Enabled = true;
                status.Text = "请在腾讯官方页面登录并允许授权，再返回点击“我已完成授权”。链接约5分钟有效；Token 不会显示到聊天。";
            }
            catch (Exception ex) { status.Text = "打开授权页面未完成：" + ex.Message; }
        };
        complete.Click += async (_, _) =>
        {
            if (busy || flow == null) return; Busy(true); status.Text = "正在完成本机授权…";
            try
            {
                var result = await flow.Finish(); token.Text = result.PersonalToken; Save();
                flow.Dispose(); flow = null; complete.Enabled = false;
                status.Text = "授权已在本机加密保存。正在读取资料和上传评价…"; status.Text = await sync();
            }
            catch (Exception ex) { status.Text = "授权或同步未完成：" + ex.Message; }
            finally { Busy(false); }
        };
        retry.Click += async (_, _) =>
        {
            if (busy || retryUnknown == null) return;
            if (MessageBox.Show(this, "仅在你已核对在线文档、确认没有重复评价后继续。若在线行已删除、移动或内容被修改，重新追加可能产生重复。\n确认重新尝试尚未核实的评价？", "核实上传结果", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            Busy(true);
            try { Save(); status.Text = retryUnknown() + "\n" + await sync(); } catch (Exception ex) { status.Text = ex.Message; }
            finally { Busy(false); }
        };
        columns.Click += (_, _) =>
        {
            try
            {
                string document = TencentMcpClient.DocumentKey(url.Text);
                using var form = new Form { Text = "无表头列设置", ClientSize = new Size(510, 310), StartPosition = FormStartPosition.CenterParent, Font = Font };
                form.Controls.Add(new Label { Text = "按当前表格实际列设置：A=1，B=2，C=3，以此类推。\n仅在没有可识别表头时使用；设置仅绑定当前文档。", AutoSize = true, Location = new Point(16, 15) });
                NumericUpDown Column(string text, int value, int y, bool optional = false)
                {
                    form.Controls.Add(new Label { Text = text, AutoSize = true, Location = new Point(20, y + 4) });
                    var control = new NumericUpDown { Minimum = optional ? 0 : 1, Maximum = 200, Value = Math.Clamp(value, optional ? 0 : 1, 200), Location = new Point(255, y), Width = 110 };
                    form.Controls.Add(control); return control;
                }
                var name = Column("昵称列", (reviewLayout?.NameColumn ?? 1) + 1, 75);
                var rating = Column("评价列", (reviewLayout?.RatingColumn ?? 2) + 1, 115);
                var link = Column("Steam链接列", (reviewLayout?.LinkColumn ?? 4) + 1, 155);
                var sequence = Column("对局序号列（0表示不写）", (reviewLayout?.SequenceColumn ?? -1) + 1, 195, true);
                var saveColumns = new Button { Text = "确认列设置", Location = new Point(260, 255), Size = new Size(120, 34), DialogResult = DialogResult.OK };
                var cancel = new Button { Text = "取消", Location = new Point(390, 255), Size = new Size(100, 34), DialogResult = DialogResult.Cancel };
                form.Controls.AddRange([saveColumns, cancel]); form.AcceptButton = saveColumns; form.CancelButton = cancel;
                if (form.ShowDialog(this) != DialogResult.OK) return;
                int[] selected = [(int)name.Value, (int)rating.Value, (int)link.Value];
                if (sequence.Value > 0) selected = [.. selected, (int)sequence.Value];
                if (selected.Distinct().Count() != selected.Length) throw new ArgumentException("每个用途必须选择不同的列。");
                reviewLayout = new() { DocumentKey = document, NameColumn = (int)name.Value - 1, RatingColumn = (int)rating.Value - 1, LinkColumn = (int)link.Value - 1, SequenceColumn = (int)sequence.Value - 1 };
                Save(); status.Text = "已保存当前文档的无表头列设置。点击“立即同步”进行读取和追加。";
            }
            catch (Exception ex) { status.Text = ex.Message; }
        };
        doc.Click += (_, _) =>
        {
            try { TencentMcpClient.DocumentKey(url.Text); Process.Start(new ProcessStartInfo(url.Text.Trim()) { UseShellExecute = true }); }
            catch (Exception ex) { status.Text = ex.Message; }
        };
        FormClosing += (_, e) => { if (busy) { e.Cancel = true; status.Text = "正在完成请求，请稍候。"; } };
        FormClosed += (_, _) => flow?.Dispose();
    }
}
