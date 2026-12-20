using System.Diagnostics;
using System.Text.RegularExpressions;
using System.Windows.Automation;
using NightReignRecorder.Core;

namespace NightReignRecorder;

internal static class PeerTelemetryReader
{
    // Public Windows accessibility tree only. No process memory, network injection or game handles.
    public static Dictionary<string, PeerTelemetry> Read(string[] ids)
    {
        var result = new Dictionary<string, PeerTelemetry>();
        foreach (var process in Process.GetProcessesByName("SteamP2PInfo"))
        {
            using (process)
            {
                try
                {
                    if (process.MainWindowHandle == IntPtr.Zero) continue;
                    var root = AutomationElement.FromHandle(process.MainWindowHandle);
                    var headers = root.FindAll(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.HeaderItem))
                        .Cast<AutomationElement>().Select(e => e.Current.Name).ToArray();
                    var rows = root.FindAll(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.DataItem));
                    foreach (AutomationElement row in rows.Cast<AutomationElement>().Take(50))
                    {
                        var cells = row.FindAll(TreeScope.Descendants, Condition.TrueCondition).Cast<AutomationElement>().Take(200).ToArray();
                        var values = new Dictionary<string, string>();
                        var allText = new List<string> { row.Current.Name };
                        foreach (var cell in cells)
                        {
                            var text = cell.TryGetCurrentPattern(ValuePattern.Pattern, out var vp) ? ((ValuePattern)vp).Current.Value : cell.Current.Name;
                            allText.Add(text);
                            if (cell.TryGetCurrentPattern(GridItemPattern.Pattern, out var gp))
                            {
                                var column = ((GridItemPattern)gp).Current.Column;
                                if (column >= 0 && column < headers.Length) values[headers[column]] = text;
                            }
                        }
                        string joined = string.Join(" | ", allText);
                        var matching = ids.Where(id => Regex.IsMatch(joined, @"(?<!\d)" + id + @"(?!\d)")).ToArray();
                        if (matching.Length != 1) continue;
                        string Field(params string[] tokens) => values.FirstOrDefault(p => tokens.Any(t => p.Key.Contains(t, StringComparison.OrdinalIgnoreCase))).Value ?? "";
                        double? Number(string value, double max)
                        {
                            var m = Regex.Match(value.Replace(",", ""), @"\d+(?:\.\d+)?");
                            return m.Success && double.TryParse(m.Value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var number) && number <= max ? number : null;
                        }
                        var ping = Number(Field("Ping", "延迟"), 10000);
                        var hours = Number(Field("游玩时长", "Playtime", "时长"), 999999);
                        var quality = Number(Field("质量", "Quality"), 1);
                        if (ping == null && hours == null && quality == null) continue;
                        result[matching[0]] = new(matching[0], ping, hours, quality, "SteamP2PInfo 界面", DateTime.UtcNow);
                    }
                }
                catch (Exception ex) when (ex is InvalidOperationException or ElementNotAvailableException or UnauthorizedAccessException or System.ComponentModel.Win32Exception) { }
            }
        }
        return result;
    }
}
