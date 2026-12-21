using NightReignRecorder.Core;

namespace NightReignRecorder;

public sealed partial class MainForm
{
    void SmokeTencentWorksheets()
    {
        List<TencentReadSheet> selection;
        using(var dialog=new TencentWorksheetForm(TencentWorksheets.Defaults(),TencentWorksheets.DefaultWriteSheet))
        {
            dialog.Show(this);Application.DoEvents();
            var grid=Descendants(dialog).OfType<DataGridView>().Single();grid.Rows.Clear();
            grid.Rows.Add("同行记录",TencentWorksheets.Reviews);grid.Rows.Add("朋友印象",TencentWorksheets.Compositions);grid.Rows.Add("社区线索",TencentWorksheets.Community);
            Descendants(dialog).OfType<Button>().Single(b=>b.Text=="添加工作表").PerformClick();grid.EndEdit();
            if(grid.Rows.Count!=4 || grid.Rows[3].Cells[1].Value as string!=TencentWorksheets.Reviews)throw new Exception("无法添加读取工作表");
            Descendants(dialog).OfType<Button>().Single(b=>b.Text=="删除选中").PerformClick();
            if(grid.Rows.Count!=3)throw new Exception("无法删除读取工作表");
            Descendants(dialog).OfType<TextBox>().Single(t=>t.Name=="write-sheet-name").Text="评价归档";
            foreach(var size in new[]{new Size(730,570),new Size(650,480)})
            {
                dialog.ClientSize=size;dialog.PerformLayout();Application.DoEvents();
                using var picture=new Bitmap(dialog.Width,dialog.Height);dialog.DrawToBitmap(picture,new Rectangle(Point.Empty,dialog.Size));picture.Save(Path.Combine(data,"worksheet-settings-"+size.Width+".png"));
            }
            Descendants(dialog).OfType<Button>().Single(b=>b.Text=="应用工作表设置").PerformClick();
            if(dialog.DialogResult!=DialogResult.OK || dialog.WriteSheetName!="评价归档" || dialog.ReadSheets.Count!=3 || dialog.ReadSheets[2].Role!=TencentWorksheets.Community)
                throw new Exception("自定义读取与写入工作表界面未保存输入");
            selection=dialog.ReadSheets;dialog.Close();
        }
        var testConfig=new AppConfig{Tencent=new(){DocumentUrl="https://docs.qq.com/sheet/DEMO",ReadSheets=selection,WriteSheetName="评价归档"}};
        string path=Path.Combine(data,"worksheet-config-roundtrip.json");int saves=0;
        using(var form=new TencentForm(testConfig,Path.Combine(data,"worksheet-credentials.bin"),()=>{JsonStore.Write(path,testConfig);saves++;},()=>throw new Exception("预览不应访问腾讯接口")))
        {
            form.Show(this);Application.DoEvents();
            if(!Descendants(form).OfType<TextBox>().Single(t=>t.Name=="read-sheet-summary").Text.Contains("朋友印象"))throw new Exception("腾讯配置没有显示自定义读取表");
            Descendants(form).OfType<TextBox>().Single(t=>t.Name=="write-sheet-name").Text="朋友点评";
            Descendants(form).OfType<Button>().Single(b=>b.Text=="保存配置").PerformClick();
            if(saves!=1 || testConfig.Tencent.WriteSheetName!="朋友点评" || !testConfig.Tencent.ReadSheets.SequenceEqual(selection))throw new Exception("腾讯工作表设置未持久化或用途丢失");
            using var picture=new Bitmap(form.Width,form.Height);form.DrawToBitmap(picture,new Rectangle(Point.Empty,form.Size));picture.Save(Path.Combine(data,"tencent-custom-worksheets.png"));
            form.Close();
        }
        var restored=JsonStore.Read(path,()=>new AppConfig());
        if(restored.Tencent.WriteSheetName!="朋友点评" || restored.Tencent.ReadSheets[1].Role!=TencentWorksheets.Compositions)throw new Exception("重启后自定义工作表丢失");
        JsonStore.Write(Path.Combine(data,"worksheet-ui-evidence.json"),new{CustomReadNamesSaved=true,ReadRolesSaved=true,SeparateWriteNameSaved=true,RestartRoundTrip=true,NoCloudRequests=true});
    }
}
