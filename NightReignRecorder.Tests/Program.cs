using System.Text.Json;
using NightReignRecorder.Core;

var output = Path.GetFullPath(args.FirstOrDefault() ?? "test-output/current");
Directory.CreateDirectory(output);
var results = new List<string>(); int failures = 0;
void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
async Task Test(string name, Func<Task> action)
{
    try { await action(); results.Add("PASS " + name); }
    catch (Exception ex) { failures++; results.Add("FAIL " + name + " " + ex); }
    Console.WriteLine(results[^1]);
}
string Case(string name) { var path = Path.Combine(output, name + "-" + Guid.NewGuid().ToString("N")[..8]); Directory.CreateDirectory(path); return path; }
string Id(uint n) => SteamIds.FromAccount(n);
var a = Id(10001); var b = Id(10002); var self = Id(123456);
string Begin(string id) => $"00006061 nightreign.exe:851972 > IClientUser::BeginAuthSession( 258, [U:1:{ulong.Parse(id) - SteamIds.Base}], 258 bytes [...], ) = 0, ";
string End(string id) => $"00007000 nightreign.exe:851972 > IClientUser::EndAuthSession( [U:1:{ulong.Parse(id) - SteamIds.Base}], )";
const string Leave = "00008000 nightreign.exe:851972 > IClientMatchmaking::LeaveLobby( [L:1:530452114], )";

