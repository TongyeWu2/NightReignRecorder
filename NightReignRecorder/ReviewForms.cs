using NightReignRecorder.Core;

namespace NightReignRecorder;

internal sealed class ReviewPromptForm : Form
{
    public string EncounterId { get; }
    public event Action? ReviewRequested;
    public event Action? SkipRequested;
    protected override bool ShowWithoutActivation => true;
    protected override CreateParams CreateParams { get { var p = base.CreateParams; p.ExStyle |= 0x08000000 | 0x80 | 0x8; return p; } }
    public ReviewPromptForm(Encounter encounter)
    {
        EncounterId = encounter.Id;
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
        var area = Screen.PrimaryScreen!.WorkingArea; Location = new Point(area.Right - Width - 20, area.Bottom - Height - 25); UiTheme.Apply(this);
    }
}


internal sealed class ReviewForm : Form
{
    sealed record Editor(EncounterPlayer Player,TextBox Rating,TextBox Comment,ComboBox Ce,NumericUpDown Hours,CheckBox Manual,double? AutoHours)
    { public double? CurrentHours {get;set;}=AutoHours; public Label? HoursDisplay {get;set;} }
    readonly List<Editor> editors=[];
    bool userRequested;
    public void RequestUserForeground()
    {
        if (IsDisposed) return;
        userRequested = true; ShowInTaskbar = true; TopMost = true;
        if (Visible) WindowActivation.Present(this, editors.FirstOrDefault()?.Rating);
    }
    public ReviewEvent[] Reviews { get; private set; }=[];
    public void UpdateProfile(SteamGameProfile profile)
    {
        if(IsDisposed)return;var editor=editors.FirstOrDefault(e=>e.Player.SteamId==profile.SteamId);if(editor==null)return;
        var resolved=PeerHoursPresentation.Resolve(profile,editor.Player.Hours);
        editor.CurrentHours=resolved.Value;
        if(!editor.Manual.Checked)editor.Hours.Value=(decimal)Math.Clamp(editor.CurrentHours??0,0,999999);
        if(editor.HoursDisplay!=null){editor.HoursDisplay.Text=resolved.Text+"  ·  "+(resolved.Automatic?resolved.Source:"时长不必填写");editor.HoursDisplay.ForeColor=resolved.Automatic?UiTheme.Good:UiTheme.Muted;}
    }
    public ReviewForm(Encounter encounter,ArchiveStore archive,string author,IReadOnlyDictionary<string,SteamGameProfile>? profiles=null)
    {
        Text="评价本局队友";ClientSize=new(850,Math.Min(780,155+encounter.Players.Count*278));MinimumSize=new(720,510);
        StartPosition=FormStartPosition.CenterParent;Font=UiTheme.Body;BackColor=UiTheme.Background;ForeColor=UiTheme.Text;AutoScaleMode=AutoScaleMode.Dpi;
        var root=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=1,RowCount=3,Padding=new(22),BackColor=UiTheme.Background};
        root.RowStyles.Add(new(SizeType.Absolute,63));root.RowStyles.Add(new(SizeType.Percent,100));root.RowStyles.Add(new(SizeType.Absolute,57));
        var heading=new Panel{Dock=DockStyle.Fill};
        heading.Controls.Add(UiTheme.Label("评价本局队友",UiTheme.Heading));
        var description=UiTheme.Label(encounter.ReviewState=="skipped"?"本局已跳过。保存补评后才计入一起游玩次数，并按设置同步腾讯文档。":"先保存在本机，再追加到腾讯文档。Steam 时长自动带入，无需补填。",UiTheme.Small,UiTheme.Muted);description.Location=new(1,37);heading.Controls.Add(description);root.Controls.Add(heading,0,0);
        var body=new FlowLayoutPanel{Dock=DockStyle.Fill,FlowDirection=FlowDirection.TopDown,WrapContents=false,AutoScroll=true,Padding=Padding.Empty,Margin=Padding.Empty,BackColor=UiTheme.Background};
        foreach(var p in encounter.Players)
        {
            var old=archive.History(p.SteamId,name:p.Name).Local;var profile=profiles?.GetValueOrDefault(p.SteamId);
            var sameMatch=archive.Snapshot.Reviews.Where(r=>r.MatchId==encounter.Id && r.SteamId==p.SteamId && r.AuthorId==archive.AuthorId)
                .OrderByDescending(r=>r.UpdatedUtc).FirstOrDefault();
            var resolved=PeerHoursPresentation.Resolve(profile,p.Hours);double? automatic=resolved.Value;
            var card=new SlatePanel{Size=new(785,270),Padding=new(15),Margin=new(0,0,0,13)};
            var layout=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=2,RowCount=5,BackColor=UiTheme.Surface,Padding=Padding.Empty,Margin=Padding.Empty};
            layout.ColumnStyles.Add(new(SizeType.Percent,100));layout.ColumnStyles.Add(new(SizeType.Absolute,205));
            layout.RowStyles.Add(new(SizeType.Absolute,43));layout.RowStyles.Add(new(SizeType.Absolute,57));layout.RowStyles.Add(new(SizeType.Absolute,28));layout.RowStyles.Add(new(SizeType.Percent,100));layout.RowStyles.Add(new(SizeType.Absolute,30));
            var name=UiTheme.Label(p.Name,UiTheme.Name);name.Margin=new(0,0,0,0);layout.Controls.Add(name,0,0);
            string hoursText=resolved.Text;
            var hoursLabel=UiTheme.Label(hoursText+"  ·  "+(resolved.Automatic?resolved.Source:"时长不必填写"),UiTheme.Caption,automatic.HasValue?UiTheme.Good:UiTheme.Muted);
            hoursLabel.Dock=DockStyle.Fill;hoursLabel.AutoSize=false;hoursLabel.TextAlign=ContentAlignment.TopRight;layout.Controls.Add(hoursLabel,1,0);
            var rating=new TextBox{Dock=DockStyle.Bottom,PlaceholderText="一句话记住这位队友",MaxLength=300,Text=p.Build,Margin=new(0,0,14,5)};
            var rateBox=new Panel{Dock=DockStyle.Fill,BackColor=UiTheme.Surface,Margin=Padding.Empty};
            rateBox.Controls.Add(UiTheme.Label("本局评价",UiTheme.Small));rateBox.Controls.Add(rating);layout.Controls.Add(rateBox,0,1);
            var ce=new ComboBox{Dock=DockStyle.Bottom,DropDownStyle=ComboBoxStyle.DropDownList,Margin=new(0,0,0,5),Name="ce-choice",Tag=p.SteamId};
            ce.Items.AddRange(CeAssessment.Options);ce.SelectedItem=CeAssessment.EditorValue(sameMatch?.CeNote);
            var ceBox=new Panel{Dock=DockStyle.Fill,BackColor=UiTheme.Surface,Margin=Padding.Empty};ceBox.Controls.Add(UiTheme.Label("CE 标记",UiTheme.Small));ceBox.Controls.Add(ce);layout.Controls.Add(ceBox,1,1);
            var choices=new FlowLayoutPanel{Dock=DockStyle.Fill,AutoSize=false,WrapContents=false,Margin=Padding.Empty,BackColor=UiTheme.Surface};
            foreach(var value in new[]{"配合很好","表现不错","一般","配合欠佳"}){string selected=value;var choice=UiTheme.Button(value,()=>rating.Text=selected,quiet:true);choice.Font=UiTheme.Caption;choice.Height=25;choice.Margin=new(0,0,5,0);choices.Controls.Add(choice);}
            layout.Controls.Add(choices,0,2);layout.SetColumnSpan(choices,2);
            var comment=new TextBox{Dock=DockStyle.Fill,Multiline=true,MaxLength=2000,ScrollBars=ScrollBars.Vertical,PlaceholderText=old==null?"补充备注，例如：愿意等待，救援很及时":"上次："+old.Rating+" "+old.Comment,Margin=new(0,8,0,4)};
            layout.Controls.Add(comment,0,3);layout.SetColumnSpan(comment,2);
            var manual=new CheckBox{Text="手动修正时长",AutoSize=true,ForeColor=UiTheme.Muted,BackColor=UiTheme.Surface,Margin=new(0,7,0,0)};
            var number=new NumericUpDown{Minimum=0,Maximum=999999,DecimalPlaces=1,Value=(decimal)Math.Clamp(automatic??old?.Hours??0,0,999999),Width=110,Enabled=true,Visible=false,Margin=new(9,3,0,0)};
            var manualRow=new FlowLayoutPanel{Dock=DockStyle.Fill,WrapContents=false,Margin=Padding.Empty,BackColor=UiTheme.Surface};
            var unit=UiTheme.Label("小时",UiTheme.Caption,UiTheme.Muted);unit.Visible=false;
            manual.CheckedChanged+=(_,_)=>{number.Visible=manual.Checked;unit.Visible=manual.Checked;};manualRow.Controls.AddRange([manual,number,unit]);
            layout.Controls.Add(manualRow,0,4);layout.SetColumnSpan(manualRow,2);
            card.Controls.Add(layout);UiTheme.Apply(card);body.Controls.Add(card);editors.Add(new(p,rating,comment,ce,number,manual,automatic){HoursDisplay=hoursLabel});
        }
        void LayoutEditors(){foreach(Control item in body.Controls)item.Width=Math.Max(540,body.ClientSize.Width-SystemInformation.VerticalScrollBarWidth-4);}
        body.Resize+=(_,_)=>LayoutEditors();Shown+=(_,_)=>LayoutEditors();root.Controls.Add(body,0,1);
        var footer=new FlowLayoutPanel{Dock=DockStyle.Fill,FlowDirection=FlowDirection.RightToLeft,WrapContents=false,Padding=new(0,13,0,0),BackColor=UiTheme.Background};
        var save=UiTheme.Button("保存并同步",()=>Save(),"cloud-upload",primary:true);
        var later=UiTheme.Button("稍后再评",()=>{DialogResult=DialogResult.Cancel;Close();},quiet:true);later.DialogResult=DialogResult.Cancel;
        footer.Controls.AddRange([save,later]);
        if (encounter.ReviewState != "reviewed") { var skip=UiTheme.Button("跳过本局",()=>{DialogResult=DialogResult.Ignore;Close();},quiet:true);footer.Controls.Add(skip); }root.Controls.Add(footer,0,2);Controls.Add(root);CancelButton=later;AcceptButton=save;
        Shown+=(_,_)=>
        {
            UiTheme.DarkCaption(this);
            if (!userRequested) return;
            var area = Screen.FromPoint(Cursor.Position).WorkingArea;
            Location = new Point(area.Left + Math.Max(0,(area.Width-Width)/2), area.Top + Math.Max(0,(area.Height-Height)/2));
            BeginInvoke(new Action(()=>WindowActivation.Present(this,editors.FirstOrDefault()?.Rating)));
        };
        void Save()
        {
            if(editors.Any(e=>!CeAssessment.IsOption(e.Ce.SelectedItem as string)))
            {MessageBox.Show(this,"请为每位队友选择 CE 标记。","本局评价");return;}
            Reviews=editors.Select(e=>new ReviewEvent(Guid.NewGuid().ToString("N"),encounter.Id,e.Player.SteamId,e.Player.Name,
                e.Rating.Text.Trim().Length==0?"未评价":e.Rating.Text.Trim(),e.Comment.Text.Trim(),"",(string)e.Ce.SelectedItem!,
                e.Manual.Checked?(e.Hours.Value==0?null:(double)e.Hours.Value):e.CurrentHours,archive.AuthorId,author,DateTime.UtcNow)).ToArray();
            DialogResult=DialogResult.OK;
        }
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
        search.TextChanged += (_, _) => RefreshRows(); Controls.Add(grid); Controls.Add(search); Controls.Add(button); RefreshRows(); UiTheme.Apply(this);
    }
}
