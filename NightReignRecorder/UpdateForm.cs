using System.Diagnostics;
using NightReignRecorder.Core;
namespace NightReignRecorder;
internal sealed class UpdateForm:Form
{
    readonly GithubUpdateClient client;
    readonly CancellationTokenSource stop=new();
    readonly Func<DownloadedUpdate,CancellationToken,Task> apply;
    readonly Func<bool> canApply;
    readonly Version current;
    readonly Label version,status,details;
    readonly TextBox notes;
    readonly ProgressBar progress;
    readonly SlateButton check,install;
    GithubRelease? release;
    DownloadedUpdate? downloaded;
    bool busy,handedOff,resourcesDisposed;
    public UpdateForm(Version current,Func<bool> canApply,Func<DownloadedUpdate,CancellationToken,Task> apply,GithubUpdateClient? client=null)
    {
        this.current=new(current.Major,current.Minor,Math.Max(0,current.Build));this.canApply=canApply;this.apply=apply;
        this.client=client??new GithubUpdateClient();
        Text="软件更新";ClientSize=new(680,510);MinimumSize=new(600,450);StartPosition=FormStartPosition.CenterParent;
        Font=UiTheme.Body;BackColor=UiTheme.Background;ForeColor=UiTheme.Text;AutoScaleMode=AutoScaleMode.Dpi;
        var root=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=1,RowCount=7,Padding=new(24)};
        foreach(float h in new[]{46,32,32,46})root.RowStyles.Add(new(SizeType.Absolute,h));
        root.RowStyles.Add(new(SizeType.Percent,100));root.RowStyles.Add(new(SizeType.Absolute,38));root.RowStyles.Add(new(SizeType.Absolute,48));
        root.Controls.Add(UiTheme.Label("更新 NightReign",UiTheme.Heading),0,0);
        version=UiTheme.Label("当前版本  v"+this.current,UiTheme.Body);root.Controls.Add(version,0,1);
        status=UiTheme.Label("正在检查 GitHub 最新正式版本…",UiTheme.Small,UiTheme.Muted);status.AutoSize=false;status.Dock=DockStyle.Fill;root.Controls.Add(status,0,2);
        details=UiTheme.Label("安装包校验通过后自动备份、替换并重启。个人数据保留。",UiTheme.Small,UiTheme.Muted);details.AutoSize=false;details.Dock=DockStyle.Fill;root.Controls.Add(details,0,3);
        notes=new TextBox{Multiline=true,ReadOnly=true,Dock=DockStyle.Fill,ScrollBars=ScrollBars.Vertical,Text="正在读取更新说明…"};root.Controls.Add(notes,0,4);
        progress=new ProgressBar{Dock=DockStyle.Fill,Margin=new(0,15,0,12),Minimum=0,Maximum=100};root.Controls.Add(progress,0,5);
        var actions=new FlowLayoutPanel{Dock=DockStyle.Fill,FlowDirection=FlowDirection.RightToLeft,WrapContents=false,Padding=new(0,8,0,0)};
        install=UiTheme.Button("下载并更新",()=>_ = Install(),"download",primary:true);install.Enabled=false;
        check=UiTheme.Button("重新检查",()=>_ = Check(),"refresh-cw");
        actions.Controls.AddRange([install,check,UiTheme.Button("查看 Release",()=>OpenRelease(),"external-link",quiet:true)]);
        root.Controls.Add(actions,0,6);Controls.Add(root);UiTheme.Apply(this);
        Shown+=async(_,_)=>await Check();
        FormClosing+=(_,_)=>{if(!handedOff&&!resourcesDisposed)stop.Cancel();};
    }
    async Task Check()
    {
        if(busy)return;busy=true;check.Enabled=install.Enabled=false;status.Text="正在检查 GitHub 最新正式版本…";
        try
        {
            release=await client.Latest(stop.Token);
            if(IsDisposed)return;
            version.Text=$"当前 v{current}     GitHub 最新 v{release.Version}";
            notes.Text=string.IsNullOrWhiteSpace(release.Notes)?"本次发布未附更新说明。":release.Notes;
            bool newer=release.IsNewerThan(current);
            status.Text=newer?"有新版本可用":"当前已是最新版本";
            status.ForeColor=newer?UiTheme.Accent:UiTheme.Good;
            details.Text=newer?$"下载 {release.Size/(1024d*1024):0.0} MB · SHA-256 校验 · 自动备份和重启":"安装位置和个人资料保持在本机。以后有新版可在这里更新。";
            install.Enabled=newer&&canApply();
            if(newer&&!canApply())details.Text="当前有评价或同步正在进行，或不是完整安装目录；请完成后重新检查。";
        }
        catch(OperationCanceledException){if(!IsDisposed)status.Text="检查已取消或超时。";}
        catch(Exception ex){if(!IsDisposed){status.Text="检查未完成："+ex.Message;status.ForeColor=UiTheme.Warning;}}
        finally{busy=false;if(!IsDisposed)check.Enabled=true;}
    }
    async Task Install()
    {
        if(busy||release==null||!release.IsNewerThan(current))return;
        if(!canApply()){status.Text="请完成当前评价或腾讯同步后再更新。";return;}
        busy=true;check.Enabled=install.Enabled=false;
        try
        {
            status.Text="正在从 GitHub 下载更新…";status.ForeColor=UiTheme.Muted;
            downloaded??=await client.Download(release,UpdateHandoff.NewDownloadDirectory(),new Progress<UpdateDownloadProgress>(p=>
            {
                if(IsDisposed)return;progress.Value=(int)Math.Clamp(p.Received*100/Math.Max(1,p.Total),0,100);
                status.Text=$"正在下载 {p.Received/(1024d*1024):0.0} / {p.Total/(1024d*1024):0.0} MB";
            }),stop.Token);
            if(!canApply())throw new InvalidOperationException("当前有评价或同步正在进行；安装包已保留，可稍后重试。");
            status.Text="下载校验通过，正在准备更新器…";details.Text="准备完成后会短暂重启记录工具，游戏保持运行。";
            await apply(downloaded,stop.Token);
            handedOff=true;DialogResult=DialogResult.OK;Close();
        }
        catch(OperationCanceledException){if(!IsDisposed)status.Text="下载已取消或超时，当前版本继续运行。";}
        catch(System.ComponentModel.Win32Exception ex)when(ex.NativeErrorCode==1223){if(!IsDisposed)status.Text="管理员确认已取消，当前版本继续运行。";}
        catch(Exception ex){if(!IsDisposed){status.Text="更新未完成："+ex.Message;status.ForeColor=UiTheme.Warning;}}
        finally{busy=false;if(!IsDisposed){check.Enabled=true;install.Enabled=release?.IsNewerThan(current)==true;}}
    }
    void OpenRelease(){try{Process.Start(new ProcessStartInfo(release?.Page.AbsoluteUri??$"https://github.com/{GithubUpdateClient.Repository}/releases/latest"){UseShellExecute=true});}catch(Exception ex){status.Text=ex.Message;}}
    protected override void Dispose(bool disposing){if(disposing&&!resourcesDisposed){resourcesDisposed=true;stop.Cancel();client.Dispose();stop.Dispose();}base.Dispose(disposing);}
}
