
namespace NightReignRecorder;

internal static class UiLayout
{
    public static Panel Field(string label,Control input,int height=65)
    {
        var panel=new Panel{Height=height,Width=300,BackColor=UiTheme.Surface,Margin=new(0,0,0,10)};
        var title=UiTheme.Label(label,UiTheme.Small);title.Dock=DockStyle.Top;title.Height=23;title.AutoSize=false;
        input.Dock=DockStyle.Bottom;input.Height=31;panel.Controls.Add(input);panel.Controls.Add(title);return panel;
    }
    public static (SlatePanel Panel,FlowLayoutPanel Content) Section(string title,string subtitle)
    {
        var panel=new SlatePanel{Dock=DockStyle.Fill,Padding=new(18),Margin=new(0,0,12,0)};
        var heading=UiTheme.Label(title,UiTheme.Subheading);heading.Dock=DockStyle.Top;heading.Height=29;heading.AutoSize=false;
        var intro=UiTheme.Label(subtitle,UiTheme.Caption,UiTheme.Muted);intro.Dock=DockStyle.Top;intro.Height=35;intro.AutoSize=false;
        var body=new FlowLayoutPanel{Dock=DockStyle.Fill,AutoScroll=true,FlowDirection=FlowDirection.TopDown,WrapContents=false,Padding=Padding.Empty,Margin=Padding.Empty,BackColor=UiTheme.Surface};
        void Fit(){foreach(Control item in body.Controls)item.Width=Math.Max(100,body.ClientSize.Width-body.Padding.Horizontal-item.Margin.Horizontal-(body.VerticalScroll.Visible?SystemInformation.VerticalScrollBarWidth:0)-3);}
        body.Resize+=(_,_)=>Fit();body.ControlAdded+=(_,_)=>Fit();
        panel.Controls.Add(body);panel.Controls.Add(intro);panel.Controls.Add(heading);
        return (panel,body);
    }
}
