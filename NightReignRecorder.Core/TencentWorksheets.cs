namespace NightReignRecorder.Core;

public sealed record TencentReadSheet(string Name, string Role);

public static class TencentWorksheets
{
    public const string Reviews = "reviews", Compositions = "compositions", Community = "community";
    public const string DefaultWriteSheet = "野排记录";
    public static List<TencentReadSheet> Defaults() => [new("野排记录", Reviews), new("红黑榜", Compositions), new("社区被挂的人", Community)];
    public static string RoleOf(TencentSheetEntry entry) => !string.IsNullOrEmpty(entry.Role) ? entry.Role
        : entry.SourceSheet switch { "野排记录" => Reviews, "红黑榜" => Compositions, "社区被挂的人" => Community, _ => "" };
    public static string Label(string role) => role switch { Reviews => "评价与次数", Compositions => "成分标签", Community => "《被挂》标记", _ => "未知用途" };
    public static void ValidateName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Length > 200 || name.Any(char.IsControl))
            throw new ArgumentException("工作表名称不能为空、超过 200 字符或包含换行等控制字符。");
    }
    public static TencentReadSheet[] Validate(TencentSettings settings)
    {
        ValidateName(settings.WriteSheetName);
        if (settings.ReadSheets == null || settings.ReadSheets.Count > 20) throw new ArgumentException("最多配置 20 个读取工作表。");
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var sheet in settings.ReadSheets)
        {
            if (sheet == null) throw new ArgumentException("读取工作表配置无效。");
            ValidateName(sheet.Name);
            if (!names.Add(sheet.Name)) throw new ArgumentException("读取工作表名称不能重复。");
            if (sheet.Role is not (Reviews or Compositions or Community)) throw new ArgumentException("请选择读取工作表的用途。");
        }
        return settings.ReadSheets.ToArray();
    }
}
