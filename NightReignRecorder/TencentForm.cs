using System.Diagnostics;
using NightReignRecorder.Core;

namespace NightReignRecorder;

internal sealed class TencentForm : Form
{
    bool busy;
    internal bool IsBusy => busy;
    public TencentForm(AppConfig config, string secretFile, Action saveConfig, Func<Task<string>> sync, Func<string>? retryUnknown = null)
    {

        Text="腾讯文档同步";Font=UiTheme.Body;ClientSize=new(940,660);MinimumSize=new(760,570);StartPosition=FormStartPosition.CenterParent;BackColor=UiTheme.Background;
        var settings=config.Tencent;var credentials=SecretStore.Load(secretFile);
        TencentReviewLayout? reviewLayout=settings.ReviewLayout;
        var readSheets=settings.ReadSheets.Select(s=>s with {}).ToList();
        var root=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=1,RowCount=2,Padding=new(12),BackColor=UiTheme.Background};
        root.RowStyles.Add(new(SizeType.Percent,100));root.RowStyles.Add(new(SizeType.Absolute,55));
        var columnsLayout=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=2,RowCount=1,Margin=Padding.Empty,BackColor=UiTheme.Background};
        columnsLayout.ColumnStyles.Add(new(SizeType.Percent,54));columnsLayout.ColumnStyles.Add(new(SizeType.Percent,46));
        var left=UiLayout.Section("共享文档","新评价逐局追加，保留所有过去记录。");
        var right=UiLayout.Section("读取工作表与写入目标","按名称精确匹配，仅访问你选择的工作表。");right.Panel.Margin=Padding.Empty;
        var url=new TextBox{Text=settings.DocumentUrl};left.Content.Controls.Add(UiLayout.Field("腾讯文档链接",url));
        var authorized=UiTheme.Label(credentials?.PersonalToken.Length>0?"授权已在本机加密保存":"尚未完成腾讯文档授权",UiTheme.Small,credentials?.PersonalToken.Length>0?UiTheme.Good:UiTheme.Warning);
        authorized.Height=25;authorized.AutoSize=false;left.Content.Controls.Add(authorized);
        var authButtons=new FlowLayoutPanel{Height=78,WrapContents=true,BackColor=UiTheme.Surface,Margin=new(0,0,0,8)};
        var authorize=new SlateButton{Text="浏览器授权",IconName="external-link",AutoSize=true,Margin=new(0,0,6,6)};
        var complete=new SlateButton{Text="我已完成授权",IconName="check",AutoSize=true,Enabled=false,Margin=new(0,0,6,6)};
        var doc=new SlateButton{Text="打开在线表格",IconName="arrow-up-right",AutoSize=true,Quiet=true,Margin=new(0,0,6,6)};
        var columns=new SlateButton{Text="无表头列设置",IconName="sliders-horizontal",AutoSize=true,Quiet=true,Margin=new(0,0,6,6)};
        authButtons.Controls.AddRange([authorize,complete,doc,columns]);left.Content.Controls.Add(authButtons);
        var token=new TextBox{Text=credentials?.PersonalToken??"",UseSystemPasswordChar=true,PlaceholderText="仅在本机粘贴个人 Token"};
        var tokenField=UiLayout.Field("个人 Token",token);tokenField.Visible=false;
        var manual=new CheckBox{Text="手动填写个人 Token",AutoSize=false,Height=27,BackColor=UiTheme.Surface,ForeColor=UiTheme.Muted,Margin=new(0,0,0,5)};
        manual.CheckedChanged+=(_,_)=>tokenField.Visible=manual.Checked;left.Content.Controls.Add(manual);left.Content.Controls.Add(tokenField);
        var status=UiTheme.Label("新评价先保存在本机，断网时保留等待同步。\n仅读取所选表，仅向指定写入表追加。\n无表头的写入表请先设置列位置。",UiTheme.Small,UiTheme.Muted);
        status.AutoSize=false;status.Height=96;left.Content.Controls.Add(status);
        var writeName=new TextBox{Text=settings.WriteSheetName,MaxLength=200,Name="write-sheet-name"};
        var readSummary=new TextBox{Multiline=true,ReadOnly=true,Height=100,ScrollBars=ScrollBars.Vertical,Name="read-sheet-summary"};
        void RefreshSheets()=>readSummary.Text=readSheets.Count==0?"不读取在线工作表（仅上传评价）":string.Join(Environment.NewLine,readSheets.Select(s=>s.Name+"  ·  "+TencentWorksheets.Label(s.Role)));
        RefreshSheets();right.Content.Controls.Add(UiLayout.Field("评价写入工作表",writeName));
        right.Content.Controls.Add(readSummary);
        var customize=new SlateButton{Text="自定义读取 / 写入工作表",IconName="sliders-horizontal",AutoSize=true,Margin=new(0,7,0,8)};
        customize.Click+=(_,_)=>
        {
            using var form=new TencentWorksheetForm(readSheets,writeName.Text);
            if(form.ShowDialog(this)!=DialogResult.OK)return;
            readSheets=form.ReadSheets;writeName.Text=form.WriteSheetName;RefreshSheets();
            status.Text="工作表选择已调整。点击“保存配置”生效，“立即同步”可读取新选择。";
        };
        right.Content.Controls.Add(customize);
        var separator=new Panel{Height=1,BackColor=UiTheme.Border,Margin=new(0,5,0,13)};right.Content.Controls.Add(separator);
        var start=new CheckBox{Text="启动时读取所选工作表一次",Checked=settings.RefreshOnStart,Height=30,BackColor=UiTheme.Surface,ForeColor=UiTheme.Text};
        var policy=UiTheme.Label("后台不定时刷新，使用启动时读取的缓存。\n需要更新共享资料时，可点击「立即同步」。",UiTheme.Small,UiTheme.Muted);policy.AutoSize=false;policy.Height=60;
        var upload=new CheckBox{Text="保存新评价后立即上传",Checked=settings.UploadReviews,Height=30,BackColor=UiTheme.Surface,ForeColor=UiTheme.Text};
        right.Content.Controls.AddRange([start,upload,policy]);
        var hint=UiTheme.Label("已手工记录的历史不会自动补传。\n切换写入表后，旧待传仍保留在原目标；\n切回原文档和表名后可继续同步。",UiTheme.Caption,UiTheme.Muted);hint.AutoSize=false;hint.Height=76;hint.Margin=new(0,12,0,0);right.Content.Controls.Add(hint);
        columnsLayout.Controls.Add(left.Panel,0,0);columnsLayout.Controls.Add(right.Panel,1,0);root.Controls.Add(columnsLayout,0,0);
        var buttons=new FlowLayoutPanel{Dock=DockStyle.Fill,FlowDirection=FlowDirection.RightToLeft,WrapContents=false,Padding=new(0,13,0,0),BackColor=UiTheme.Background};
        var save=new SlateButton{Text="保存配置",IconName="check",AutoSize=true};
        var run=new SlateButton{Text="立即同步",IconName="refresh-cw",Primary=true,AutoSize=true};
        var retry=new SlateButton{Text="核实后重试待确认评价",IconName="info",Quiet=true,AutoSize=true,Enabled=retryUnknown!=null};
        buttons.Controls.AddRange([run,save,retry]);root.Controls.Add(buttons,0,1);Controls.Add(root);UiTheme.Apply(this);

        void Save()
        {
            TencentMcpClient.DocumentKey(url.Text);
            TencentWorksheets.Validate(new TencentSettings{ReadSheets=readSheets,WriteSheetName=writeName.Text});
            string value = token.Text.Trim();
            if (value.Length > 8192 || value.Any(c => c < 33 || c > 126)) throw new ArgumentException("个人 Token 格式无效，请勿包含空格或换行。");
            if (value != "") { credentials = new(PersonalToken: value); SecretStore.Save(secretFile, credentials); }
            config.Tencent = new()
            {
                DocumentUrl = url.Text.Trim(), AuthorName = settings.AuthorName, FileId = settings.FileId,
                AutoSync = false, SyncPolicyVersion = 1, RefreshOnStart = start.Checked, RefreshSeconds = settings.RefreshSeconds,
                UploadReviews = upload.Checked, ReadOnly = !upload.Checked, ReviewLayout = reviewLayout,
                ReadSheets = readSheets.Select(s=>s with {}).ToList(), WriteSheetName = writeName.Text
            };
            saveConfig();
        }
        busy = false; TencentBrowserAuth? flow = null;
        void Busy(bool value) { busy = value; buttons.Enabled = authButtons.Enabled = customize.Enabled = writeName.Enabled = !value; }
        save.Click += (_, _) => { try { Save(); status.Text = "配置已保存。按设置在启动时读取、保存评价时上传，后台不定时刷新。"; } catch (Exception ex) { status.Text = ex.Message; } };
        run.Click += async (_, _) =>
        {
            if (busy) return; Busy(true); status.Text = "正在读取所选工作表并同步当前写入表的待上传评价…";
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
                TencentWorksheets.ValidateName(writeName.Text);
                var activeLayout=reviewLayout?.DocumentKey==document && reviewLayout.SheetName==writeName.Text?reviewLayout:null;
                using var form = new Form { Text = "无表头列设置 - "+writeName.Text, ClientSize = new Size(510, 310), StartPosition = FormStartPosition.CenterParent, Font = Font };
                form.Controls.Add(new Label { Text = "按实际列设置：A=1，B=2，C=3，以此类推。\n仅用于无表头；绑定当前文档和写入工作表。", AutoSize = true, Location = new Point(16, 15) });
                NumericUpDown Column(string text, int value, int y, bool optional = false)
                {
                    form.Controls.Add(new Label { Text = text, AutoSize = true, Location = new Point(20, y + 4) });
                    var control = new NumericUpDown { Minimum = optional ? 0 : 1, Maximum = 200, Value = Math.Clamp(value, optional ? 0 : 1, 200), Location = new Point(255, y), Width = 110 };
                    form.Controls.Add(control); return control;
                }
                var name = Column("昵称列", (activeLayout?.NameColumn ?? 0) + 1, 75);
                var rating = Column("评价列", (activeLayout?.RatingColumn ?? 1) + 1, 115);
                var link = Column("Steam链接列", (activeLayout?.LinkColumn ?? 3) + 1, 155);
                var sequence = Column("对局序号列（0表示不写）", (activeLayout?.SequenceColumn ?? -1) + 1, 195, true);
                var saveColumns = new Button { Text = "确认列设置", Location = new Point(260, 255), Size = new Size(120, 34), DialogResult = DialogResult.OK };
                var cancel = new Button { Text = "取消", Location = new Point(390, 255), Size = new Size(100, 34), DialogResult = DialogResult.Cancel };
                form.Controls.AddRange([saveColumns, cancel]); form.AcceptButton = saveColumns; form.CancelButton = cancel;
                if (form.ShowDialog(this) != DialogResult.OK) return;
                int[] selected = [(int)name.Value, (int)rating.Value, (int)link.Value];
                if (sequence.Value > 0) selected = [.. selected, (int)sequence.Value];
                if (selected.Distinct().Count() != selected.Length) throw new ArgumentException("每个用途必须选择不同的列。");
                reviewLayout = new() { DocumentKey = document, SheetName = writeName.Text, NameColumn = (int)name.Value - 1, RatingColumn = (int)rating.Value - 1, LinkColumn = (int)link.Value - 1, SequenceColumn = (int)sequence.Value - 1 };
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
