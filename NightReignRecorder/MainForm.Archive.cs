using NightReignRecorder.Core;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;

namespace NightReignRecorder;

public sealed partial class MainForm
{
    ArchiveStore archive = null!;
    RoundMonitor rounds = null!;
    OverlayForm overlay = null!;
    ReviewPromptForm? prompt;
    readonly Dictionary<string, PeerTelemetry> telemetry = [];
    readonly Dictionary<string, DateTime> remindAfter = [];
    bool overlayPreview, telemetryBusy, syncing, reviewing, archiveRecovered, startupSyncRequested;
    string? queuedSyncTrigger;
    DateTime lastTelemetry, lastPromptCheck;
    DateTime automaticSyncNotBefore;
    bool tencentAccessLimited;
    DateTime? startupDocumentReadUtc;
    readonly string syncRunId = Guid.NewGuid().ToString("N");
    int gamePid;
    string lastRoundEvidence = "";
    string ArchiveKey(SessionSnapshot s) => archive.SessionKey(s.Key);
    Encounter? FinishOrFindReview()
    {
        if (snapshot.PartyUncertain && rounds.ActiveKey != null) { Notify("连接切换中，当前队伍尚未确认；请稍后评价，历史对局仍可补评。"); return null; }
        var encounter = rounds.FinishNow(DateTime.UtcNow) ?? archive.NextPending();
        return encounter ?? (archive.LatestEncounter() is { ReviewState: "skipped", Players.Count: > 0 } recent ? recent : null);
    }
    string DisplayName(string id) => names.GetValueOrDefault(id) ?? profiles.CachedName(id) ?? "玩家 " + id;
    string SecretFile => smoke ? Path.Combine(data, "tencent-credentials.bin") : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NightReignRecorder",
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(data).ToUpperInvariant())))[..16], "tencent-credentials.bin");
    void InitializeArchive()
    {
        config.Tencent ??= new(); if(config.Tencent.ApplyEventDrivenPolicy())SaveConfig(); config.Tencent.ReadOnly = !config.Tencent.UploadReviews;
        archive = new(Path.Combine(data, "encounters.json")); archive.RemoveLegacyExcelSources(); rounds = new(archive); overlay = new();
        overlay.SetClickThrough(config.OverlayClickThrough);
        overlay.SetBackgroundOpacity(config.OverlayBackgroundOpacity);
        var area = Screen.PrimaryScreen!.WorkingArea;
        var location = new Point(config.OverlayX, config.OverlayY);
        if (location == new Point(-1, -1) || !Screen.AllScreens.Any(s => s.WorkingArea.IntersectsWith(new Rectangle(location, overlay.Size)))) location = new(area.Right - overlay.Width - 20, area.Top + 60);
        overlay.Location = location;
        overlay.PositionSaved += point => { config.OverlayX = point.X; config.OverlayY = point.Y; SaveConfig(); };
    }
    void StartArchiveFeatures()
    {
        if (Environment.GetCommandLineArgs().Contains("--tencent-settings")) BeginInvoke((Action)OpenTencent);
        if (!startupSyncRequested && config.Tencent.RefreshOnStart && config.Tencent.DocumentUrl.Length > 0) { startupSyncRequested=true; _ = AutoSyncReviews("startup"); }
    }
    void EnsureSteamLogging()
    {
        if(!config.EnableSteamIpcOnStart || DateTime.UtcNow-lastSteamLogCheck<TimeSpan.FromSeconds(5))return;
        lastSteamLogCheck=DateTime.UtcNow;
        foreach(var process in Process.GetProcessesByName("steam"))
        {
            using(process)
            {
                string identity=process.Id.ToString();
                try{identity+="-"+process.StartTime.ToUniversalTime().Ticks;}catch(System.ComponentModel.Win32Exception){}
                if(identity!=steamLogIdentity){steamLogIdentity=identity;EnableSteamLog();}
                return;
            }
        }
        steamLogIdentity="";
    }

    void EnableSteamLog()
    {
        try
        {
            var steam = Path.Combine(config.SteamPath, "steam.exe");
            if (!File.Exists(steam)) throw new FileNotFoundException("找不到 Steam，请在设置中修改 Steam 目录。");
            using var process = Process.Start(new ProcessStartInfo(steam)
            {
                Arguments = "+log_ipc \"BeginAuthSession,EndAuthSession,LeaveLobby,SendClanChatMessage,GetServerRealTime\"",
                WorkingDirectory = config.SteamPath, UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden
            });
        }
        catch (Exception ex) { Log(ex); Notify("开启 Steam 日志未完成：" + ex.Message); }
    }
    PeerHistory HistoryFor(string id, string key) => archive.History(id, key, names.GetValueOrDefault(id) ?? profiles.CachedName(id) ?? "");
    string[] BuildPeerRow(string id)
    {
        var history = HistoryFor(id, ArchiveKey(snapshot)); var metrics = EffectiveTelemetry(id);
        double? hours = metrics?.Hours ?? history.Local?.Hours;
        return [DisplayName(id), id, SteamIds.Url(id), blacklist.Contains(id) ? "是" : "否", archive.Find(ArchiveKey(snapshot))?.ReviewState == "pending" ? "是" : "否", PeerPresentation.EncounterText(history),
            PeerPresentation.Evaluation(history),
            metrics?.PingMs is { } ping ? $"{ping:0} ms" : "—", hours.HasValue ? $"{hours:0.0} h" : "—", history.Local?.Build ?? "未标注", history.Local?.CeNote ?? "未标注",
            string.Join("；", HintLabels(history)), metrics?.IsFriend == true ? "Steam 好友" : metrics?.IsFriend == false ? "非好友" : "未确认"];
    }
    static string[] HintLabels(PeerHistory history) => [.. PeerPresentation.Compositions(history), .. PeerPresentation.CommunityMention(history) ? new[] { "《被挂》" } : []];
    void PaintHints(object? sender, DataGridViewCellPaintingEventArgs e)
    {
        if (e.RowIndex < 0 || e.ColumnIndex != 11 || e.Graphics == null) return;
        string? id = grid.Rows[e.RowIndex].Cells[1].Value as string;
        if (id == null) return;
        var hints = HintLabels(HistoryFor(id, ArchiveKey(snapshot)));
        if (hints.Length == 0) return;
        e.Paint(e.ClipBounds, DataGridViewPaintParts.All & ~DataGridViewPaintParts.ContentForeground);
        BadgePainter.Draw(e.Graphics, grid.Font, hints, new(e.CellBounds.X + 6, e.CellBounds.Y + 7), e.CellBounds.Width - 12);
        e.Handled = true;
    }
    PeerTelemetry? CurrentTelemetry(string id) => telemetry.TryGetValue(id, out var value) && DateTime.UtcNow - value.ReadUtc < TimeSpan.FromSeconds(15) ? value : null;
    void UpdateArchiveFeatures(bool gameRunning)
    {
        var s = snapshot; var ids = s.Ids.Where(id => id != selfId).ToArray(); var now = DateTime.UtcNow;
        var eligible = ids.Where(id => !blacklist.Contains(id)).Select(id =>
        {
            var metrics = EffectiveTelemetry(id); return new EncounterPlayer(id, DisplayName(id), metrics?.PingMs, metrics?.Hours);
        }).ToArray();
        var historySnapshot = s with { Key = ArchiveKey(s), Ready = s.Ready && s.Ids.Length <= 2 };
        archive.ExcludeActivePlayers(rounds.ActiveKey,blacklist.Entries.Keys);
        if (!archiveRecovered && (historySnapshot.Ready || !gameRunning))
        { archive.RecoverInterrupted(historySnapshot.Key, now); archiveRecovered = true; }
        var ended = rounds.Observe(historySnapshot, gameRunning, eligible, now);
        WriteRoundEvidence(gameRunning);
        if (rounds.ActiveKey != null) prompt?.Close();
        if (ended.Count > 0 && !smoke) Notify($"联机已结束，有 {archive.PendingCount} 局等待评价。");
        if (gameRunning && !telemetryBusy && now - lastTelemetry > TimeSpan.FromSeconds(5) && ids.Length > 0 && !smoke) _ = RefreshTelemetry(ids);
        var peers = DashboardPeers();
        if (ids.Length > 0 && !smoke && !publicReading) _ = RefreshPublicProfiles(ids);
        overlay.UpdatePeers(peers, s.PartyUncertain ? "连接切换中 · 保留上次确认名单" : rounds.WaitingForDisconnect ? "连接暂时中断 · 保留本局队友" : rounds.ActiveKey != null || ids.Length > 0 ? "进行中对局" : "最近一局 · 等待评价", archive.PendingCount);
        bool visible = overlayPreview || config.OverlayEnabled && gameRunning && OverlayForm.GameIsForeground(gamePid) && peers.Length > 0;
        if (visible && !overlay.Visible) overlay.Show(); else if (!visible && overlay.Visible) overlay.Hide();
        if (!smoke) PromptNextReview();
        RefreshDashboard(); WriteRuntimeEvidence(gameRunning);
        // Tencent has no periodic poll. Only startup, review-save and explicit manual actions call it.
    }
    void WriteRoundEvidence(bool gameRunning)
    {
        if (smoke) return;
        var evidence = $"game={snapshot.GameIdentity} running={gameRunning} ready={snapshot.Ready} peers={snapshot.Ids.Length} uncertain={snapshot.PartyUncertain} candidates={snapshot.CandidateCount} source={snapshot.Key} round={rounds.ActiveKey} confirming={rounds.WaitingForDisconnect} pending={archive.PendingCount}";
        if (evidence == lastRoundEvidence) return;
        lastRoundEvidence = evidence;
        try
        {
            Directory.CreateDirectory(Path.Combine(data, "logs"));
            File.AppendAllText(Path.Combine(data, "logs", "rounds-" + DateTime.Now.ToString("yyyy-MM") + ".log"), DateTime.Now.ToString("O") + " " + evidence + Environment.NewLine);
        }
        catch (Exception ex) { Log(ex); }
    }
    async Task RefreshTelemetry(string[] ids)
    {
        telemetryBusy = true; lastTelemetry = DateTime.UtcNow;
        try
        {
            var read = builtinP2P.Read(ids);
            await Task.CompletedTask;
            if (exiting) return; telemetry.Clear(); foreach (var pair in read) telemetry[pair.Key] = pair.Value;
            UpdateGrid();
        }
        catch (Exception ex) { if (!exiting) Log(ex); }
        finally { telemetryBusy = false; }
    }
    void PromptNextReview()
    {
        if (!config.AskForReviews || rounds.ActiveKey != null || reviewing || prompt != null || OwnedForms.Any(f => f.Modal) || DateTime.UtcNow - lastPromptCheck < TimeSpan.FromSeconds(5)) return;
        lastPromptCheck = DateTime.UtcNow;
        var pending = archive.Snapshot.Encounters.FirstOrDefault(e => e.ReviewState == "pending" && (!remindAfter.TryGetValue(e.Id, out var until) || DateTime.UtcNow >= until));
        if (pending == null) return;
        ShowReviewPrompt(pending);
    }
    void ShowReviewPrompt(Encounter encounter)
    {
        if (prompt?.EncounterId == encounter.Id) return;
        prompt?.Close();
        prompt = new(encounter);
        prompt.ReviewRequested += () => EditReview(encounter);
        prompt.SkipRequested += () => SkipEncounter(encounter);
        prompt.FormClosed += (_, _) => { remindAfter[encounter.Id] = DateTime.UtcNow.AddMinutes(5); prompt = null; };
        prompt.Show();
    }
    void FinishAndReview()
    {
        var e = FinishOrFindReview();
        if (e == null && snapshot.PartyUncertain) return;
        if (e == null) { Notify("没有可评价的对局。进入联机后会自动建立本机对局档案。"); return; }
        EditReview(e);
    }
    void SkipEncounter(Encounter encounter)
    {
        try { archive.Skip(encounter.Id); UpdateGrid(); RefreshDashboard(); overlay.UpdatePeers(DashboardPeers(), archive.Find(ArchiveKey(snapshot))?.ReviewState == "skipped" ? "本局已跳过" : snapshot.Ids.Length > 0 ? "进行中对局" : "最近一局 · 等待评价", archive.PendingCount); shellPreview?.Invalidate(); Notify($"已跳过本局，本局 {encounter.Players.Count} 位队友不计入一起游玩次数。"); }
        catch (Exception ex) { Log(ex); Notify("跳过未保存：" + ex.Message); }
    }
    ReviewForm? activeReview;
    void EditReview(Encounter encounter)
    {
        if (encounter.Players.Count == 0) { Notify("本局没有可评价的队友，全部队友已被本地过滤。"); return; }
        if (applyingUpdate) return;
        if (reviewing) { if (!smoke) activeReview?.RequestUserForeground(); return; } reviewing = true;
        try
        {
            using var form = new ReviewForm(encounter, archive, config.Tencent.AuthorName, publicInfo);
            activeReview = form;
            if (!smoke) form.RequestUserForeground();
            void UpdateProfile(SteamGameProfile value) => form.UpdateProfile(value);
            PublicProfileRead += UpdateProfile;
            DialogResult outcome;
            try { _ = RefreshPublicProfiles(encounter.Players.Select(p => p.SteamId).ToArray()); outcome = form.ShowDialog(this); }
            finally { PublicProfileRead -= UpdateProfile; }
            if (outcome == DialogResult.Ignore) { SkipEncounter(encounter); return; }
            if (outcome != DialogResult.OK) return;
            archive.SaveReviews(encounter.Id, form.Reviews, config.Tencent.UploadReviews && config.Tencent.DocumentUrl.Length > 0 ? config.Tencent.DocumentUrl : null, config.Tencent.WriteSheetName); UpdateGrid(); Notify(config.Tencent.UploadReviews ? "评价已保存到本机，正在同步腾讯文档。" : "评价已保存到本机。");
            if (config.Tencent.UploadReviews) _ = AutoSyncReviews();
        }
        catch (Exception ex) { Log(ex); Notify("评价未保存：" + ex.Message); }
        finally { activeReview = null; reviewing = false; }
    }
    async Task AutoSyncReviews(string trigger = "review-saved") { try { Notify(await SyncShared(trigger)); } catch (OperationCanceledException) when (exiting) { } catch (Exception ex) { Log(ex); Notify("腾讯同步未完成，本机评价已保留：" + ex.Message); } }
    void OpenHistory() { using var f = new HistoryForm(archive); UiTheme.Apply(f); f.ReviewRequested += EditReview; f.ShowDialog(this); UpdateGrid(); }
    void ToggleOverlayPreview()
    {
        overlayPreview = !overlayPreview;
        if (overlayPreview) { overlay.UpdatePeers(DashboardPeers(), "队友悬浮窗 · 预览", archive.PendingCount); overlay.Show(); }
        else overlay.Hide();
    }
    void ChangeOverlayOpacity()
    {
        using var form = new Form { Text = "悬浮窗背景透明度", ClientSize = new Size(440, 165), StartPosition = FormStartPosition.CenterParent, Font = Font };
        var label = new Label { AutoSize = true, Location = new Point(18, 16) };
        var slider = new TrackBar { Minimum = 0, Maximum = 85, TickFrequency = 10, Value = (int)Math.Round((1 - Math.Clamp(config.OverlayBackgroundOpacity, .15, 1)) * 100), Location = new Point(16, 47), Width = 400 };
        void Refresh() { label.Text = $"背景透明度 {slider.Value}%（越高越透明，文字保持清晰）"; overlay.SetBackgroundOpacity(1 - slider.Value / 100d); }
        slider.ValueChanged += (_, _) => Refresh();
        var save = new Button { Text = "保存", DialogResult = DialogResult.OK, Location = new Point(235, 115), Size = new Size(88, 32) };
        var cancel = new Button { Text = "取消", DialogResult = DialogResult.Cancel, Location = new Point(330, 115), Size = new Size(88, 32) };
        form.Controls.AddRange([label, slider, save, cancel]); form.AcceptButton = save; form.CancelButton = cancel; Refresh();
        UiTheme.Apply(form);
        if (form.ShowDialog(this) == DialogResult.OK) { config.OverlayBackgroundOpacity = 1 - slider.Value / 100d; SaveConfig(); }
        else overlay.SetBackgroundOpacity(config.OverlayBackgroundOpacity);
    }
    void ToggleOverlayInput()
    {
        config.OverlayClickThrough = !config.OverlayClickThrough; overlay.SetClickThrough(config.OverlayClickThrough);
        overlay.SetBackgroundOpacity(config.OverlayBackgroundOpacity); SaveConfig();
        Notify(config.OverlayClickThrough ? "悬浮窗已开启鼠标穿透。" : "悬浮窗已解锁，可以拖动。双击队友可打开 Steam 主页。");
    }
    void OpenTencent()
    {
        try { using var f = new TencentForm(config, SecretFile, SaveTencentConfig, SyncShared, () => $"已允许重试 {archive.ConfirmTencentRetry(config.Tencent.DocumentUrl,config.Tencent.WriteSheetName)} 条待确认评价。"); UiTheme.Apply(f); f.ShowDialog(this); } catch (Exception ex) { Notify("腾讯文档配置未打开：" + ex.Message); }
    }
    void SaveTencentConfig()
    {
        TencentWorksheets.Validate(config.Tencent);
        archive.ReconcileDocumentCache(config.Tencent);SaveConfig();UpdateGrid();UpdateInfo();
    }
    Task<string> SyncShared() => SyncShared("manual");
    async Task<string> SyncShared(string trigger)
    {
        if(trigger!="manual" && DateTime.UtcNow<automaticSyncNotBefore)
            return $"腾讯接口暂受限，评价已保存到本机；{automaticSyncNotBefore.ToLocalTime():HH:mm} 后可再次同步。";
        if(syncing)
        {
            queuedSyncTrigger=queuedSyncTrigger=="manual" || trigger=="manual" ? "manual" : "review-saved";
            return "正在同步，新评价已排队。";
        }
        syncing=true;UpdateShellStatus();
        DateTime syncStarted=DateTime.UtcNow;TencentReadResult? observed=null;
        string targetKey="",targetSheet="",syncError="";int sent=0;bool succeeded=false;
        try
        {
            var settings=new TencentSettings
            {
                DocumentUrl=config.Tencent.DocumentUrl,FileId=config.Tencent.FileId,AuthorName=config.Tencent.AuthorName,
                UploadReviews=config.Tencent.UploadReviews,ReviewLayout=config.Tencent.ReviewLayout,
                ReadSheets=config.Tencent.ReadSheets.Select(s=>s with {}).ToList(),WriteSheetName=config.Tencent.WriteSheetName
            };
            targetKey=TencentMcpClient.DocumentKey(settings.DocumentUrl);
            targetSheet=settings.WriteSheetName;
            var credentials=SecretStore.Load(SecretFile)??throw new InvalidOperationException("本机尚未授权；请打开“腾讯文档同步”完成浏览器授权。待上传评价已保留。");
            var mode=trigger=="startup"?TencentSyncMode.Startup:trigger=="manual"?TencentSyncMode.Manual:TencentSyncMode.ReviewSaved;
            var result=await TencentSyncCoordinator.Run(mode,settings,credentials,archive,stop.Token);
            observed=result.Read;sent=result.Uploaded;
            if(trigger=="startup" && observed?.MissingSheets.Length==0 && observed.ReadSheets.Length==settings.ReadSheets.Count)startupDocumentReadUtc=DateTime.UtcNow;
            if(exiting)return "程序已退出，本机评价已保留。";
            UpdateGrid();UpdateInfo();succeeded=true;
            automaticSyncNotBefore=DateTime.MinValue;tencentAccessLimited=false;
            string message=observed==null
                ? $"腾讯上传完成：已追加/核实 {sent} 条评价，待同步 {result.Pending} 条。"
                : $"腾讯同步完成：读取 {observed.ReadSheets.Length} 张指定表、{observed.Entries.Length} 条玩家资料；已追加/核实 {sent} 条评价，待同步 {result.Pending} 条。";
            if(result.Uncertain>0)message+=$" 其中 {result.Uncertain} 条需核实上传结果。";
            int retained=archive.Snapshot.TencentUploads.Count(u=>(u.TargetKey!=targetKey || u.TargetSheetName!=targetSheet) && u.State is "pending" or "uncertain");
            if(retained>0)message+=$" 另有 {retained} 条保留在其他写入目标，切回原文档和表名后可同步。";
            if(observed?.MissingSheets.Length>0)message+=" 未找到："+string.Join("、",observed.MissingSheets);
            return message;
        }
        catch(TencentServiceException ex)
        {
            syncError=ex.Message;tencentAccessLimited=ex.AccessLimited;
            automaticSyncNotBefore=DateTime.UtcNow+ex.AutomaticRetryDelay;throw;
        }
        catch(Exception ex){syncError=ex.Message;throw;}
        finally
        {
            try
            {
                var queue=archive.Snapshot.TencentUploads.Where(u=>u.TargetKey==targetKey && u.TargetSheetName==targetSheet && u.State is "pending" or "uncertain").ToArray();
                JsonStore.Write(Path.Combine(data,"tencent-sync-status.json"),new
                {
                    RunId=syncRunId,ProcessId=Environment.ProcessId,Trigger=trigger,
                    StartedUtc=syncStarted,CompletedUtc=DateTime.UtcNow,StartupReadUtc=startupDocumentReadUtc,
                    State=succeeded?queue.Any(u=>u.State=="uncertain")?"needs-review":"ok":"error",
                    TargetKey=targetKey,TargetSheetName=targetSheet,ReadSheets=observed?.ReadSheets??[],MissingSheets=observed?.MissingSheets??[],
                    CachedEntries=archive.Snapshot.DocumentEntries.Count,Uploaded=sent,Pending=queue.Length,
                    Uncertain=queue.Count(u=>u.State=="uncertain"),Error=syncError,
                    AccessLimited=tencentAccessLimited,RetryAllowedAfterUtc=automaticSyncNotBefore>DateTime.UtcNow?(DateTime?)automaticSyncNotBefore:null,
                    PeriodicRefreshEnabled=false
                });
            }
            catch(Exception statusError){Log(statusError);}
            lastTencentSucceeded=succeeded && (observed==null || observed.MissingSheets.Length==0);
            syncing=false;if(!exiting)UpdateInfo();
            if(queuedSyncTrigger is {} queued && !exiting){queuedSyncTrigger=null;_ = AutoSyncReviews(queued);}
        }
    }
    void ExportReviews()
    {
        using var dialog = new SaveFileDialog { Filter = "CSV 文件 (*.csv)|*.csv", FileName = "黑夜君临队友评价.csv" };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        try { archive.ExportCsv(dialog.FileName); Notify("评价 CSV 已导出，可在腾讯文档中手动导入。"); } catch (Exception ex) { Notify("导出未完成：" + ex.Message); }
    }
    void CloseArchiveWindows() { prompt?.Close(); overlay.Close(); }
    void SmokeArchive(string a, string b)
    {
        SmokeTelemetryParsing();SmokeBuiltinProtocol();
        var encounter = archive.Observe("smoke-round", [new(a, "示例队友A", 45, 123.5), new(b, "示例队友B")], DateTime.UtcNow);
        archive.Finish("smoke-round", DateTime.UtcNow, "测试结束");
        if (archive.PendingCount != 1) throw new Exception("赛后待评价未保存");
        using var review = new ReviewForm(archive.NextPending()!, archive, "测试作者", publicInfo);
        using var cloud = new TencentForm(config, SecretFile, SaveConfig, () => Task.FromResult("离线测试"));
        using var history = new HistoryForm(archive);
        using var toast = new ReviewPromptForm(archive.NextPending()!);
        void Capture(Form form, string file)
        {
            var focus = OverlayForm.ForegroundWindow;
            var focusBeforeShow = OverlayForm.ForegroundWindow;
            form.Show(); var focusAfterShow = OverlayForm.ForegroundWindow; form.PerformLayout();
            if (form is OverlayForm shownOverlay) { shownOverlay.RenderNow(); if (!shownOverlay.LastPresentationSucceeded) throw new Exception("原生透明悬浮窗呈现失败：" + LayeredOverlayPresenter.LastError); }
            if ((form == toast || form == overlay) && OverlayForm.ForegroundWindow == form.Handle) throw new Exception($"悬浮窗或赛后提醒抢占了前台焦点：{form.GetType().Name} before={focusBeforeShow} afterShow={focusAfterShow} afterRender={OverlayForm.ForegroundWindow} form={form.Handle}");
            using var bmp = form is OverlayForm hud ? hud.RenderPreview() : new Bitmap(form.Width, form.Height);
            if (form is not OverlayForm) form.DrawToBitmap(bmp, new Rectangle(Point.Empty, form.Size));
            bmp.Save(Path.Combine(data, file)); form.Hide();
        }
        overlay.UpdatePeers([new(a, "示例队友A", new(3, new(Guid.NewGuid().ToString("N"), encounter.Id, a, "示例队友A", "配合很好", "愿意等队友，配合救援", "大剑", "未标注", 123.5, archive.AuthorId, "测试", DateTime.UtcNow), null), new(a, 45, 123.5, IsFriend: true), false), new(b, "示例队友B", new(1, null, null), null, false)], "进行中对局", 1);
        var taggedHistory = new PeerHistory(3, new(Guid.NewGuid().ToString("N"), encounter.Id, a, "示例队友A", "配合很好", "愿意等待队友、配合救援", "大剑", "未标注", 123.5, archive.AuthorId, "测试", DateTime.UtcNow), null)
        {
            DocumentGameCount = 6, NameMatchedSheets = ["野排记录"],
            DocumentNotes = [
                new TencentSheetEntry("sample-red", a, "示例", "这段红黑榜评价不显示", "红黑榜", "https://docs.qq.com/sheet/DEMO", 2)
                    { Compositions = ["惊人的老人👴", "神人😵", "⚠卡比", "不懂事萌新👶", "CE😈"] },
                new("sample-community", a, "示例", "社区详情不展开", "社区被挂的人", "https://docs.qq.com/sheet/DEMO", 3)
            ]
        };
        overlay.UpdatePeers([new(a, "示例队友A", taggedHistory, new(a, 45, 123.5, IsFriend: true), false, PublicFor(a)), new(b, "示例队友B", new(1,null,null), null, false, PublicFor(b))], "进行中对局", 1);
        using (var pixels = overlay.RenderPreview())
        {
            if (pixels.GetPixel(20, 45).A > 160 || pixels.GetPixel(2, 2).A > 140) throw new Exception("悬浮窗背景未单独变透明");
            bool opaqueText = false;
            for (int x = 16; x < 300 && !opaqueText; x++) for (int y = 10; y < 34; y++) if (pixels.GetPixel(x, y).A == 255) { opaqueText = true; break; }
            if (!opaqueText) throw new Exception("透明背景导致文字同时变淡");
            var expectedColors = new HashSet<int>(PeerPresentation.Compositions(taggedHistory).Select(t => BadgePainter.Background(t).ToArgb()));
            for (int x = 0; x < pixels.Width && expectedColors.Count > 0; x++)
                for (int y = 40; y < pixels.Height; y++) expectedColors.Remove(pixels.GetPixel(x,y).ToArgb());
            if (expectedColors.Count != 0) throw new Exception("多选成分标签的五种背景色未全部呈现");
        }
        Capture(overlay, "overlay-smoke.png"); Capture(review, "review-smoke.png"); Capture(toast, "prompt-smoke.png"); Capture(cloud, "tencent-smoke.png"); Capture(history, "history-smoke.png");
        var secret = Path.Combine(data, "smoke-credentials.bin"); var c = new TencentCredentials("test-client", "test-open", "test-secret"); SecretStore.Save(secret, c);
        if (SecretStore.Load(secret) != c || System.Text.Encoding.UTF8.GetString(File.ReadAllBytes(secret)).Contains("test-secret")) throw new Exception("Windows 授权信息保护测试失败");
    }
}
