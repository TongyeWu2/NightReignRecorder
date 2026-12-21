using System.Net;
using System.Text;
using System.Text.Json;
using NightReignRecorder.Core;

public static class TencentSyncTests
{
    const string Url = "https://docs.qq.com/sheet/DTEST_NIGHTREIGN?tab=BB08J2", Token = "unit-test-personal-secret";
    static readonly TencentSettings Settings = new() { DocumentUrl = Url };
    static TencentCredentials Credentials => new(PersonalToken: Token);
    static void Check(bool value, string message) { if (!value) throw new Exception(message); }
    static async Task<Exception> Fails(Func<Task> action)
    { try { await action(); } catch (Exception ex) { Check(!ex.ToString().Contains(Token), "Token leaked in exception"); return ex; } throw new Exception("Expected failure"); }
    static ReviewEvent Review(string match, string author, string? id = null) => new(id ?? Guid.NewGuid().ToString("N"), match,
        SteamIds.FromAccount(10001), "=1+1", "配合很好", "耐心等队友", "大剑", "未标注", 123.5, author, "我", DateTime.Parse("2026-01-01T12:00:00Z").ToUniversalTime());

    public static async Task Run(string directory)
    {
        Directory.CreateDirectory(directory); var caseDirectory = Path.Combine(directory, "run-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(caseDirectory); var results = new List<string>();
        async Task Test(string title, Func<Task> action) { await action(); results.Add("PASS " + title); }
        try
        {
            await Test("Startup refresh and immediate upload defaults; document identity ignores tab", () =>
            {
                var config = new TencentSettings();
                Check(config.RefreshOnStart && !config.AutoSync && config.UploadReviews, "Event-driven startup/save defaults incorrect");
                var legacy=new TencentSettings{AutoSync=true,RefreshOnStart=false,UploadReviews=false};
                Check(legacy.ApplyEventDrivenPolicy() && !legacy.AutoSync && legacy.RefreshOnStart && legacy.UploadReviews && !legacy.ApplyEventDrivenPolicy(),"Legacy periodic policy not migrated exactly once");
                Check(TencentMcpClient.DocumentKey(Url) == TencentMcpClient.DocumentKey(Url.Replace("BB08J2", "OTHER")), "Tab changed outbox destination identity");
                return Task.CompletedTask;
            });
            await Test("Startup reads three sheets once; saved reviews upload without reference refresh",async()=>
            {
                var server=new Server{NonemptyReferenceSheets=true};
                var store=new ArchiveStore(Path.Combine(caseDirectory,"event-driven.json"));
                var start=await TencentSyncCoordinator.Run(TencentSyncMode.Startup,Settings,Credentials,store,handler:new Handler(server));
                Check(start.Read?.ReadSheets.Length==3 && server.ReadSheets.Count(s=>s=="RED")==1 && server.ReadSheets.Count(s=>s=="COMM")==1,"Startup must read references once");
                int reads=server.ReadSheets.Count, handshakes=server.Handshakes;
                var cached=store.Snapshot.DocumentEntries;
                var encounter=store.Observe("saved-event",[new(SteamIds.FromAccount(10001),"A")],DateTime.UtcNow);
                store.SaveReviews(encounter.Id,[Review(encounter.Id,store.AuthorId)],Url);
                var saved=await TencentSyncCoordinator.Run(TencentSyncMode.ReviewSaved,Settings,Credentials,store,handler:new Handler(server));
                Check(saved.Read==null && saved.Uploaded==1 && saved.Pending==0,"Saved review not uploaded");
                Check(server.ReadSheets.Skip(reads).All(s=>s=="PLAY"),"Saving reread reference sheets");
                Check(server.ReadSheets.Count(s=>s=="RED")==1 && server.ReadSheets.Count(s=>s=="COMM")==1,"Post-upload full refresh occurred");
                Check(store.Snapshot.DocumentEntries.SequenceEqual(cached),"Upload cleared startup cache");
                Check(server.Mutations.Count(n=>n=="sheet.set_range_value")==1 && server.Handshakes==handshakes+1,"Unexpected upload retry");
                reads=server.ReadSheets.Count;
                await TencentSyncCoordinator.Run(TencentSyncMode.Manual,Settings,Credentials,store,handler:new Handler(server));
                Check(server.ReadSheets.Skip(reads).Contains("RED") && server.ReadSheets.Skip(reads).Contains("COMM"),"Manual refresh missing");
                Check(server.Mutations.Count(n=>n=="sheet.set_range_value")==1,"Manual action duplicated review");
                cached=store.Snapshot.DocumentEntries;
                var next=store.Observe("quota-event",[new(SteamIds.FromAccount(10001),"A")],DateTime.UtcNow);
                store.SaveReviews(next.Id,[Review(next.Id,store.AuthorId)],Url);
                server.RpcErrorCode=400007;
                var quota=await Fails(async()=>await TencentSyncCoordinator.Run(TencentSyncMode.ReviewSaved,Settings,Credentials,store,handler:new Handler(server)));
                Check(quota is TencentServiceException{Code:400007} && store.TencentQueue(Url).Single().State=="pending","Quota lost pending review");
                Check(store.Snapshot.DocumentEntries.SequenceEqual(cached) && server.Mutations.Count(n=>n=="sheet.set_range_value")==1,"Quota changed cache or wrote review");

            });
            await Test("MCP handshake, session headers, exact three-table reads and typed identities", async () =>
            {
                var server = new Server(); using var client = new TencentMcpClient(Settings, Credentials, new Handler(server) { Sse = true, KeepStreamOpen = true });
                using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                var read = await client.Read(deadline.Token);
                Check(read.ReadSheets.SequenceEqual(TencentMcpClient.Titles) && !server.ReadSheets.Contains("SECRET"), "Unexpected worksheet content read");
                Check(read.Entries.Length == 1 && read.Entries[0].SteamId == SteamIds.FromAccount(10001), "Text Steam profile not parsed");
                Check(server.Mutations.Count == 0 && server.Handshakes == 1 && server.SessionChecked, "Read mutated data or skipped handshake");
            });
            await Test("Legacy prefixed tool names remain compatible", async () =>
            {
                var server = new Server { BareToolNames = false }; using var client = new TencentMcpClient(Settings, Credentials, new Handler(server));
                Check((await client.Read()).ReadSheets.Length == 3 && server.Mutations.Count == 0, "Prefixed tool compatibility failed");
            });
            await Test("Append each game, preserve existing cells, text-only names and full Steam hyperlinks", async () =>
            {
                var server = new Server(); using var client = new TencentMcpClient(Settings, Credentials, new Handler(server));
                var review = Review("match1", "author"); bool persisted = false;
                server.BeforeMutation = () => Check(persisted, "Network write occurred before durable attempt marker");
                var first = await client.Append(review, false, () => persisted = true);
                Check(first.Row == 3 && server.Value(1, 1) == "原评价" && server.Value(1, 2) == "5", "Existing data overwritten");
                Check(server.Value(2, 0) == "=1+1" && server.WrittenTypes.All(t => t == "STRING"), "Nickname evaluated or converted");
                Check(server.Links[2] == SteamIds.Url(review.SteamId) && server.DisplayTexts[2] == server.Links[2], "Steam link not clickable/full URL");
                var next = await client.Append(review with { Id = Guid.NewGuid().ToString("N"), MatchId = "match2" }, false, () => persisted = true);
                Check(next.Row == 4 && server.Mutations.Count(n => n == "sheet.set_range_value") == 2, "Same player in next game not appended");
                Check(server.ReadSheets.All(s => s == "PLAY"), "Append read unrelated tables");
                var read = await client.Read(); Check(read.Entries.Any(e => e.Content.Contains("耐心等队友") && !e.Content.Contains("[NR评价:")), "Uploaded review not readable or marker shown in overlay");
            });
            await Test("Verified headerless B/C/E layout preserves jail notes and groups round numbers", async () =>
            {
                var server = new Server { Width = 5 }; server.Cells.Clear();
                server.Set(0, 0, "284"); server.NumericCells.Add((0, 0)); server.Set(0, 1, "原队友"); server.Set(0, 2, "原评价");
                server.Set(0, 3, "监牢旧备注"); server.Set(0, 4, SteamIds.Url(SteamIds.FromAccount(10002)));
                var layout = new TencentReviewLayout { DocumentKey = TencentMcpClient.DocumentKey(Url), NameColumn = 1, RatingColumn = 2, LinkColumn = 4, SequenceColumn = 0 };
                var settings = new TencentSettings { DocumentUrl = Url, ReviewLayout = layout };
                using var client = new TencentMcpClient(settings, Credentials, new Handler(server));
                Check((await client.Read()).Entries.Single().Name == "原队友", "Headerless nickname mapping failed");
                var review = Review("same-round", "author"); TencentUploadPlan? firstPlan = null;
                var first = await client.Append(review, false, () => { }, savePlan: value => firstPlan = value);
                await client.Append(review with { Id = Guid.NewGuid().ToString("N"), SteamId = SteamIds.FromAccount(10003), Name = "第二位" }, false, () => { }, roundSequence: firstPlan!.Sequence);
                await client.Append(review with { Id = Guid.NewGuid().ToString("N"), MatchId = "next-round" }, false, () => { });
                Check(first.Row == 2 && server.Value(1, 0) == "285" && server.Value(2, 0) == "285" && server.Value(3, 0) == "286", "Round sequence not grouped by match");
                Check(server.Value(0, 3) == "监牢旧备注" && server.Value(1, 3) == "" && server.Value(1, 1) == "=1+1", "Headerless columns overwrote jail/name data");
                Check(server.Value(1, 2) == ReviewText.Format(review) && !server.Value(1, 2).Contains(review.Id) && !server.Value(1, 2).Contains("时间：") && server.Value(1, 4) == SteamIds.Url(review.SteamId), "Review metadata leaked or link in wrong column");
                var parsed = await client.Read(); Check(parsed.Entries.All(e => !e.Content.Contains("[NR对局:")), "Match markers leaked into overlay text");
                var wrongTable = new TencentTable("PLAY", "野排记录", 100, 5, 1, 5, [new(0, 4, SteamIds.Url(review.SteamId), true)]);
                await Fails(() => { TencentTableParser.ReviewColumns(wrongTable, layout, "ANOTHER"); return Task.CompletedTask; });
            });
            await Test("Only newly saved reviews queue; manually recorded history never retransmits", () =>
            {
                string path = Path.Combine(caseDirectory, "manual-history.json"); var store = new ArchiveStore(path);
                var e = store.Observe("manual", [new(SteamIds.FromAccount(10001), "A")], DateTime.UtcNow);
                var old = Review(e.Id, store.AuthorId); store.SaveReviews(e.Id, [old]);
                Check(store.TencentQueue(Url).Length == 0, "Old local history auto-enqueued");
                var fresh = old with { Id = Guid.NewGuid().ToString("N"), Comment = "新评价" };
                store.SaveReviews(e.Id, [fresh], Url); Check(store.TencentQueue(Url).Single().Review.Id == fresh.Id, "New save not atomically queued");
                store.MarkTencentManuallyRecorded(TencentMcpClient.DocumentKey(Url), [fresh.Id]);
                Check(new ArchiveStore(path).TencentQueue(Url).Length == 0, "Manual record was eligible for retransmit");
                Check(store.ConfirmTencentRetry(Url) == 0, "Manual record changed by uncertain retry action");
                return Task.CompletedTask;
            });
            await Test("Composition-only tags, merged evaluation and conditional community marker", () =>
            {
                string id = SteamIds.FromAccount(10001);
                var table = new TencentTable("RED", "红黑榜", 100, 5, 3, 5,
                [
                    new(0,0,"公告",true), new(1,0,"steam昵称\n(必填：方便查询)",true), new(1,1,"评价",true),
                    new(1,3,"主页链接\n(以防改名)",true), new(1,4,"成分",true),
                    new(2,0,"玩家",true), new(2,1,"不应出现在标签里的长评价",true), new(2,3,SteamIds.Url(id),true),
                    new(2,4,"神人😵，CE😈",true)
                ]);
                var entry = TencentTableParser.Parse([table], "https://docs.qq.com/sheet/DTEST_NIGHTREIGN").Entries.Single();
                Check(entry.Compositions.SequenceEqual(["神人😵","CE😈"]), "Multiple composition options not parsed");
                var history = new PeerHistory(1, Review("m","a") with { Build = "大剑", Rating = "配合很好", Comment = "愿意救援" }, null) { DocumentNotes = [entry] };
                Check(PeerPresentation.Evaluation(history) == "大剑 · 配合很好 · 愿意救援", "Build and rating not merged");
                Check(PeerPresentation.Compositions(history).Length == 2 && !PeerPresentation.Compositions(history).Any(v => v.Contains("长评价")), "Red list exposed other columns");
                Check(!PeerPresentation.CommunityMention(history) && PeerPresentation.Compositions(new(0,null,null)).Length == 0, "Missing sources produced labels");
                var community = entry with { Key = "community", SourceSheet = "社区被挂的人", Role = TencentWorksheets.Community, Compositions = [] };
                Check(PeerPresentation.CommunityMention(history with { DocumentNotes = [community] }), "Community match missing label");
                var linkOnly = new TencentTable("COMM", "社区被挂的人", 10, 2, 2, 2,
                    [new(0,0,"名字",true), new(0,1,"Steam链接",true), new(1,0,"玩家",true),
                     new TencentCell(1,1,"点击主页",true) { ProfileLinks = [SteamIds.Url(id)] }]);
                var found = TencentTableParser.Parse([linkOnly], "https://docs.qq.com/sheet/DTEST_NIGHTREIGN").Entries;
                Check(found.Length == 1 && found[0].SteamId == id, "Hyperlinked identity or empty-note community entry lost");
                return Task.CompletedTask;
            });
            await Test("Lost write acknowledgement recovers exactly once across restart", async () =>
            {
                string path = Path.Combine(caseDirectory, "outbox.json"); var store = new ArchiveStore(path);
                var encounter = store.Observe("real", [new(SteamIds.FromAccount(10001), "=1+1")], DateTime.UtcNow);
                var review = Review(encounter.Id, store.AuthorId); store.SaveReviews(encounter.Id, [review]); store.QueueTencentReviews(Url);
                store.QueueTencentReviews(Url); Check(store.TencentQueue(Url).Length == 1, "Review enqueued twice");
                var server = new Server { LoseWriteReply = true }; string key = TencentMcpClient.DocumentKey(Url);
                using (var client = new TencentMcpClient(Settings, Credentials, new Handler(server)))
                {
                    var error = await Fails(async () => await client.Append(review, false, () => store.BeginTencentUpload(key, review.Id), savePlan: plan => store.BeginTencentUpload(key, review.Id, plan)));
                    Check(error is TencentUploadUncertainException, "Ambiguous write was declared safe to retry");
                }
                var restored = new ArchiveStore(path); var item = restored.TencentQueue(Url).Single();
                Check(item.State == "uncertain" && item.Plan?.Row == 3 && server.Value(2, 1) == ReviewText.Format(review), "Unknown outcome or row plan not durable");
                using (var client = new TencentMcpClient(Settings, Credentials, new Handler(server)))
                {
                    var receipt = await client.Append(item.Review, true, () => restored.BeginTencentUpload(key, review.Id), priorPlan: item.Plan, savePlan: plan => restored.BeginTencentUpload(key, review.Id, plan));
                    Check(receipt.Recovered && receipt.Row == 3, "Written row not reconciled"); restored.CompleteTencentUpload(key, review.Id, receipt.Row);
                }
                Check(new ArchiveStore(path).TencentQueue(Url).Length == 0 && server.Mutations.Count(n => n == "sheet.set_range_value") == 1, "Duplicate append or success not persisted");
                Check(restored.TencentQueue("https://docs.qq.com/sheet/ANOTHER").Length == 0, "Outbox crossed document destination");
                restored.QueueTencentReviews(Url); Check(restored.TencentQueue(Url).Length == 0, "Synced review requeued on startup");
            });
            await Test("Missing marker on ambiguous attempt requires explicit retry; failed reads do not mark sent", async () =>
            {
                var server = new Server(); using var client = new TencentMcpClient(Settings, Credentials, new Handler(server));
                bool attempted = false; var review = Review("match", "author");
                Check(await Fails(async () => await client.Append(review, true, () => attempted = true)) is TencentUploadUncertainException && !attempted && server.Mutations.Count == 0, "Ambiguous request blindly retried");
                server.FailRead = true;
                await Fails(async () => await client.Append(review, false, () => attempted = true));
                Check(!attempted && server.Mutations.Count == 0, "Read error marked review sent");
            });
            await Test("A locked outbox prevents a network write and retains local review", async () =>
            {
                string path = Path.Combine(caseDirectory, "locked-outbox.json"); var store = new ArchiveStore(path);
                var encounter = store.Observe("locked", [new(SteamIds.FromAccount(10001), "=1+1")], DateTime.UtcNow);
                var review = Review(encounter.Id, store.AuthorId); store.SaveReviews(encounter.Id, [review]); store.QueueTencentReviews(Url);
                var server = new Server(); using var client = new TencentMcpClient(Settings, Credentials, new Handler(server));
                using (var locked = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                    await Fails(async () => await client.Append(review, false, () => store.BeginTencentUpload(TencentMcpClient.DocumentKey(Url), review.Id)));
                Check(server.Mutations.Count == 0 && new ArchiveStore(path).TencentQueue(Url).Single().State == "pending", "Failed journal save allowed upload");
                store.BeginTencentUpload(TencentMcpClient.DocumentKey(Url), review.Id);
                Check(store.ConfirmTencentRetry(Url) == 1 && new ArchiveStore(path).TencentQueue(Url).Single().State == "pending", "Explicit retry not persisted");
            });
            await Test("Bad/duplicate headers reject writes and occupied row stays untouched", async () =>
            {
                var server = new Server(); server.Set(0, 3, "未知列");
                using var client = new TencentMcpClient(Settings, Credentials, new Handler(server));
                await Fails(async () => await client.Append(Review("m", "a"), false, () => { })); Check(server.Mutations.Count == 0, "Unknown schema modified");
                server.Set(0, 3, "Steam链接"); server.OccupyDestination = true;
                Check(await Fails(async () => await client.Append(Review("m", "a"), false, () => { })) is TencentUploadUncertainException, "Concurrent row occupation ignored");
                Check(server.Value(2, 0) == "其他编辑" && server.Mutations.Count == 0, "Occupied row overwritten");
            });
            await Test("Steam link first; exact nickname fallback retains headerless history", () =>
            {
                string a = SteamIds.FromAccount(10001), b = SteamIds.FromAccount(10002), source = "https://docs.qq.com/sheet/" + TencentMcpClient.DocumentKey(Url);
                var layout = new TencentReviewLayout { DocumentKey = TencentMcpClient.DocumentKey(Url), NameColumn = 1, RatingColumn = 2, LinkColumn = 4, SequenceColumn = 0 };
                var table = new TencentTable("PLAY", "野排记录", 100, 5, 6, 5,
                [new(0,0,"1",false),new(0,1,"同名",true),new(0,2,"旧评价",true),
                 new(1,0,"2",false),new(1,1,"同名",true),
                 new(2,0,"3",false),new(2,1,"改名前",true),new(2,2,"链接优先",true),new(2,4,SteamIds.Url(a),true),
                 new(3,0,"4",false),new(3,1,"同名",true),new(3,2,"另一个人",true),new(3,4,SteamIds.Url(b),true),
                 new(4,1,"=1+1",true),new(4,2,"纯文本",true)]);
                var entries = TencentTableParser.Parse([table], source, layout).Entries;
                Check(entries.Length == 5 && entries.Count(e => e.SteamId == "") == 3, "Nickname-only or empty-review rows lost");
                var direct = HistoryMatcher.Match(entries, a, "同名");
                Check(direct.Entries.Length == 1 && direct.Entries[0].ReviewText == "链接优先" && direct.NameMatchedSheets.Length == 0, "Nickname overrode linked SteamID");
                var named = HistoryMatcher.Match(entries, SteamIds.FromAccount(10003), " 同名 ");
                Check(named.Entries.Length == 2 && named.Entries.All(e => e.SteamId == "") && named.NameMatchedSheets.SequenceEqual(["野排记录"]), "Name fallback reassigned another account");
                Check(HistoryMatcher.Match(entries, SteamIds.FromAccount(10003), "同").Entries.Length == 0, "Substring nickname match allowed");
                var store = new ArchiveStore(Path.Combine(caseDirectory, "name-history.json")); store.ReplaceDocumentEntries(entries);
                var history = store.History(SteamIds.FromAccount(10003), name: "同名");
                Check(history.DocumentGameCount == 2 && PeerPresentation.EncounterText(history).Contains("昵称") && PeerPresentation.Evaluation(history) == "旧评价", "Cloud count or previous nonempty evaluation missing");
                Check(ReviewText.Clean("好；时间：2026-12-20 01:54:00 UTC\n[NR对局:abc]\n[NR评价:123]") == "好", "Legacy technical suffix not stripped");
                return Task.CompletedTask;
            });
            await Test("Metadata cleanup backs up first and preserves other cells", async () =>
            {
                var server = new Server(); string original = "原评价；时间：2026-12-20 01:54:00 UTC\n[NR对局:abc]\n[NR评价:123]";
                server.Set(1,1,original); bool backedUp = false;
                server.BeforeMutation = () => Check(backedUp, "Cleanup wrote before backup");
                using var client = new TencentMcpClient(Settings, Credentials, new Handler(server));
                await Fails(async () => await client.CleanLegacyMetadata(_ => throw new IOException("Backup unavailable")));
                Check(server.Mutations.Count == 0, "Backup failure allowed cleanup");
                var result = await client.CleanLegacyMetadata(changes => { Check(changes.Single().Before == original && changes.Single().Row == 2, "Backup inaccurate"); backedUp = true; });
                Check(result.Changed == 1 && server.Value(1,1) == "原评价" && server.Value(1,2) == "5" && server.Value(1,0) == "76561197960265799", "Cleanup modified user content or columns");
                Check((await client.CleanLegacyMetadata(_ => throw new Exception("Unexpected backup"))).Changed == 0, "Cleanup not idempotent");
            });
            await Test("Changed reserved row never creates another copy", async () =>
            {
                var server = new Server { LoseWriteReply = true }; TencentUploadPlan? plan = null; var review = Review("match", "author");
                using var client = new TencentMcpClient(Settings, Credentials, new Handler(server));
                await Fails(async () => await client.Append(review, false, () => { }, savePlan: value => plan = value));
                server.Set(plan!.Row - 1, 1, "用户改过");
                Check(await Fails(async () => await client.Append(review, true, () => { }, priorPlan: plan)) is TencentUploadUncertainException
                    && server.Mutations.Count(n => n == "sheet.set_range_value") == 1, "Changed row blindly retried");
            });
            await Test("Browser authorization only fetches on Finish and returns protected-store-ready credentials", async () =>
            {
                var handler = new AuthHandler(); using var auth = new TencentBrowserAuth(handler);
                Check(handler.Calls == 0 && auth.Url.StartsWith("https://docs.qq.com/scenario/open-claw.html?"), "Authorization polled automatically or wrong host");
                var denied = await Fails(async () => await auth.Finish()); Check(denied.Message.Contains("尚未完成"), "Not-authorized response ignored");
                handler.Ready = true; var credentials = await auth.Finish();
                Check(credentials.PersonalToken == Token && handler.Calls == 2, "Authorization token missing");
            });
            await Test("Quota and authorization errors remain distinct, safe and never mutate",async()=>
            {
                foreach(int code in new[]{400007,400006,-32603})
                foreach(bool sse in new[]{false,true})
                {
                    var server=new Server{RpcErrorCode=code};
                    using var client=new TencentMcpClient(Settings,Credentials,new Handler(server){Sse=sse});
                    var error=await Fails(async()=>await client.Read());
                    Check(error is TencentServiceException service && service.Code==code,"RPC business code lost");
                    var typed=(TencentServiceException)error;
                    Check(server.Mutations.Count==0,"Rejected read performed mutation");
                    Check(typed.AccessLimited==(code==400007),"Authorization mislabeled as quota");
                    Check(code!=400007 || typed.AutomaticRetryDelay>=TimeSpan.FromMinutes(30),"Quota immediately retried");
                    Check(error.Message.Contains(code.ToString()),"Error code hidden");
                }
            });
            await Test("HTTP and business errors redact personal token", async () =>
            {
                foreach (bool business in new[] { false, true })
                {
                    var server = new Server { Denied = !business, BusinessDenied = business }; using var client = new TencentMcpClient(Settings, Credentials, new Handler(server));
                    await Fails(async () => await client.Read()); Check(server.Mutations.Count == 0, "Denied access wrote data");
                }
            });
        }
        finally { File.WriteAllLines(Path.Combine(directory, "sync-test-results.txt"), results); }
    }
    public static async Task RunCustomWorksheets(string directory)
    {
        string root=Path.Combine(directory,"run-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(root);
        var custom=new TencentSettings{DocumentUrl=Url,WriteSheetName="评价归档",ReadSheets=[new("同行记录",TencentWorksheets.Reviews)]};
        {
            var server=new Server();server.SheetNames["PLAY"]="同行记录";server.SheetNames["RED"]="同行记录备份";
            using var client=new TencentMcpClient(custom,Credentials,new Handler(server));
            var read=await client.Read();
            Check(read.ReadSheets.SequenceEqual(["同行记录"]) && read.Entries.Single().Role==TencentWorksheets.Reviews && server.ReadSheets.All(s=>s=="PLAY"),"Custom exact read selection fetched unrelated tables");
            Check(read.MissingSheets.Length==0 && server.Mutations.Count==0,"Read selection mutated data");
        }
        {
            var server=new Server();server.SheetNames["DEST"]="评价归档";server.WriteSheetId="DEST";
            var store=new ArchiveStore(Path.Combine(root,"routes.json"));
            var encounter=store.Observe("custom",[new(SteamIds.FromAccount(10001),"A")],DateTime.UtcNow);
            var old=Review(encounter.Id,store.AuthorId);store.SaveReviews(encounter.Id,[old],Url);
            var fresh=old with{Id=Guid.NewGuid().ToString("N"),Comment="新写入目标"};store.SaveReviews(encounter.Id,[fresh],Url,"评价归档");
            var result=await TencentSyncCoordinator.Run(TencentSyncMode.ReviewSaved,custom,Credentials,store,handler:new Handler(server));
            Check(result.Read==null && result.Uploaded==1 && result.Pending==0 && server.WriteTargets.All(s=>s=="DEST") && server.ReadSheets.All(s=>s=="DEST"),"Custom write routed to default/read-only table or refreshed references");
            Check(store.TencentQueue(Url).Single().Review.Id==old.Id && store.TencentQueue(Url,"评价归档").Length==0,"Changing write sheet retargeted old queue");
            var restored=new ArchiveStore(Path.Combine(root,"routes.json"));
            Check(restored.Snapshot.TencentUploads.Single(u=>u.Review.Id==fresh.Id).TargetSheetName=="评价归档" && restored.TencentQueue(Url).Length==1,"Write target not durable");
            server.WriteSheetId="PLAY";server.ReadSheets.Clear();server.WriteTargets.Clear();
            await TencentSyncCoordinator.Run(TencentSyncMode.ReviewSaved,new TencentSettings{DocumentUrl=Url},Credentials,restored,handler:new Handler(server));
            Check(restored.TencentQueue(Url).Length==0 && server.WriteTargets.All(s=>s=="PLAY"),"Switching back did not resume original destination");
        }
        {
            var server=new Server();using var client=new TencentMcpClient(custom,Credentials,new Handler(server));
            var error=await Fails(async()=>await client.Append(Review("missing","a"),false,()=>{}));
            Check(error.Message.Contains("评价归档") && server.Mutations.Count==0 && server.ReadSheets.Count==0,"Missing configured writer fell back to default");
        }
        {
            var store=new ArchiveStore(Path.Combine(root,"same-review-id.json"));var e=store.Observe("same-id",[new(SteamIds.FromAccount(10001),"A")],DateTime.UtcNow);
            var review=Review(e.Id,store.AuthorId);store.SaveReviews(e.Id,[review],Url);store.SaveReviews(e.Id,[review],Url,"评价归档");
            string key=TencentMcpClient.DocumentKey(Url);
            store.BeginTencentUpload(key,review.Id,new("PLAY",3,0,1,3,4,11));
            store.BeginTencentUpload(key,review.Id,new("DEST",3,0,1,3,4,77),"评价归档");
            Check(store.TencentRoundSequence(key,e.Id)==11 && store.TencentRoundSequence(key,e.Id,"评价归档")==77,"Round sequence crossed sheet destination");
            store.CompleteTencentUpload(key,review.Id,3,"评价归档");
            Check(store.TencentQueue(Url).Single().State=="uncertain" && store.TencentQueue(Url,"评价归档").Length==0 && store.ConfirmTencentRetry(Url,"评价归档")==0,"Receipt/retry crossed same-ID destinations");
            store.MarkTencentManuallyRecorded(key,[review.Id]);
            Check(store.Snapshot.TencentUploads.Single(u=>u.TargetSheetName=="评价归档").State=="synced","Manual marker crossed destinations");
        }
        {
            var server=new Server{WriteSheetId="DEST",LoseWriteReply=true};server.SheetNames["DEST"]="评价归档";
            string path=Path.Combine(root,"custom-uncertain.json");var store=new ArchiveStore(path);var e=store.Observe("custom-lost",[new(SteamIds.FromAccount(10001),"A")],DateTime.UtcNow);
            store.SaveReviews(e.Id,[Review(e.Id,store.AuthorId)],Url,"评价归档");
            var first=await TencentSyncCoordinator.Run(TencentSyncMode.ReviewSaved,custom,Credentials,store,handler:new Handler(server));
            Check(first.Uncertain==1 && store.TencentQueue(Url,"评价归档").Single().Plan?.SheetId=="DEST","Lost acknowledgement did not retain custom target plan");
            var second=await TencentSyncCoordinator.Run(TencentSyncMode.ReviewSaved,custom,Credentials,new ArchiveStore(path),handler:new Handler(server));
            Check(second.Uploaded==1 && second.Pending==0 && server.Mutations.Count(n=>n=="sheet.set_range_value")==1,"Custom destination retry duplicated a review");
        }
        {
            var none=new TencentSettings{DocumentUrl=Url,ReadSheets=[],WriteSheetName="单独写入"};var server=new Server();
            using var client=new TencentMcpClient(none,Credentials,new Handler(server));
            var read=await client.Read();Check(read.ReadSheets.Length==0 && server.Handshakes==0,"Empty read selection made quota-consuming requests");
        }
        {
            string id=SteamIds.FromAccount(10001),source="https://docs.qq.com/sheet/DTEST_NIGHTREIGN";
            var bindings=new[]{new TencentReadSheet("同行记录",TencentWorksheets.Reviews),new("朋友印象",TencentWorksheets.Compositions),new("社区线索",TencentWorksheets.Community)};
            TencentTable Table(string name,string key,string label,string value)=>new(key,name,10,3,2,3,
                [new(0,0,"名字",true),new(0,1,label,true),new(0,2,"Steam链接",true),new(1,0,"玩家",true),new(1,1,value,true),new(1,2,SteamIds.Url(id),true)]);
            var parsed=TencentTableParser.Parse([Table("同行记录","H","评价","很稳"),Table("朋友印象","C","成分","神人，CE"),Table("社区线索","M","备注","不应直接显示的详情"),Table("其他表","S","评价","不能读")],source,selections:bindings);
            var store=new ArchiveStore(Path.Combine(root,"roles.json"));store.ReplaceDocumentEntries(parsed.Entries,bindings);
            var history=store.History(id);
            Check(parsed.Entries.Length==3 && history.DocumentGameCount==1 && PeerPresentation.Evaluation(history)=="很稳" && PeerPresentation.Compositions(history).SequenceEqual(["神人","CE"]) && PeerPresentation.CommunityMention(history),"Custom names broke evaluation/count/tags");
            var local=store.Observe("local",[new(id,"玩家")],DateTime.UtcNow);
            store.ReconcileDocumentCache(new TencentSettings{DocumentUrl=Url,ReadSheets=[new("同行记录",TencentWorksheets.Community)]});
            Check(store.History(id).DocumentGameCount==0 && store.Snapshot.DocumentEntries.Count==1 && PeerPresentation.CommunityMention(store.History(id)) && store.Find(local.Key)!=null,"Selection changes kept unrelated cache or removed local game");
            store.ReconcileDocumentCache(new TencentSettings{DocumentUrl="https://docs.qq.com/sheet/ANOTHER",ReadSheets=bindings.ToList()});
            Check(store.Snapshot.DocumentEntries.Count==0 && store.Find(local.Key)!=null,"Cache crossed document destination");
            var layout=new TencentReviewLayout{DocumentKey="DTEST_NIGHTREIGN",SheetName="评价归档",NameColumn=0,RatingColumn=2,LinkColumn=4};
            var bare=new TencentTable("W","评价归档",100,5,1,5,[new(0,0,"玩家",true),new(0,2,"好",true),new(0,4,SteamIds.Url(id),true)]);
            Check(TencentTableParser.ReviewColumns(bare,layout,"DTEST_NIGHTREIGN").Link==4,"Custom headerless mapping ignored");
            await Fails(()=>{TencentTableParser.ReviewColumns(bare with{Title="另一个表"},layout,"DTEST_NIGHTREIGN");return Task.CompletedTask;});
            var bareRead=TencentTableParser.Parse([bare],source,layout,[new("评价归档",TencentWorksheets.Reviews)]);
            Check(bareRead.Entries.Single().ReviewText=="好","Custom headerless read lost evaluation");
        }
        {
            var defaults=JsonSerializer.Deserialize<TencentSettings>("{}",JsonStore.Options)!;
            Check(defaults.ReadSheets.SequenceEqual(TencentWorksheets.Defaults()) && defaults.WriteSheetName=="野排记录" && JsonSerializer.Deserialize<TencentReviewLayout>("{}",JsonStore.Options)!.SheetName=="野排记录","Legacy config/layout defaults changed");
            var store=new ArchiveStore(Path.Combine(root,"legacy-queue.json"));var e=store.Observe("old",[new(SteamIds.FromAccount(10001),"A")],DateTime.UtcNow);
            store.SaveReviews(e.Id,[Review(e.Id,store.AuthorId)],Url);
            var json=System.Text.Json.Nodes.JsonNode.Parse(JsonSerializer.Serialize(store.Snapshot,JsonStore.Options))!;
            json["Version"]=2;
            json["TencentUploads"]![0]!.AsObject().Remove("TargetSheetName");File.WriteAllText(Path.Combine(root,"legacy-queue.json"),json.ToJsonString());
            var old=new ArchiveStore(Path.Combine(root,"legacy-queue.json"));Check(old.TencentQueue(Url).Length==1 && old.TencentQueue(Url,"评价归档").Length==0,"Legacy pending review changed destination");
            Check(old.Snapshot.Version==3 && Directory.GetFiles(root,"legacy-queue.json.v2-before-v3-*.bak").Length==1 && JsonStore.Read(Path.Combine(root,"legacy-queue.json"),()=>new ArchiveData()).Version==3,"Legacy archive migration did not back up and persist v3");
            foreach(var invalid in new[]{new TencentSettings{DocumentUrl=Url,WriteSheetName=" "},new(){DocumentUrl=Url,ReadSheets=[new("同名",TencentWorksheets.Reviews),new("同名",TencentWorksheets.Community)]},new(){DocumentUrl=Url,ReadSheets=[new("测试","wrong")]}})
            {
                var server=new Server();await Fails(()=>{using var client=new TencentMcpClient(invalid,Credentials,new Handler(server));return Task.CompletedTask;});Check(server.Handshakes==0,"Invalid selection contacted server");
            }
        }
    }
    sealed class Server
    {
        public Dictionary<(int Row, int Col), string> Cells = [];
        public HashSet<(int Row, int Col)> NumericCells = [];
        public int Width = 4;
        public List<string> Mutations = [], ReadSheets = [], WrittenTypes = [];
        public List<string> WriteTargets = [];
        public string WriteSheetId = "PLAY";
        public Dictionary<string,string> SheetNames = new() { ["PLAY"]="野排记录", ["RED"]="红黑榜", ["COMM"]="社区被挂的人", ["SECRET"]="其他表" };
        public Dictionary<int, string> Links = [], DisplayTexts = [];
        public bool LoseWriteReply, FailRead, Denied, BusinessDenied, OccupyDestination, SessionChecked;
        public bool BareToolNames = true, NonemptyReferenceSheets;
        public int Handshakes, RpcErrorCode;
        public Action? BeforeMutation;
        public Server()
        {
            Set(0, 0, "名字"); Set(0, 1, "评价"); Set(0, 2, "监牢数量"); Set(0, 3, "Steam链接");
            Set(1, 0, "76561197960265799"); Set(1, 1, "原评价"); Set(1, 2, "5"); Set(1, 3, SteamIds.Url(SteamIds.FromAccount(10001)));
        }
        public void Set(int row, int col, string value) => Cells[(row, col)] = value;
        public string Value(int row, int col) => Cells.GetValueOrDefault((row, col)) ?? "";
    }
    sealed class Handler(Server server) : HttpMessageHandler
    {
        public bool Sse, KeepStreamOpen;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Check(request.RequestUri!.AbsoluteUri == "https://docs.qq.com/api/v6/sheet/mcp" && request.Method == HttpMethod.Post, "Unexpected host or endpoint");
            Check(request.Headers.GetValues("Authorization").Single() == Token, "Wrong token header");
            using var doc = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct)); var root = doc.RootElement;
            string method = root.GetProperty("method").GetString()!;
            if (method == "notifications/initialized") return new(HttpStatusCode.Accepted);
            int id = root.GetProperty("id").GetInt32(); object result;
            if (method == "initialize") { server.Handshakes++; result = new { protocolVersion = "2025-03-26", capabilities = new { }, serverInfo = new { name = "fake", version = "1" } }; }
            else
            {
                Check(request.Headers.GetValues("Mcp-Session-Id").Single() == "session-one", "Session not forwarded"); server.SessionChecked = true;
                if (server.Denied) return new(HttpStatusCode.Unauthorized) { Content = new StringContent(Token) };
                if(server.RpcErrorCode!=0 && method=="tools/call")
                {
                    string rejected=JsonSerializer.Serialize(new{jsonrpc="2.0",id,error=new{code=server.RpcErrorCode,message=Token}});
                    return new(HttpStatusCode.OK){Content=new StringContent(Sse?"data: "+rejected+"\n\n":rejected,Encoding.UTF8,Sse?"text/event-stream":"application/json")};
                }
                if (method == "tools/list") result = new { tools = new[] { "sheet.get_sheet_info", "sheet.get_cell_data", "sheet.set_range_value", "sheet.insert_dimension", "sheet.set_link" }.Select(n => new { name = server.BareToolNames ? n["sheet.".Length..] : n }) };
                else
                {
                    var p = root.GetProperty("params"); string remoteName = p.GetProperty("name").GetString()!;
                    Check(server.BareToolNames ? !remoteName.StartsWith("sheet.", StringComparison.Ordinal) : remoteName.StartsWith("sheet.", StringComparison.Ordinal), "Tool name did not match advertised wire name");
                    string name = server.BareToolNames ? "sheet." + remoteName : remoteName; var args = p.GetProperty("arguments");
                    Check(args.GetProperty("file_id").GetString() == "DTEST_NIGHTREIGN", "Wrong document"); object payload;
                    if (server.BusinessDenied) payload = new { ret = 400006, msg = Token };
                    else if (name == "sheet.get_sheet_info")
                    {
                        payload = new { sheets = server.SheetNames.Select(s => new { sheet_id = s.Key, sheet_name = s.Value, sheet_type = "worksheet", row_count = 1000, col_count = 26, used_range = new { row_count = s.Key == server.WriteSheetId ? server.Cells.Keys.Max(k => k.Row) + 1 : server.NonemptyReferenceSheets ? 1 : 0, col_count = s.Key == server.WriteSheetId ? server.Width : server.NonemptyReferenceSheets ? server.Width : 0 } }) };
                    }
                    else if (name == "sheet.get_cell_data")
                    {
                        if (server.FailRead) throw new HttpRequestException(Token);
                        string sheet = args.GetProperty("sheet_id").GetString()!; server.ReadSheets.Add(sheet); Check(sheet != "SECRET", "Read forbidden sheet");
                        int start = args.GetProperty("start_row").GetInt32(), end = args.GetProperty("end_row").GetInt32();
                        if (server.OccupyDestination && start == 2 && end == 2) server.Set(2, 0, "其他编辑");
                        payload = new { cells = server.Cells.Where(k => k.Key.Row >= start && k.Key.Row <= end).Select(k => new { row = k.Key.Row, col = k.Key.Col, value_type = server.NumericCells.Contains(k.Key) ? "NUMBER" : "STRING", string_value = server.NumericCells.Contains(k.Key) ? "" : k.Value, number_value = server.NumericCells.Contains(k.Key) ? double.Parse(k.Value, System.Globalization.CultureInfo.InvariantCulture) : 0 }) };
                    }
                    else
                    {
                        Check(args.GetProperty("sheet_id").GetString() == server.WriteSheetId, "Wrote non-target table"); server.BeforeMutation?.Invoke(); server.Mutations.Add(name); server.WriteTargets.Add(args.GetProperty("sheet_id").GetString()!);
                        if (name == "sheet.set_range_value")
                        {
                            foreach (var value in args.GetProperty("values").EnumerateArray())
                            {
                                string type = value.GetProperty("value_type").GetString()!; server.WrittenTypes.Add(type);
                                int row = value.GetProperty("row").GetInt32(), col = value.GetProperty("col").GetInt32();
                                if (type == "NUMBER") { server.Set(row, col, value.GetProperty("number_value").GetRawText()); server.NumericCells.Add((row, col)); }
                                else { Check(type == "STRING", "Unexpected value type"); server.Set(row, col, value.GetProperty("string_value").GetString()!); }
                            }
                            if (server.LoseWriteReply) { server.LoseWriteReply = false; throw new HttpRequestException("write applied but response lost " + Token); }
                        }
                        else if (name == "sheet.set_link") { int row = args.GetProperty("row").GetInt32(); server.Links[row] = args.GetProperty("url").GetString()!; server.DisplayTexts[row] = args.GetProperty("display_text").GetString()!; }
                        else Check(name == "sheet.insert_dimension", "Unknown mutation");
                        payload = new { };
                    }
                    result = new { content = new[] { new { type = "text", text = JsonSerializer.Serialize(payload) } }, isError = false };
                }
            }
            string json = JsonSerializer.Serialize(new { jsonrpc = "2.0", id, result });
            HttpContent content;
            if (Sse && KeepStreamOpen)
            {
                content = new StreamContent(new OpenEventStream(Encoding.UTF8.GetBytes("event: message\ndata: " + json + "\n\n")));
                content.Headers.ContentType = new("text/event-stream");
            }
            else content = new StringContent(Sse ? "event: message\ndata: " + json + "\n\n" : json, Encoding.UTF8, Sse ? "text/event-stream" : "application/json");
            var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
            if (method == "initialize") response.Headers.Add("Mcp-Session-Id", "session-one"); return response;
        }
    }
    sealed class OpenEventStream(byte[] data) : Stream
    {
        int position;
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => position; set => throw new NotSupportedException(); }
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
        {
            if (position >= data.Length) { await Task.Delay(Timeout.Infinite, ct); return 0; }
            int size = Math.Min(buffer.Length, Math.Min(17, data.Length - position));
            data.AsMemory(position, size).CopyTo(buffer); position += size; return size;
        }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
    sealed class AuthHandler : HttpMessageHandler
    {
        public int Calls; public bool Ready;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++; Check(request.RequestUri!.Host == "docs.qq.com" && request.RequestUri.AbsolutePath == "/oauth/v2/mcp/token/get", "Auth contacted wrong host");
            object result = Ready ? new { ret = 0, data = new { token = Token } } : new { ret = 11510, data = new { token = "" } };
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(result), Encoding.UTF8, "application/json") });
        }
    }
}
