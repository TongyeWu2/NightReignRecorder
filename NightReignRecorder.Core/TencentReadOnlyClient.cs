using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace NightReignRecorder.Core;

public sealed record TencentSheetEntry(string Key, string SteamId, string Name, string Content, string SourceSheet, string SourceUrl, int Row)
{
    public string ReviewText { get; init; } = "";
    public string[] Compositions { get; init; } = [];
    public string RoundKey { get; init; } = "";
    public string Role { get; init; } = "";
}
public sealed record TencentReadResult(TencentSheetEntry[] Entries, string[] ReadSheets, string[] MissingSheets, int UnmatchedRows);

/// <summary>Reads only explicitly selected ordinary Tencent Docs worksheets using official GET APIs.</summary>
public sealed class TencentReadOnlyClient : IDisposable
{
    readonly string[] allowedTitles;
    readonly TencentReadSheet[] readSheets;
    const int MaxRows = 20_000, MaxColumns = 200, MaxResponseBytes = 8 * 1024 * 1024;
    const long MaxTotalBytes = 64L * 1024 * 1024;
    static readonly HashSet<string> IdentityHeaders = new(StringComparer.Ordinal)
    {
        "steamid", "steamid64", "steam64", "steamurl", "steamprofile", "steam主页", "steam链接",
        "steam个人主页", "steam个人主页链接", "steam个人资料", "steam资料链接", "steam社区主页",
        "steam账号", "主页链接", "个人主页", "个人主页链接", "steam地址"
    };
    static readonly HashSet<string> NameHeaders = new(StringComparer.Ordinal)
    { "name", "steamname", "昵称", "steam昵称", "玩家昵称", "玩家名称", "玩家名", "名字", "名称", "steam名称" };
    static readonly HashSet<string> ContentHeaders = new(StringComparer.Ordinal)
    { "评价", "备注", "监牢", "监牢数量", "原因", "说明", "事件", "记录", "举报原因", "表现", "社区评价" };
    readonly HttpClient http;
    readonly SemaphoreSlim gate = new(1);
    readonly string configuredFileId;
    readonly string configuredEncodedId;

