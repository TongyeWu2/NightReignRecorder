namespace NightReignRecorder.Core;

/// <summary>Explicit, document-scoped layout for existing sheets without a header row.</summary>
public sealed class TencentReviewLayout
{
    public string DocumentKey { get; set; } = "";
    public string SheetName { get; set; } = TencentWorksheets.DefaultWriteSheet;
    public int NameColumn { get; set; } = -1;
    public int RatingColumn { get; set; } = -1;
    public int LinkColumn { get; set; } = -1;
    public int SequenceColumn { get; set; } = -1;
}
