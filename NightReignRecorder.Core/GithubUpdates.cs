using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
namespace NightReignRecorder.Core;

public sealed record GithubRelease(Version Version,string Tag,string Title,string Notes,string ZipName,long Size,Uri ZipUrl,Uri ChecksumUrl)
{
    public Uri Page=>new($"https://github.com/{GithubUpdateClient.Repository}/releases/tag/{Uri.EscapeDataString(Tag)}");
    public bool IsNewerThan(Version current)=>Version.CompareTo(new Version(current.Major,current.Minor,Math.Max(0,current.Build)))>0;
}
public sealed record DownloadedUpdate(GithubRelease Release,string Archive,string Sha256);
public sealed record UpdateDownloadProgress(long Received,long Total);
public sealed class GithubUpdateClient:IDisposable
{
    public const string Repository="TongyeWu2/NightReignRecorder";
    public const long MaxArchiveBytes=512L*1024*1024;
    readonly HttpClient http;
    public GithubUpdateClient(HttpMessageHandler? handler=null)
    {
        http=handler==null?new(new HttpClientHandler{AllowAutoRedirect=false}):new(handler);
        http.Timeout=Timeout.InfiniteTimeSpan;
        http.DefaultRequestHeaders.UserAgent.ParseAdd("NightReignRecorder-Updater/2.8.0");
    }
    public static Version ParseVersion(string tag)
    {
        if(!Regex.IsMatch(tag,@"\Av?(0|[1-9]\d*)\.(0|[1-9]\d*)\.(0|[1-9]\d*)\z") || !Version.TryParse(tag.TrimStart('v'),out var v))
            throw new InvalidDataException("GitHub 发布版本号无效。");
        return v;
    }
    public Task<GithubRelease> Latest(CancellationToken ct=default)=>ReadRelease("latest",ct);
    public Task<GithubRelease> ByTag(string tag,CancellationToken ct=default)
    {_=ParseVersion(tag);return ReadRelease("tags/"+Uri.EscapeDataString(tag),ct);}
    async Task<GithubRelease> ReadRelease(string suffix,CancellationToken ct)
    {
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);timeout.CancelAfter(TimeSpan.FromSeconds(20));
        var bytes=await ReadSmall(new($"https://api.github.com/repos/{Repository}/releases/{suffix}"),2*1024*1024,false,timeout.Token);
        using var document=JsonDocument.Parse(bytes,new JsonDocumentOptions{MaxDepth=32});var root=document.RootElement;
        if(root.GetProperty("draft").GetBoolean() || root.GetProperty("prerelease").GetBoolean())throw new InvalidDataException("暂不安装草稿或预发布版本。");
        string tag=root.GetProperty("tag_name").GetString()??"";var version=ParseVersion(tag);
        string name=$"NightReignRecorder-V{version}-Windows-x64.zip";
        JsonElement Asset(string expected)
        {
            var items=root.GetProperty("assets").EnumerateArray().Where(a=>a.GetProperty("name").GetString()==expected).ToArray();
            if(items.Length!=1)throw new InvalidDataException("Release 缺少安装包或 SHA-256 校验文件。");
            return items[0];
        }
        var zip=Asset(name);var checksum=Asset(name+".sha256");long size=zip.GetProperty("size").GetInt64();
        if(size<=0 || size>MaxArchiveBytes || checksum.GetProperty("size").GetInt64() is <1 or >2048)throw new InvalidDataException("Release 文件大小不符合更新要求。");
        Uri Url(JsonElement asset,string filename)
        {
            var uri=new Uri(asset.GetProperty("browser_download_url").GetString()??"",UriKind.Absolute);
            if(!Https(uri) || uri.IdnHost!="github.com" || uri.AbsolutePath!=$"/{Repository}/releases/download/{tag}/{filename}" || uri.Query.Length!=0 || uri.Fragment.Length!=0)
                throw new InvalidDataException("更新地址不属于本项目的 GitHub Release。");
            return uri;
        }
        string notes=root.TryGetProperty("body",out var body)?body.GetString()??"":"";
        if(notes.Length>12000)notes=notes[..12000];
        return new(version,tag,root.TryGetProperty("name",out var title)?title.GetString()??tag:tag,notes,name,size,Url(zip,name),Url(checksum,name+".sha256"));
    }
    static bool Https(Uri u)=>u.Scheme=="https"&&u.Port==443&&u.UserInfo.Length==0;
    async Task<HttpResponseMessage> Get(Uri uri,bool asset,CancellationToken ct)
    {
        for(int n=0;n<5;n++)
        {
            using var request=new HttpRequestMessage(HttpMethod.Get,uri);
            request.Headers.Accept.ParseAdd(asset?"application/octet-stream":"application/vnd.github+json");
            var response=await http.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,ct);
            if(response.StatusCode is HttpStatusCode.MovedPermanently or HttpStatusCode.Redirect or HttpStatusCode.SeeOther or HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect)
            {
                var location=response.Headers.Location;response.Dispose();
                if(!asset||location==null)throw new IOException("GitHub 更新接口出现非预期跳转。");
                var next=new Uri(uri,location);
                if(!Https(next)||next.IdnHost is not ("github.com" or "release-assets.githubusercontent.com" or "objects.githubusercontent.com"))throw new IOException("GitHub 下载跳转地址不受信任。");
                uri=next;continue;
            }
            if(!response.IsSuccessStatusCode)
            {
                int status=(int)response.StatusCode;response.Dispose();
                throw new IOException(status is 403 or 429?"GitHub 请求暂时受限，请稍后重新检查。":$"GitHub 请求失败（HTTP {status}）。");
            }
            return response;
        }
        throw new IOException("GitHub 下载跳转次数过多。");
    }
    async Task<byte[]> ReadSmall(Uri uri,int limit,bool asset,CancellationToken ct)
    {
        using var response=await Get(uri,asset,ct);
        if(response.Content.Headers.ContentLength>limit)throw new InvalidDataException("GitHub 响应过大。");
        await using var input=await response.Content.ReadAsStreamAsync(ct);using var memory=new MemoryStream();var buffer=new byte[8192];
        int n;while((n=await input.ReadAsync(buffer,ct))>0){if(memory.Length+n>limit)throw new InvalidDataException("GitHub 响应过大。");memory.Write(buffer,0,n);}
        return memory.ToArray();
    }
    public async Task<string> ExpectedChecksum(GithubRelease release,CancellationToken ct=default)
    {
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);timeout.CancelAfter(TimeSpan.FromSeconds(20));
        string text=Encoding.UTF8.GetString(await ReadSmall(release.ChecksumUrl,2048,true,timeout.Token)).Trim().TrimStart('\uFEFF');
        var match=Regex.Match(text,@"\A([a-fA-F0-9]{64})[ \t]+\*?"+Regex.Escape(release.ZipName)+@"\z");
        if(!match.Success)throw new InvalidDataException("SHA-256 校验文件格式或安装包名称不匹配。");
        return match.Groups[1].Value.ToLowerInvariant();
    }
    public async Task<DownloadedUpdate> Download(GithubRelease release,string directory,IProgress<UpdateDownloadProgress>? progress=null,CancellationToken ct=default)
    {
        Directory.CreateDirectory(directory);string final=Path.Combine(directory,release.ZipName),partial=final+".download";
        if(File.Exists(final)||File.Exists(partial))throw new IOException("更新暂存文件已存在，请重新检查版本。");
        bool created=false,complete=false;
        try
        {
            string expected=await ExpectedChecksum(release,ct);
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);timeout.CancelAfter(TimeSpan.FromMinutes(10));
            using var response=await Get(release.ZipUrl,true,timeout.Token);
            if(response.Content.Headers.ContentLength is {} length && length!=release.Size)throw new InvalidDataException("安装包大小与 Release 信息不一致。");
            long total=0;
            await using(var file=new FileStream(partial,FileMode.CreateNew,FileAccess.Write,FileShare.None,131072,true))
            {
                created=true;await using var input=await response.Content.ReadAsStreamAsync(timeout.Token);var buffer=new byte[131072];
                int n;while((n=await input.ReadAsync(buffer,timeout.Token))>0)
                {
                    total+=n;if(total>release.Size||total>MaxArchiveBytes)throw new InvalidDataException("安装包超过下载大小限制。");
                    await file.WriteAsync(buffer.AsMemory(0,n),timeout.Token);progress?.Report(new(total,release.Size));
                }
                await file.FlushAsync(timeout.Token);file.Flush(true);
            }
            if(total!=release.Size)throw new InvalidDataException("安装包未下载完整。");
            string actual;await using(var input=File.OpenRead(partial))actual=Convert.ToHexString(await SHA256.HashDataAsync(input,ct)).ToLowerInvariant();
            if(actual!=expected)throw new InvalidDataException("安装包 SHA-256 校验失败，未执行更新。");
            File.Move(partial,final);complete=true;return new(release,final,actual);
        }
        finally{if(created&&!complete&&File.Exists(partial))File.Delete(partial);}
    }
    public void Dispose()=>http.Dispose();
}
