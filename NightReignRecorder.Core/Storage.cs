using System.Text.Json;

namespace NightReignRecorder.Core;

public static class JsonStore
{
    public static readonly JsonSerializerOptions Options = new() { WriteIndented = true, PropertyNameCaseInsensitive = true };
    public static T Read<T>(string path, Func<T> defaults) => File.Exists(path)
        ? JsonSerializer.Deserialize<T>(File.ReadAllText(path), Options) ?? throw new InvalidDataException($"JSON 内容为空：{path}")
        : defaults();

    public static void Write<T>(string path, T value)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var fs = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(fs, value, Options);
                fs.Flush(true);
            }
            if (File.Exists(path)) File.Replace(temp, path, path + ".bak", true);
            else File.Move(temp, path);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
}

public sealed class AppConfig
{
    public string ToolPath { get; set; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "NightReign", "SteamP2PInfo", "SteamP2PInfo.exe");
    public string SteamPath { get; set; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Steam");
    public string SelfId { get; set; } = "";
    public int Hotkey { get; set; } = 0xDC;
    public uint Modifiers { get; set; }
    public bool OverlayEnabled { get; set; } = true;
    public double OverlayBackgroundOpacity { get; set; } = .50;
    public bool OverlayClickThrough { get; set; } = true;
    public bool AskForReviews { get; set; } = true;
    public bool EnableSteamIpcOnStart { get; set; } = true;
    public int OverlayX { get; set; } = -1;
    public int OverlayY { get; set; } = -1;
    public TencentSettings Tencent { get; set; } = new();
}

public sealed record BlacklistEntry(string SteamId, string Name, string Note, DateTime AddedUtc);
public sealed class Blacklist
{
    readonly string path;
    public Dictionary<string, BlacklistEntry> Entries { get; }
    public Blacklist(string path)
    {
        this.path = path;
        Entries = JsonStore.Read(path, () => new Dictionary<string, BlacklistEntry>());
        if (Entries.Any(x => !SteamIds.Valid(x.Key) || x.Key != x.Value.SteamId))
            throw new InvalidDataException("blacklist.json 含有无效 SteamID64，请检查文件（未覆盖）。");
        if (!File.Exists(path)) JsonStore.Write(path, Entries);
    }
    public bool Contains(string id) => Entries.ContainsKey(id);
    public void Add(string id, string name, string note)
    {
        if (!SteamIds.Valid(id)) throw new ArgumentException("无效的 SteamID64。");
        var next = new Dictionary<string, BlacklistEntry>(Entries)
        { [id] = new(id, name, note, Entries.TryGetValue(id, out var old) ? old.AddedUtc : DateTime.UtcNow) };
        JsonStore.Write(path, next);
        Entries[id] = next[id];
    }
    public void Remove(string id)
    {
        var next = new Dictionary<string, BlacklistEntry>(Entries); next.Remove(id);
        JsonStore.Write(path, next); Entries.Remove(id);
    }
}