    public TencentReadOnlyClient(TencentSettings settings, TencentCredentials credentials, HttpMessageHandler? handler = null)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(credentials);
        readSheets = TencentWorksheets.Validate(settings);
        allowedTitles = readSheets.Select(s => s.Name).ToArray();
        configuredFileId = settings.FileId?.Trim() ?? "";
        if (configuredFileId.Length != 0 && !ValidId(configuredFileId, true))
            throw new ArgumentException("腾讯文档 FileID 格式无效。");
        configuredEncodedId = ParseDocumentUrl(settings.DocumentUrl ?? "");
        if (configuredFileId.Length == 0 && configuredEncodedId.Length == 0)
            throw new ArgumentException("请填写腾讯文档在线表格链接。");
        foreach (var value in new[] { credentials.ClientId, credentials.OpenId, credentials.AccessToken })
            if (string.IsNullOrWhiteSpace(value) || value.Length > 8192 || value.Any(c => c < 33 || c > 126))
                throw new ArgumentException("请在本机配置完整有效的腾讯文档授权信息。");
        http = handler == null
            ? new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, AutomaticDecompression = DecompressionMethods.All })
            : new HttpClient(handler);
        http.BaseAddress = new Uri("https://docs.qq.com/");
        http.Timeout = TimeSpan.FromSeconds(20);
        http.DefaultRequestHeaders.Add("Access-Token", credentials.AccessToken);
        http.DefaultRequestHeaders.Add("Client-Id", credentials.ClientId);
        http.DefaultRequestHeaders.Add("Open-Id", credentials.OpenId);
        http.DefaultRequestHeaders.Accept.ParseAdd("application/json");
    }

    static bool ValidId(string value, bool file = false) => Regex.IsMatch(value,
        file ? @"\A[A-Za-z0-9_$-]{1,180}\z" : @"\A[A-Za-z0-9_-]{1,180}\z", RegexOptions.CultureInvariant);

    static string ParseDocumentUrl(string input)
    {
        if (string.IsNullOrWhiteSpace(input)) return "";
        if (!Uri.TryCreate(input.Trim(), UriKind.Absolute, out var uri) || uri.Scheme != "https"
            || !string.Equals(uri.IdnHost, "docs.qq.com", StringComparison.OrdinalIgnoreCase)
            || uri.Port != 443 || uri.UserInfo.Length != 0)
            throw new ArgumentException("腾讯文档链接必须为 https://docs.qq.com/sheet/ 开头的在线表格链接。");
        var match = Regex.Match(uri.AbsolutePath, @"\A/sheet/([A-Za-z0-9_-]{1,180})/?\z", RegexOptions.CultureInvariant);
        if (!match.Success) throw new ArgumentException("请填写腾讯文档普通在线表格的完整分享链接。");
        return match.Groups[1].Value;
    }

    sealed class Budget { public long Bytes; }

    async Task<JsonElement> Get(string route, Budget budget, CancellationToken ct)
    {
        // Every request is constructed here. No write method or caller-supplied destination is accepted.
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(http.BaseAddress!, route));
        HttpResponseMessage response;
        try { response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw new OperationCanceledException("腾讯文档读取已取消。", ct); }
        catch (Exception ex) when (ex is HttpRequestException or IOException or OperationCanceledException or InvalidOperationException)
        { throw new IOException("腾讯文档读取失败，请检查网络和授权信息。"); }
        using (response)
        {
            if (!response.IsSuccessStatusCode)
                throw new IOException($"腾讯文档读取失败（HTTP {(int)response.StatusCode}），请检查文档权限和授权信息。");
            if (response.Content.Headers.ContentLength is > MaxResponseBytes)
                throw new InvalidDataException("腾讯文档单次响应超过 8 MiB，已停止读取。");
            Stream stream;
            try { stream = await response.Content.ReadAsStreamAsync(ct); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw new OperationCanceledException("腾讯文档读取已取消。", ct); }
            catch (Exception ex) when (ex is HttpRequestException or IOException or OperationCanceledException or InvalidOperationException)
            { throw new IOException("腾讯文档响应读取失败。"); }
            await using (stream)
            using (var body = new MemoryStream())
            {
                var buffer = new byte[16 * 1024];
                while (true)
                {
                    int read;
                    try { read = await stream.ReadAsync(buffer.AsMemory(), ct); }
                    catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw new OperationCanceledException("腾讯文档读取已取消。", ct); }
                    catch (Exception ex) when (ex is HttpRequestException or IOException or OperationCanceledException or InvalidOperationException)
                    { throw new IOException("腾讯文档响应读取失败。"); }
                    if (read == 0) break;
                    if (body.Length + read > MaxResponseBytes)
                        throw new InvalidDataException("腾讯文档单次响应超过 8 MiB，已停止读取。");
                    budget.Bytes += read;
                    if (budget.Bytes > MaxTotalBytes)
                        throw new InvalidDataException("腾讯文档本次读取超过 64 MiB，已停止读取，未返回部分结果。");
                    body.Write(buffer, 0, read);
                }
                try
                {
                    using var document = JsonDocument.Parse(body.ToArray(), new JsonDocumentOptions { MaxDepth = 64 });
                    var root = document.RootElement;
                    if (root.ValueKind != JsonValueKind.Object) throw new InvalidDataException("腾讯文档响应格式无效。");
                    // Official V3 pages show both ret/msg and code/message envelopes, plus unwrapped payloads.
                    foreach (var field in new[] { "ret", "code" })
                        if (root.TryGetProperty(field, out var value))
                        {
                            if (value.ValueKind != JsonValueKind.Number || !value.TryGetInt32(out var code)) throw new InvalidDataException("腾讯文档未返回有效业务状态。");
                            if (code != 0) throw new IOException($"腾讯文档拒绝只读请求（业务码 {code}）。请检查 Token 和只读权限。");
                        }
                    return root.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Object ? data.Clone() : root.Clone();
                }
                catch (JsonException) { throw new InvalidDataException("腾讯文档返回的 JSON 无效。"); }
            }
        }
    }

    public async Task<TencentReadResult> Read(CancellationToken ct = default)
    {
        if (allowedTitles.Length == 0) return new([], [], [], 0);
        await gate.WaitAsync(ct);
        try
        {
            var budget = new Budget();
            string fileId = configuredFileId, encodedId = configuredEncodedId;
            if (fileId.Length == 0)
            {
                var converted = await Get("openapi/drive/v2/util/converter?type=2&value=" + Uri.EscapeDataString(encodedId), budget, ct);
                fileId = String(converted, "fileID");
                if (!ValidId(fileId, true)) throw new InvalidDataException("腾讯文档未返回有效 FileID。");
            }
            if (encodedId.Length == 0)
            {
                var converted = await Get("openapi/drive/v2/util/converter?type=1&value=" + Uri.EscapeDataString(fileId), budget, ct);
                encodedId = String(converted, "encodedID");
                if (!ValidId(encodedId)) throw new InvalidDataException("腾讯文档未返回有效分享链接 ID。");
            }
            string fileRoute = "openapi/spreadsheet/v3/files/" + Uri.EscapeDataString(fileId);
            // Deliberately omit concise=1: used bounds avoid downloading large empty formatting tails.
            var metadata = await Get(fileRoute, budget, ct);
            if (!metadata.TryGetProperty("properties", out var properties) || properties.ValueKind != JsonValueKind.Array || properties.GetArrayLength() > 1000)
                throw new InvalidDataException("腾讯文档未返回有效工作表列表。");
            var allowed = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
            var sheetIds = new HashSet<string>(StringComparer.Ordinal);
            foreach (var property in properties.EnumerateArray())
            {
                if (property.ValueKind != JsonValueKind.Object) throw new InvalidDataException("腾讯文档工作表列表格式无效。");
                var title = String(property, "title");
                if (!allowedTitles.Contains(title, StringComparer.Ordinal)) continue;
                if (!allowed.TryAdd(title, property.Clone())) throw new InvalidDataException("腾讯文档存在重复的目标工作表名称，已停止读取。");
                var id = String(property, "sheetId");
                if (!ValidId(id) || !sheetIds.Add(id)) throw new InvalidDataException("腾讯文档目标工作表 ID 无效或重复。");
            }
            var entries = new List<TencentSheetEntry>();
            var readSheets = new List<string>();
            int unmatched = 0;
            foreach (var title in allowedTitles)
            {
                if (!allowed.TryGetValue(title, out var property)) continue;
                ct.ThrowIfCancellationRequested();
                int rowCount = Bound(property, "rowCount", "rowTotal", MaxRows);
                int columnCount = Bound(property, "columnCount", "columnTotal", MaxColumns);
                if ((rowCount == 0) != (columnCount == 0)) throw new InvalidDataException("腾讯文档目标工作表的使用范围不一致。");
                string sheetId = String(property, "sheetId");
                var rows = new List<SheetRow>();
                if (rowCount > 0)
                {
                    int pageSize = Math.Min(1000, 10_000 / columnCount);
                    for (int start = 0; start < rowCount; start += pageSize)
                    {
                        int count = Math.Min(pageSize, rowCount - start);
                        string range = "A" + (start + 1).ToString(CultureInfo.InvariantCulture) + ":" + Column(columnCount - 1) + (start + count).ToString(CultureInfo.InvariantCulture);
                        var data = await Get(fileRoute + "/" + Uri.EscapeDataString(sheetId) + "/" + range, budget, ct);
                        if (!data.TryGetProperty("gridData", out var grid) || grid.ValueKind != JsonValueKind.Object)
                            throw new InvalidDataException("腾讯文档未返回有效单元格区域。");
                        AddRows(rows, grid, start, count, columnCount);
                    }
                }
                var header = rows.FirstOrDefault(r => r.Number <= 50 && IsHeader(r.Cells));
                string sourceUrl = "https://docs.qq.com/sheet/" + encodedId + "?tab=" + Uri.EscapeDataString(sheetId);
                foreach (var row in rows)
                {
                    if (row == header) continue;
                    var ids = row.Cells.SelectMany((c, i) => header != null && i < header.Cells.Length
                        && NameHeaders.Contains(Normalize(header.Cells[i].Text)) && !c.IsProfile ? [] : c.Ids)
                        .Distinct(StringComparer.Ordinal).ToArray();
                    if (ids.Length != 1) { unmatched++; continue; }
                    string name = "";
                    if (header != null)
                        for (int i = 0; i < row.Cells.Length && i < header.Cells.Length; i++)
                            if (NameHeaders.Contains(Normalize(header.Cells[i].Text)) && row.Cells[i].Text.Length > 0)
                            { name = row.Cells[i].LinkName.Length != 0 ? row.Cells[i].LinkName : row.Cells[i].Text; break; }
                    if (name.Length == 0) name = row.Cells.Select(c => c.LinkName).FirstOrDefault(n => n.Length != 0) ?? "";
                    var pairs = new List<string>();
                    var ratings = new List<string>(); var compositions = new List<string>();
                    for (int i = 0; i < row.Cells.Length; i++)
                    {
                        var cell = row.Cells[i];
                        if (cell.Text.Length == 0 || cell.IsIdentity) continue;
                        string label = header != null && i < header.Cells.Length ? header.Cells[i].Text : "";
                        if (IdentityHeaders.Contains(Normalize(label)) || NameHeaders.Contains(Normalize(label))) continue;
                        pairs.Add((label.Length == 0 ? Column(i) + "列" : Clip(label, 80)) + "：" + cell.Text);
                        if (Normalize(label) is "评价" or "队友评价" or "本局评价" or "rating") ratings.Add(ReviewText.Clean(cell.Text));
                        if (label.Trim() == "成分") compositions.Add(cell.Text);
                    }
                    entries.Add(new($"tencent:{fileId}:{sheetId}:{row.Number}:{ids[0]}", ids[0], Clip(name, 200),
                        Clip(string.Join("；", pairs), 2000), title, sourceUrl, row.Number)
                    { ReviewText = Clip(string.Join("；", ratings), 2000), Compositions = PeerPresentation.SplitCompositions(string.Join("，", compositions)) });
                }
                readSheets.Add(title);
            }
            var attributed = entries.Select(e => e with { Role = this.readSheets.Single(s => s.Name == e.SourceSheet).Role }).ToArray();
            return new(attributed, readSheets.ToArray(), allowedTitles.Where(t => !allowed.ContainsKey(t)).ToArray(), unmatched);
        }
        finally { gate.Release(); }
    }

    static int Bound(JsonElement property, string used, string total, int maximum)
    {
        if (!property.TryGetProperty(used, out var value) && !property.TryGetProperty(total, out value))
            throw new InvalidDataException("腾讯文档未返回目标工作表的范围。");
        if (value.ValueKind != JsonValueKind.Number || !value.TryGetInt32(out var count) || count < 0) throw new InvalidDataException("腾讯文档目标工作表范围无效。");
        if (count > maximum) throw new InvalidDataException($"腾讯文档目标工作表超过读取上限（20,000 行、200 列），已停止读取，未返回部分结果。");
        return count;
    }

    sealed record Cell(string Text, string[] Ids, bool IsIdentity, string LinkName, bool IsProfile = false);
    sealed record SheetRow(int Number, Cell[] Cells);

    static void AddRows(List<SheetRow> result, JsonElement grid, int start, int count, int width)
    {
        int actualStart = OptionalIndex(grid, "startRow", start), actualColumn = OptionalIndex(grid, "startColumn", 0);
        if (actualStart < start || actualStart >= start + count || actualColumn < 0 || actualColumn >= width)
            throw new InvalidDataException("腾讯文档响应区域超出请求范围。");
        if (!grid.TryGetProperty("rows", out var rows) || rows.ValueKind == JsonValueKind.Null) return;
        if (rows.ValueKind != JsonValueKind.Array || rows.GetArrayLength() > start + count - actualStart)
            throw new InvalidDataException("腾讯文档返回行数或区域格式异常。");
        int rowNumber = actualStart + 1;
        foreach (var row in rows.EnumerateArray())
        {
            if (row.ValueKind == JsonValueKind.Null) { rowNumber++; continue; }
            if (row.ValueKind != JsonValueKind.Object) throw new InvalidDataException("腾讯文档返回行格式异常。");
            if (!row.TryGetProperty("values", out var values) || values.ValueKind == JsonValueKind.Null) { rowNumber++; continue; }
            if (values.ValueKind != JsonValueKind.Array || values.GetArrayLength() > width - actualColumn)
                throw new InvalidDataException("腾讯文档返回列数或单元格格式异常。");
            var cells = new Cell[actualColumn + values.GetArrayLength()];
            for (int i = 0; i < actualColumn; i++) cells[i] = new("", [], false, "");
            int column = actualColumn;
            foreach (var value in values.EnumerateArray()) cells[column++] = Decode(value);
            if (cells.Any(c => c.Text.Length != 0 || c.Ids.Length != 0)) result.Add(new(rowNumber, cells));
            rowNumber++;
        }
    }

    static int OptionalIndex(JsonElement value, string name, int fallback)
    {
        if (!value.TryGetProperty(name, out var index)) return fallback;
        if (index.ValueKind != JsonValueKind.Number || !index.TryGetInt32(out var result)) throw new InvalidDataException("腾讯文档返回的区域坐标无效。");
        return result;
    }

    static Cell Decode(JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.Null) return new("", [], false, "");
        if (value.ValueKind != JsonValueKind.Object) throw new InvalidDataException("腾讯文档单元格格式无效。");
        if (!value.TryGetProperty("cellValue", out var cell) || cell.ValueKind == JsonValueKind.Null) return new("", [], false, "");
        if (cell.ValueKind != JsonValueKind.Object) throw new InvalidDataException("腾讯文档单元格内容格式无效。");
        if (cell.TryGetProperty("text", out var text) && text.ValueKind == JsonValueKind.String)
        {
            var raw = text.GetString() ?? "";
            string? id = SteamIds.Direct(raw.Trim());
            return new(Clean(raw), id == null ? [] : [id], id != null, "", id != null && !SteamIds.Valid(raw.Trim()));
        }
        if (cell.TryGetProperty("number", out var number) && number.ValueKind == JsonValueKind.Number)
            // A floating-point SteamID64 may already have lost digits. Numeric values are content only.
            return new(Clip(number.GetRawText(), 4000), [], false, "");
        if (cell.TryGetProperty("link", out var link))
        {
            string textValue = link.ValueKind == JsonValueKind.Object ? String(link, "text") : link.ValueKind == JsonValueKind.String ? link.GetString() ?? "" : "";
            string url = link.ValueKind == JsonValueKind.Object ? String(link, "url") : textValue;
            string? urlId = SteamIds.Valid(url.Trim()) ? null : SteamIds.Direct(url.Trim()), textId = SteamIds.Direct(textValue.Trim());
            var ids = new[] { urlId, textId }.OfType<string>().Distinct(StringComparer.Ordinal).ToArray();
            string display = textValue.Length == 0 ? url : url.Length != 0 && url != textValue ? textValue + " (" + url + ")" : textValue;
            return new(Clean(display), ids, ids.Length != 0, urlId != null && textId == null ? Clean(textValue) : "",
                urlId != null || textId != null && !SteamIds.Valid(textValue.Trim()));
        }
        return new("", [], false, "");
    }

    static bool IsHeader(Cell[] cells) => cells.All(c => c.Ids.Length == 0) && (cells.Any(c => IdentityHeaders.Contains(Normalize(c.Text)))
        || cells.Any(c => NameHeaders.Contains(Normalize(c.Text))) && cells.Any(c => ContentHeaders.Contains(Normalize(c.Text))));
    static string Normalize(string value) => string.Concat(value.Where(char.IsLetterOrDigit)).ToLowerInvariant();
    static string String(JsonElement value, string name) => value.TryGetProperty(name, out var text) && text.ValueKind == JsonValueKind.String ? text.GetString() ?? "" : "";
    static string Clean(string value) => Clip(string.Concat(value.Select(c => char.IsControl(c) ? ' ' : c)).Trim(), 4000);
    static string Clip(string value, int maximum) => value.Length <= maximum ? value : value[..(char.IsHighSurrogate(value[maximum - 1]) ? maximum - 1 : maximum)];
    static string Column(int index)
    {
        string value = "";
        for (int number = index + 1; number > 0; number = (number - 1) / 26) value = (char)('A' + (number - 1) % 26) + value;
        return value;
    }

    public void Dispose() { http.Dispose(); gate.Dispose(); }
}
