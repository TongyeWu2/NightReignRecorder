namespace NightReignRecorder.Core;

public enum TencentSyncMode { Startup, ReviewSaved, Manual }
public sealed record TencentSyncResult(TencentReadResult? Read, int Uploaded, int Uncertain, int Pending);

/// <summary>Runs only in response to startup, a saved review, or a manual action. No timer or polling.</summary>
public static class TencentSyncCoordinator
{
    public static async Task<TencentSyncResult> Run(TencentSyncMode mode, TencentSettings settings,
        TencentCredentials credentials, ArchiveStore archive, CancellationToken ct = default, HttpMessageHandler? handler = null)
    {
        bool readTables=mode is TencentSyncMode.Startup or TencentSyncMode.Manual;
        TencentReadResult? read=null; int sent=0, uncertain=0;
        string target=TencentMcpClient.DocumentKey(settings.DocumentUrl);
        if(credentials.PersonalToken.Length>0)
        {
            using var client=new TencentMcpClient(settings,credentials,handler);
            if(readTables)
            {
                read=await client.Read(ct);
                archive.ReplaceDocumentEntries(read.Entries, settings.ReadSheets);
            }
            if(settings.UploadReviews)
            {
                foreach(var item in archive.TencentQueue(settings.DocumentUrl, settings.WriteSheetName).Take(20))
                {
                    ct.ThrowIfCancellationRequested();
                    try
                    {
                        var receipt=await client.Append(item.Review,item.State=="uncertain",
                            ()=>archive.BeginTencentUpload(target,item.Review.Id,sheetName:settings.WriteSheetName),ct,item.Plan,
                            plan=>archive.BeginTencentUpload(target,item.Review.Id,plan,settings.WriteSheetName),
                            archive.TencentRoundSequence(target,item.Review.MatchId,settings.WriteSheetName));
                        archive.CompleteTencentUpload(target,item.Review.Id,receipt.Row,settings.WriteSheetName);sent++;
                    }
                    catch(TencentUploadUncertainException ex)
                    {
                        archive.TencentUploadError(target,item.Review.Id,ex.Message,settings.WriteSheetName);uncertain++;break;
                    }
                }
            }
            // Append verifies the written row itself. Never reread the three sheets after uploading.
        }
        else
        {
            if(!readTables)throw new InvalidOperationException("旧版 API 授权仅可读取，请完成腾讯文档浏览器授权后上传评价。");
            using var client=new TencentReadOnlyClient(settings,credentials,handler);
            read=await client.Read(ct);
            archive.ReplaceDocumentEntries(read.Entries, settings.ReadSheets);
            if(settings.UploadReviews)throw new InvalidOperationException("旧版 API 授权仅可读取，请完成腾讯文档浏览器授权后上传评价。");
        }
        return new(read,sent,uncertain,archive.TencentQueue(settings.DocumentUrl,settings.WriteSheetName).Length);
    }
}
