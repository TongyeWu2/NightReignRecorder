using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text.RegularExpressions;
using System.Windows.Automation;
using NightReignRecorder.Core;

namespace NightReignRecorder;

internal static class P2PTelemetryAdapter
{
    // Official nightreign release: MainWindow.xaml/dataGridSession only.
    // Read public accessibility values; never realize, scroll, focus, or invoke controls.
    // No values survive a Read call: an inaccessible or missing row stays unknown.
    static string lastStatus = "尚未读取 SteamP2PInfo 延迟";
    public static string LastStatus => Volatile.Read(ref lastStatus);

    public static Dictionary<string, PeerTelemetry> Read(string[] ids)
    {
        var result = new Dictionary<string, PeerTelemetry>(StringComparer.Ordinal);
        var requested = ids.Where(SteamIds.Valid).ToHashSet(StringComparer.Ordinal);
        if (requested.Count == 0)
        {
            Volatile.Write(ref lastStatus, "等待当前队友 SteamID");
            return result;
        }

        bool foundProcess = false, foundGrid = false, foundRow = false, inaccessible = false;
        foreach (var process in Process.GetProcessesByName("SteamP2PInfo"))
        {
            using (process)
            {
                foundProcess = true;
                try
                {
                    // Enumerate this tool's top-level windows, because its overlay is
                    // a separate HWND and must never be treated as the session table.
                    var windows = WindowsForProcess(process.Id);
                    foreach (AutomationElement window in windows)
                    {
                        if (window.Current.ProcessId != process.Id) continue;
                        var grid = window.FindFirst(TreeScope.Descendants,
                            new PropertyCondition(AutomationElement.AutomationIdProperty, "dataGridSession"));
                        if (grid == null) continue;
                        foundGrid = true;
                        var rows = grid.FindAll(TreeScope.Children,
                            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.DataItem));
                        foreach (AutomationElement row in rows.Cast<AutomationElement>().Take(50))
                        {
                            try
                            {
                                var cells = ReadCells(row, grid);
                                var steamCell = cells.FirstOrDefault(c => c.Field == Field.SteamId);
                                var id = NormalizeSteamId(steamCell?.Text);
                                if (id == null || !requested.Contains(id)) continue;
                                foundRow = true;
                                var ping = Number(cells.FirstOrDefault(c => c.Field == Field.Ping)?.Text, 10000, integer: true);
                                var hours = Number(cells.FirstOrDefault(c => c.Field == Field.Hours)?.Text, 999999);
                                var quality = Number(cells.FirstOrDefault(c => c.Field == Field.Quality)?.Text, 1);
                                // The original refreshes its entire row collection every
                                // second. Recheck identity so a recycled row cannot mix peers.
                                if (NormalizeSteamId(ReadText(steamCell!.Element)) != id) continue;
                                if (ping == null && hours == null && quality == null) continue;
                                result[id] = new(id, ping, hours, quality,
                                    "SteamP2PInfo 会话信息", DateTime.UtcNow);
                            }
                            catch (Exception ex) when (Unavailable(ex)) { inaccessible = true; }
                        }
                    }
                }
                catch (Exception ex) when (Unavailable(ex)) { inaccessible = true; }
            }
        }

