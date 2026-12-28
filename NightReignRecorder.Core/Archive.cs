using System.Security.Cryptography;
using System.Text;

namespace NightReignRecorder.Core;

public sealed record PeerTelemetry(string SteamId, double? PingMs = null, double? Hours = null, double? Quality = null, string Source = "", DateTime? ReadUtc = null, bool? IsFriend = null);
public sealed record EncounterPlayer(string SteamId, string Name, double? PingMs = null, double? Hours = null, string Build = "", string CeNote = "");
public sealed record ReviewEvent(string Id, string MatchId, string SteamId, string Name, string Rating, string Comment,
    string Build, string CeNote, double? Hours, string AuthorId, string AuthorName, DateTime UpdatedUtc);
public sealed class Encounter
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Key { get; set; } = "";
    public DateTime StartedUtc { get; set; }
    public DateTime? EndedUtc { get; set; }
    public string EndReason { get; set; } = "";
    public string ReviewState { get; set; } = "active";
    public List<EncounterPlayer> Players { get; set; } = [];
    public List<string> PartyIds { get; set; } = [];
}
public sealed class ArchiveData
{
    public int Version { get; set; } = 3;
    public string InstallationId { get; set; } = Guid.NewGuid().ToString("N");
    public List<Encounter> Encounters { get; set; } = [];
    public List<ReviewEvent> Reviews { get; set; } = [];
    public List<ReviewEvent> SharedReviews { get; set; } = [];
    public List<TencentSheetEntry> DocumentEntries { get; set; } = [];
    public List<TencentPendingReview> TencentUploads { get; set; } = [];
    public Dictionary<string, string> RoundResets { get; set; } = [];
    public Dictionary<string, string> SessionAliases { get; set; } = [];
}
public sealed record PeerHistory(int Count, ReviewEvent? Local, ReviewEvent? Shared)
{
    public TencentSheetEntry[] DocumentNotes { get; init; } = [];
    public string[] NameMatchedSheets { get; init; } = [];
    public int DocumentGameCount { get; init; }
}

