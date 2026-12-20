namespace NightReignRecorder.Core;
public sealed record UpdatePlan(string RequestId,string InstallRoot,string Archive,string Tag,string TargetVersion,string CurrentVersion,
    string Sha256,int ParentId,long ParentStartedUtcTicks,bool NoRestart=false);
public sealed record UpdateApplyResult(string BackupDirectory,int FilesCopied);
public sealed class UpdateApplyException(string message,string backup,bool restored):IOException(message)
{
    public string BackupDirectory{get;}=backup;
    public bool RollbackSucceeded{get;}=restored;
}
/// <summary>Copies verified program files only. Personal JSON and DPAPI storage are never replaced.</summary>
public static class UpdateInstaller
{
    public static string ContainedPath(string root,string relative)
    {
        root=Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        string full=Path.GetFullPath(Path.Combine(root,relative));
        if(!full.StartsWith(Path.EndsInDirectorySeparator(root)?root:root+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("更新路径超出安装目录。");
        string? cursor=full;
        while(cursor!=null && cursor.Length>=root.Length)
        {
            FileSystemInfo info=Directory.Exists(cursor)?new DirectoryInfo(cursor):new FileInfo(cursor);
            if(info.Exists && info.LinkTarget!=null)throw new InvalidDataException("更新路径不允许符号链接或目录联接。");
            cursor=Path.GetDirectoryName(cursor);
        }
        return full;
    }
    static bool PersonalJson(string path)=>path.EndsWith(".json",StringComparison.OrdinalIgnoreCase)
        && !path.EndsWith(".deps.json",StringComparison.OrdinalIgnoreCase) && !path.EndsWith(".runtimeconfig.json",StringComparison.OrdinalIgnoreCase);
    static Dictionary<string,string> PersonalHashes(string root)
    {
        var result=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        string data=Path.Combine(root,"NightReignRecorder");
        if(Directory.Exists(data))foreach(string path in Directory.GetFiles(data,"*",SearchOption.TopDirectoryOnly))
            if(PersonalJson(path)||path.EndsWith(".bak",StringComparison.OrdinalIgnoreCase)||path.EndsWith("tencent-credentials.bin",StringComparison.OrdinalIgnoreCase))result[path]=UpdatePackage.FileHash(path);
        return result;
    }
    public static UpdateApplyResult Apply(ExtractedUpdate package,string installRoot,Action<string>? progress=null)
    {
        installRoot=Path.TrimEndingDirectorySeparator(Path.GetFullPath(installRoot));
        if(!Directory.Exists(Path.Combine(installRoot,"NightReignRecorder"))||!Directory.Exists(Path.Combine(installRoot,"NightReignLauncher")))
            throw new InvalidDataException("找不到完整安装目录，请使用完整 Release 安装包。");
        var personal=PersonalHashes(installRoot);
        string backup=ContainedPath(installRoot,Path.Combine("update-backups",DateTime.Now.ToString("yyyyMMdd-HHmmss")+"-"+Guid.NewGuid().ToString("N")[..8]));
        Directory.CreateDirectory(backup);
        var changed=new List<(string Relative,bool Existed)>();
        try
        {
            int count=0;
            foreach(string relative in package.ProgramFiles)
            {
                var first=relative.Split(Path.DirectorySeparatorChar)[0];
                if(first is not ("NightReignRecorder" or "NightReignLauncher"))throw new InvalidDataException("更新文件不属于程序目录。");
                string source=ContainedPath(package.Directory,relative),target=ContainedPath(installRoot,relative);
                if(PersonalJson(target))throw new InvalidDataException("更新包尝试替换个人 JSON 数据。");
                bool existed=File.Exists(target);string saved=ContainedPath(backup,relative);
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                if(existed){Directory.CreateDirectory(Path.GetDirectoryName(saved)!);Retry(()=>File.Copy(target,saved,false));}
                string temporary=target+".update-"+Guid.NewGuid().ToString("N")+".tmp";
                try
                {
                    File.Copy(source,temporary,false);
                    if(!package.FileHashes.TryGetValue(relative,out var expected)||UpdatePackage.FileHash(temporary)!=expected)throw new InvalidDataException("解压后的更新文件已改变，停止更新。");
                    Retry(()=>File.Move(temporary,target,true));
                    changed.Add((relative,existed));count++;
                }
                finally{if(File.Exists(temporary))File.Delete(temporary);}
                if(count%25==0)progress?.Invoke($"正在替换程序文件 {count}/{package.ProgramFiles.Length}");
            }
            if(personal.Any(p=>!File.Exists(p.Key)||UpdatePackage.FileHash(p.Key)!=p.Value))throw new IOException("个人数据校验异常，停止更新。");
            JsonStore.Write(Path.Combine(backup,"update-receipt.json"),new{CompletedUtc=DateTime.UtcNow,FilesCopied=count,PersonalDataUnchanged=true});
            return new(backup,count);
        }
        catch(Exception error)
        {
            bool restored=true;
            foreach(var item in changed.AsEnumerable().Reverse())
            {
                try
                {
                    string target=ContainedPath(installRoot,item.Relative),saved=ContainedPath(backup,item.Relative);
                    if(item.Existed)Retry(()=>File.Copy(saved,target,true));else if(File.Exists(target))Retry(()=>File.Delete(target));
                }
                catch(Exception){restored=false;}
            }
            throw new UpdateApplyException(restored?"更新未完成，程序文件已恢复；个人数据保留。":"更新未完成，部分程序文件需从备份恢复。",backup,restored)
            {Source=error.GetType().Name};
        }
    }
    static void Retry(Action operation)
    {
        for(int attempt=0;;attempt++)
        {
            try{operation();return;}
            catch(Exception e)when((e is IOException or UnauthorizedAccessException)&&attempt<7){Thread.Sleep(200*(attempt+1));}
        }
    }
}
