using System.Drawing.Drawing2D;
using System.Globalization;

namespace NightReignRecorder;

internal static class BadgePainter
{
    const int Line = 25;
    static readonly Dictionary<string, int> widths = [];
    static IEnumerable<(string Text, bool Emoji)> Runs(string value)
    {
        var elements = StringInfo.GetTextElementEnumerator(value);
        string current = ""; bool role = false;
        while (elements.MoveNext())
        {
            string element = elements.GetTextElement();
            bool emoji = element.Any(char.IsSurrogate) || CharUnicodeInfo.GetUnicodeCategory(element, 0) == UnicodeCategory.OtherSymbol;
            if (current.Length > 0 && emoji != role) { yield return (current, role); current = ""; }
            role = emoji; current += element;
        }
        if (current.Length > 0) yield return (current, role);
    }
    static int Width(string text, Font font)
    {
        string key = font.Name + "|" + font.SizeInPoints + "|" + text;
        if (widths.TryGetValue(key, out int found)) return found;
        using var bitmap = new Bitmap(1, 1); using var graphics = Graphics.FromImage(bitmap);
        using var emoji = new Font("Segoe UI Emoji", font.SizeInPoints, FontStyle.Regular);
        float size = Runs(text).Sum(r => graphics.MeasureString(r.Text, r.Emoji ? emoji : font, PointF.Empty, StringFormat.GenericTypographic).Width);
        int result = (int)Math.Ceiling(size) + 16;
        if (widths.Count >= 512) widths.Clear(); widths[key] = result; return result;
    }
    public static Color Background(string text) => text.Contains("惊人的老人") ? Color.FromArgb(99, 173, 119)
        : text.Contains("神人") ? Color.FromArgb(218, 76, 49)
        : text.Contains("卡比") ? Color.FromArgb(236, 194, 43)
        : text.Contains("萌新") ? Color.FromArgb(75, 113, 238)
        : text.Contains("CE", StringComparison.OrdinalIgnoreCase) ? Color.FromArgb(145, 68, 220)
        : text == "《被挂》" ? Color.FromArgb(184, 50, 67) : Color.FromArgb(92, 108, 128);
    public static int Height(Font font, IReadOnlyList<string> labels, int width)
    {
        if (labels.Count == 0) return 0;
        int x = 0, lines = 1;
        foreach (var label in labels)
        {
            int w = Math.Min(width, Width(label, font));
            if (x > 0 && x + w > width) { x = 0; lines++; }
            x += w + 5;
        }
        return lines * Line;
    }
    public static void Draw(Graphics graphics, Font font, IReadOnlyList<string> labels, Point origin, int width)
    {
        int x = origin.X, y = origin.Y;
        using var emoji = new Font("Segoe UI Emoji", font.SizeInPoints, FontStyle.Regular);
        foreach (string label in labels)
        {
            int w = Math.Min(width, Width(label, font));
            if (x > origin.X && x + w > origin.X + width) { x = origin.X; y += Line; }
            var rect = new Rectangle(x, y, w, 21);
            using var shape = new GraphicsPath();
            shape.AddArc(rect.X, rect.Y, 4, 4, 180, 90); shape.AddArc(rect.Right - 4, rect.Y, 4, 4, 270, 90);
            shape.AddArc(rect.Right - 4, rect.Bottom - 4, 4, 4, 0, 90); shape.AddArc(rect.X, rect.Bottom - 4, 4, 4, 90, 90); shape.CloseFigure();
            using var background = new SolidBrush(Background(label)); graphics.FillPath(background, shape);
            var state = graphics.Save(); graphics.SetClip(rect);
            float cursor = x + 8;
            foreach (var run in Runs(label))
            {
                var face = run.Emoji ? emoji : font;
                var size = graphics.MeasureString(run.Text, face, PointF.Empty, StringFormat.GenericTypographic);
                graphics.DrawString(run.Text, face, Brushes.White, new PointF(cursor, y + (21 - face.GetHeight(graphics)) / 2), StringFormat.GenericTypographic);
                cursor += size.Width;
            }
            graphics.Restore(state); x += w + 5;
        }
    }
}