        string status = result.Values.Any(p => p.PingMs.HasValue) ? "已读取 SteamP2PInfo 当前队友延迟"
            : result.Count > 0 ? "已读取队友信息；SteamP2PInfo 尚未测得延迟"
            : !foundProcess ? "SteamP2PInfo 未运行；延迟未知"
            : !IsAdministrator() && (inaccessible || !foundGrid)
                ? "需要以管理员身份运行记录器，才能读取 SteamP2PInfo 延迟"
            : inaccessible ? "SteamP2PInfo 界面不可读取；延迟未知"
            : !foundGrid ? "未找到 SteamP2PInfo 会话信息表；延迟未知"
            : !foundRow ? "SteamP2PInfo 尚无当前队友；请附加游戏并进入新的联机局"
            : "SteamP2PInfo 尚未测得当前队友延迟";
        Volatile.Write(ref lastStatus, status);
        return result;
    }

    // Include the tool's hidden/tray host without showing or focusing it.
    // Desktop UIA discovery may omit it; a verified HWND can still expose WPF peers.
    static List<AutomationElement> WindowsForProcess(int processId)
    {
        var result = new List<AutomationElement>();
        EnumWindows((window, _) =>
        {
            GetWindowThreadProcessId(window, out uint owner);
            if (owner != processId) return true;
            try
            {
                GetWindowThreadProcessId(window, out uint checkedOwner);
                if (checkedOwner != processId) return true;
                var element = AutomationElement.FromHandle(window);
                if (element.Current.ProcessId == processId) result.Add(element);
            }
            catch (Exception ex) when (Unavailable(ex)) { }
            return true;
        }, IntPtr.Zero);
        return result;
    }
    delegate bool EnumerateWindow(IntPtr window, IntPtr context);
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumerateWindow callback, IntPtr context);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);

    enum Field { Unknown, SteamId, Ping, Hours, Quality }
    sealed record Cell(AutomationElement Element, Field Field, string Text);

    static List<Cell> ReadCells(AutomationElement row, AutomationElement grid)
    {
        var result = new List<Cell>();
        bool officialLayout = grid.TryGetCurrentPattern(GridPattern.Pattern, out var gridPattern)
            && ((GridPattern)gridPattern).Current.ColumnCount == 5;
        foreach (AutomationElement cell in row.FindAll(TreeScope.Children, Condition.TrueCondition))
        {
            if (!cell.TryGetCurrentPattern(GridItemPattern.Pattern, out var pattern)) continue;
            var info = ((GridItemPattern)pattern).Current;
            if (!info.ContainingGrid.Equals(grid)) continue;
            Field field = Field.Unknown;
            if (cell.TryGetCurrentPattern(TableItemPattern.Pattern, out var tablePattern))
            {
                var headers = ((TableItemPattern)tablePattern).Current.GetColumnHeaderItems();
                foreach (var header in headers)
                {
                    field = HeaderField(header.Current.Name);
                    if (field != Field.Unknown) break;
                }
            }
            // Known source column indexes, not display order. MainWindow.xaml
            // declares Name, SteamID, PlaytimeText, PingText, QualityText.
            if (field == Field.Unknown && officialLayout)
                field = info.Column switch
                {
                    1 => Field.SteamId, 2 => Field.Hours,
                    3 => Field.Ping, 4 => Field.Quality, _ => Field.Unknown
                };
            if (field != Field.Unknown) result.Add(new(cell, field, ReadText(cell)));
        }
        return result;
    }

    static Field HeaderField(string header)
    {
        var text = Regex.Replace(header.Trim(), @"\s+", " ");
        if (text.Equals("Steam ID", StringComparison.OrdinalIgnoreCase) || text.Equals("SteamID", StringComparison.OrdinalIgnoreCase)) return Field.SteamId;
        if (text.Equals("Ping", StringComparison.OrdinalIgnoreCase) || text is "延迟") return Field.Ping;
        if (text.Equals("Playtime", StringComparison.OrdinalIgnoreCase) || text is "游玩时长" or "时长") return Field.Hours;
        if (text.Equals("Connection Quality", StringComparison.OrdinalIgnoreCase) || text.Equals("Quality", StringComparison.OrdinalIgnoreCase) || text is "连接质量") return Field.Quality;
        return Field.Unknown;
    }

    static string ReadText(AutomationElement element)
    {
        if (element.TryGetCurrentPattern(ValuePattern.Pattern, out var value))
        {
            var text = ((ValuePattern)value).Current.Value;
            if (!string.IsNullOrWhiteSpace(text)) return text.Trim();
        }
        // A WPF cell's Name may describe its data object rather than the
        // displayed text. Prefer its actual direct text child when available.
        var child = element.FindFirst(TreeScope.Children,
            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Text));
        return (child?.Current.Name ?? element.Current.Name ?? "").Trim();
    }

    static string? NormalizeSteamId(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        value = value.Trim();
        if (SteamIds.Valid(value)) return value;
        var match = Regex.Match(value, @"^\[U:1:(\d{1,10})\]$", RegexOptions.CultureInvariant);
        return match.Success && uint.TryParse(match.Groups[1].Value, out var account) && account != 0
            ? SteamIds.FromAccount(account) : null;
    }

    static double? Number(string? text, double max, bool integer = false)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        text = text.Trim().TrimEnd('h', 'H').Trim();
        if (text is "--" or "—" or "-" || !Regex.IsMatch(text, @"^\d[\d\s\u00a0\u202f.,]*$")) return null;
        text = Regex.Replace(text, @"[\s\u00a0\u202f]", "");
        // Official PingText is N0, while hours/quality use one/two decimal
        // places. Accept dot/comma decimal cultures without guessing from names.
        if (integer) text = text.Replace(",", "").Replace(".", "");
        else if (text.Contains(',') && text.Contains('.'))
        {
            char decimalMark = text.LastIndexOf(',') > text.LastIndexOf('.') ? ',' : '.';
            text = decimalMark == ',' ? text.Replace(".", "").Replace(',', '.') : text.Replace(",", "");
        }
        else if (text.Contains(',')) text = text.Replace(',', '.');
        return double.TryParse(text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var value)
            && double.IsFinite(value) && value >= 0 && value <= max ? value : null;
    }

    static bool IsAdministrator()
    {
        using var identity = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
    }

    static bool Unavailable(Exception ex) => ex is InvalidOperationException
        or ElementNotAvailableException or UnauthorizedAccessException or Win32Exception
        or COMException or NotSupportedException or System.Security.SecurityException;
}
