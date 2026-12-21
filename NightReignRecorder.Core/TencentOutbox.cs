namespace NightReignRecorder.Core;

public sealed class TencentPendingReview
{
    public string TargetKey { get; set; } = "";
    public string TargetSheetName { get; set; } = TencentWorksheets.DefaultWriteSheet;
    public ReviewEvent Review { get; set; } = null!;
    public string State { get; set; } = "pending";
    public string LastError { get; set; } = "";
    public int RemoteRow { get; set; }
    public DateTime? UploadedUtc { get; set; }
    public TencentUploadPlan? Plan { get; set; }
}

public sealed partial class ArchiveStore
{
    public void QueueTencentReviews(string documentUrl, string sheetName = TencentWorksheets.DefaultWriteSheet)
    {
        string target = TencentMcpClient.DocumentKey(documentUrl);
        lock (gate)
        {
            TencentWorksheets.ValidateName(sheetName);
            var ids = state.TencentUploads.Where(u => u.TargetKey == target && u.TargetSheetName == sheetName).Select(u => u.Review.Id).ToHashSet();
            if (state.Reviews.All(r => ids.Contains(r.Id))) return;
            Change(s =>
            {
                foreach (var review in s.Reviews.Where(r => !ids.Contains(r.Id)))
                    s.TencentUploads.Add(new() { TargetKey = target, TargetSheetName = sheetName, Review = review });
            });
        }
    }
    public TencentPendingReview[] TencentQueue(string documentUrl, string sheetName = TencentWorksheets.DefaultWriteSheet)
    {
        string target = TencentMcpClient.DocumentKey(documentUrl);
        lock (gate) return Clone(state.TencentUploads.Where(u => u.TargetKey == target && u.TargetSheetName == sheetName && u.State is "pending" or "uncertain").ToArray());
    }
    public void BeginTencentUpload(string target, string reviewId, TencentUploadPlan? plan = null, string sheetName = TencentWorksheets.DefaultWriteSheet)
    {
        lock (gate)
        {
            var current = state.TencentUploads.Single(u => u.TargetKey == target && u.TargetSheetName == sheetName && u.Review.Id == reviewId);
            if (current.State == "uncertain" && (plan == null || current.Plan == plan)) return;
            Change(s => { var u = s.TencentUploads.Single(u => u.TargetKey == target && u.TargetSheetName == sheetName && u.Review.Id == reviewId); u.State = "uncertain"; if (plan != null) u.Plan = plan; u.LastError = "上传已发出，等待核实"; });
        }
    }
    public int? TencentRoundSequence(string target, string matchId, string sheetName = TencentWorksheets.DefaultWriteSheet)
    {
        lock (gate) return state.TencentUploads.Where(u => u.TargetKey == target && u.TargetSheetName == sheetName && u.Review.MatchId == matchId && u.State != "manual" && u.Plan?.Sequence != null)
            .Select(u => u.Plan!.Sequence).FirstOrDefault();
    }
    public void CompleteTencentUpload(string target, string reviewId, int row, string sheetName = TencentWorksheets.DefaultWriteSheet)
        => Change(s => { var u = s.TencentUploads.Single(u => u.TargetKey == target && u.TargetSheetName == sheetName && u.Review.Id == reviewId); u.State = "synced"; u.LastError = ""; u.RemoteRow = row; u.UploadedUtc = DateTime.UtcNow; });
    public void TencentUploadError(string target, string reviewId, string message, string sheetName = TencentWorksheets.DefaultWriteSheet)
        => Change(s => s.TencentUploads.Single(u => u.TargetKey == target && u.TargetSheetName == sheetName && u.Review.Id == reviewId).LastError = message);
    public int MarkTencentManuallyRecorded(string targetKey, IEnumerable<string> reviewIds, string sheetName = TencentWorksheets.DefaultWriteSheet)
    {
        var selected = reviewIds.ToHashSet(StringComparer.Ordinal); int count = 0;
        Change(s =>
        {
            foreach (var item in s.TencentUploads.Where(u => u.TargetKey == targetKey && u.TargetSheetName == sheetName && selected.Contains(u.Review.Id)))
            {
                if (item.State == "manual") continue;
                item.State = "manual"; item.LastError = "已手工记录，用户撤销在线新行，不自动补传"; count++;
            }
        });
        return count;
    }
    public int ConfirmTencentRetry(string documentUrl, string sheetName = TencentWorksheets.DefaultWriteSheet)
    {
        string target = TencentMcpClient.DocumentKey(documentUrl); int count = 0;
        Change(s => { foreach (var u in s.TencentUploads.Where(u => u.TargetKey == target && u.TargetSheetName == sheetName && u.State == "uncertain")) { u.State = "pending"; u.LastError = "用户核实后允许重试"; count++; } });
        return count;
    }
}
