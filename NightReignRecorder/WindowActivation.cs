using System.Runtime.InteropServices;

namespace NightReignRecorder;

/// <summary>Used only after an explicit user request to edit a review.</summary>
internal static class WindowActivation
{
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr window);
    [DllImport("user32.dll")] static extern bool IsWindow(IntPtr window);

    public static void Present(Form form, Control? input)
    {
        if (form.IsDisposed || !form.Visible) return;
        form.WindowState = FormWindowState.Normal;
        // The no-activate reminder can be clicked while the game still owns focus.
        // Keep the requested editor above that game for the lifetime of this dialog.
        form.TopMost = true;
        form.BringToFront();
        form.Activate();
        SetForegroundWindow(form.Handle);
        if (input is { IsDisposed: false, CanFocus: true }) { input.Select(); input.Focus(); }
    }

    public static void Restore(IntPtr previous)
    {
        if (previous != IntPtr.Zero && IsWindow(previous)) SetForegroundWindow(previous);
    }
}
