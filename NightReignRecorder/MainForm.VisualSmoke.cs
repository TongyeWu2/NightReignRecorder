using System.Net.Http;

using NightReignRecorder.Core;

namespace NightReignRecorder;
public sealed partial class MainForm
{
    void SmokeShellScreens()
    {
        var original=ClientSize;var evidence=new List<object>();
        void Screenshot(string name)
        {
            PerformLayout();Application.DoEvents();
            using var bitmap=new Bitmap(Width,Height);DrawToBitmap(bitmap,new Rectangle(Point.Empty,Size));bitmap.Save(Path.Combine(data,name+".png"));
            evidence.Add(new{Page=page,ClientWidth=ClientSize.Width,ClientHeight=ClientSize.Height,Dpi=DeviceDpi,Visible=Visible,PeerCards=peerCards.Count,
                Buttons=Descendants(pageHost).OfType<Button>().Where(b=>b.Visible).Select(b=>new{b.Text,b.Bounds,ParentSize=b.Parent?.ClientSize}).ToArray()});
        }
        ShowPage("live");Screenshot("slate-live");
        foreach(string id in new[]{"history","blacklist","sync","overlay","settings"}){ShowPage(id);Screenshot("slate-"+id);}
        ShowPage("live");
        foreach(var size in new[]{new Size(1000,720),new Size(1180,800),new Size(1220,790),new Size(1320,880)})
        {
            ClientSize=size;PerformLayout();LayoutLive();RefreshDashboard();
            foreach(var card in peerCards.Values)
                if(card.Bounds.Width>liveColumn.ClientSize.Width+2)throw new Exception("队友卡片超出页面宽度");
            Screenshot("slate-live-"+size.Width);
        }
        ClientSize=original;ShowPage("live");RefreshDashboard();
        if(peerCards.Values.Any(c=>c.Peer.Profile?.AccessLabels.Contains("私密资料")==true&&c.Peer.Profile.HoursLabel!="私密资料"))throw new Exception("私密资料标签不一致");
        // Exercise the navigation forms without touching the live document or SDK.
        JsonStore.Write(Path.Combine(data,"slate-ui-evidence.json"),new{Screens=evidence,ProfilePrivate=publicInfo.Values.Count(p=>p.Visibility==SteamProfileVisibility.Private),
            CommentsClosed=publicInfo.Values.Count(p=>p.Comments==SteamCommentsStatus.Closed),PositiveAwards=publicInfo.Values.Sum(p=>p.AwardLabels.Length),
            NoRealSteamRequests=true,NoCloudWrites=true});
        SmokeUpdateWindow();
        SmokeTencentWorksheets();
        SmokeCeChoices();
        SmokeRosterReplacement();
        SmokeReviewFlows();
        if (Environment.GetCommandLineArgs().Contains("--focus-smoke-test")) SmokeReviewActivation();
        using var iconFile=File.Create(Path.Combine(data,"slate-app.ico"));UiIcons.ApplicationIcon.Save(iconFile);
    }

