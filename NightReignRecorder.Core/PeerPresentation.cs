using System.Text.RegularExpressions;

namespace NightReignRecorder.Core;

public static class PeerPresentation
{
    public static string Evaluation(PeerHistory history)
    {
        if (history.Local is { } local)
        {
            var parts = new[] { local.Build, local.Rating == "未评价" ? "" : local.Rating, local.Comment }
                .Where(s => !string.IsNullOrWhiteSpace(s) && s != "未标注").Select(Clean).Distinct().ToArray();
            if (parts.Length > 0) return ReviewText.Clean(string.Join(" · ", parts));
        }
        var remote = history.DocumentNotes.Where(e => TencentWorksheets.RoleOf(e) == TencentWorksheets.Reviews && !string.IsNullOrWhiteSpace(e.ReviewText)).OrderByDescending(e => e.Row).FirstOrDefault();
        return remote?.ReviewText is { Length: > 0 } text ? ReviewText.Clean(Clean(text)) : "暂无评价";
    }
    public static string EncounterText(PeerHistory history)
    {
        if (history.DocumentGameCount == 0) return $"同场 {history.Count} 次";
        string byName = history.DocumentNotes.Any(e => TencentWorksheets.RoleOf(e) == TencentWorksheets.Reviews && history.NameMatchedSheets.Contains(e.SourceSheet)) ? "（昵称）" : "";
        return $"野排 {history.DocumentGameCount} 局{byName} · 本机 {history.Count} 次";
    }
    public static string[] Compositions(PeerHistory history) => history.DocumentNotes.Where(e => TencentWorksheets.RoleOf(e) == TencentWorksheets.Compositions)
        .SelectMany(e => e.Compositions).Where(s => !string.IsNullOrWhiteSpace(s)).Select(Tag).Distinct(StringComparer.Ordinal).Take(12).ToArray();
    public static bool CommunityMention(PeerHistory history) => history.DocumentNotes.Any(e => TencentWorksheets.RoleOf(e) == TencentWorksheets.Community);
    public static string[] SplitCompositions(string value) => Regex.Split(value, @"[,，;；、|\r\n]+").Select(s => s.Trim())
        .Where(s => s.Length != 0).Select(Tag).Distinct(StringComparer.Ordinal).Take(12).ToArray();
    static string Tag(string value)
    {
        string text = Clean(value);
        return text.Length <= 80 ? text : text[..(char.IsHighSurrogate(text[79]) ? 79 : 80)];
    }
    static string Clean(string value) => value.Replace('\r', ' ').Replace('\n', ' ').Trim();
}