await Test("Steam identity, self exclusion and real IPC lifecycle", () =>
{
    Check(SteamIds.Valid(a) && SteamIds.Direct(SteamIds.Url(a)) == a && SteamIds.Direct("12345") == null, "invalid identity conversion");
    var e = new SessionEngine { SelfId = self };
    e.Feed(Begin(self), "epoch", 0); e.Feed(Begin(a), "epoch", 1); var key = e.Key;
    e.Feed(Begin(a), "epoch", 2); e.Feed(Begin(b), "epoch", 3);
    Check(e.Ids.Length == 2 && e.Key == key && !e.Ids.Contains(self), "self/duplicate connection");
    e.Feed(End(a), "epoch", 4); e.Feed(Begin(a), "epoch", 5); Check(e.Key == key, "temporary reconnect changed round");
    e.Feed(Leave, "epoch", 6); Check(e.Ids.Length == 2 && e.Key == key, "leaving lobby removed authenticated peers");
    e.Feed(End(a), "epoch", 6); e.Feed(End(b), "epoch", 6);
    e.Feed(Leave, "epoch", 6); Check(e.Ids.Length == 0 && e.Key == "", "auth end not consumed");
    e.Feed(Begin(a), "epoch", 7); Check(e.Key != key, "next game same teammate rejected"); return Task.CompletedTask;
});
await Test("Timestamped log rotation and partial rows keep stable session identity", () =>
{
    var dir = Case("log"); var log = Path.Combine(dir, "console_log.txt"); var now = DateTime.Now;
    string Stamp(string value) => "[" + now.ToString("yyyy-MM-dd HH:mm:ss") + "] " + value + "\n";
    File.WriteAllText(log, Stamp(Begin(a)));
    var reader = new SteamLogReader(Path.Combine(dir, "ipc_SteamClient.log"), new() { SelfId = self });
    var first = reader.Poll("game", now.AddMinutes(-1).ToUniversalTime());
    File.Move(log, Path.Combine(dir, "console_log.previous.txt")); File.WriteAllText(log, Stamp(Begin(b)));
    var after = reader.Poll("game", now.AddMinutes(-1).ToUniversalTime());
    Check(after.Ready && after.Ids.Length == 2 && after.Key == first.Key, "rotation lost current game");
    var line = Stamp(End(a))+Stamp(End(b))+Stamp(Leave); File.AppendAllText(log, line[..15]); Check(reader.Poll("game", now.AddMinutes(-1).ToUniversalTime()).Ids.Length == 2, "partial line parsed");
    File.AppendAllText(log, line[15..]); Check(reader.Poll("game", now.AddMinutes(-1).ToUniversalTime()).Ids.Length == 0, "partial line completion not parsed"); return Task.CompletedTask;
});
await Test("Exactly-once review prompt, disconnect grace and read-error handling", () =>
{
    var store = new ArchiveStore(Path.Combine(Case("rounds"), "archive.json")); var monitor = new RoundMonitor(store); var now = DateTime.UtcNow;
    var s = new SessionSnapshot("round1", [a,b], true, ""); EncounterPlayer[] peers = [new(a,"A"),new(b,"B")];
    Check(monitor.Observe(s,true,peers,now).Count == 0, "prompted on connect");
    monitor.Observe(s,true,peers,now.AddSeconds(1)); Check(store.History(a,s.Key).Count == 0 && store.Snapshot.Encounters.Count == 1, "duplicate count");
    monitor.Observe(s with { Ids=[] },true,[],now.AddSeconds(2)); Check(monitor.Observe(s with { Ids=[] },true,[],now.AddSeconds(10)).Count == 0, "short disconnect ended game");
    monitor.Observe(s,true,peers,now.AddSeconds(11)); Check(monitor.Observe(new("",[],false,"read error"),true,[],now.AddSeconds(30)).Count == 0, "read error ended round");
    Check(monitor.Observe(new("",[],true,"left"),true,[],now.AddSeconds(31)).Count == 0, "empty key bypassed disconnect grace");
    Check(monitor.Observe(new("",[],true,"left"),true,[],now.AddSeconds(76)).Count == 1, "missing review after confirmed disconnect");
    Check(monitor.Observe(new("",[],true,"left"),true,[],now.AddSeconds(77)).Count == 0, "duplicate review");
    s = s with {Key="round2"}; monitor.Observe(s,true,peers,now.AddMinutes(2));
    Check(store.History(a,s.Key).Count == 1, "next game count wrong"); return Task.CompletedTask;
});
await Test("Reviews persist without Excel and round reset state survives restart", () =>
{
    var file = Path.Combine(Case("review"), "archive.json"); var store = new ArchiveStore(file); var now=DateTime.UtcNow;
    var e = store.Observe("session",[new(a,"A")],now); store.Finish(e.Key,now,"end");
    var review = new ReviewEvent(Guid.NewGuid().ToString("N"),e.Id,a,"A","配合很好","愿意救援","大剑","未标注",100,store.AuthorId,"我",now);
    store.SaveReviews(e.Id,[review]); store.StartNewRound("session"); var phase=store.SessionKey("session");
    var reload = new ArchiveStore(file); Check(reload.History(a).Local == review && reload.PendingCount == 0 && reload.SessionKey("session") == phase && phase != "session", "review or phase lost");
    Check(!Directory.GetFiles(Path.GetDirectoryName(file)!).Any(f=>f.EndsWith(".xlsx")), "unexpected workbook generated"); return Task.CompletedTask;
});
await Test("Legacy Excel content removed, current reviews and original files preserved", () =>
{
    var dir=Case("remove-excel"); var file=Path.Combine(dir,"archive.json"); var original=Path.Combine(dir,"original.xlsx"); File.WriteAllText(original,"original user workbook sentinel");
    var data=new ArchiveData(); var oldId=Guid.NewGuid().ToString("N"); var liveId=Guid.NewGuid().ToString("N"); var now=DateTime.UtcNow;
    data.Encounters.Add(new(){Id=oldId,Key="excel:old-path:335",ReviewState="imported",Players=[new(a,"old")]});
    data.Encounters.Add(new(){Id=liveId,Key="live",ReviewState="reviewed",Players=[new(b,"new")]});
    data.Reviews.Add(new(oldId,oldId,a,"old","旧表评价","旧表内容","","",null,data.InstallationId,"Excel 导入",now));
    data.Reviews.Add(new(liveId,liveId,b,"new","好","本机新评价","","",null,data.InstallationId,"我",now));
    JsonStore.Write(file,data); var store=new ArchiveStore(file);
    Check(store.RemoveLegacyExcelSources() == 1 && store.RemoveLegacyExcelSources() == 0,"migration not idempotent");
    var after=new ArchiveStore(file).Snapshot; Check(after.Encounters.Count == 1 && after.Reviews.Count == 1 && after.Reviews[0].Comment == "本机新评价","unrelated review removed");
    Check(File.ReadAllText(original)=="original user workbook sentinel","original workbook touched"); return Task.CompletedTask;
});
await Test("Read-only document cache admits exactly three titles and preserves local state", () =>
{
    var store=new ArchiveStore(Path.Combine(Case("cache"),"archive.json")); var e=store.Observe("live",[new(a,"A")],DateTime.UtcNow);
    string url="https://docs.qq.com/sheet/DTEST_NIGHTREIGN?tab=BB08J2";
    var accepted=new TencentSheetEntry("one",a,"A","评价：配合好","野排记录",url,2){Role=TencentWorksheets.Reviews};
    var ignored=accepted with {Key="two",SourceSheet="其他表"};
    Check(store.ReplaceDocumentEntries([accepted,ignored])==1 && store.History(a).DocumentNotes.Single()==accepted,"non-whitelisted data cached");
    Check(store.History(a).Count==1 && store.Find(e.Key)!=null,"remote source changed local rounds");
    store.ReplaceDocumentEntries([]); Check(store.History(a).DocumentNotes.Length==0 && store.History(a).Count==1,"cache refresh removed local rounds"); return Task.CompletedTask;
});
await Test("Interrupted rounds recover and failed save keeps pending state", () =>
{
    var file=Path.Combine(Case("recovery"),"archive.json"); var store=new ArchiveStore(file); var now=DateTime.UtcNow;
    var e=store.Observe("interrupted",[new(a,"A")],now); Check(store.RecoverInterrupted("",now)==1,"interrupted round not recovered");
    using(var locked=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.Read))
    {
        bool failed=false; try {store.SaveReviews(e.Id,[new(Guid.NewGuid().ToString("N"),e.Id,a,"A","好","","","",null,store.AuthorId,"我",now)]);} catch(IOException){failed=true;}
        Check(failed && store.PendingCount==1 && store.Snapshot.Reviews.Count==0,"failed review mutated state");
    }
    Check(new ArchiveStore(file).PendingCount==1,"pending not durable"); return Task.CompletedTask;
});
await Test("Persistent blacklist uses SteamID instead of nickname", () =>
{
    var path=Path.Combine(Case("blacklist"),"blacklist.json"); var list=new Blacklist(path); list.Add(a,"old name","朋友");
    var reload=new Blacklist(path); Check(reload.Contains(a)&&reload.Entries[a].Note=="朋友","blacklist lost"); reload.Add(a,"new name","备注");
    Check(reload.Entries.Count==1,"nickname caused duplicate"); reload.Remove(a); Check(!new Blacklist(path).Contains(a),"remove not persisted"); return Task.CompletedTask;
});