    void SmokeUpdateWindow()
    {
        using var client=new GithubUpdateClient(new UpdateSmokeHandler());
        bool applied=false;
        using var dialog=new UpdateForm(new Version(2,7,0),()=>true,(_,_)=>{applied=true;return Task.CompletedTask;},client);
        dialog.Show(this);Application.DoEvents();
        if(!Descendants(dialog).OfType<Label>().Any(l=>l.Text.Contains("GitHub 最新 v2.8.0")))throw new Exception("更新窗口未自动检查版本");
        if(!Descendants(dialog).OfType<Button>().Single(b=>b.Text=="下载并更新").Enabled)throw new Exception("更新入口不可用");
        using var image=new Bitmap(dialog.Width,dialog.Height);dialog.DrawToBitmap(image,new Rectangle(Point.Empty,dialog.Size));
        image.Save(Path.Combine(data,"software-update-smoke.png"));dialog.Close();
        if(applied)throw new Exception("预览更新窗口触发了安装");
    }
    sealed class UpdateSmokeHandler:HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)
        {
            if(request.RequestUri!.AbsoluteUri!="https://api.github.com/repos/TongyeWu2/NightReignRecorder/releases/latest")throw new Exception("更新预览发起了下载");
            string zip="NightReignRecorder-V2.8.0-Windows-x64.zip",baseUrl="https://github.com/TongyeWu2/NightReignRecorder/releases/download/v2.8.0/";
            var body=new{tag_name="v2.8.0",name="NightReignRecorder v2.8.0",draft=false,prerelease=false,
                body="新增软件更新窗口：自动检查版本，下载、校验、备份并重启。\r\n\r\n内置 P2P 延迟检测，无需独立工具。\r\n启动读取三表一次，保存评价时上传。\r\n保留个人设置、评价历史、黑名单和腾讯授权。",
                assets=new[]{new{name=zip,size=146000000,browser_download_url=baseUrl+zip},new{name=zip+".sha256",size=109,browser_download_url=baseUrl+zip+".sha256"}}};
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK){Content=new StringContent(System.Text.Json.JsonSerializer.Serialize(body),System.Text.Encoding.UTF8,"application/json")});
        }
    }

    void SmokeReviewFlows()
    {
        var encounter=archive.NextPending()??throw new Exception("缺少评价测试对局");
        var id=encounter.Players[0].SteamId;var other=encounter.Players[1].SteamId;
        using(var automatic=new ReviewForm(encounter,archive,"测试",publicInfo))
        {
            automatic.Show(this);
            automatic.UpdateProfile(publicInfo[id] with{Hours=2468.5,HoursStatus=SteamHoursStatus.Available});
            Descendants(automatic).OfType<TextBox>().First(t=>t.PlaceholderText=="一句话记住这位队友").Text="自动时长测试";
            ((Button)automatic.AcceptButton!).PerformClick();
            if(automatic.Reviews.Single(r=>r.SteamId==id).Hours!=2468.5||automatic.Reviews.Single(r=>r.SteamId==other).Hours!=null)throw new Exception("评价自动时长或私密空值保存失败");
            automatic.Close();
        }
        using(var manual=new ReviewForm(encounter,archive,"测试",publicInfo))
        {
            manual.Show(this);var inputs=Descendants(manual).OfType<TextBox>().Where(t=>t.PlaceholderText=="一句话记住这位队友").ToArray();inputs[0].Text="手动覆盖测试";
            Descendants(manual).OfType<CheckBox>().First(c=>c.Text=="手动修正时长").Checked=true;
            Descendants(manual).OfType<NumericUpDown>().First().Value=111.5m;
            manual.UpdateProfile(publicInfo[id] with{Hours=9999,HoursStatus=SteamHoursStatus.Available});
            ((Button)manual.AcceptButton!).PerformClick();
            if(manual.Reviews.Single(r=>r.SteamId==id).Hours!=111.5)throw new Exception("后台查询覆盖了用户手动时长");
            manual.Close();
        }
        int uploads=archive.Snapshot.TencentUploads.Count;
        using(var skip=new ReviewForm(encounter,archive,"测试",publicInfo))
        {
            skip.Show(this);Descendants(skip).OfType<Button>().Single(b=>b.Text=="跳过本局").PerformClick();
            if(skip.DialogResult!=DialogResult.Ignore||skip.Reviews.Length!=0)throw new Exception("跳过产生了评价");
            skip.Close();
        }
        snapshot=snapshot with{Key=encounter.Key};SkipEncounter(encounter);RefreshDashboard();
        if(archive.History(id).Count!=0||archive.History(other).Count!=0||archive.Snapshot.TencentUploads.Count!=uploads)throw new Exception("GUI 跳过后次数或上传状态不正确");
        if(!finishRoundButton.Enabled||finishRoundButton.Text!="评价最近一局"||peerCards.Values.Any(c=>c.Controls.OfType<SlateButton>().Any(b=>b.Text=="写评价"&&b.Enabled)))throw new Exception("跳过后应只保留显式补评入口，不应自动重复记录");
        using var screen=new Bitmap(Width,Height);DrawToBitmap(screen,new Rectangle(Point.Empty,Size));screen.Save(Path.Combine(data,"slate-skipped.png"));
        snapshot = new("", [], true, "已断开"); RefreshDashboard();
        bool recovered=false;
        using(var closeReview=new System.Windows.Forms.Timer{Interval=75})
        {
            closeReview.Tick+=(_,_)=>
            {
                if(activeReview==null)return;
                recovered=Descendants(activeReview).OfType<TextBox>().Count(t=>t.PlaceholderText=="一句话记住这位队友")==2;
                using var image=new Bitmap(activeReview.Width,activeReview.Height);activeReview.DrawToBitmap(image,new Rectangle(Point.Empty,activeReview.Size));image.Save(Path.Combine(data,"skipped-review-recovery.png"));
                closeReview.Stop();((Button)activeReview.CancelButton!).PerformClick();
            };
            closeReview.Start();finishRoundButton.PerformClick();closeReview.Stop();
        }
        if(!recovered || archive.LatestEncounter()?.ReviewState!="skipped" || archive.History(id).Count!=0 || archive.Snapshot.TencentUploads.Count!=uploads)
            throw new Exception("断开后无法手动找回已跳过的两人对局，或取消补评改变了记录");
        var now=DateTime.UtcNow;
        snapshot=new("gui-retained-round",[id,other],true,"");
        rounds.Observe(snapshot,true,[new(id,"示例队友A"),new(other,"示例队友B")],now);
        snapshot=new("",[],true,"");rounds.Observe(snapshot,true,[],now.AddSeconds(1));RefreshDashboard();
        if(!rounds.WaitingForDisconnect || peerCards.Count!=2 || finishRoundButton.Text!="本局结束 / 评价")throw new Exception("确认断线期间未保留两位队友和手动评价按钮");
        rounds.FinishNow(now.AddSeconds(2));
        JsonStore.Write(Path.Combine(data,"slate-review-flow.json"),new{AutomaticHoursSaved=true,PrivateHoursRemainNull=true,ManualOverridePreserved=true,SkipCreatesNoReview=true,SkippedBothCountsZero=true,NoNewUploads=true,ManualRecoveryFindsBothPlayers=recovered,CancelRecoveryKeepsSkipped=true,DisconnectRetainsBothCards=true});
    }
    void SmokeReviewActivation()
    {
        var previous = OverlayForm.ForegroundWindow;
        bool foreground=false, keyboard=false, topmost=false, clicked=false;
        using var reminder = new ReviewPromptForm(archive.Snapshot.Encounters.First());
        reminder.ReviewRequested += () =>
        {
            clicked=true;
            using var editor = new ReviewForm(archive.Snapshot.Encounters.First(),archive,"测试",publicInfo);
            using var check = new System.Windows.Forms.Timer { Interval=250 };
            editor.RequestUserForeground();
            editor.Shown += (_,_)=>check.Start();
            check.Tick += (_,_) =>
            {
                check.Stop();
                foreground=OverlayForm.ForegroundWindow==editor.Handle;
                keyboard=Descendants(editor).OfType<TextBox>().First(t=>t.PlaceholderText=="一句话记住这位队友").Focused;
                topmost=editor.TopMost;
                editor.DialogResult=DialogResult.Cancel;editor.Close();
            };
            editor.ShowDialog(this);
        };
        try
        {
            reminder.Show();
            Descendants(reminder).OfType<Button>().Single(b=>b.Text=="填写评价").PerformClick();
        }
        finally { WindowActivation.Restore(previous); }
        JsonStore.Write(Path.Combine(data,"review-focus-evidence.json"),new{ClickedReview=clicked,Foreground=foreground,RatingInputFocused=keyboard,TopMost=topmost,NoReviewSaved=true});
        if(!clicked||!foreground||!keyboard||!topmost)throw new Exception("点击提醒后，评价窗口未置前或输入框未获得焦点");
    }

    DateTime lastRuntimeEvidence=DateTime.UtcNow;
    int runtimeEvidenceCount;
    void WriteRuntimeEvidence(bool gameRunning)
    {
        if(smoke||runtimeEvidenceCount>=12||!Environment.GetCommandLineArgs().Contains("--diagnostic-status")||DateTime.UtcNow-lastRuntimeEvidence<TimeSpan.FromSeconds(10))return;
        lastRuntimeEvidence=DateTime.UtcNow;runtimeEvidenceCount++;
        try
        {
            var ids=snapshot.Ids.Where(id=>id!=selfId).ToArray();
            var values=ids.Select(id=>CurrentTelemetry(id)).ToArray();
            var profiles=ids.Select(PublicFor).OfType<SteamGameProfile>().ToArray();
            JsonStore.Write(Path.Combine(data,"runtime-status.json"),new{Version=typeof(MainForm).Assembly.GetName().Version?.ToString(),ProcessId=Environment.ProcessId,CheckedUtc=DateTime.UtcNow,
                GameRunning=gameRunning,PeerCount=ids.Length,PingRead=values.Count(v=>v?.PingMs!=null),FriendKnown=values.Count(v=>v?.IsFriend!=null),
                SteamHoursRead=profiles.Count(p=>p.HoursStatus==SteamHoursStatus.Available),P2PHoursRead=values.Count(v=>v?.Hours!=null),
                PrivateProfiles=profiles.Count(p=>p.Visibility==SteamProfileVisibility.Private),ClosedComments=profiles.Count(p=>p.Comments==SteamCommentsStatus.Closed),
                AwardLabels=profiles.Sum(p=>p.AwardLabels.Length),ToolStatus=builtinP2P.Status,FriendStatus=values.Any(v=>v?.IsFriend!=null)?"好友状态来自 Steam 客户端":builtinP2P.Status,
                BuiltinAttached=builtinP2P.Attached,BuiltinWorker=builtinP2P.WorkerProcessId,EtwRunning=builtinP2P.Diagnostics?.EtwRunning,
                LegacyPeers=builtinP2P.Diagnostics?.LegacyPeers,LatencySamples=builtinP2P.Diagnostics?.Samples,MatchedSends=builtinP2P.Diagnostics?.Sends,MatchedReceives=builtinP2P.Diagnostics?.Receives,
                ExternalP2PRunning=IsRunning("SteamP2PInfo")});
        }
        catch(Exception ex){if(!exiting)Log(ex);}
    }

}
