using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using NightReignRecorder.Core;

namespace NightReignLauncher;

internal sealed class UpdateProgressForm:Form
{
    readonly Label status=new(){AutoSize=false,Dock=DockStyle.Fill,ForeColor=Color.FromArgb(164,175,189),Padding=new(0,14,0,0)};
    readonly ProgressBar progress=new(){Dock=DockStyle.Bottom,Height=7,Style=ProgressBarStyle.Marquee};
    readonly string planFile;
    readonly bool quiet;
    protected override bool ShowWithoutActivation=>quiet;
    public UpdateProgressForm(string file)
    {
        planFile=Path.GetFullPath(file);
        var initial=JsonStore.Read<UpdatePlan?>(planFile,()=>null)??throw new InvalidDataException("更新计划不存在。");
        quiet=initial.NoRestart;
        Text="NightReign 软件更新";ClientSize=new(590,190);FormBorderStyle=FormBorderStyle.FixedDialog;
        MaximizeBox=false;MinimizeBox=false;ControlBox=false;StartPosition=FormStartPosition.CenterScreen;
        Font=new("Microsoft YaHei UI",10);BackColor=Color.FromArgb(21,25,30);ForeColor=Color.FromArgb(232,237,243);Padding=new(24);
        var title=new Label{Text="正在更新 NightReign",Font=new(Font.FontFamily,17,FontStyle.Bold),Dock=DockStyle.Top,Height=42};
        Controls.Add(status);Controls.Add(title);Controls.Add(progress);
        Shown+=async(_,_)=>await Run(initial);
    }
    async Task Run(UpdatePlan plan)
    {
        string work=Path.GetDirectoryName(planFile)!,resultFile=Path.Combine(work,"result.json");bool parentExited=false;
        UpdateApplyResult? applied=null;
        using var stop=new CancellationTokenSource(TimeSpan.FromMinutes(5));
        var feedback=new Progress<string>(message=>status.Text=message);
        try
        {
            if(!Guid.TryParseExact(plan.RequestId,"N",out _) || !Path.IsPathFullyQualified(plan.InstallRoot) || !Path.IsPathFullyQualified(plan.Archive))
                throw new InvalidDataException("更新计划格式无效。");
            var target=GithubUpdateClient.ParseVersion(plan.TargetVersion);var current=GithubUpdateClient.ParseVersion(plan.CurrentVersion);
            if(target<=current)throw new InvalidDataException("更新版本必须高于当前版本。");
            using var parent=Process.GetProcessById(plan.ParentId);
            string expected=Path.Combine(Path.GetFullPath(plan.InstallRoot),"NightReignRecorder","NightReignRecorder.exe");
            if(!string.Equals(parent.MainModule?.FileName,expected,StringComparison.OrdinalIgnoreCase)
                ||parent.StartTime.ToUniversalTime().Ticks!=plan.ParentStartedUtcTicks)throw new InvalidDataException("更新进程与安装位置不匹配。");
            var old=FileVersionInfo.GetVersionInfo(expected);
            if(old.FileMajorPart!=current.Major||old.FileMinorPart!=current.Minor||old.FileBuildPart!=current.Build)throw new InvalidDataException("当前程序版本已改变，请重新检查更新。");
            status.Text="正在核对 GitHub 官方发布与安装包…";
            using var client=new GithubUpdateClient();
            var release=await client.ByTag(plan.Tag,stop.Token);
            if(release.Version!=target)throw new InvalidDataException("更新版本与 GitHub 发布不匹配。");
            var checksum=await client.ExpectedChecksum(release,stop.Token);
            using var archiveGuard=new FileStream(plan.Archive,FileMode.Open,FileAccess.Read,FileShare.Read);
            string actual=Convert.ToHexString(await SHA256.HashDataAsync(archiveGuard,stop.Token)).ToLowerInvariant();
            if(checksum!=plan.Sha256 || actual!=checksum)throw new InvalidDataException("安装包校验失败，未替换程序。");
            var unpacked=await Task.Run(()=>UpdatePackage.Extract(plan.Archive,Path.Combine(work,"package")),stop.Token);
            UpdatePackage.CheckVersions(unpacked,target);
            JsonStore.Write(Path.Combine(work,"ready.json"),new{RequestId=plan.RequestId,IsReady=true});
            status.Text="正在等待记录工具保存状态并退出…";
            for(int i=0;i<600&&!parent.HasExited;i++)
            {
                if(File.Exists(Path.Combine(work,"abort")))throw new OperationCanceledException("已取消更新。");
                await Task.Delay(100,stop.Token);
            }
            if(!parent.HasExited)throw new IOException("记录工具未退出，更新已停止。");
            parentExited=true;
            string data=Path.Combine(Path.GetFullPath(plan.InstallRoot),"NightReignRecorder")+Path.DirectorySeparatorChar;
            string mutexName="Local\\NightReignRecorder-"+Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(data.ToUpperInvariant())))[..16];
            // The async continuation owns this mutex until file replacement completes.
            using(var mutex=new Mutex(false,mutexName))
            {
                bool acquired;try{acquired=mutex.WaitOne(5000);}catch(AbandonedMutexException){acquired=true;}
                if(!acquired)throw new IOException("记录工具再次启动，请关闭后重试。");
                try{applied=await Task.Run(()=>UpdateInstaller.Apply(unpacked,plan.InstallRoot,message=>((IProgress<string>)feedback).Report(message)),stop.Token);}
                finally{mutex.ReleaseMutex();}
            }
            JsonStore.Write(resultFile,new{Success=true,Version=plan.TargetVersion,Backup=applied.BackupDirectory,applied.FilesCopied,PersonalDataUnchanged=true});
            status.Text="更新完成，正在重新启动记录工具…";
            if(!plan.NoRestart)Restart(expected);
            await Task.Delay(quiet?100:800);Close();
        }
        catch(Exception ex)
        {
            try{JsonStore.Write(resultFile,new{Success=false,Error=ex.Message,Backup=(ex as UpdateApplyException)?.BackupDirectory,RollbackSucceeded=(ex as UpdateApplyException)?.RollbackSucceeded});}catch(Exception){}
            status.Text=ex.Message;progress.Style=ProgressBarStyle.Blocks;
            if(parentExited&&!plan.NoRestart){try{Restart(Path.Combine(plan.InstallRoot,"NightReignRecorder","NightReignRecorder.exe"));}catch(Exception){}}
            if(quiet){Environment.ExitCode=1;Close();return;}
            ControlBox=true;
            var close=new Button{Text="关闭",Dock=DockStyle.Bottom,Height=32,FlatStyle=FlatStyle.Flat};close.Click+=(_,_)=>Close();Controls.Add(close);
        }
    }
    static void Restart(string recorder)=>Process.Start(new ProcessStartInfo(recorder){UseShellExecute=false,Arguments="--minimized",WorkingDirectory=Path.GetDirectoryName(recorder),WindowStyle=ProcessWindowStyle.Hidden})?.Dispose();
}
