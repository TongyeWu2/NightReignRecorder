
using System.Drawing.Drawing2D;

namespace NightReignRecorder;

internal sealed class SlateButton : Button
{
    readonly System.Windows.Forms.Timer transition=new() { Interval=16 };
    float hover, target; bool pressed;
    public string IconName { get; set; } = "";
    public bool Primary { get; set; }
    public bool Quiet { get; set; }
    public bool Selected { get; set; }
    public bool AlignLeft { get; set; }
    public SlateButton()
    {
        SetStyle(ControlStyles.UserPaint|ControlStyles.AllPaintingInWmPaint|ControlStyles.OptimizedDoubleBuffer|ControlStyles.ResizeRedraw,true);
        FlatStyle=FlatStyle.Flat; Font=UiTheme.Small; Cursor=Cursors.Hand; Height=36; TabStop=true;
        transition.Tick+=(_,_)=>{hover+=(target-hover)*.25f;if(Math.Abs(target-hover)<.02f){hover=target;transition.Stop();}Invalidate();};
        MouseEnter+=(_,_)=>{target=1;transition.Start();}; MouseLeave+=(_,_)=>{target=0;pressed=false;transition.Start();};
        MouseDown+=(_,_)=>{pressed=true;Invalidate();}; MouseUp+=(_,_)=>{pressed=false;Invalidate();};
        GotFocus+=(_,_)=>Invalidate(); LostFocus+=(_,_)=>Invalidate(); EnabledChanged+=(_,_)=>{Cursor=Enabled?Cursors.Hand:Cursors.Default;Invalidate();};
    }
    public override Size GetPreferredSize(Size proposedSize)
    {
        var measured=TextRenderer.MeasureText(Text,Font,Size.Empty,TextFormatFlags.NoPadding);
        int s=UiTheme.Scale(this,1);return new(measured.Width+(IconName.Length>0?24:0)*s+28*s,UiTheme.Scale(this,36));
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        var g=e.Graphics;g.SmoothingMode=SmoothingMode.AntiAlias;
        var parent=Parent?.BackColor??UiTheme.Background;g.Clear(parent);
        Color basis=Primary?UiTheme.Accent:Selected?UiTheme.Active:Quiet?parent:UiTheme.Surface;
        Color over=Primary?Color.FromArgb(177,203,255):UiTheme.Raised;
        float amount=pressed ? .95f : hover*.8f;
        Color fill=Color.FromArgb((int)(basis.R+(over.R-basis.R)*amount),(int)(basis.G+(over.G-basis.G)*amount),(int)(basis.B+(over.B-basis.B)*amount));
        if(!Enabled)fill=UiTheme.Surface;
        Color foreground=!Enabled?Color.FromArgb(99,109,123):Primary?UiTheme.AccentInk:Selected?UiTheme.Accent:Quiet?UiTheme.Muted:UiTheme.Text;
        int scale=UiTheme.Scale(this,1);var bounds=new Rectangle(scale,scale,Width-2*scale-1,Height-2*scale-1);
        using var shape=UiTheme.Shape(bounds,UiTheme.Scale(this,4));using var brush=new SolidBrush(fill);g.FillPath(brush,shape);
        if(!Quiet||Selected||hover>.1f){using var pen=new Pen(Selected?Color.FromArgb(70,94,130):Primary?UiTheme.Accent:UiTheme.Border);g.DrawPath(pen,shape);}
        var textSize=TextRenderer.MeasureText(Text,Font,Size.Empty,TextFormatFlags.NoPadding);
        int icon=UiTheme.Scale(this,16),gap=IconName.Length>0&&Text.Length>0?UiTheme.Scale(this,8):0;
        int contentWidth=textSize.Width+(IconName.Length>0?icon+gap:0);
        int x=AlignLeft?UiTheme.Scale(this,13):Math.Max(UiTheme.Scale(this,8),(Width-contentWidth)/2);
        if(IconName.Length>0){UiIcons.Draw(g,IconName,new(x,(Height-icon)/2,icon,icon),foreground);x+=icon+gap;}
        if(Text.Length>0)TextRenderer.DrawText(g,Text,Font,new Rectangle(x,0,Math.Max(1,Width-x-UiTheme.Scale(this,8)),Height),foreground,TextFormatFlags.VerticalCenter|TextFormatFlags.Left|TextFormatFlags.EndEllipsis|TextFormatFlags.NoPadding);
        if(Focused&&ShowFocusCues){using var focus=new Pen(UiTheme.Accent,UiTheme.Scale(this,1));var inset=Rectangle.Inflate(bounds,-UiTheme.Scale(this,3),-UiTheme.Scale(this,3));using var ring=UiTheme.Shape(inset,UiTheme.Scale(this,2));g.DrawPath(focus,ring);}
    }
    protected override void Dispose(bool disposing){if(disposing)transition.Dispose();base.Dispose(disposing);}
}
internal class SlatePanel : Panel
{
    public Color Fill { get; set; } = UiTheme.Surface;
    public bool ShowBorder { get; set; } = true;
    public SlatePanel(){DoubleBuffered=true;ResizeRedraw=true;BackColor=UiTheme.Surface;}
    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.SmoothingMode=SmoothingMode.AntiAlias;e.Graphics.Clear(Parent?.BackColor??UiTheme.Background);
        var bounds=new Rectangle(0,0,Width-1,Height-1);using var path=UiTheme.Shape(bounds,UiTheme.Scale(this,4));
        using var brush=new SolidBrush(Fill);e.Graphics.FillPath(brush,path);
        if(ShowBorder){using var pen=new Pen(UiTheme.Border);e.Graphics.DrawPath(pen,path);}base.OnPaint(e);
    }
}
internal sealed class OverlayPreviewControl : Control
{
    public Func<Bitmap>? Render { get; set; }
    public OverlayPreviewControl(){DoubleBuffered=true;BackColor=UiTheme.Surface;MinimumSize=new(100,180);}
    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.Clear(BackColor);if(Render==null)return;
        using var bitmap=Render();if(bitmap.Width==0||bitmap.Height==0)return;
        double ratio=Math.Min((double)Width/bitmap.Width,(double)Height/bitmap.Height);
        int w=(int)(bitmap.Width*ratio),h=(int)(bitmap.Height*ratio);
        e.Graphics.InterpolationMode=InterpolationMode.HighQualityBicubic;e.Graphics.DrawImage(bitmap,new Rectangle((Width-w)/2,0,w,h));
    }
}
