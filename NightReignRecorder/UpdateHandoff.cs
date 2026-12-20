using System.Diagnostics;
using System.Security.Principal;
using NightReignRecorder.Core;
namespace NightReignRecorder;
internal static class UpdateHandoff
{
    public static bool Supported(string data)
    {
        string root=Path.GetFullPath(AppContext.BaseDirectory).TrimEnd(Path.DirectorySeparatorChar);
        return string.Equals(Path.GetFullPath(data).TrimEnd(Path.DirectorySeparatorChar),root,StringComparison.OrdinalIgnoreCase)
            &&File.Exists(Path.Combine(Path.GetDirectoryName(root)!,"NightReignLauncher","NightReignLauncher.exe"));
    }
    public static string NewDownloadDirectory()
    {
        string root=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"NightReignRecorder","Updates",Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);return root;
    }
    public static async Task<string> Prepare(DownloadedUpdate downloaded,CancellationToken ct)
    {
        string data=Path.GetFullPath(AppContext.BaseDirectory).TrimEnd(Path.DirectorySeparatorChar);
        string install=Path.GetDirectoryName(data)!,source=Path.Combine(install,"NightReignLauncher");
        string work=Path.Combine(Path.GetDirectoryName(downloaded.Archive)!,"apply-"+Guid.NewGuid().ToString("N")),runner=Path.Combine(work,"runner");
        Directory.CreateDirectory(runner);
        foreach(string file in Directory.GetFiles(source,"*",SearchOption.AllDirectories))
        {
            string relative=Path.GetRelativePath(source,file);
            if(!(file.EndsWith(".dll",StringComparison.OrdinalIgnoreCase)||file.EndsWith(".exe",StringComparison.OrdinalIgnoreCase)
                ||file.EndsWith(".deps.json",StringComparison.OrdinalIgnoreCase)||file.EndsWith(".runtimeconfig.json",StringComparison.OrdinalIgnoreCase)))continue;
            string target=UpdateInstaller.ContainedPath(runner,relative);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);File.Copy(file,target,false);
        }
        using var current=Process.GetCurrentProcess();
        var version=typeof(MainForm).Assembly.GetName().Version!;
        var plan=new UpdatePlan(Guid.NewGuid().ToString("N"),install,downloaded.Archive,downloaded.Release.Tag,downloaded.Release.Version.ToString(),
            version.ToString(3),downloaded.Sha256,Environment.ProcessId,current.StartTime.ToUniversalTime().Ticks);
        string planFile=Path.Combine(work,"plan.json");JsonStore.Write(planFile,plan);
        using var identity=WindowsIdentity.GetCurrent();
        bool administrator=new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        var start=new ProcessStartInfo(Path.Combine(runner,"NightReignLauncher.exe"))
        {UseShellExecute=!administrator,WorkingDirectory=runner,WindowStyle=ProcessWindowStyle.Normal};
        if(!administrator)start.Verb="runas";
        start.ArgumentList.Add("--apply-update");start.ArgumentList.Add(planFile);
        Process? child=null;
        try
        {
            child=await Task.Run(()=>Process.Start(start))??throw new IOException("更新器未启动。");
            for(int i=0;i<1800;i++)
            {
                ct.ThrowIfCancellationRequested();
                string ready=Path.Combine(work,"ready.json"),result=Path.Combine(work,"result.json");
                if(File.Exists(ready))
                {
                    var value=JsonStore.Read<Ready?>(ready,()=>null);
                    if(value?.RequestId==plan.RequestId&&value.IsReady)return work;
                }
                if(File.Exists(result))throw new IOException("更新器准备未完成，请查看更新窗口中的错误说明。");
                if(child.HasExited)throw new IOException("更新器已退出，记录工具继续运行。");
                await Task.Delay(100,ct);
            }
            throw new IOException("更新器准备超时，记录工具继续运行。");
        }
        catch
        {
            File.WriteAllText(Path.Combine(work,"abort"),"cancel");throw;
        }
        finally{child?.Dispose();}
    }
    sealed record Ready(string RequestId,bool IsReady);
}
