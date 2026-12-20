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
    bool overlayPreview, telemetryBusy, syncing, reviewing, archiveRecovered, syncRequested;
    DateTime lastTelemetry, lastPromptCheck, lastDocumentRead;
    DateTime? startupDocumentReadUtc;
    readonly string syncRunId = Guid.NewGuid().ToString("N");
    int gamePid;
    string ArchiveKey(SessionSnapshot s) => archive.SessionKey(s.Key);
    string DisplayName(string id) => names.GetValueOrDefault(id) ?? profiles.CachedName(id) ?? "玩家 " + id;
    string SecretFile => smoke ? Path.Combine(data, "tencent-credentials.bin") : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NightReignRecorder",
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(data).ToUpperInvariant())))[..16], "tencent-credentials.bin");
    void InitializeArchive()
    {
        config.Tencent ??= new(); config.Tencent.ReadOnly = !config.Tencent.UploadReviews;
        archive = new(Path.Combine(data, "encounters.json")); archive.RemoveLegacyExcelSources(); rounds = new(archive); overlay = new();
        overlay.SetClickThrough(config.OverlayClickThrough);
        overlay.SetBackgroundOpacity(config.OverlayBackgroundOpacity);
        var area = Screen.PrimaryScreen!.WorkingArea;
        var location = new Point(config.OverlayX, config.OverlayY);
        if (location == new Point(-1, -1) || !Screen.AllScreens.Any(s => s.WorkingArea.IntersectsWith(new Rectangle(location, overlay.Size)))) location = new(area.Right - overlay.Width - 20, area.Top + 60);
        overlay.Location = location;
        overlay.PositionSaved += point => { config.OverlayX = point.X; config.OverlayY = point.Y; SaveConfig(); };
    }
    void AddArchiveButtons(FlowLayoutPanel panel)
    {
        Add(panel, "悬浮窗预览/隐藏", ToggleOverlayPreview); Add(panel, "悬浮窗鼠标穿透", ToggleOverlayInput);
        Add(panel, "悬浮窗透明度", ChangeOverlayOpacity);
        Add(panel, "本局结束/评价", FinishAndReview); Add(panel, "评价与历史", OpenHistory);
        Add(panel, "腾讯文档同步", OpenTencent);
        Add(panel, "开启Steam日志", EnableSteamLog);
        Add(panel, "导出评价CSV", ExportReviews);
        Add(panel, "赛后询问开关", () => { config.AskForReviews = !config.AskForReviews; SaveConfig(); Notify(config.AskForReviews ? "已开启赛后评价提醒。" : "已关闭弹出提醒；待评价仍保留在历史中。"); });
    }
    void StartArchiveFeatures()
    {
        if (Environment.GetCommandLineArgs().Contains("--tencent-settings")) BeginInvoke((Action)OpenTencent);
        if (config.Tencent.RefreshOnStart && config.Tencent.DocumentUrl.Length > 0) _ = AutoSyncReviews("startup");
    }
    void EnableSteamLog()
    {
        try
        {
            var steam = Path.Combine(config.SteamPath, "steam.exe");
            if (!File.Exists(steam)) throw new FileNotFoundException("找不到 Steam，请在设置中修改 Steam 目录。");
            using var process = Process.Start(new ProcessStartInfo(steam)
            {
                Arguments = "+log_ipc \"BeginAuthSession,EndAuthSession,LeaveLobby,SendClanChatMessage\"",
                WorkingDirectory = config.SteamPath, UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden
            });
        }
        catch (Exception ex) { Log(ex); Notify("开启 Steam 日志未完成：" + ex.Message); }
    }
    PeerHistory HistoryFor(string id, string key) => archive.History(id, key, names.GetValueOrDefault(id) ?? profiles.CachedName(id) ?? "");
    string[] BuildPeerRow(string id)
    {
        var history = HistoryFor(id, ArchiveKey(snapshot)); var metrics = CurrentTelemetry(id);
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
            var metrics = CurrentTelemetry(id); return new EncounterPlayer(id, DisplayName(id), metrics?.PingMs, metrics?.Hours);
        }).ToArray();
        var historySnapshot = s with { Key = ArchiveKey(s), Ready = s.Ready && s.Ids.Length <= 2 };
        if (!archiveRecovered && (historySnapshot.Ready || !gameRunning))
        { archive.RecoverInterrupted(historySnapshot.Key, now); archiveRecovered = true; }
        var ended = rounds.Observe(historySnapshot, gameRunning, eligible, now);
        if (ended.Count > 0 && !smoke) Notify($"联机已结束，有 {archive.PendingCount} 局等待评价。");
        if (gameRunning && !telemetryBusy && now - lastTelemetry > TimeSpan.FromSeconds(5) && ids.Length > 0 && !smoke) _ = RefreshTelemetry(ids);
        var peers = ids.Select(id => new OverlayPeer(id, DisplayName(id), HistoryFor(id, ArchiveKey(s)), CurrentTelemetry(id), blacklist.Contains(id))).ToArray();
        if (peers.Length == 0 && archive.NextPending() is { } last)
            peers = last.Players.Select(p => new OverlayPeer(p.SteamId, p.Name, archive.History(p.SteamId, last.Key, p.Name), null, blacklist.Contains(p.SteamId))).ToArray();
        overlay.UpdatePeers(peers, ids.Length > 0 ? "进行中对局" : "最近一局 · 等待评价", archive.PendingCount);
        bool visible = overlayPreview || config.OverlayEnabled && gameRunning && OverlayForm.GameIsForeground(gamePid) && peers.Length > 0;
        if (visible && !overlay.Visible) overlay.Show(); else if (!visible && overlay.Visible) overlay.Hide();
        if (!smoke) PromptNextReview();
        if (!smoke && config.Tencent.AutoSync && !syncing && config.Tencent.DocumentUrl != "" && DateTime.UtcNow - lastDocumentRead > TimeSpan.FromSeconds(Math.Clamp(config.Tencent.RefreshSeconds, 30, 3600)) && File.Exists(SecretFile)) _ = AutoSyncReviews();
    }
    async Task RefreshTelemetry(string[] ids)
    {
        telemetryBusy = true; lastTelemetry = DateTime.UtcNow;
        try
        {
            string currentSelf = selfId, toolPath = config.ToolPath;
            var read = await Task.Run(() =>
            {
                var values = P2PTelemetryAdapter.Read(ids);
                if (exiting) return values;
                var friends = SteamFriendQuery.Read(toolPath, currentSelf, ids);
                foreach (string id in ids)
                {
                    var metrics = values.GetValueOrDefault(id) ?? new PeerTelemetry(id, ReadUtc: DateTime.UtcNow);
                    values[id] = metrics with { IsFriend = friends.GetValueOrDefault(id), ReadUtc = DateTime.UtcNow };
                }
                return values;
            });
            if (exiting || currentSelf != selfId) return; telemetry.Clear(); foreach (var pair in read) telemetry[pair.Key] = pair.Value;
            UpdateGrid();
        }
        catch (Exception ex) { if (!exiting) Log(ex); }
        finally { telemetryBusy = false; }
    }
    void PromptNextReview()
    {
        if (!config.AskForReviews || reviewing || prompt != null || OwnedForms.Any(f => f.Modal) || DateTime.UtcNow - lastPromptCheck < TimeSpan.FromSeconds(5)) return;
        lastPromptCheck = DateTime.UtcNow;
        var pending = archive.Snapshot.Encounters.FirstOrDefault(e => e.ReviewState == "pending" && (!remindAfter.TryGetValue(e.Id, out var until) || DateTime.UtcNow >= until));
        if (pending == null) return;
        ShowReviewPrompt(pending);
    }
    void ShowReviewPrompt(Encounter encounter)
    {
        if (prompt != null) return;
        prompt = new(encounter);
        prompt.ReviewRequested += () => EditReview(encounter);
        prompt.SkipRequested += () => { try { archive.Skip(encounter.Id); } catch (Exception ex) { Notify(ex.Message); } };
        prompt.FormClosed += (_, _) => { remindAfter[encounter.Id] = DateTime.UtcNow.AddMinutes(5); prompt = null; };
        prompt.Show();
    }
    void FinishAndReview()
    {
        var e = rounds.FinishNow(DateTime.UtcNow) ?? archive.NextPending();
        if (e == null) { Notify("没有可评价的对局。进入联机后会自动建立本机对局档案。"); return; }
        EditReview(e);
    }
    void EditReview(Encounter encounter)
    {
        if (reviewing) return; reviewing = true;
        try
        {
            using var form = new ReviewForm(encounter, archive, config.Tencent.AuthorName);
            if (form.ShowDialog(this) != DialogResult.OK) return;
            archive.SaveReviews(encounter.Id, form.Reviews, config.Tencent.UploadReviews && config.Tencent.DocumentUrl.Length > 0 ? config.Tencent.DocumentUrl : null); UpdateGrid(); Notify(config.Tencent.UploadReviews ? "评价已保存到本机，正在同步腾讯文档。" : "评价已保存到本机。");
            if (config.Tencent.UploadReviews) _ = AutoSyncReviews();
        }
        catch (Exception ex) { Log(ex); Notify("评价未保存：" + ex.Message); }
        finally { reviewing = false; }
    }
    async Task AutoSyncReviews(string trigger = "background") { try { Notify(await SyncShared(trigger)); } catch (OperationCanceledException) when (exiting) { } catch (Exception ex) { Log(ex); Notify("腾讯同步未完成，本机评价已保留：" + ex.Message); } }
    void OpenHistory() { using var f = new HistoryForm(archive); f.ReviewRequested += EditReview; f.ShowDialog(this); UpdateGrid(); }
    void ToggleOverlayPreview()
    {
        overlayPreview = !overlayPreview;
        if (overlayPreview) { overlay.UpdatePeers(snapshot.Ids.Select(id => new OverlayPeer(id, DisplayName(id), HistoryFor(id, ArchiveKey(snapshot)), CurrentTelemetry(id), blacklist.Contains(id))).ToArray(), "队友悬浮窗 · 预览", archive.PendingCount); overlay.Show(); }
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
        try { using var f = new TencentForm(config, SecretFile, SaveConfig, SyncShared, () => $"已允许重试 {archive.ConfirmTencentRetry(config.Tencent.DocumentUrl)} 条待确认评价。"); f.ShowDialog(this); } catch (Exception ex) { Notify("腾讯文档配置未打开：" + ex.Message); }
    }
    Task<string> SyncShared() => SyncShared("manual");
    async Task<string> SyncShared(string trigger)
    {
        if (syncing) { syncRequested = true; return "正在同步，新评价已排队。"; }
        syncing = true;
        DateTime syncStarted = DateTime.UtcNow;
        TencentReadResult? observed = null;
        string targetKey = "", syncError = "";
        int sent = 0; bool succeeded = false;
        try
        {
            var settings = new TencentSettings
            {
                DocumentUrl = config.Tencent.DocumentUrl, FileId = config.Tencent.FileId, AuthorName = config.Tencent.AuthorName,
                UploadReviews = config.Tencent.UploadReviews, RefreshSeconds = config.Tencent.RefreshSeconds, ReviewLayout = config.Tencent.ReviewLayout
            };
            string target = TencentMcpClient.DocumentKey(settings.DocumentUrl); targetKey = target;
            var credentials = SecretStore.Load(SecretFile) ?? throw new InvalidOperationException("本机尚未授权；请打开“腾讯文档同步”，点击“浏览器授权”。待上传评价已保留。");
            TencentReadResult read; int uncertain = 0;
            if (credentials.PersonalToken.Length != 0)
            {
                using var client = new TencentMcpClient(settings, credentials);
                read = await client.Read(stop.Token);
                observed = read;
                if (trigger == "startup" && read.MissingSheets.Length == 0 && read.ReadSheets.Length == 3) startupDocumentReadUtc = DateTime.UtcNow;
                if (exiting) return "程序已退出，本机评价已保留。";
                archive.ReplaceDocumentEntries(read.Entries);
                if (settings.UploadReviews)
                {
                    foreach (var item in archive.TencentQueue(settings.DocumentUrl).Take(20))
                    {
                        stop.Token.ThrowIfCancellationRequested();
                        try
                        {
                            var receipt = await client.Append(item.Review, item.State == "uncertain", () => archive.BeginTencentUpload(target, item.Review.Id), stop.Token,
                                item.Plan, plan => archive.BeginTencentUpload(target, item.Review.Id, plan), archive.TencentRoundSequence(target, item.Review.MatchId));
                            archive.CompleteTencentUpload(target, item.Review.Id, receipt.Row); sent++;
                        }
                        catch (TencentUploadUncertainException ex)
                        {
                            archive.TencentUploadError(target, item.Review.Id, ex.Message); uncertain++; break;
                        }
                    }
                }
                if (sent > 0) read = await client.Read(stop.Token);
            }
            else
            {
                using var client = new TencentReadOnlyClient(settings, credentials); read = await client.Read(stop.Token);
                if (settings.UploadReviews) throw new InvalidOperationException("旧版 API 授权仅可读取。请在“腾讯文档同步”完成新的浏览器授权，以追加评价。");
            }
            if (exiting) return "程序已退出，本机评价已保留。";
            int count = archive.ReplaceDocumentEntries(read.Entries); observed = read; UpdateGrid(); UpdateInfo();
            succeeded = true;
            int pending = archive.TencentQueue(settings.DocumentUrl).Length;
            return $"腾讯同步完成：读取 {read.ReadSheets.Length} 张指定表、{count} 条玩家资料；已追加/核实 {sent} 条评价，待同步 {pending} 条。" +
                (uncertain > 0 ? $" 其中 {uncertain} 条需核实上传结果。" : "") +
                (read.MissingSheets.Length > 0 ? " 未找到：" + string.Join("、", read.MissingSheets) : "");
        }
        catch (Exception ex) { syncError = ex.Message; throw; }
        finally
        {
            try
            {
                var queue = archive.Snapshot.TencentUploads.Where(u => u.TargetKey == targetKey && u.State is "pending" or "uncertain").ToArray();
                JsonStore.Write(Path.Combine(data, "tencent-sync-status.json"), new
                {
                    RunId = syncRunId, ProcessId = Environment.ProcessId, Trigger = trigger,
                    StartedUtc = syncStarted, CompletedUtc = DateTime.UtcNow, StartupReadUtc = startupDocumentReadUtc,
                    State = succeeded ? queue.Any(u => u.State == "uncertain") ? "needs-review" : "ok" : "error",
                    TargetKey = targetKey, ReadSheets = observed?.ReadSheets ?? [], MissingSheets = observed?.MissingSheets ?? [],
                    CachedEntries = observed?.Entries.Length ?? 0, Uploaded = sent, Pending = queue.Length,
                    Uncertain = queue.Count(u => u.State == "uncertain"), Error = syncError
                });
            }
            catch (Exception statusError) { Log(statusError); }
            lastDocumentRead = DateTime.UtcNow; syncing = false;
            if (!exiting) UpdateInfo();
            if (syncRequested && !exiting) { syncRequested = false; _ = AutoSyncReviews(); }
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
        SmokeTelemetryParsing();
        var encounter = archive.Observe("smoke-round", [new(a, "示例队友A", 45, 123.5), new(b, "示例队友B")], DateTime.UtcNow);
        archive.Finish("smoke-round", DateTime.UtcNow, "测试结束");
        if (archive.PendingCount != 1) throw new Exception("赛后待评价未保存");
        using var review = new ReviewForm(archive.NextPending()!, archive, "测试作者");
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
        overlay.UpdatePeers([new(a, "示例队友A", taggedHistory, new(a, 45, 123.5, IsFriend: true), false), new(b, "示例队友B", new(1,null,null), null, false)], "进行中对局", 1);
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
