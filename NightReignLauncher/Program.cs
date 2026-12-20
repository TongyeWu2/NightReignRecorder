using System.Diagnostics;
using System.Security.Principal;
using System.Text.Json;

namespace NightReignLauncher;

internal sealed record LaunchPlan(string Recorder, string Tool, string Steam, int AppId,
    bool StartRecorder, bool StartTool, bool StartGame, bool ToolsOnly, bool ElevationRequired);

internal static class Program
{
    const int GameAppId = 2622380;

    [STAThread]
    static int Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        string? checkOutput = null;
        var recorder = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "NightReignRecorder", "NightReignRecorder.exe"));
        var config = Path.Combine(Path.GetDirectoryName(recorder)!, "config.json");
        string tool = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "NightReign", "SteamP2PInfo", "SteamP2PInfo.exe");
        string steamDirectory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Steam");

        try
        {
            // Shortcut creation and --check must never request elevation or launch anything.
            if (args.Length >= 2 && args[0] is "--create-shortcut" or "--create-recorder-shortcut")
            {
                bool recorderShortcut = args[0] == "--create-recorder-shortcut";
                if (args.Length > 3 || recorderShortcut && args.Length != 2) throw new ArgumentException("快捷方式参数无效。");
                var target = Path.Combine(AppContext.BaseDirectory, "NightReignLauncher.exe");
                var shortcutArgs = recorderShortcut ? "--tools-only" : args.Length == 3 ? "--check \"" + Path.GetFullPath(args[2]) + "\"" : "";
                WindowsShortcut.Create(args[1], target, shortcutArgs,
                    Path.Combine(steamDirectory, "steamapps", "common", "ELDEN RING NIGHTREIGN", "Game", "nightreign.exe"),
                    recorderShortcut ? "启动队友记录和 SteamP2PInfo" : "启动队友记录、SteamP2PInfo 和黑夜君临");
                return 0;
            }
            bool toolsOnly = false;
            for (int i = 0; i < args.Length; i++)
            {
                if (args[i] == "--tools-only" && !toolsOnly) toolsOnly = true;
                else if (args[i] == "--check" && checkOutput == null && i + 1 < args.Length)
                    checkOutput = Path.GetFullPath(args[++i]);
                else throw new ArgumentException("启动参数无效。支持 --tools-only 和 --check 文件路径。");
            }
            if (File.Exists(config))
            {
                using var json = JsonDocument.Parse(File.ReadAllText(config));
                if (json.RootElement.TryGetProperty("ToolPath", out var toolPath) && !string.IsNullOrWhiteSpace(toolPath.GetString())) tool = toolPath.GetString()!;
                if (json.RootElement.TryGetProperty("SteamPath", out var steamPath) && !string.IsNullOrWhiteSpace(steamPath.GetString())) steamDirectory = steamPath.GetString()!;
            }
            var plan = new LaunchPlan(recorder, tool, Path.Combine(steamDirectory, "steam.exe"), GameAppId,
                !Running("NightReignRecorder"), File.Exists(tool) && !Running(Path.GetFileNameWithoutExtension(tool)),
                !toolsOnly && !Running("nightreign"), toolsOnly, !IsAdministrator());
            foreach (var path in toolsOnly ? new[] { plan.Recorder } : new[] { plan.Recorder, plan.Steam })
                if (!File.Exists(path)) throw new FileNotFoundException("找不到启动文件，请检查程序位置：", path);

            if (checkOutput != null)
            {
                File.WriteAllText(checkOutput, JsonSerializer.Serialize(plan, new JsonSerializerOptions { WriteIndented = true }));
                return 0;
            }
            if (!File.Exists(plan.Tool)) throw new FileNotFoundException("找不到 SteamP2PInfo，请在记录工具设置中修改路径：", plan.Tool);

            if (plan.ElevationRequired)
            {
                // One ordinary Windows UAC prompt grants both tools the same integrity level.
                // Never accept or bypass that prompt, and never restart an existing game.
                var start = new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "NightReignLauncher.exe"))
                {
                    Verb = "runas", UseShellExecute = true, WorkingDirectory = AppContext.BaseDirectory
                };
                if (toolsOnly) start.ArgumentList.Add("--tools-only");
                try { using var elevated = Process.Start(start); }
                catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223) { return 0; }
                return 0;
            }

            using var mutex = new Mutex(true, "Local\\NightReignOneClickLauncher", out var acquired);
            if (!acquired) return 0;
            var errors = new List<string>();
            RunStep(() =>
            {
                if (!plan.StartRecorder) return;
                using var process = Process.Start(new ProcessStartInfo(plan.Recorder)
                {
                    Arguments = "--minimized", WorkingDirectory = Path.GetDirectoryName(plan.Recorder)!, UseShellExecute = false
                });
                WaitForProcess("NightReignRecorder", 5000);
            }, "队友记录工具", errors);
            RunStep(() =>
            {
                if (!plan.StartTool) return;
                // Direct creation inherits this already elevated token: no second UAC prompt.
                using var process = Process.Start(new ProcessStartInfo(plan.Tool)
                {
                    UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(plan.Tool)!
                });
                WaitForProcess(Path.GetFileNameWithoutExtension(plan.Tool), 10000);
            }, "SteamP2PInfo", errors);
            RunStep(() =>
            {
                if (!plan.StartGame) return;
                // Steam chooses the game's normal protected launch entry point.
                using var process = Process.Start(new ProcessStartInfo(plan.Steam)
                {
                    Arguments = "-applaunch " + plan.AppId,
                    UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(plan.Steam)!
                });
            }, "黑夜君临", errors);

            if (errors.Count > 0)
            {
                MessageBox.Show("部分程序未能启动：\n\n" + string.Join("\n\n", errors), "黑夜君临一键启动", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return 1;
            }
            return 0;
        }
        catch (Exception ex)
        {
            if (args.Length >= 2 && args[0] is "--create-shortcut" or "--create-recorder-shortcut")
            { File.WriteAllText(Path.GetFullPath(args[1]) + ".error.txt", ex.ToString()); return 1; }
            if (checkOutput != null)
            { File.WriteAllText(checkOutput, "ERROR: " + ex); return 1; }
            MessageBox.Show(ex.Message + (ex is FileNotFoundException f ? "\n" + f.FileName : ""), "黑夜君临一键启动", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 1;
        }
    }

    static bool IsAdministrator()
    {
        using var identity = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
    }
    static bool Running(string name)
    {
        var processes = Process.GetProcessesByName(name);
        try { return processes.Length > 0; }
        finally { foreach (var process in processes) process.Dispose(); }
    }
    static void WaitForProcess(string name, int timeout)
    {
        var until = Environment.TickCount64 + timeout;
        while (Environment.TickCount64 < until)
        {
            if (Running(name)) return;
            Thread.Sleep(200);
        }
        throw new IOException("启动后未检测到进程，请检查程序或权限提示。");
    }
    static void RunStep(Action action, string label, List<string> errors)
    {
        try { action(); }
        catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223)
        { errors.Add(label + "：管理员权限提示被取消。"); }
        catch (Exception ex) { errors.Add(label + "：" + ex.Message); }
    }
}