public sealed partial class ArchiveStore
{
    readonly string path;
    readonly object gate = new();
    ArchiveData state;
    public ArchiveStore(string path)
    {
        this.path = path; state = JsonStore.Read(path, () => new ArchiveData());
        if (state.Version is not (2 or 3) || !Guid.TryParse(state.InstallationId, out _)) throw new InvalidDataException("不支持的历史档案版本，原文件未覆盖。");
        if (state.Version == 2)
        {
            // Older programs reject v3 instead of ignoring worksheet destinations and
            // accidentally sending custom-table queues to their hard-coded default.
            File.Copy(path, path + ".v2-before-v3-" + Guid.NewGuid().ToString("N") + ".bak", false);
            state.Version = 3;
            JsonStore.Write(path, state);
        }
    }
    static T Clone<T>(T value) => System.Text.Json.JsonSerializer.Deserialize<T>(System.Text.Json.JsonSerializer.Serialize(value, JsonStore.Options), JsonStore.Options)!;
    public ArchiveData Snapshot { get { lock (gate) return Clone(state); } }
    public string AuthorId { get { lock (gate) return state.InstallationId; } }
    void Change(Action<ArchiveData> mutate)
    {
        lock (gate)
        {
            var next = Clone(state); mutate(next); JsonStore.Write(path, next); state = next;
        }
    }
    public Encounter? Find(string key)
    { lock (gate) return state.Encounters.FirstOrDefault(e => e.Key == key) is { } e ? Clone(e) : null; }
    public Encounter? NextPending()
    { lock (gate) return state.Encounters.FirstOrDefault(e => e.ReviewState == "pending") is { } e ? Clone(e) : null; }
    public Encounter? LatestEncounter()
    { lock (gate) return state.Encounters.OrderByDescending(e => e.StartedUtc).FirstOrDefault() is { } e ? Clone(e) : null; }
    public int PendingCount { get { lock (gate) return state.Encounters.Count(e => e.ReviewState == "pending"); } }
    public PeerHistory History(string id, string? excludeMatchKey = null, string name = "")
    {
        lock (gate)
        {
            var matched = HistoryMatcher.Match(state.DocumentEntries, id, name);
            int documentGames = matched.Entries.Where(e => TencentWorksheets.RoleOf(e) == TencentWorksheets.Reviews).Select(e => e.RoundKey.Length > 0 ? e.RoundKey : e.Key).Distinct(StringComparer.Ordinal).Count();
            return new PeerHistory(state.Encounters.Count(e => e.ReviewState != "skipped" && e.Key != excludeMatchKey && e.Players.Any(p => p.SteamId == id)),
                state.Reviews.Where(r => r.SteamId == id).OrderByDescending(r => r.UpdatedUtc).FirstOrDefault(),
                state.SharedReviews.Where(r => r.SteamId == id && r.AuthorId != state.InstallationId).OrderByDescending(r => r.UpdatedUtc).FirstOrDefault())
            { DocumentNotes = matched.Entries, NameMatchedSheets = matched.NameMatchedSheets, DocumentGameCount = documentGames };
        }
    }
    public Encounter Observe(string key, IEnumerable<EncounterPlayer> players, DateTime now, IEnumerable<string>? currentPeerIds = null)
    {
        var input = players.Where(p => SteamIds.Valid(p.SteamId)).DistinctBy(p => p.SteamId).ToArray();
        var connected = (currentPeerIds ?? input.Select(p => p.SteamId)).Where(SteamIds.Valid).Distinct().ToArray();
        var existing = Find(key);
        if (key == "" || connected.Length == 0 || input.Length == 0 && existing == null) throw new ArgumentException("没有可归档的队友。");
        if (connected.Length > 2 || input.Length > 2 || input.Any(p => !connected.Contains(p.SteamId))) throw new ArgumentException("当前队伍名单尚未确认，未写入档案。");
        var known = existing?.PartyIds.Count > 0 ? existing.PartyIds : existing?.Players.Select(p => p.SteamId).ToList() ?? [];
        bool replacement = known.Count > 2 || existing?.Players.Count > 2 || connected.Any(id => !known.Contains(id));
        bool newlyFiltered = existing?.Players.Any(p => connected.Contains(p.SteamId) && !input.Any(n => n.SteamId == p.SteamId)) == true;
        if (existing != null && (existing.ReviewState != "active" || !replacement && !newlyFiltered && existing.PartyIds.Count > 0 && input.All(p => existing.Players.Any(old => old == p)))) return existing;
        Change(s =>
        {
            var encounter = s.Encounters.FirstOrDefault(e => e.Key == key);
            if (encounter == null) { encounter = new() { Key = key, StartedUtc = now }; s.Encounters.Add(encounter); }
            if (replacement)
            {
                // A failed match can keep the same auth session (or its reconnect alias).
                // A newly observed player defines the new current roster, not a union
                // of everybody who briefly appeared while matching.
                encounter.Players = input.ToList(); encounter.PartyIds = connected.ToList(); return;
            }
            if (encounter.PartyIds.Count == 0) encounter.PartyIds = known.ToList();
            encounter.Players.RemoveAll(p => connected.Contains(p.SteamId) && !input.Any(n => n.SteamId == p.SteamId));
            foreach (var p in input)
            {
                var index = encounter.Players.FindIndex(old => old.SteamId == p.SteamId);
                if (index < 0) encounter.Players.Add(p); else encounter.Players[index] = p;
            }
        });
        return Find(key)!;
    }
    public Encounter? Finish(string key, DateTime now, string reason)
    {
        var old = Find(key); if (old == null || old.ReviewState != "active") return null;
        Change(s => { var e = s.Encounters.Single(e => e.Key == key); e.EndedUtc = now; e.EndReason = reason; e.ReviewState = e.Players.Count > 0 ? "pending" : "skipped"; });
        return old.Players.Count > 0 ? Find(key) : null;
    }
    public void ExcludeActivePlayers(string? key, IEnumerable<string> excludedIds)
    {
        if (key == null) return;
        var excluded=excludedIds.ToHashSet(StringComparer.Ordinal);var current=Find(key);
        if(current?.ReviewState!="active" || !current.Players.Any(p=>excluded.Contains(p.SteamId)))return;
        Change(s=>s.Encounters.Single(e=>e.Key==key).Players.RemoveAll(p=>excluded.Contains(p.SteamId)));
    }
    public int RecoverInterrupted(string currentKey, DateTime now)
    {
        lock (gate) if (!state.Encounters.Any(e => e.ReviewState == "active" && e.Key != currentKey)) return 0;
        int count = 0;
        Change(s => { foreach (var e in s.Encounters.Where(e => e.ReviewState == "active" && e.Key != currentKey)) { e.ReviewState = e.Players.Count > 0 ? "pending" : "skipped"; e.EndedUtc = now; e.EndReason = "上次程序退出前的对局，请确认后评价"; if(e.Players.Count>0)count++; } });
        return count;
    }
    public void Skip(string id) => Change(s => s.Encounters.Single(e => e.Id == id).ReviewState = "skipped");
    public void SaveReviews(string matchId, IEnumerable<ReviewEvent> reviews, string? tencentDocumentUrl = null, string writeSheetName = TencentWorksheets.DefaultWriteSheet)
    {
        var input = reviews.ToArray();
        string? target = tencentDocumentUrl == null ? null : TencentMcpClient.DocumentKey(tencentDocumentUrl);
        if (target != null) TencentWorksheets.ValidateName(writeSheetName);
        if (input.Length == 0 || input.Any(r => !SteamIds.Valid(r.SteamId) || r.MatchId != matchId || r.AuthorId != AuthorId || r.Comment.Length > 2000 || r.Build.Length > 100 || r.CeNote.Length > 100)) throw new InvalidDataException("评价数据无效。");
        Change(s =>
        {
            var encounter = s.Encounters.Single(e => e.Id == matchId);
            if (input.Any(r => !encounter.Players.Any(p => p.SteamId == r.SteamId))) throw new InvalidDataException("评价玩家与本局不匹配。");
            foreach (var review in input)
            {
                var index = s.Reviews.FindIndex(r => r.Id == review.Id);
                if (index < 0) s.Reviews.Add(review); else s.Reviews[index] = review;
            }
            encounter.ReviewState = "reviewed";
            if (target != null)
                foreach (var review in input)
                    if (!s.TencentUploads.Any(u => u.TargetKey == target && u.TargetSheetName == writeSheetName && u.Review.Id == review.Id))
                        s.TencentUploads.Add(new() { TargetKey = target, TargetSheetName = writeSheetName, Review = review });
        });
    }
    public int MergeShared(IEnumerable<ReviewEvent> reviews)
    {
        var valid = reviews.Where(r => SteamIds.Valid(r.SteamId) && Guid.TryParse(r.Id, out _) && r.AuthorId != AuthorId
            && r.Comment.Length <= 2000 && r.Name.Length <= 200 && r.Build.Length <= 100 && r.CeNote.Length <= 100
            && r.UpdatedUtc <= DateTime.UtcNow.AddDays(1)).DistinctBy(r => r.Id).ToArray();
        int changed = 0;
        Change(s =>
        {
            foreach (var item in valid)
            {
                var index = s.SharedReviews.FindIndex(r => r.Id == item.Id);
                if (index < 0) { s.SharedReviews.Add(item); changed++; }
                else if (s.SharedReviews[index].AuthorId == item.AuthorId && item.UpdatedUtc > s.SharedReviews[index].UpdatedUtc) { s.SharedReviews[index] = item; changed++; }
            }
        });
        return changed;
    }
    public int ReplaceDocumentEntries(IEnumerable<TencentSheetEntry> entries, IEnumerable<TencentReadSheet>? selections = null)
    {
        var allowed = (selections ?? TencentWorksheets.Defaults()).ToDictionary(s => s.Name, StringComparer.Ordinal);
        var next = entries.Where(e => (SteamIds.Valid(e.SteamId) || e.SteamId == "" && !string.IsNullOrWhiteSpace(e.Name)) && allowed.ContainsKey(e.SourceSheet)
            && e.Content.Length <= 2000 && e.Name.Length <= 200 && e.Row > 0).DistinctBy(e => e.Key)
            .Select(e => e with { Role = allowed[e.SourceSheet].Role }).ToList();
        Change(s => s.DocumentEntries = next); return next.Count;
    }
    public void ReconcileDocumentCache(TencentSettings settings)
    {
        TencentWorksheets.Validate(settings);
        string document = TencentMcpClient.DocumentKey(settings.DocumentUrl);
        bool SameDocument(TencentSheetEntry entry)
        {
            try { return TencentMcpClient.DocumentKey(entry.SourceUrl) == document; }
            catch (ArgumentException) { return false; }
        }
        ReplaceDocumentEntries(Snapshot.DocumentEntries.Where(SameDocument), settings.ReadSheets);
    }
    public int RemoveLegacyExcelSources()
    {
        lock (gate)
            if (!state.Encounters.Any(e => e.Key.StartsWith("excel:", StringComparison.OrdinalIgnoreCase))) return 0;
        int removed = 0;
        Change(s =>
        {
            var old = s.Encounters.Where(e => e.Key.StartsWith("excel:", StringComparison.OrdinalIgnoreCase)).Select(e => e.Id).ToHashSet();
            removed = s.Encounters.RemoveAll(e => old.Contains(e.Id));
            s.Reviews.RemoveAll(r => old.Contains(r.MatchId));
        });
        return removed;
    }
    public string SessionKey(string raw)
    {
        if (raw == "") return "";
        lock (gate)
        {
            var key = raw + (state.RoundResets.TryGetValue(raw, out var suffix) ? "|" + suffix : "");
            for (int i = 0; i < 16 && state.SessionAliases.TryGetValue(key, out var target); i++) key = target;
            return key;
        }
    }
    public void AliasSession(string key, string canonical)
    {
        if (key == "" || canonical == "" || key == canonical) return;
        if (Find(canonical)?.ReviewState != "active") throw new InvalidOperationException("只能关联当前进行中的对局。");
        Change(s => s.SessionAliases[key] = canonical);
    }
    public void StartNewRound(string raw)
    {
        if (raw == "") throw new ArgumentException("当前没有联机会话。");
        Change(s => s.RoundResets[raw] = Guid.NewGuid().ToString("N"));
    }
    public void ExportCsv(string file)
    {
        var s = Snapshot;
        static string Cell(string text)
        {
            if (text.Length > 0 && "=+-@\t\r".Contains(text[0])) text = "'" + text;
            return "\"" + text.Replace("\"", "\"\"") + "\"";
        }
        using var w = new StreamWriter(file, false, new UTF8Encoding(true));
        w.WriteLine("SteamID64,Steam昵称,评价,备注,流派,CE手动标注,时长,作者,时间,评价ID");
        foreach (var r in s.Reviews.Concat(s.SharedReviews)) w.WriteLine(string.Join(",", new[] { r.SteamId, r.Name, r.Rating, r.Comment, r.Build, r.CeNote, r.Hours?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "", r.AuthorName, r.UpdatedUtc.ToString("O"), r.Id }.Select(Cell)));
    }
}

