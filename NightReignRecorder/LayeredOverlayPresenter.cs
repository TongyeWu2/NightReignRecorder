using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace NightReignRecorder;

internal static class LayeredOverlayPresenter
{
    [StructLayout(LayoutKind.Sequential)] struct NativePoint { public int X, Y; public NativePoint(int x, int y) { X = x; Y = y; } }
    [StructLayout(LayoutKind.Sequential)] struct NativeSize { public int Width, Height; public NativeSize(int w, int h) { Width = w; Height = h; } }
    [StructLayout(LayoutKind.Sequential, Pack = 1)] struct Blend { public byte Operation, Flags, Alpha, Format; }
    [DllImport("user32.dll")] static extern IntPtr GetDC(IntPtr window);
    [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr window, IntPtr dc);
    [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr dc);
    [DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr obj);
    [DllImport("user32.dll", SetLastError = true)] static extern bool UpdateLayeredWindow(IntPtr window, IntPtr screen, ref NativePoint location, ref NativeSize size, IntPtr memory, ref NativePoint source, int key, ref Blend blend, int flags);
    public static int LastError { get; private set; }
    public static bool Present(IntPtr window, Point location, Bitmap image)
    {
        var screen = GetDC(IntPtr.Zero); if (screen == IntPtr.Zero) return false;
        var memory = CreateCompatibleDC(screen); IntPtr bitmap = IntPtr.Zero, previous = IntPtr.Zero;
        try
        {
            if (memory == IntPtr.Zero) return false;
            bitmap = image.GetHbitmap(Color.FromArgb(0)); previous = SelectObject(memory, bitmap);
            var target = new NativePoint(location.X, location.Y); var source = new NativePoint(0, 0); var size = new NativeSize(image.Width, image.Height);
            var blend = new Blend { Alpha = 255, Format = 1 };
            bool success = UpdateLayeredWindow(window, screen, ref target, ref size, memory, ref source, 0, ref blend, 2);
            LastError = success ? 0 : Marshal.GetLastWin32Error(); return success;
        }
        finally
        {
            if (previous != IntPtr.Zero) SelectObject(memory, previous);
            if (bitmap != IntPtr.Zero) DeleteObject(bitmap);
            if (memory != IntPtr.Zero) DeleteDC(memory); ReleaseDC(IntPtr.Zero, screen);
        }
    }
}
