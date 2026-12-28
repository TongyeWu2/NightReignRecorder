
using NightReignRecorder.Core;

namespace NightReignRecorder;

public sealed partial class MainForm
{
    readonly SteamGameProfiles publicProfiles=new();
    readonly Dictionary<string,SteamGameProfile> publicInfo=[];
    readonly Dictionary<string,DateTime> publicAttempts=[];
    readonly Dictionary<string,PeerCard> peerCards=[];
    readonly Dictionary<string,SlateButton> navButtons=[];
    Panel pageHost=null!, liveColumn=null!;
    FlowLayoutPanel liveCards=null!;
    TableLayoutPanel? liveBody;
    SlateButton finishRoundButton=null!;
    bool? lastTencentSucceeded;
    Label shellCloud=null!, shellConnection=null!, shellTool=null!, shellDocument=null!, emptyLive=null!;
    OverlayPreviewControl? shellPreview;
    Form? embeddedForm;
    string page="live";
    int publicReads;
    bool publicReading=>publicReads>0;
    event Action<SteamGameProfile>? PublicProfileRead;
    int S(int value)=>UiTheme.Scale(this,value);
    void FitShellToWorkArea()
    {
        if(smoke)return;var area=Screen.FromControl(this).WorkingArea;
        MinimumSize=new(Math.Min(S(1000),area.Width-S(16)),Math.Min(S(720),area.Height-S(24)));
        Size=new(Math.Min(Width,area.Width-S(16)),Math.Min(Height,area.Height-S(16)));
        Location=new(Math.Clamp(Left,area.Left,Math.Max(area.Left,area.Right-Width)),Math.Clamp(Top,area.Top,Math.Max(area.Top,area.Bottom-Height)));
    }
    SteamGameProfile? PublicFor(string id)=>publicInfo.GetValueOrDefault(id);
    PeerTelemetry? EffectiveTelemetry(string id)
    {
        var raw=CurrentTelemetry(id);var info=PublicFor(id);
        if(raw==null&&info==null)return null;
        double? hours=info?.HoursStatus==SteamHoursStatus.Private||info?.Visibility==SteamProfileVisibility.Private?null:info?.Hours??raw?.Hours;
        return (raw??new(id,ReadUtc:DateTime.UtcNow)) with { Hours=hours };
    }
    void BuildShell()
    {
        Text="黑夜君临队友档案";Font=UiTheme.Body;BackColor=UiTheme.Background;ForeColor=UiTheme.Text;
        AutoScaleMode=AutoScaleMode.Dpi;AutoScaleDimensions=new(96,96);
        ClientSize=new(1320,880);MinimumSize=new(1000,720);StartPosition=FormStartPosition.CenterScreen;
        Icon=UiIcons.ApplicationIcon;DoubleBuffered=true;HandleCreated+=(_,_)=>UiTheme.DarkCaption(this);
        Shown+=(_,_)=>FitShellToWorkArea();DpiChanged+=(_,_)=>BeginInvoke((Action)FitShellToWorkArea);
        // The existing data model remains available to keyboard actions and regression checks.
        foreach(var title in new[]{"Steam 昵称","SteamID64","Steam 主页链接","黑名单","本局待评","一起玩过","评价 / 流派","延迟","游玩时长","流派备注","CE手动标注","成分 / 提示","Steam 好友"})grid.Columns.Add(title,title);
        grid.ReadOnly=true;grid.AllowUserToAddRows=false;grid.SelectionMode=DataGridViewSelectionMode.FullRowSelect;grid.MultiSelect=false;
        var root=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=1,RowCount=3,Margin=Padding.Empty,Padding=Padding.Empty,BackColor=UiTheme.Background};
        root.RowStyles.Add(new(SizeType.Absolute,65));root.RowStyles.Add(new(SizeType.Percent,100));root.RowStyles.Add(new(SizeType.Absolute,35));
        var header=new Panel{Dock=DockStyle.Fill,BackColor=UiTheme.Surface,Padding=new(21,12,20,9)};
        var brand=UiTheme.Label("NightReign",UiTheme.Subheading);brand.Location=new(55,12);
        var caption=UiTheme.Label("T E A M M A T E   A R C H I V E",UiTheme.Caption,UiTheme.Muted);caption.Location=new(56,35);
        var moon=new PictureBox{Location=new(21,18),Size=new(25,25),SizeMode=PictureBoxSizeMode.Zoom,Image=UiIcons.Get("moon",25,UiTheme.Accent)};
        var headerActions=new FlowLayoutPanel{Dock=DockStyle.Right,AutoSize=true,WrapContents=false,BackColor=UiTheme.Surface};
        shellCloud=UiTheme.Label("腾讯文档未配置",UiTheme.Small,UiTheme.Muted);shellCloud.Padding=new(0,9,12,0);shellCloud.Cursor=Cursors.Hand;shellCloud.Click+=(_,_)=>ShowPage("sync");
        var finish=UiTheme.Button("本局结束 / 评价",FinishAndReview,"message-square",primary:true);finish.Height=36;finishRoundButton=finish;
        headerActions.Controls.AddRange([shellCloud,finish]);header.Controls.AddRange([brand,caption,moon,headerActions]);root.Controls.Add(header,0,0);
        var workspace=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=2,RowCount=1,Margin=Padding.Empty,Padding=Padding.Empty};
        workspace.ColumnStyles.Add(new(SizeType.Absolute,180));workspace.ColumnStyles.Add(new(SizeType.Percent,100));
        var sidebar=new Panel{Dock=DockStyle.Fill,BackColor=UiTheme.Surface,Padding=new(12,20,12,12)};
        var nav=new FlowLayoutPanel{Dock=DockStyle.Top,AutoSize=true,FlowDirection=FlowDirection.TopDown,WrapContents=false,BackColor=UiTheme.Surface};
        nav.Controls.Add(UiTheme.Label("工作区",UiTheme.Caption,UiTheme.Muted));
        foreach(var item in new[]{("live","当前对局","layout-dashboard"),("history","评价历史","history"),("blacklist","排除名单","ban"),("sync","腾讯文档","cloud"),("overlay","悬浮窗","panel-top"),("settings","设置","settings-2")})
        {
            string id=item.Item1;var button=UiTheme.Button(item.Item2,()=>ShowPage(id),item.Item3,quiet:true);
            button.AutoSize=false;button.AlignLeft=true;button.Size=new(155,42);button.Margin=new(0,3,0,3);nav.Controls.Add(button);navButtons[id]=button;
        }
        var start=UiTheme.Button("重新连接游戏",StartTool,"refresh-cw",quiet:true);start.Margin=new(0,18,0,0);nav.Controls.Add(start);
        var sideFooter=UiTheme.Label("你的野排档案\n本机保存 · 腾讯同步\nv2.9.1  /  Slate",UiTheme.Caption,UiTheme.Muted);sideFooter.Dock=DockStyle.Bottom;sideFooter.AutoSize=false;sideFooter.Height=69;sideFooter.Padding=new(7,7,0,0);
        sidebar.Controls.Add(nav);sidebar.Controls.Add(sideFooter);
        pageHost=new Panel{Dock=DockStyle.Fill,AutoScroll=true,BackColor=UiTheme.Background,Padding=new(24,23,24,16)};
        pageHost.Resize+=(_,_)=>LayoutLive();workspace.Controls.Add(sidebar,0,0);workspace.Controls.Add(pageHost,1,0);root.Controls.Add(workspace,0,1);
        var footer=new Panel{Dock=DockStyle.Fill,BackColor=UiTheme.Surface,Padding=new(15,0,15,0)};
        result.AutoSize=false;result.Dock=DockStyle.Fill;result.ForeColor=UiTheme.Muted;result.Font=UiTheme.Caption;result.TextAlign=ContentAlignment.MiddleLeft;result.AutoEllipsis=true;result.Margin=Padding.Empty;
        result.Text="准备就绪。Steam 公开时长自动读取，新评价按设置同步到腾讯文档。";footer.Controls.Add(result);root.Controls.Add(footer,0,2);
        Controls.Add(root);toolStatus.TextChanged+=(_,_)=>UpdateShellStatus();connection.TextChanged+=(_,_)=>UpdateShellStatus();fileLabel.TextChanged+=(_,_)=>UpdateShellStatus();hotkeyLabel.TextChanged+=(_,_)=>UpdateShellStatus();
        UpdateInfo();ShowPage("live");
    }
    void ShowPage(string value)
    {
        if(embeddedForm is BlacklistForm { IsBusy:true } || embeddedForm is TencentForm { IsBusy:true }){Notify("正在完成当前操作，请稍候再切换页面。");return;}
        page=value;embeddedForm?.Close();embeddedForm?.Dispose();embeddedForm=null;shellPreview=null;liveBody=null;
        foreach(Control child in pageHost.Controls.Cast<Control>().ToArray()){pageHost.Controls.Remove(child);child.Dispose();}
        peerCards.Clear();
        foreach(var pair in navButtons){pair.Value.Selected=pair.Key==page;pair.Value.Invalidate();}
        if(value=="live"){BuildLive();RefreshDashboard();return;}
        if(value=="overlay"){BuildOverlayPage();return;}
        Form view=value switch{
            "history"=>new HistoryForm(archive),"blacklist"=>new BlacklistForm(blacklist,profiles),
            "sync"=>new TencentForm(config,SecretFile,SaveTencentConfig,SyncShared,()=>$"已允许重试 {archive.ConfirmTencentRetry(config.Tencent.DocumentUrl,config.Tencent.WriteSheetName)} 条待确认评价。"),
            _=>new SettingsForm(config)
        };
        if(view is HistoryForm history){history.ReviewRequested+=EditReview;var g=Descendants(view).OfType<DataGridView>().FirstOrDefault();if(g!=null&&g.Columns.Count>5)g.Columns[5].Visible=false;}
        if(value=="settings")
        {
            foreach(var button in Descendants(view).OfType<Button>().Where(b=>b.Text=="保存设置"))
                button.Click+=(_,_)=>{if(view.DialogResult!=DialogResult.OK)return;SaveConfig();reader=new(Path.Combine(config.SteamPath,"logs","ipc_SteamClient.log"),engine);view.DialogResult=DialogResult.None;Poll();Notify("设置已保存。");};
        }
        var host=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=1,RowCount=2,BackColor=UiTheme.Background};
        host.RowStyles.Add(new(SizeType.Absolute,74));host.RowStyles.Add(new(SizeType.Percent,100));
        host.Controls.Add(PageHeader(value switch{"history"=>"评价历史","blacklist"=>"排除名单","sync"=>"腾讯文档",_=>"设置"},
            value switch{"history"=>"每一局的评价都保留，下一次遇见时不再陌生","blacklist"=>"固定队朋友不会进入新的野排记录","sync"=>"自定义读取工作表、显示用途和评价写入目标",_=>"配置 Steam、账号与记录习惯"},
            value=="history"?new[]{UiTheme.Button("导出 CSV",ExportReviews,"download")}:value=="settings"?new[]{UiTheme.Button("修改快捷键",ChangeHotkey,"keyboard")}:[]),0,0);
        embeddedForm=view;view.TopLevel=false;view.FormBorderStyle=FormBorderStyle.None;view.MinimumSize=Size.Empty;view.Dock=DockStyle.Fill;
        UiTheme.Apply(view);host.Controls.Add(view,0,1);pageHost.Controls.Add(host);view.Show();
        void FitLabels(){foreach(var label in Descendants(view).OfType<Label>().Where(l=>l.AutoSize&&l.MaximumSize.Width>0))label.MaximumSize=new(Math.Max(120,Math.Min(785,view.ClientSize.Width-48)),0);}
        view.Resize+=(_,_)=>FitLabels();FitLabels();
        if(value=="settings")
        {
            var row=Descendants(view).OfType<FlowLayoutPanel>().First(p=>p.Name=="settings-actions");
            row.Controls.AddRange([UiTheme.Button("软件更新",OpenUpdates,"refresh-cw"),UiTheme.Button("开启 Steam 日志",EnableSteamLog,"file-text"),UiTheme.Button("导出 CSV",ExportReviews,"download"),UiTheme.Button("退出程序",Exit,"log-out",quiet:true)]);
        }
        UpdateShellStatus();
    }
    static IEnumerable<Control> Descendants(Control root){foreach(Control child in root.Controls){yield return child;foreach(var sub in Descendants(child))yield return sub;}}
    Control PageHeader(string title,string subtitle,IReadOnlyList<SlateButton> actions)
    {
        var header=new Panel{Dock=DockStyle.Fill,Height=74,BackColor=UiTheme.Background,Margin=Padding.Empty};
        var text=UiTheme.Label(title,UiTheme.Heading);text.Location=new(0,0);
        var sub=UiTheme.Label(subtitle,UiTheme.Small,UiTheme.Muted);sub.Location=new(1,38);sub.AutoSize=false;sub.Size=new(600,22);sub.AutoEllipsis=true;
        var buttons=new FlowLayoutPanel{Dock=DockStyle.Right,AutoSize=true,WrapContents=false,Padding=new(0,5,0,0),BackColor=UiTheme.Background};
        foreach(var b in actions)buttons.Controls.Add(b);
        header.Controls.AddRange([text,sub,buttons]);header.Resize+=(_,_)=>sub.Width=Math.Max(160,header.Width-buttons.Width-15);return header;
    }
    void BuildLive()
    {
        var stack=new TableLayoutPanel{Dock=DockStyle.Top,AutoSize=true,AutoSizeMode=AutoSizeMode.GrowAndShrink,ColumnCount=1,RowCount=4,BackColor=UiTheme.Background,Margin=Padding.Empty};
        stack.RowStyles.Add(new(SizeType.Absolute,76));stack.RowStyles.Add(new(SizeType.Absolute,59));stack.RowStyles.Add(new(SizeType.AutoSize));stack.RowStyles.Add(new(SizeType.AutoSize));
        stack.Controls.Add(PageHeader("当前对局","已检测到的队友 · 在本局结束后留下评价",[UiTheme.Button("刷新队友",Poll,"refresh-cw"),UiTheme.Button("标记为新一局",ResetSession,"plus")]),0,0);
        var health=new SlatePanel{Dock=DockStyle.Fill,Margin=new(0,0,0,16),Padding=new(14,9,14,8)};
        var state=new FlowLayoutPanel{Dock=DockStyle.Fill,AutoSize=true,WrapContents=true,BackColor=UiTheme.Surface};
        shellTool=UiTheme.Label("等待 P2P",UiTheme.Small,UiTheme.Good);shellTool.Margin=new(0,0,22,0);
        shellConnection=UiTheme.Label("等待联机",UiTheme.Small,UiTheme.Muted);shellConnection.Margin=new(0,0,22,0);
        shellDocument=UiTheme.Label("腾讯文档",UiTheme.Small,UiTheme.Muted);state.Controls.AddRange([shellTool,shellConnection,shellDocument]);health.Controls.Add(state);stack.Controls.Add(health,0,1);
        liveBody=new TableLayoutPanel{Dock=DockStyle.Fill,AutoSize=true,ColumnCount=2,RowCount=1,BackColor=UiTheme.Background,Margin=Padding.Empty,Padding=Padding.Empty};
        liveBody.ColumnStyles.Add(new(SizeType.Percent,100));liveBody.ColumnStyles.Add(new(SizeType.Absolute,254));
        liveColumn=new Panel{Dock=DockStyle.Fill,AutoSize=true,Margin=new(0,0,18,0),BackColor=UiTheme.Background};
        liveCards=new FlowLayoutPanel{Dock=DockStyle.Top,AutoSize=true,FlowDirection=FlowDirection.TopDown,WrapContents=false,BackColor=UiTheme.Background,Margin=Padding.Empty,Padding=Padding.Empty};
        emptyLive=UiTheme.Label("等待下一次同行\n\n延迟检测已内置，游戏启动后自动连接。进入联机后将显示队友。\nSteam 公开时长会自动查询，无需手填。",UiTheme.Body,UiTheme.Muted);
        emptyLive.AutoSize=false;emptyLive.Dock=DockStyle.Top;emptyLive.Height=230;emptyLive.TextAlign=ContentAlignment.MiddleCenter;
        liveColumn.Controls.Add(liveCards);liveColumn.Controls.Add(emptyLive);liveBody.Controls.Add(liveColumn,0,0);
        var aside=new FlowLayoutPanel{Dock=DockStyle.Top,AutoSize=true,FlowDirection=FlowDirection.TopDown,WrapContents=false,BackColor=UiTheme.Background,Margin=Padding.Empty};
        var previewBox=new SlatePanel{Size=new(248,308),Margin=new(0,0,0,12),Padding=new(15)};
        var heading=UiTheme.Label("游戏内悬浮窗",UiTheme.Small);heading.Dock=DockStyle.Top;heading.Height=26;heading.AutoSize=false;
        shellPreview=new OverlayPreviewControl{Dock=DockStyle.Fill,Render=()=>overlay.RenderPreview()};
        var customize=UiTheme.Button("调整悬浮窗",()=>ShowPage("overlay"),"sliders-horizontal",quiet:true);customize.Dock=DockStyle.Bottom;customize.Height=34;
        previewBox.Controls.Add(shellPreview);previewBox.Controls.Add(heading);previewBox.Controls.Add(customize);aside.Controls.Add(previewBox);
        var sourceBox=new SlatePanel{Size=new(248,129),Margin=Padding.Empty,Padding=new(15)};
        var sourceTitle=UiTheme.Label("Steam 时长与资料",UiTheme.Small);sourceTitle.Dock=DockStyle.Top;sourceTitle.AutoSize=false;sourceTitle.Height=26;
        var sourceText=UiTheme.Label("公开时长自动读取。\n私密资料、关闭评论区分别标注。\n小丑 / 欢乐有趣仅在有数量时显示。",UiTheme.Caption,UiTheme.Muted);sourceText.Dock=DockStyle.Fill;sourceText.AutoSize=false;
        sourceBox.Controls.Add(sourceText);sourceBox.Controls.Add(sourceTitle);aside.Controls.Add(sourceBox);liveBody.Controls.Add(aside,1,0);stack.Controls.Add(liveBody,0,2);
        var recent=new SlatePanel{Dock=DockStyle.Fill,Height=130,Margin=new(0,18,0,0),Padding=new(15)};
        var recentTitle=UiTheme.Label("最近对局",UiTheme.Subheading);recentTitle.Dock=DockStyle.Top;recentTitle.Height=27;recentTitle.AutoSize=false;
        var rows=new Label{Dock=DockStyle.Fill,Name="recent-summary",AutoSize=false,Font=UiTheme.Small,ForeColor=UiTheme.Muted,BackColor=UiTheme.Surface,Padding=new(0,5,0,0)};
        var all=UiTheme.Button("全部历史",()=>ShowPage("history"),"arrow-up-right",quiet:true);all.Dock=DockStyle.Right;all.Width=112;
        recent.Controls.Add(rows);recent.Controls.Add(all);recent.Controls.Add(recentTitle);stack.Controls.Add(recent,0,3);pageHost.Controls.Add(stack);
        LayoutLive();UpdateShellStatus();
    }
    OverlayPeer[] DashboardPeers()
    {
        var s=snapshot;var ids=s.Ids.Where(id=>id!=selfId).ToArray();
        if(rounds.ActiveKey is {} activeKey && archive.Find(activeKey) is {} current)
            return current.Players.Select(p=>new OverlayPeer(p.SteamId,DisplayName(p.SteamId),archive.History(p.SteamId,current.Key,p.Name),
                EffectiveTelemetry(p.SteamId),blacklist.Contains(p.SteamId),PublicFor(p.SteamId),current.ReviewState)).ToArray();
        if(ids.Length>0)return ids.Select(id=>new OverlayPeer(id,DisplayName(id),HistoryFor(id,ArchiveKey(s)),EffectiveTelemetry(id),blacklist.Contains(id),PublicFor(id),archive.Find(ArchiveKey(s))?.ReviewState??"")).ToArray();
        if(archive.NextPending() is {} last)return last.Players.Select(p=>new OverlayPeer(p.SteamId,p.Name,archive.History(p.SteamId,last.Key,p.Name),
            new(p.SteamId,p.PingMs,p.Hours,ReadUtc:DateTime.UtcNow),blacklist.Contains(p.SteamId),PublicFor(p.SteamId),last.ReviewState)).ToArray();
        return [];
    }
    void RefreshDashboard()
    {
        if(page!="live"||liveCards==null||liveCards.IsDisposed)return;
        var peers=DashboardPeers();var ids=peers.Select(p=>p.SteamId).ToHashSet();
        foreach(var id in peerCards.Keys.Where(id=>!ids.Contains(id)).ToArray()){var card=peerCards[id];liveCards.Controls.Remove(card);card.Dispose();peerCards.Remove(id);}
        foreach(var peer in peers)
        {
            if(!peerCards.TryGetValue(peer.SteamId,out var card))
            {
                card=new(peer);card.ReviewRequested+=_=>FinishAndReview();card.ExcludeRequested+=ExcludeById;card.DetailsRequested+=ShowPeerDetails;card.ProfileRequested+=id=>Open(SteamIds.Url(id));
                peerCards[peer.SteamId]=card;liveCards.Controls.Add(card);
            }
            card.SetPeer(peer);
        }
        emptyLive.Visible=peers.Length==0;liveCards.Visible=peers.Length>0;LayoutLive();
        var recent=Descendants(pageHost).OfType<Label>().FirstOrDefault(l=>l.Name=="recent-summary");
        if(recent!=null)
        {
            var data=archive.Snapshot;
            recent.Text=string.Join("\n\n",data.Encounters.OrderByDescending(e=>e.StartedUtc).Take(2).Select(e=>
                $"{e.StartedUtc.ToLocalTime():MM-dd HH:mm}    {string.Join(" · ",e.Players.Select(p=>p.Name))}     "+(e.ReviewState=="pending"?"待评价":e.ReviewState=="active"?"联机中":e.ReviewState=="skipped"?"已跳过 · 不计次数":"已保存")));
            if(recent.Text.Length==0)recent.Text="暂无已归档对局。联机结束后会主动提醒评价。";
        }
        shellPreview?.Invalidate();UpdateShellStatus();
    }
    void LayoutLive()
    {
        if(liveBody==null||liveBody.IsDisposed||liveCards==null)return;
        bool wide=pageHost.ClientSize.Width>S(850);liveBody.ColumnStyles[1].Width=wide?S(254):0;liveBody.GetControlFromPosition(1,0)!.Visible=wide;
        liveColumn.Margin=new(0,0,wide?S(18):0,0);
        int width=Math.Max(S(280),liveColumn.ClientSize.Width);
        foreach(var card in peerCards.Values)if(card.Width!=width)card.Width=width;
    }
    void UpdateShellStatus()
    {
        if(shellCloud==null||shellCloud.IsDisposed)return;
        int pending=archive.Snapshot.TencentUploads.Count(u=>u.State is "pending" or "uncertain");
        shellCloud.Text=config.Tencent.DocumentUrl.Length==0?"腾讯文档未配置":syncing?"正在同步腾讯文档":!File.Exists(SecretFile)?"腾讯文档待授权":lastTencentSucceeded==false?tencentAccessLimited?$"腾讯接口额度受限 · 待传 {pending} 条":"腾讯同步未完成":pending>0?$"待同步 {pending} 条":lastTencentSucceeded==true?"已同步到腾讯文档":"腾讯文档已配置";
        shellCloud.ForeColor=config.Tencent.DocumentUrl.Length==0?UiTheme.Muted:pending>0||lastTencentSucceeded==false?UiTheme.Warning:lastTencentSucceeded==true?UiTheme.Good:UiTheme.Muted;
        if(finishRoundButton!=null)
        {
            finishRoundButton.Text=rounds.ActiveKey!=null?"本局结束 / 评价":"评价最近一局";
            finishRoundButton.Enabled=rounds.ActiveKey!=null || archive.PendingCount>0 || archive.LatestEncounter() is {ReviewState:"skipped",Players.Count:>0};
        }
        if(page=="settings"){var key=Descendants(pageHost).OfType<Label>().FirstOrDefault(l=>l.Name=="settings-hotkey");if(key!=null)key.Text="全局评价快捷键   "+NativeHotkey.Display(config.Hotkey,config.Modifiers);}
        if(page=="live"&&shellTool!=null&&!shellTool.IsDisposed)
        {
            shellTool.Text=smoke?"●  内置 P2P 已连接":builtinP2P.Attached?"●  内置 P2P 已连接":gamePid>0?"●  内置 P2P 自动连接中":"●  等待游戏启动";
            shellTool.ForeColor=smoke||builtinP2P.Attached?UiTheme.Good:UiTheme.Warning;
            shellConnection.Text=snapshot.PartyUncertain?"连接切换中 · 名单未确认":rounds.WaitingForDisconnect?"连接暂时中断 · 正在确认结束":rounds.ActiveKey!=null?$"本局 {DashboardPeers().Length} 位队友":snapshot.Ready?$"已检测到 {snapshot.Ids.Count(id=>id!=selfId)} 位队友":"等待联机";
            shellDocument.Text=config.Tencent.DocumentUrl.Length>0?$"{config.Tencent.ReadSheets.Count} 张读取表 · 已配置":"腾讯文档尚未配置";
        }
    }
    void ExcludeById(string id)
    {
        var note=Prompt.Ask(this,"加入本地排除名单","备注（可留空）：","");if(note==null)return;
        try{blacklist.Add(id,DisplayName(id),note);UpdateGrid();RefreshDashboard();Notify("已将该队友加入本地排除名单。");}catch(Exception ex){Notify("保存排除名单失败："+ex.Message);}
    }
    void ShowPeerDetails(string id)
    {
        var peer=DashboardPeers().FirstOrDefault(p=>p.SteamId==id);if(peer==null)return;
        using var form=new Form{Text="玩家资料",ClientSize=new(620,460),MinimumSize=new(520,420),StartPosition=FormStartPosition.CenterParent,Font=UiTheme.Body,BackColor=UiTheme.Background};
        var body=new FlowLayoutPanel{Dock=DockStyle.Fill,FlowDirection=FlowDirection.TopDown,WrapContents=false,Padding=new(23),AutoScroll=true};
        body.Controls.Add(UiTheme.Label(peer.Name,UiTheme.Heading));body.Controls.Add(UiTheme.Label("SteamID64   "+id,UiTheme.Small,UiTheme.Muted));
        body.Controls.Add(UiTheme.Label("Steam 好友："+(peer.Telemetry?.IsFriend==true?"是":peer.Telemetry?.IsFriend==false?"否":"尚未确认"),UiTheme.Small,UiTheme.Muted));
        body.Controls.Add(UiTheme.Label(PeerPresentation.EncounterText(peer.History),UiTheme.Body));
        string[] extra=[.. peer.Profile?.AccessLabels??[],..peer.Profile?.AwardLabels??[]];
        body.Controls.Add(UiTheme.Label("黑夜君临时长："+(peer.Profile?.HoursLabel??"暂未获取"),UiTheme.Body));
        if(extra.Length>0)body.Controls.Add(UiTheme.Label(string.Join("  ·  ",extra),UiTheme.Small,UiTheme.Muted));
        body.Controls.Add(UiTheme.Label(PeerPresentation.Evaluation(peer.History),UiTheme.Body));
        if(peer.History.Local?.CeNote is {Length:>0} ce && ce!="未标注")body.Controls.Add(UiTheme.Label("CE 手动备注："+ce,UiTheme.Small,UiTheme.Muted));
        body.Controls.Add(UiTheme.Label(string.Join("  ",PeerPresentation.Compositions(peer.History).Select(BadgePainter.DisplayText)),UiTheme.Small,UiTheme.Muted));
        body.Controls.Add(UiTheme.Button("打开 Steam 主页",()=>Open(SteamIds.Url(id)),"external-link"));
        body.Controls.Add(UiTheme.Button("复制 SteamID64",()=>Clipboard.SetText(id),"copy",quiet:true));
        body.Controls.Add(UiTheme.Button("重新查询公开资料",()=>{publicAttempts.Remove(id);_ = RefreshPublicProfiles([id],true);form.Close();},"refresh-cw",quiet:true));
        foreach(var label in body.Controls.OfType<Label>())label.MaximumSize=new(550,0);
        form.Controls.Add(body);UiTheme.DarkCaption(form);form.ShowDialog(this);
    }
    async Task RefreshPublicProfiles(string[] ids,bool force=false)
    {
        if(smoke||exiting)return;
        var now=DateTime.UtcNow;
        var needed=ids.Where(id=>SteamIds.Valid(id)&&(force||!publicAttempts.TryGetValue(id,out var at)||now-at>((PublicFor(id)?.HoursStatus==SteamHoursStatus.Unavailable||PublicFor(id)?.Note.Length>0)?TimeSpan.FromMinutes(1):TimeSpan.FromMinutes(10)))).Distinct().Take(2).ToArray();
        if(needed.Length==0)return;publicReads++;foreach(var id in needed)publicAttempts[id]=now;
        try
        {
            var results=await Task.WhenAll(needed.Select(id=>publicProfiles.Read(id,stop.Token,force)));
            if(exiting)return;
            foreach(var value in results){publicInfo[value.SteamId]=value;if(value.Name.Length>0)names[value.SteamId]=value.Name;PublicProfileRead?.Invoke(value);}
            UpdateGrid();RefreshDashboard();
        }
        catch(OperationCanceledException)when(exiting){}
        catch(Exception ex){if(!exiting)Log(ex);}
        finally{publicReads--;}
    }
    void BuildOverlayPage()
    {
        var root=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=1,RowCount=3,BackColor=UiTheme.Background};
        root.RowStyles.Add(new(SizeType.Absolute,75));root.RowStyles.Add(new(SizeType.Percent,100));root.RowStyles.Add(new(SizeType.Absolute,70));
        root.Controls.Add(PageHeader("悬浮窗","背景透明、文字保持清晰。只在游戏前台显示，不抢占焦点。",[]),0,0);
        var preview=new OverlayPreviewControl{Dock=DockStyle.Fill,BackColor=UiTheme.Raised,Render=()=>overlay.RenderPreview()};root.Controls.Add(preview,0,1);
        var actions=new FlowLayoutPanel{Dock=DockStyle.Fill,Padding=new(0,15,0,0)};
        actions.Controls.AddRange([UiTheme.Button("预览 / 隐藏",ToggleOverlayPreview,"eye"),UiTheme.Button("背景透明度",()=>{ChangeOverlayOpacity();preview.Invalidate();},"sliders-horizontal"),
            UiTheme.Button("鼠标穿透 / 解锁拖动",ToggleOverlayInput,"move"),UiTheme.Button(config.OverlayEnabled?"关闭悬浮窗":"开启悬浮窗",()=>{config.OverlayEnabled=!config.OverlayEnabled;SaveConfig();ShowPage("overlay");},"panel-top")]);
        root.Controls.Add(actions,0,2);pageHost.Controls.Add(root);
    }
}
