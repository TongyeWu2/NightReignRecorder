using NightReignRecorder.Core;

namespace NightReignRecorder;

internal static class Program
{
    [STAThread]
    static void Main(string[] args)
    {
        if (args.Length>0 && args[0]=="--network-check") { Environment.Exit(BuiltinP2PProbe.Run(args)); return; }
        if (args.Contains(BuiltinP2PWorker.Option, StringComparer.Ordinal)) { Environment.Exit(BuiltinP2PWorker.Run(args)); return; }
        if (args.Contains("--friend-query", StringComparer.Ordinal))
        {
            int result = SteamFriendQuery.RunHelper(args);
            Environment.Exit(result);
            return;
        }
        ApplicationConfiguration.Initialize();
        string data = AppContext.BaseDirectory;
        int option = Array.IndexOf(args, "--data-dir");
        if (option >= 0 && option + 1 < args.Length) data = Path.GetFullPath(args[option + 1]);
        Directory.CreateDirectory(data);
        bool smoke = args.Contains("--smoke-test");
        using var mutex = new Mutex(false, "Local\\NightReignRecorder-" + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(data.ToUpperInvariant())))[..16]);
        bool acquired;
        try { acquired = mutex.WaitOne(0); } catch (AbandonedMutexException) { acquired = true; }
        if (!acquired) { MessageBox.Show("程序已经在后台运行，请双击系统托盘图标。", "黑夜君临队友记录"); return; }
        Application.ThreadException += (_, e) => Report(data, e.Exception);
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Report(data, e.ExceptionObject as Exception ?? new Exception("未知错误"));
        try { Application.Run(new MainForm(data, args.Contains("--minimized"), smoke)); }
        catch (Exception ex) { Report(data, ex); if (smoke) Environment.ExitCode = 1; }
        finally { mutex.ReleaseMutex(); }
    }
    static void Report(string data, Exception ex)
    {
        try { Directory.CreateDirectory(Path.Combine(data, "logs")); File.AppendAllText(Path.Combine(data, "logs", "errors.log"), DateTime.Now.ToString("O") + " " + ex + Environment.NewLine); } catch { }
        MessageBox.Show("程序遇到错误：" + ex.Message + "\n配置和黑名单不会被自动覆盖。详情见 logs\\errors.log。", "黑夜君临队友记录", MessageBoxButtons.OK, MessageBoxIcon.Error);
    }
}
