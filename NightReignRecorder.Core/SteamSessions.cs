using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace NightReignRecorder.Core;

public sealed record SessionSnapshot(string Key, string[] Ids, bool Ready, string Status)
{
    public string GameIdentity { get; init; } = "";
    public bool PartyUncertain { get; init; }
    public int CandidateCount { get; init; }
}

public sealed class SessionEngine
{
    static readonly Regex Event = new(@"^\d+\s+nightreign\.exe:(\d+)\s+>\s+IClient(?:User|Matchmaking)::(BeginAuthSession|EndAuthSession|LeaveLobby)\((.*)$", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    static readonly Regex Account = new(@"\[U:1:(\d+)\]", RegexOptions.Compiled);
    readonly HashSet<string> active = [];
    string context = "", key = "";
    public string SelfId { get; set; } = "";
    public string Key => key;
    public string[] Ids => active.Order().ToArray();
    public void Clear() { active.Clear(); context = ""; key = ""; }
    public void Feed(string line, string epoch, long offset)
    {
        var m = Event.Match(line);
        if (!m.Success) return;
        var method = m.Groups[2].Value;
        // Matchmaking lobbies can be left while authenticated game peers are still
        // connected (observed during a real expedition). Only auth end events remove
        // individual peers; leaving a lobby is not proof that the expedition ended.
        if (method == "LeaveLobby") { if (active.Count == 0) Clear(); return; }
        var account = Account.Match(m.Groups[3].Value);
        if (!account.Success || !uint.TryParse(account.Groups[1].Value, out var aid) || aid == 0) return;
        var id = SteamIds.FromAccount(aid);
        if (method == "EndAuthSession")
        {
            if (context != "" && context != m.Groups[1].Value) return;
            active.Remove(id);
            if (active.Count == 0) key = "";
            return;
        }
        if (!Regex.IsMatch(m.Groups[3].Value, @"\)\s*=\s*0\s*,?\s*$")) return;
        // The number following nightreign.exe is an IPC context, not a Windows PID.
        if (context != "" && context != m.Groups[1].Value) Clear();
        context = m.Groups[1].Value;
        if (id == SelfId) return;
        if (key == "") key = epoch + ":" + offset;
        active.Add(id);
    }
}

public sealed class SteamLogReader
{
    readonly string path;
    readonly SessionEngine engine;
    long position;
    long lineStart;
    long creation;
    byte[] pending = [];
    string epoch = "", firstLine = "";
    string gameIdentity = "";
    string selectedPath = "";
    public SteamLogReader(string path, SessionEngine engine) { this.path = path; this.engine = engine; }
    public SessionSnapshot Poll(string identity, DateTime? gameStartUtc)
    {
        if (identity != gameIdentity) { Reset(); gameIdentity = identity; }
        if (identity == "") { engine.Clear(); return new("", [], false, "游戏未运行；等待黑夜君临联机"); }
        if (!SteamIds.Valid(engine.SelfId)) return new("", [], false, "无法确定本人的 SteamID64，请在设置中填写");
        try
        {
            // This installation mirrors IPC events into console_log.txt with wall-clock timestamps.
            // Prefer that verified source so a stale game's unclosed auth session cannot be replayed.
            var console = Path.Combine(Path.GetDirectoryName(path)!, "console_log.txt");
            bool timestamped = File.Exists(console);
            var source = timestamped ? console : path;
            if (selectedPath != source) { Reset(); selectedPath = source; }
            var fi = new FileInfo(source);
            if (!fi.Exists) return new("", [], false, "尚无 Steam IPC 日志，请启动并附加 SteamP2PInfo");
            if (gameStartUtc.HasValue && fi.LastWriteTimeUtc < gameStartUtc.Value.AddSeconds(-3))
            { Reset(); return new("", [], false, "IPC 日志早于本次游戏；请附加 SteamP2PInfo 后重新联机"); }
            using var fs = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using (var sr = new StreamReader(fs, Encoding.UTF8, true, 1024, true))
            {
                var line = sr.ReadLine() ?? "";
                if (fi.CreationTimeUtc.Ticks != creation || fs.Length < position || firstLine.Length > 0 && firstLine != line)
                {
                    Reset(); creation = fi.CreationTimeUtc.Ticks; firstLine = line;
                    epoch = creation + "-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(line)))[..16];
                    if (timestamped && gameStartUtc.HasValue)
                    {
                        var previous = Path.Combine(Path.GetDirectoryName(source)!, Path.GetFileNameWithoutExtension(source) + ".previous" + Path.GetExtension(source));
                        if (File.Exists(previous) && File.GetLastWriteTimeUtc(previous) >= gameStartUtc.Value.AddSeconds(-1))
                        {
                            using var prior = new StreamReader(new FileStream(previous, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
                            while (prior.ReadLine() is { } oldLine) FeedTimestamped(oldLine, identity, gameStartUtc.Value);
                        }
                    }
                    // Raw IPC has only a relative clock. Without the mirror, consume only new events.
                    if (!timestamped) { position = fs.Length; lineStart = position; }
                }
                if (firstLine.Length == 0) firstLine = line;
            }
            fs.Position = position;
            var buffer = new byte[64 * 1024];
            int count, total = 0;
            while (total < 16 * 1024 * 1024 && (count = fs.Read(buffer, 0, buffer.Length)) > 0)
            {
                var bytes = new byte[pending.Length + count];
                pending.CopyTo(bytes, 0); Buffer.BlockCopy(buffer, 0, bytes, pending.Length, count);
                int start = 0;
                for (int i = 0; i < bytes.Length; i++)
                    if (bytes[i] == 10)
                    {
                        var line = Encoding.UTF8.GetString(bytes, start, i - start).TrimEnd('\r');
                        if (timestamped)
                        {
                            if (gameStartUtc.HasValue) FeedTimestamped(line, identity, gameStartUtc.Value);
                        }
                        else engine.Feed(line, epoch, lineStart);
                        lineStart += i - start + 1; start = i + 1;
                    }
                pending = bytes[start..]; position += count; total += count;
                if (pending.Length > 2_000_000) throw new InvalidDataException("IPC 日志单行异常过长。");
            }
            if (position < fs.Length) return new(engine.Key, [], false, "正在回放 IPC 日志，请稍候");
            var ids = engine.Ids;
            if (ids.Length > 2) return new(engine.Key, [], false, "连接切换中：认证连接超过两人，等待旧连接退出后确认队伍") { PartyUncertain = true, CandidateCount = ids.Length };
            if (timestamped && !gameStartUtc.HasValue) return new("", [], false, "无法读取游戏启动时间，无法安全回放旧日志；请以相同权限启动记录工具");
            return new(engine.Key, ids, true, ids.Length == 0 ? (timestamped ? "游戏运行中；暂无联机队友" : "原始 IPC 无时间戳，仅识别启动记录工具后的新连接；请重新联机") : $"已连接 {ids.Length} 位队友（Steam IPC）");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { return new(engine.Key, [], false, "无法读取队友信息：" + ex.Message); }
    }
    void FeedTimestamped(string line, string identity, DateTime gameStartUtc)
    {
        if (!line.Contains("nightreign.exe:", StringComparison.OrdinalIgnoreCase)) return;
        if (line.Length > 22 && line[0] == '[' && line[20] == ']' && DateTime.TryParseExact(line.Substring(1, 19), "yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var at)
            && at.ToUniversalTime() >= gameStartUtc.AddSeconds(-1))
        {
            var payload = line[22..].TrimEnd();
            // Canonical event identity survives Steam moving the file to *.previous.txt.
            var token = identity + ":" + at.ToUniversalTime().Ticks + ":" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(payload)))[..16];
            engine.Feed(payload, token, 0);
        }
    }
    void Reset() { position = 0; lineStart = 0; creation = 0; pending = []; firstLine = ""; engine.Clear(); }
}
