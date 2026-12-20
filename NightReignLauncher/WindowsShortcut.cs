using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;

namespace NightReignLauncher;

internal static class WindowsShortcut
{
    [ComImport, Guid("00021401-0000-0000-C000-000000000046")]
    class ShellLink { }

    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("000214F9-0000-0000-C000-000000000046")]
    interface IShellLinkW
    {
        void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder path, int count, IntPtr findData, uint flags);
        void GetIDList(out IntPtr list);
        void SetIDList(IntPtr list);
        void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder value, int count);
        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string value);
        void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder value, int count);
        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string value);
        void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder value, int count);
        void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string value);
        void GetHotkey(out short value);
        void SetHotkey(short value);
        void GetShowCmd(out int value);
        void SetShowCmd(int value);
        void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder value, int count, out int index);
        void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string value, int index);
        void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string value, uint reserved);
        void Resolve(IntPtr window, uint flags);
        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string value);
    }

    public static void Create(string path, string target, string arguments, string? icon, string description = "启动队友记录、SteamP2PInfo 和黑夜君临")
    {
        object obj = new ShellLink();
        try
        {
            var link = (IShellLinkW)obj;
            link.SetPath(target);
            link.SetArguments(arguments);
            link.SetWorkingDirectory(Path.GetDirectoryName(target)!);
            link.SetDescription(description);
            link.SetShowCmd(1);
            if (icon != null && File.Exists(icon)) link.SetIconLocation(icon, 0);
            ((IPersistFile)obj).Save(Path.GetFullPath(path), true);
        }
        finally { Marshal.FinalReleaseComObject(obj); }
        obj = new ShellLink();
        try
        {
            ((IPersistFile)obj).Load(Path.GetFullPath(path), 0);
            var link = (IShellLinkW)obj; var actualPath = new StringBuilder(32768); var actualArgs = new StringBuilder(32768);
            link.GetPath(actualPath, actualPath.Capacity, IntPtr.Zero, 4);
            link.GetArguments(actualArgs, actualArgs.Capacity);
            if (!string.Equals(actualPath.ToString(), target, StringComparison.OrdinalIgnoreCase) || actualArgs.ToString() != arguments)
                throw new IOException("快捷方式保存后的路径验证失败。");
        }
        finally { Marshal.FinalReleaseComObject(obj); }
    }
}
