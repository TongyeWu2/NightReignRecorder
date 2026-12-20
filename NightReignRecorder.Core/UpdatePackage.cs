using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
namespace NightReignRecorder.Core;
public sealed record ExtractedUpdate(string Directory,string[] ProgramFiles,long ExpandedBytes)
{ public IReadOnlyDictionary<string,string> FileHashes{get;init;}=new Dictionary<string,string>(); }
public static class UpdatePackage
{
    public const long MaxExpandedBytes=2L*1024*1024*1024;
    static readonly HashSet<string> PrivateNames=new(StringComparer.OrdinalIgnoreCase)
    {"config.json","encounters.json","blacklist.json","profile-cache.json","session-state.json","runtime-status.json","tencent-sync-status.json","tencent-credentials.bin"};
    public static ExtractedUpdate Extract(string archive,string destination)
    {
        destination=Path.GetFullPath(destination);
        if(Directory.Exists(destination))throw new IOException("解压目标已存在。");
        using var zip=ZipFile.OpenRead(archive);
        if(zip.Entries.Count is <1 or >6000)throw new InvalidDataException("更新包文件数量无效。");
        var names=new HashSet<string>(StringComparer.OrdinalIgnoreCase);long expanded=0;
        var accepted=new List<(ZipArchiveEntry Entry,string Relative)>();
        foreach(var entry in zip.Entries)
        {
            string raw=entry.FullName.Replace('\\','/');
            if(raw.StartsWith('/')||raw.Contains(':')||raw.IndexOf('\0')>=0)throw new InvalidDataException("更新包含有不安全的路径。");
            var parts=raw.TrimEnd('/').Split('/');
            if(parts.Any(p=>p.Length==0||p is "." or ".."||p.EndsWith('.')||p.EndsWith(' ')||p.IndexOfAny(['<','>','|','"','?','*'])>=0))throw new InvalidDataException("更新包路径无效。");
            if(parts.Any(p=>System.Text.RegularExpressions.Regex.IsMatch(p,@"\A(CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])(\.|$)",System.Text.RegularExpressions.RegexOptions.IgnoreCase)))throw new InvalidDataException("更新包含有保留设备名称。");
            if(!names.Add(raw.TrimEnd('/')))throw new InvalidDataException("更新包含有重复或大小写冲突的路径。");
            if(((entry.ExternalAttributes>>16)&0xF000)==0xA000)throw new InvalidDataException("更新包不允许符号链接。");
            if(parts.Any(p=>p.Equals("logs",StringComparison.OrdinalIgnoreCase)||p.Equals("backups",StringComparison.OrdinalIgnoreCase)||p.Equals(".git",StringComparison.OrdinalIgnoreCase))
                ||PrivateNames.Contains(parts[^1])||parts[^1].EndsWith(".bak",StringComparison.OrdinalIgnoreCase)||parts[^1].EndsWith(".tmp",StringComparison.OrdinalIgnoreCase)
                ||parts[^1].Equals("steam_api64.dll",StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("更新包包含个人数据或不应分发的文件。");
            if(parts[0] is not ("NightReignRecorder" or "NightReignLauncher" or "docs" or "README.md" or "LICENSE" or "Install-Shortcuts.ps1" or "Create-Desktop-Shortcuts.cmd"))throw new InvalidDataException("更新包目录结构不受支持。");
            expanded=checked(expanded+entry.Length);
            if(expanded>MaxExpandedBytes||entry.Length>512L*1024*1024)throw new InvalidDataException("更新包解压大小超过限制。");
            string relative=string.Join(Path.DirectorySeparatorChar,parts);
            if(!Path.GetFullPath(Path.Combine(destination,relative)).StartsWith(destination+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("更新包路径超出暂存目录。");
            accepted.Add((entry,relative));
        }
        foreach(var required in new[]{"NightReignRecorder/NightReignRecorder.exe","NightReignRecorder/NightReignRecorder.dll","NightReignRecorder/NightReignRecorder.runtimeconfig.json","NightReignLauncher/NightReignLauncher.exe","NightReignLauncher/NightReignLauncher.dll","NightReignLauncher/NightReignLauncher.runtimeconfig.json"})
            if(!names.Contains(required))throw new InvalidDataException("更新包缺少必要的程序文件。");
        Directory.CreateDirectory(destination);var programFiles=new List<string>();var hashes=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);var copyBuffer=new byte[131072];
        foreach(var item in accepted)
        {
            string target=Path.Combine(destination,item.Relative);
            if(item.Entry.FullName.EndsWith('/')||item.Entry.FullName.EndsWith('\\')){Directory.CreateDirectory(target);continue;}
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            using var input=item.Entry.Open();using var output=new FileStream(target,FileMode.CreateNew,FileAccess.Write,FileShare.None);
            using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);int count;
            while((count=input.Read(copyBuffer,0,copyBuffer.Length))>0){output.Write(copyBuffer,0,count);hash.AppendData(copyBuffer,0,count);}output.Flush(true);
            hashes[item.Relative]=Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
            if(item.Relative.StartsWith("NightReignRecorder"+Path.DirectorySeparatorChar,StringComparison.Ordinal)||item.Relative.StartsWith("NightReignLauncher"+Path.DirectorySeparatorChar,StringComparison.Ordinal))programFiles.Add(item.Relative);
        }
        return new(destination,programFiles.ToArray(),expanded){FileHashes=hashes};
    }
    public static void CheckVersions(ExtractedUpdate package,Version expected)
    {
        foreach(string name in new[]{"NightReignRecorder","NightReignLauncher"})
        {
            var info=FileVersionInfo.GetVersionInfo(Path.Combine(package.Directory,name,name+".exe"));
            if(info.FileMajorPart!=expected.Major||info.FileMinorPart!=expected.Minor||info.FileBuildPart!=expected.Build)throw new InvalidDataException("更新包中的程序版本与 Release 版本不一致。");
        }
    }
    public static string FileHash(string path){using var file=File.OpenRead(path);return Convert.ToHexString(SHA256.HashData(file)).ToLowerInvariant();}
}
