namespace NightReignRecorder.Core;

public static class TencentTableParser
{
    static readonly string[] NameHeaders = ["名字", "姓名", "昵称", "steam昵称", "玩家", "玩家昵称", "name"];
    static readonly string[] LinkHeaders = ["steam链接", "steam主页", "steam个人主页", "steamurl", "steamprofile", "steamid", "steamid64", "steamid链接", "主页", "主页链接"];
    static readonly string[] RatingHeaders = ["评价", "队友评价", "本局评价", "rating"];
    static string Normalize(string text) => string.Concat(text.Where(char.IsLetterOrDigit)).ToLowerInvariant();
    static string Header(string value) => value.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.Trim() ?? "";
    static bool Matches(string value, string[] names) => names.Contains(Normalize(Header(value)), StringComparer.Ordinal);
    public sealed record Columns(int HeaderRow, int Name, int Rating, int Link, int Sequence = -1);
    public static Columns ReviewColumns(TencentTable table, TencentReviewLayout? layout = null, string? documentKey = null)
    {
        foreach (var row in table.Cells.Where(c => c.Row < 50).GroupBy(c => c.Row).OrderBy(g => g.Key))
        {
            var names = row.Where(c => Matches(c.Text, NameHeaders)).ToArray();
            var ratings = row.Where(c => Matches(c.Text, RatingHeaders)).ToArray();
            var links = row.Where(c => Matches(c.Text, LinkHeaders)).ToArray();
            if (names.Length == 1 && ratings.Length == 1 && links.Length == 1 && new[] { names[0].Column, ratings[0].Column, links[0].Column }.Distinct().Count() == 3)
                return new(row.Key, names[0].Column, ratings[0].Column, links[0].Column);
        }
        if (layout != null && layout.DocumentKey == documentKey && table.Title == layout.SheetName)
        {
            int[] required = [layout.NameColumn, layout.RatingColumn, layout.LinkColumn];
            var all = layout.SequenceColumn < 0 ? required : [.. required, layout.SequenceColumn];
            if (all.Any(c => c < 0 || c >= table.ColumnCount || c >= 200) || all.Distinct().Count() != all.Length)
                throw new InvalidDataException("无表头列设置超出范围或存在重复列，请核对列设置。");
            var profiles = table.Cells.Where(c => c.IsText && SteamIds.Direct(c.Text.Trim()) != null).ToArray();
            if (profiles.Length > 0 && !profiles.Any(c => c.Column == layout.LinkColumn))
                throw new InvalidDataException("在线 Steam 链接列与保存的列设置不一致，未写入任何评价。");
            return new(-1, layout.NameColumn, layout.RatingColumn, layout.LinkColumn, layout.SequenceColumn);
        }
        throw new InvalidDataException($"“{table.Title}”没有可识别表头。请在“列设置”中确认当前写入表的列位置；未修改在线表格。");
    }
    public static TencentReadResult Parse(IEnumerable<TencentTable> tables, string source, TencentReviewLayout? layout = null, IEnumerable<TencentReadSheet>? selections = null)
    {
        var selected = (selections ?? TencentWorksheets.Defaults()).ToDictionary(s => s.Name, StringComparer.Ordinal);
        var entries = new List<TencentSheetEntry>(); var read = new List<string>(); int unmatched = 0;
        foreach (var table in tables.Where(t => selected.ContainsKey(t.Title)))
        {
            string role = selected[table.Title].Role;
            read.Add(table.Title);
            var groups = table.Cells.GroupBy(c => c.Row).OrderBy(g => g.Key).ToArray();
            var header = groups.FirstOrDefault(g => g.Key < 50 && (g.Any(c => Matches(c.Text, LinkHeaders))
                || g.Any(c => Matches(c.Text, NameHeaders)) && g.Any(c => Matches(c.Text, RatingHeaders))
                || role == TencentWorksheets.Compositions && g.Any(c => Header(c.Text) == "成分")));
            var labels = header?.ToDictionary(c => c.Column, c => Header(c.Text)) ?? [];
            int sequenceColumn = -1; string round = "";
            if (header == null && table.Title == layout?.SheetName && role == TencentWorksheets.Reviews && layout != null
                && layout.DocumentKey == TencentMcpClient.DocumentKey(source))
            {
                var map = ReviewColumns(table, layout, layout.DocumentKey);
                labels[map.Name] = "名字"; labels[map.Rating] = "评价"; labels[map.Link] = "Steam链接";
                sequenceColumn = map.Sequence;
                if (sequenceColumn >= 0) labels[sequenceColumn] = "对局序号";
            }
            foreach (var row in groups)
            {
                if (header != null && row.Key <= header.Key) continue;
                if (sequenceColumn >= 0 && row.FirstOrDefault(c => c.Column == sequenceColumn)?.Text.Trim() is { Length: > 0 } sequence)
                    round = sequence;
                var candidates = row.SelectMany(c =>
                {
                    bool name = labels.TryGetValue(c.Column, out var label) && Matches(label, NameHeaders);
                    var linked = c.ProfileLinks.Select(SteamIds.Direct).OfType<string>();
                    string? direct = c.IsText ? SteamIds.Direct(c.Text.Trim()) : null;
                    return direct != null && (!name || !SteamIds.Valid(c.Text.Trim())) ? linked.Append(direct) : linked;
                }).Distinct(StringComparer.Ordinal).ToArray();
                string name = row.FirstOrDefault(c => labels.TryGetValue(c.Column, out var label) && Matches(label, NameHeaders))?.Text.Trim() ?? "";
                if (candidates.Length > 1 || candidates.Length == 0 && name.Length == 0) { unmatched++; continue; }
                string id = candidates.SingleOrDefault() ?? "";
                var notes = row.Where(c => !string.IsNullOrWhiteSpace(c.Text)
                    && !(labels.TryGetValue(c.Column, out var label) && (Matches(label, NameHeaders) || Matches(label, LinkHeaders)))
                    && c.Column != sequenceColumn && (!c.IsText || SteamIds.Direct(c.Text.Trim()) == null))
                    .Select(c => (labels.GetValueOrDefault(c.Column) ?? "第" + (c.Column + 1) + "列") + "：" + ReviewText.Clean(c.Text)).ToArray();
                string reviewText = string.Join("；", row.Where(c => labels.TryGetValue(c.Column, out var label) && Matches(label, RatingHeaders)).Select(c => ReviewText.Clean(c.Text)));
                string composition = string.Join("，", row.Where(c => labels.GetValueOrDefault(c.Column) == "成分").Select(c => c.Text));
                entries.Add(new($"mcp:{source}:{table.Id}:{row.Key}:{id}", id, Clip(name, 200), Clip(string.Join("；", notes), 2000), table.Title,
                    source + "?tab=" + Uri.EscapeDataString(table.Id), row.Key + 1)
                {
                    ReviewText = Clip(reviewText, 2000),
                    RoundKey = role == TencentWorksheets.Reviews && round.Length > 0 ? table.Id + ":" + round : "",
                    Compositions = role == TencentWorksheets.Compositions ? PeerPresentation.SplitCompositions(composition) : [],
                    Role = role
                });
            }
        }
        return new(entries.ToArray(), read.ToArray(), selected.Keys.Except(read, StringComparer.Ordinal).ToArray(), unmatched);
    }
    static string Clip(string value, int length) => value.Length <= length ? value : value[..(char.IsHighSurrogate(value[length - 1]) ? length - 1 : length)];
}
