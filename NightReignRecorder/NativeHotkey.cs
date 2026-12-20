using System.Runtime.InteropServices;

namespace NightReignRecorder;

internal static class NativeHotkey
{
    [DllImport("user32.dll", SetLastError = true)] public static extern bool RegisterHotKey(IntPtr window, int id, uint modifiers, uint key);
    [DllImport("user32.dll", SetLastError = true)] public static extern bool UnregisterHotKey(IntPtr window, int id);
    public const int Message = 0x0312, Id = 14261;
    public const uint NoRepeat = 0x4000;
    public static string Display(int key, uint mods)
    {
        var s = ((mods & 2) != 0 ? "Ctrl + " : "") + ((mods & 1) != 0 ? "Alt + " : "") + ((mods & 4) != 0 ? "Shift + " : "");
        return s + (key == 0xDC ? "\\" : ((Keys)key).ToString());
    }
}
