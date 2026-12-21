using NightReignRecorder.Core;

internal static class RoundLifecycleTests
{
    public static Task Run(string root)
    {
        root = Path.Combine(root, "run-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        string a = SteamIds.FromAccount(11001), b = SteamIds.FromAccount(11002), c = SteamIds.FromAccount(11003);
        var now = new DateTime(2026, 12, 21, 4, 22, 3, DateTimeKind.Utc);
        static void Check(bool value, string message) { if (!value) throw new Exception(message); }
        ArchiveStore Store(string name) => new(Path.Combine(root, name + ".json"));
        EncounterPlayer Player(string id) => new(id, id == a ? "A" : id == b ? "B" : "C");
        string Begin(string id, string context = "327684") => $"00001000 nightreign.exe:{context} > IClientUser::BeginAuthSession( 252, [U:1:{ulong.Parse(id) - SteamIds.Base}], 252 bytes [...], ) = 0, ";
        string End(string id, string context = "327684") => $"00002000 nightreign.exe:{context} > IClientUser::EndAuthSession( [U:1:{ulong.Parse(id) - SteamIds.Base}], )";
        const string leave = "00003000 nightreign.exe:327684 > IClientMatchmaking::LeaveLobby( [L:1:123], )";

        // Sanitized event order and delays from the user's 2026-12-20 expedition:
        // 22:22:03 A joins, 22:22:20 B joins, 22:25:48 A ends + LeaveLobby,
        // 23:03:27 both auth sessions end + LeaveLobby. B must survive the first leave.
        {
            var engine = new SessionEngine(); var store = Store("observed-leave-during-game"); var monitor = new RoundMonitor(store);
            List<Encounter> Poll(int seconds)
            {
                var ids = engine.Ids;
                return monitor.Observe(new(store.SessionKey(engine.Key), ids, true, ""), true, ids.Select(Player), now.AddSeconds(seconds));
            }
            engine.Feed(Begin(a), "game", 1); Poll(0); string first = engine.Key;
            engine.Feed(Begin(b), "game", 2); Poll(17);
            engine.Feed(End(a), "game", 3); engine.Feed(leave, "game", 4);
            Check(Poll(225).Count == 0 && engine.Ids.SequenceEqual([b]) && engine.Key == first, "mid-game LeaveLobby ended expedition");
            Check(Poll(2000).Count == 0 && monitor.ActiveKey == first && store.PendingCount == 0, "remaining authenticated teammate lost");
            engine.Feed(End(b), "game", 5); engine.Feed(End(a), "game", 6); engine.Feed(leave, "game", 7);
            Check(Poll(2484).Count == 0 && monitor.WaitingForDisconnect, "final leave bypassed grace");
            Check(Poll(2528).Count == 0, "ended before continuous grace elapsed");
            var ended = Poll(2529);
            Check(ended.Count == 1 && ended[0].Players.Select(p => p.SteamId).Order().SequenceEqual(new[] { a, b }.Order()), "lost one of the actual teammates at review");
            Check(Poll(2530).Count == 0 && store.Snapshot.Encounters.Count == 1, "duplicate end or game count");
        }
        {
            var engine = new SessionEngine(); var store = Store("auth-reconnect"); var monitor = new RoundMonitor(store);
            List<Encounter> Poll(int seconds)
            {
                var ids = engine.Ids;
                return monitor.Observe(new(store.SessionKey(engine.Key), ids, true, ""), true, ids.Select(Player), now.AddSeconds(seconds));
            }
            engine.Feed(Begin(a), "epoch", 1); engine.Feed(Begin(b), "epoch", 2); Poll(0);
            string original = engine.Key;
            engine.Feed(End(a), "epoch", 3); engine.Feed(End(b), "epoch", 4); engine.Feed(leave, "epoch", 5); Poll(1);
            engine.Feed(Begin(b), "epoch", 6); string rawReconnect = engine.Key;
            Check(rawReconnect != original && Poll(8).Count == 0, "auth reconnect ended round");
            engine.Feed(Begin(a), "epoch", 7); Poll(9);
            Check(store.Snapshot.Encounters.Count == 1 && monitor.ActiveKey == original && store.SessionKey(rawReconnect) == original, "reconnect created another encounter");
            var reloaded = new ArchiveStore(Path.Combine(root, "auth-reconnect.json"));
            Check(reloaded.SessionKey(rawReconnect) == original && reloaded.History(a, original).Count == 0, "reconnect identity not durable or history double counted");
            engine.Feed(End(a), "epoch", 8); engine.Feed(End(b), "epoch", 9); Poll(10);
            Check(Poll(55).Count == 1, "real end after reconnect not detected");
            engine.Feed(Begin(a), "epoch", 10); engine.Feed(Begin(b), "epoch", 11); Poll(100);
            Check(store.Snapshot.Encounters.Count == 2 && store.History(a, monitor.ActiveKey).Count == 1, "next real round with same teammates merged forever");
        }
        {
            var store = Store("read-errors"); var monitor = new RoundMonitor(store);
            var connected = new SessionSnapshot("first", [a, b], true, ""); var empty = new SessionSnapshot("", [], true, "");
            monitor.Observe(connected, true, [Player(a), Player(b)], now);
            monitor.Observe(empty, true, [], now.AddSeconds(1));
            monitor.Observe(empty with { Ready = false }, true, [], now.AddSeconds(40));
            Check(monitor.Observe(empty, true, [], now.AddSeconds(100)).Count == 0, "read failure counted as continuous disconnect");
            Check(monitor.Observe(empty, true, [], now.AddSeconds(144)).Count == 0 && monitor.Observe(empty, true, [], now.AddSeconds(145)).Count == 1, "valid observation grace was not restarted");
        }
        {
            var store = Store("manual-new-round"); var monitor = new RoundMonitor(store);
            monitor.Observe(new("raw", [a], true, ""), true, [Player(a)], now);
            store.StartNewRound("raw"); var explicitKey = store.SessionKey("raw");
            Check(monitor.Observe(new(explicitKey, [a], true, ""), true, [Player(a)], now.AddSeconds(1)).Count == 1 && store.Snapshot.Encounters.Count == 2, "explicit round marker incorrectly coalesced");
            Check(monitor.Observe(new("other", [b, c], true, ""), true, [Player(b), Player(c)], now.AddSeconds(2)).Count == 1, "different party was merged");
            Check(monitor.Observe(new("other", [c], true, ""), true, [], now.AddSeconds(90)).Count == 0, "blacklisted connected peer caused false end");
            Check(monitor.Observe(new("", [], false, ""), false, [], now.AddSeconds(91)).Count == 1, "game exit not finalized");
        }
        {
            var store = Store("manual-recover-skipped"); var monitor = new RoundMonitor(store);
            monitor.Observe(new("last", [a, b], true, ""), true, [Player(a), Player(b)], now);
            var ended = monitor.FinishNow(now.AddMinutes(30))!; store.Skip(ended.Id);
            Check(store.NextPending() == null && store.LatestEncounter()?.Id == ended.Id && store.LatestEncounter()?.Players.Count == 2, "manual review cannot recover skipped teammates");
            Check(store.History(a).Count == 0 && store.History(b).Count == 0 && store.Snapshot.TencentUploads.Count == 0, "manual recovery silently unskipped or uploaded players");
            monitor.Observe(new("last", [a, b], true, ""), true, [Player(a), Player(b)], now.AddMinutes(31));
            Check(store.Find("last")?.ReviewState == "skipped" && store.History(a).Count == 0, "same-session polling resurrected skipped round");
            var reload = new ArchiveStore(Path.Combine(root, "manual-recover-skipped.json")); var recent = reload.LatestEncounter()!;
            reload.SaveReviews(recent.Id, [new(Guid.NewGuid().ToString("N"), recent.Id, a, "A", "手动补评", "", "", "", null, reload.AuthorId, "我", now)]);
            Check(reload.History(a).Count == 1 && reload.Snapshot.Reviews.Count == 1, "explicit saved review did not restore exactly one encounter");
        }
        {
            var store = Store("game-restart"); var monitor = new RoundMonitor(store);
            monitor.Observe(new("first", [a], true, "") { GameIdentity = "game-one" }, true, [Player(a)], now);
            Check(monitor.Observe(new("second", [a], true, "") { GameIdentity = "game-two" }, true, [Player(a)], now.AddSeconds(1)).Count == 1
                && store.Snapshot.Encounters.Count == 2, "different game processes were coalesced");
        }
        {
            var engine = new SessionEngine(); engine.Feed(Begin(a), "epoch", 1);
            engine.Feed(Begin(b, "999"), "epoch", 2);
            engine.Feed(End(b), "epoch", 3);
            Check(engine.Ids.SequenceEqual([b]), "old IPC context ended current peer");
        }
        return Task.CompletedTask;
    }
}
