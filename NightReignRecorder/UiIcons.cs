
using System.Reflection;
using System.Xml;
using Svg;

namespace NightReignRecorder;

internal static class UiIcons
{
    static readonly Dictionary<string,Bitmap> cache=[];
    public static Bitmap Get(string name,int pixels,Color color)
    {
        string key=name+"|"+pixels+"|"+color.ToArgb();
        if(cache.TryGetValue(key,out var found)) return found;
        string resource="NightReignRecorder.Assets.Icons."+name+".svg";
        using var stream=Assembly.GetExecutingAssembly().GetManifestResourceStream(resource)
            ?? Assembly.GetExecutingAssembly().GetManifestResourceStream("NightReignRecorder.Assets.Icons.info.svg")
            ?? throw new InvalidOperationException("图标资源缺失。");
        using var reader=new StreamReader(stream);
        string svg=reader.ReadToEnd().Replace("currentColor",ColorTranslator.ToHtml(color));
        // All input is embedded, pinned Lucide artwork; no external SVG or web resources are loaded.
        var document=SvgDocument.FromSvg<SvgDocument>(svg);
        var image=document.Draw(pixels,pixels) ?? new Bitmap(pixels,pixels);
        cache[key]=image; return image;
    }

    static readonly Lazy<Icon> applicationIcon=new(CreateApplicationIcon);
    public static Icon ApplicationIcon=>applicationIcon.Value;
    static Icon CreateApplicationIcon()
    {
        using var image=new Bitmap(64,64);
        using(var g=Graphics.FromImage(image))
        {
            g.SmoothingMode=System.Drawing.Drawing2D.SmoothingMode.AntiAlias;g.Clear(Color.Transparent);
            using var shape=UiTheme.Shape(new Rectangle(0,0,63,63),10);using var background=new SolidBrush(UiTheme.Surface);g.FillPath(background,shape);
            Draw(g,"moon",new Rectangle(13,13,38,38),UiTheme.Accent);
        }
        IntPtr handle=image.GetHicon();
        try{return (Icon)Icon.FromHandle(handle).Clone();}
        finally{DestroyIcon(handle);}
    }
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool DestroyIcon(IntPtr handle);

    public static void Draw(Graphics graphics,string name,Rectangle bounds,Color color) => graphics.DrawImage(Get(name,Math.Max(1,bounds.Width),color),bounds);
}
