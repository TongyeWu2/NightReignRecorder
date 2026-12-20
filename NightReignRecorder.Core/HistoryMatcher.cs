using System.Text;

namespace NightReignRecorder.Core;

public static class HistoryMatcher
{
    public static string NameKey(string value) => value.Trim().Normalize(NormalizationForm.FormC);
    public static (TencentSheetEntry[] Entries, string[] NameMatchedSheets) Match(IEnumerable<TencentSheetEntry> source, string steamId, string name)
    {
        var result = new List<TencentSheetEntry>(); var fallback = new List<string>();
        string key = NameKey(name);
        foreach (var sheet in source.GroupBy(e => e.SourceSheet))
        {
            var direct = sheet.Where(e => e.SteamId == steamId).ToArray();
            if (direct.Length > 0) { result.AddRange(direct); continue; }
            if (key.Length == 0) continue;
            // A row explicitly linked to another account must never be reassigned by nickname.
            var named = sheet.Where(e => !SteamIds.Valid(e.SteamId) && string.Equals(NameKey(e.Name), key, StringComparison.OrdinalIgnoreCase)).ToArray();
            if (named.Length > 0) { result.AddRange(named); fallback.Add(sheet.Key); }
        }
        return (result.ToArray(), fallback.ToArray());
    }
}
