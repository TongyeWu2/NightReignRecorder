namespace NightReignRecorder.Core;

public sealed class TencentSettings
{
    public string FileId { get; set; } = "";
    public string SheetId { get; set; } = ""; // Legacy field; read selection uses exact sheet titles.
    public string DocumentUrl { get; set; } = "";
    public string AuthorName { get; set; } = Environment.UserName;
    public bool AutoSync { get; set; } = true;
    public bool RefreshOnStart { get; set; } = true;
    public bool UploadReviews { get; set; } = true;
    public int RefreshSeconds { get; set; } = 60;
    public TencentReviewLayout? ReviewLayout { get; set; }
    public bool ReadOnly { get; set; } = true;
}
public sealed record TencentCredentials(string ClientId = "", string OpenId = "", string AccessToken = "", string PersonalToken = "");
