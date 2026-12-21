namespace NightReignRecorder.Core;

public sealed class TencentSettings
{
    public string FileId { get; set; } = "";
    public string SheetId { get; set; } = ""; // Legacy field; read selection uses exact sheet titles.
    public string DocumentUrl { get; set; } = "";
    public string AuthorName { get; set; } = Environment.UserName;
    public bool AutoSync { get; set; } = false; // Legacy field; periodic refresh is no longer scheduled.
    public int SyncPolicyVersion { get; set; }
    public bool RefreshOnStart { get; set; } = true;
    public bool UploadReviews { get; set; } = true;
    public int RefreshSeconds { get; set; } = 60;
    public TencentReviewLayout? ReviewLayout { get; set; }
    public List<TencentReadSheet> ReadSheets { get; set; } = TencentWorksheets.Defaults();
    public string WriteSheetName { get; set; } = TencentWorksheets.DefaultWriteSheet;
    public bool ReadOnly { get; set; } = true;
    public bool ApplyEventDrivenPolicy()
    {
        bool changed=AutoSync || SyncPolicyVersion<1;
        AutoSync=false;
        if(SyncPolicyVersion<1){RefreshOnStart=true;UploadReviews=true;ReadOnly=false;SyncPolicyVersion=1;}
        return changed;
    }
}
public sealed record TencentCredentials(string ClientId = "", string OpenId = "", string AccessToken = "", string PersonalToken = "");
