
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Text;

namespace NightReignRecorder;

internal static class BadgePainter
{
    public static string DisplayText(string label)
    {
        var text=new StringBuilder();
        foreach(var rune in label.EnumerateRunes())
            if(rune.Value is not (>=0x1F000 and <=0x1FAFF) && rune.Value is not (0x26A0 or 0xFE0F or 0x200D)) text.Append(rune.ToString());
        return text.ToString().Trim();
    }
    public static Color Background(string text) => text.Contains("惊人的老人") ? Color.FromArgb(48,88,69)
        : text.Contains("神人") ? Color.FromArgb(99,61,57) : text.Contains("卡比") ? Color.FromArgb(104,86,35)
        : text.Contains("萌新") ? Color.FromArgb(52,73,101) : text.Contains("CE",StringComparison.OrdinalIgnoreCase) ? Color.FromArgb(83,64,101)
        : text=="《被挂》" ? Color.FromArgb(97,51,53) : UiTheme.Raised;
    static Color Foreground(string text) => text.Contains("惊人的老人") ? Color.FromArgb(199,230,211)
        : text.Contains("神人") || text=="《被挂》" ? Color.FromArgb(255,215,208)
        : text.Contains("卡比") ? Color.FromArgb(246,227,166) : text.Contains("萌新") ? Color.FromArgb(210,224,255)
        : text.Contains("CE",StringComparison.OrdinalIgnoreCase) ? Color.FromArgb(237,218,255) : UiTheme.Muted;
    static string Icon(string text) => text=="私密资料"?"lock-keyhole":text=="关闭评论区"?"message-square-off":text.StartsWith("小丑")?"drama":text.StartsWith("欢乐有趣")?"smile":"";
    static int Width(string text,Font font,int dpi)
    {
        using var bitmap=new Bitmap(1,1);bitmap.SetResolution(dpi,dpi);using var graphics=Graphics.FromImage(bitmap);
        int width=(int)Math.Ceiling(graphics.MeasureString(DisplayText(text),font,PointF.Empty,StringFormat.GenericTypographic).Width);
        return width+(int)Math.Round((Icon(text).Length>0?35:18)*dpi/96d);
    }
    public static int Height(Font font,IReadOnlyList<string> labels,int width,int dpi=96)
    {
        if(labels.Count==0||width<1)return 0;int x=0,lines=1,gap=(int)(5*dpi/96d);
        foreach(var label in labels){int w=Math.Min(width,Width(label,font,dpi));if(x>0&&x+w>width){x=0;lines++;}x+=w+gap;}
        return lines*(int)Math.Round(25*dpi/96d);
    }
    public static void Draw(Graphics graphics,Font font,IReadOnlyList<string> labels,Point origin,int width,int dpi=96)
    {
        if(width<1)return;int x=origin.X,y=origin.Y;
        int S(int value)=>(int)Math.Round(value*dpi/96d);
        foreach(string raw in labels)
        {
            string text=DisplayText(raw);int w=Math.Min(width,Width(raw,font,dpi));
            if(x>origin.X&&x+w>origin.X+width){x=origin.X;y+=S(25);}
            var rect=new Rectangle(x,y,w,S(21));using var shape=UiTheme.Shape(rect,S(2));
            using var background=new SolidBrush(Background(raw));graphics.FillPath(background,shape);
            if(raw=="《被挂》"){using var pen=new Pen(Color.FromArgb(154,92,83));graphics.DrawPath(pen,shape);}
            int cursor=x+S(7);string icon=Icon(raw);if(icon.Length>0){UiIcons.Draw(graphics,icon,new(cursor,y+S(4),S(13),S(13)),Foreground(raw));cursor+=S(19);}
            using var ink=new SolidBrush(Foreground(raw));using var format=new StringFormat(StringFormat.GenericTypographic){FormatFlags=StringFormatFlags.NoWrap};
            var state=graphics.Save();graphics.SetClip(rect);graphics.DrawString(text,font,ink,new PointF(cursor,y+(S(21)-font.GetHeight(graphics))/2),format);graphics.Restore(state);
            x+=w+S(5);
        }
    }
}