await Test("Skipped two-player rounds never increase shared-play counts or upload", () =>
{
    string file=Path.Combine(Case("skip-count"),"archive.json");var store=new ArchiveStore(file);var now=DateTime.UtcNow;
    var first=store.Observe("previous",[new(a,"A"),new(b,"B")],now);store.Finish("previous",now,"结束");
    store.SaveReviews(first.Id,[new(Guid.NewGuid().ToString("N"),first.Id,a,"A","配合好","","","",null,store.AuthorId,"我",now)]);
    var skipped=store.Observe("skipped",[new(a,"A"),new(b,"B")],now.AddMinutes(1));store.Finish("skipped",now.AddMinutes(2),"结束");
    store.Skip(skipped.Id);
    Check(store.History(a).Count==1&&store.History(b).Count==1,"Skipped game counted for one or both teammates");
    Check(store.TencentQueue("https://docs.qq.com/sheet/DTEST_NIGHTREIGN").Length==0&&store.Snapshot.Reviews.All(r=>r.MatchId!=skipped.Id),"Skipped round generated upload or review");
    var reload=new ArchiveStore(file);
    Check(reload.History(a).Count==1&&reload.History(b).Count==1&&reload.Snapshot.Encounters.Single(e=>e.Id==skipped.Id).ReviewState=="skipped","Skipped count not durable");
    var solo=reload.Observe("solo",[new(a,"A")],now.AddMinutes(3));reload.Skip(solo.Id);
    Check(reload.History(a).Count==1,"One-player skipped round counted");
    return Task.CompletedTask;
});
await Test("Steam SDK is discovered from installed game without external tool",()=>SteamSdkLocatorTests.Run(Path.Combine(output,"sdk-discovery")));
await Test("Observed mid-game lobby leave, reconnects and manual review recovery",()=>RoundLifecycleTests.Run(Path.Combine(output,"round-lifecycle")));
await Test("Failed matchmaking replaces stale roster across reconnect aliases and blacklist filtering",()=>RosterSwitchTests.Run(Path.Combine(output,"roster-switch")));
await Test("Built-in P2P metadata matches only current peers and expires stale samples",()=>LegacyPingTests.Run());
await Test("Steam public playtime, private/comment states and received award counts",()=>SteamProfileTests.Run(Path.Combine(output,"steam-profile")));
await Test("Tencent GET-only protocol, exact title whitelist and safe identity matching",()=>TencentReadOnlyTests.Run(Path.Combine(output,"tencent-readonly")));
await Test("Tencent startup refresh, append-only uploads, durable outbox and browser authorization",()=>TencentSyncTests.Run(Path.Combine(output,"tencent-sync")));
await Test("Custom Tencent read/write sheets, role mappings and isolated upload destinations",()=>TencentSyncTests.RunCustomWorksheets(Path.Combine(output,"custom-worksheets")));
await Test("GitHub updater validates downloads, protects paths and rolls back safely",()=>UpdateTests.Run(Path.Combine(output,"updates")));
results.Add($"TOTAL {results.Count-failures} passed, {failures} failed"); Console.WriteLine(results[^1]); File.WriteAllLines(Path.Combine(output,"test-results.txt"),results); Environment.ExitCode=failures==0?0:1;