/// <summary>Observes only sessions seen while this program is running; it does not replay old rounds as new prompts.</summary>
public sealed class RoundMonitor
{
    readonly ArchiveStore archive;
    string? active;
    DateTime? missingSince;
    DateTime? lastSeen;
    string gameIdentity = "";
    public TimeSpan DisconnectGrace { get; set; } = TimeSpan.FromSeconds(45);
    public string? ActiveKey => active;
    public bool WaitingForDisconnect => active != null && missingSince != null;
    public RoundMonitor(ArchiveStore archive) { this.archive = archive; }
    public List<Encounter> Observe(SessionSnapshot snapshot, bool gameRunning, IEnumerable<EncounterPlayer> players, DateTime now)
    {
        var finished = new List<Encounter>();
        void Finish(string reason)
        {
            if (active != null && archive.Finish(active, now, reason) is { } e) finished.Add(e);
            active = null; missingSince = null; lastSeen = null;
        }
        if (!gameRunning) { Finish("游戏已退出"); gameIdentity = ""; return finished; }
        if (snapshot.GameIdentity != "")
        {
            if (gameIdentity != "" && gameIdentity != snapshot.GameIdentity) Finish("游戏进程已重新启动");
            gameIdentity = snapshot.GameIdentity;
        }
        if (!snapshot.Ready || snapshot.Ids.Length > 2) { missingSince = null; return finished; } // Unknown time must not count as confirmed absence.
        var eligible = players.ToArray();
        bool connected = snapshot.Key != "" && snapshot.Ids.Length > 0;
        if (active != null && connected && snapshot.Key != active)
        {
            // The IPC key can change during a short auth reconnect or log rollover.
            // Coalesce the same party while the previous round is still open. An
            // explicit manual round marker always starts another round.
            var previous = archive.Find(active)!;
            var previousParty = previous.PartyIds.Count > 0 ? previous.PartyIds : previous.Players.Select(p=>p.SteamId).ToList();
            bool sameParty = !snapshot.Key.Contains('|') && lastSeen.HasValue && now - lastSeen.Value <= DisconnectGrace
                && snapshot.Ids.Any(previousParty.Contains)
                && previousParty.Concat(snapshot.Ids).Distinct().Count() <= 2;
            if (sameParty)
            {
                archive.AliasSession(snapshot.Key, active);
                snapshot = snapshot with { Key = active };
            }
            else Finish("检测到新的联机队伍");
        }
        if (connected)
        {
            if (eligible.Length > 0 || active != null)
            {
                var encounter = archive.Observe(snapshot.Key, eligible, now, snapshot.Ids);
                active = encounter.ReviewState == "active" ? snapshot.Key : null;
            }
            if (active != null)
            {
                lastSeen = now;
            }
            missingSince = null;
        }
        else if (active != null)
        {
            missingSince ??= now;
            if (now - missingSince >= DisconnectGrace) Finish($"全部队友连接已结束，已等待 {DisconnectGrace.TotalSeconds:0} 秒确认（可手动补评）");
        }
        return finished;
    }
    public Encounter? FinishNow(DateTime now)
    {
        var result = active == null ? null : archive.Finish(active, now, "手动结束本局"); active = null; missingSince = null; lastSeen = null; return result;
    }
}
