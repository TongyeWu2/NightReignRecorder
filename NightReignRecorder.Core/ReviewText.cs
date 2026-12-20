using System.Globalization;
using System.Text.RegularExpressions;

namespace NightReignRecorder.Core;

public static class ReviewText
{
    static readonly Regex Markers = new(@"\s*\[NR(?:评价|对局):[A-Za-z0-9_-]{1,100}\]", RegexOptions.CultureInvariant);
    static readonly Regex Timestamp = new(@"[；;]?\s*时间[：:]\s*\d{4}-\d{2}-\d{2}\s+\d{2}:\d{2}:\d{2}\s*(?:UTC)?", RegexOptions.CultureInvariant);
    public static string Clean(string value) => Timestamp.Replace(Markers.Replace(value, ""), "").Trim();
    public static string Format(ReviewEvent review) => Clean(review.Rating + (review.Comment.Length > 0 ? "；" + review.Comment : "")
        + (review.Build.Length > 0 ? "；流派：" + review.Build : "")
        + (review.CeNote.Length > 0 ? "；CE手动：" + review.CeNote : "")
        + (review.Hours.HasValue ? "；时长：" + review.Hours.Value.ToString("0.0", CultureInfo.InvariantCulture) + " h" : ""));
}

public sealed record TencentUploadPlan(string SheetId, int Row, int NameColumn, int RatingColumn, int LinkColumn, int SequenceColumn, int? Sequence);
public sealed record TencentTextChange(string SheetId, int Row, int Column, string Before, string After);
public sealed record TencentTextCleanupResult(int Changed, int Skipped);
