using NightReignRecorder.Core;
namespace NightReignRecorder;
public sealed partial class MainForm
{
    bool applyingUpdate;
    bool CanApplyUpdate()=>!applyingUpdate&&!reviewing&&!syncing&&embeddedForm is not TencentForm{IsBusy:true}
        &&!OwnedForms.Any(f=>f.Modal&&f is not UpdateForm)&&UpdateHandoff.Supported(data);
    void OpenUpdates()
    {
        if(applyingUpdate)return;
        string? prepared=null;
        using(var dialog=new UpdateForm(typeof(MainForm).Assembly.GetName().Version!,CanApplyUpdate,async(download,ct)=>
        {
            if(!CanApplyUpdate())throw new InvalidOperationException("请完成当前评价或同步后再更新。");
            prepared=await UpdateHandoff.Prepare(download,ct);
            if(!CanApplyUpdate())
            {
                File.WriteAllText(Path.Combine(prepared,"abort"),"busy");prepared=null;
                throw new InvalidOperationException("当前操作尚未完成，请稍后更新。");
            }
            applyingUpdate=true;timer.Stop();tray.ContextMenuStrip!.Enabled=false;
        }))
        {
            if(dialog.ShowDialog(this)!=DialogResult.OK&&prepared!=null)
            {
                File.WriteAllText(Path.Combine(prepared,"abort"),"cancel");applyingUpdate=false;
                tray.ContextMenuStrip!.Enabled=true;timer.Start();
            }
        }
        if(applyingUpdate)Exit();
    }
}
