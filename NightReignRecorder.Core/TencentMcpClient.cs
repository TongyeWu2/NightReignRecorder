using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace NightReignRecorder.Core;

public sealed class TencentUploadUncertainException(string message) : IOException(message);
public sealed record TencentUploadReceipt(int Row, bool Recovered);
public sealed record TencentCell(int Row, int Column, string Text, bool IsText)
{
    public string[] ProfileLinks { get; init; } = [];
}
public sealed record TencentTable(string Id, string Title, int RowCount, int ColumnCount, int UsedRows, int UsedColumns, TencentCell[] Cells);

/// <summary>Official Sheet MCP, fixed origin and an intentionally small tool allowlist.</summary>
public sealed class TencentMcpClient : IDisposable
{
    public static readonly string[] Titles = ["野排记录", "红黑榜", "社区被挂的人"];
    const string Route = "https://docs.qq.com/api/v6/sheet/mcp";
    const int MaxBytes = 8 * 1024 * 1024;
    readonly HttpClient http;
    readonly string fileId, source;
    readonly TencentReviewLayout? layout;
    readonly TencentReadSheet[] readSheets;
    readonly string writeSheetName;
    readonly SemaphoreSlim gate = new(1);
    HashSet<string>? tools;
    int requestId;
    long readBytes;

    public static string DocumentKey(string url)
    {
        if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri) || uri.Scheme != "https"
            || uri.IdnHost != "docs.qq.com" || uri.Port != 443 || uri.UserInfo.Length != 0)
            throw new ArgumentException("请填写 https://docs.qq.com/sheet/ 开头的表格链接。");
        var match = Regex.Match(uri.AbsolutePath, @"\A/sheet/([A-Za-z0-9_-]{1,180})/?\z");
        if (!match.Success) throw new ArgumentException("腾讯表格分享链接无效。");
        return match.Groups[1].Value;
    }
    public TencentMcpClient(TencentSettings settings, TencentCredentials credentials, HttpMessageHandler? handler = null)
    {
        fileId = DocumentKey(settings.DocumentUrl); source = "https://docs.qq.com/sheet/" + fileId; layout = settings.ReviewLayout;
        readSheets = TencentWorksheets.Validate(settings); writeSheetName = settings.WriteSheetName;
        string token = credentials.PersonalToken;
        if (string.IsNullOrWhiteSpace(token) || token.Length > 8192 || token.Any(c => c < 33 || c > 126))
            throw new ArgumentException("请先在本机完成腾讯文档浏览器授权。");
        http = handler == null ? new(new HttpClientHandler { AllowAutoRedirect = false, AutomaticDecompression = DecompressionMethods.All }) : new(handler);
        http.Timeout = TimeSpan.FromSeconds(20);
        http.DefaultRequestHeaders.Add("Authorization", token);
        http.DefaultRequestHeaders.Accept.ParseAdd("application/json");
        http.DefaultRequestHeaders.Accept.ParseAdd("text/event-stream");
    }
    async Task<JsonElement> Rpc(string method, object parameters, CancellationToken ct, bool notification = false)
    {
        int id = Interlocked.Increment(ref requestId);
        object body = notification ? new { jsonrpc = "2.0", method, @params = parameters }
            : new { jsonrpc = "2.0", id, method, @params = parameters };
        using var request = new HttpRequestMessage(HttpMethod.Post, Route) { Content = JsonContent.Create(body) };
        try
        {
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            if (response.StatusCode == HttpStatusCode.TooManyRequests) throw new TencentServiceException(429);
            if (!response.IsSuccessStatusCode) throw new IOException($"腾讯连接失败（HTTP {(int)response.StatusCode}），请检查授权及文档权限。");
            if (response.Headers.TryGetValues("Mcp-Session-Id", out var sessions))
            {
                string session = sessions.Single();
                if (session.Length > 256 || session.Any(c => c < 33 || c > 126)) throw new InvalidDataException("腾讯会话标识无效。");
                http.DefaultRequestHeaders.Remove("Mcp-Session-Id"); http.DefaultRequestHeaders.Add("Mcp-Session-Id", session);
            }
            if (notification) return JsonSerializer.SerializeToElement(new { });
            if (response.Content.Headers.ContentLength is > MaxBytes) throw new InvalidDataException("腾讯响应过大，已停止同步。");
            await using var stream = await response.Content.ReadAsStreamAsync(ct);
            using var buffer = new MemoryStream(); var bytes = new byte[16384];
            bool sse = response.Content.Headers.ContentType?.MediaType == "text/event-stream";
            int count, scanned = 0, eventStart = 0;
            while ((count = await stream.ReadAsync(bytes, ct)) != 0)
            {
                readBytes += count;
                if (buffer.Length + count > MaxBytes || readBytes > 64L * 1024 * 1024) throw new InvalidDataException("腾讯响应超过同步上限。");
                buffer.Write(bytes, 0, count);
                if (!sse) continue;
                var raw = buffer.GetBuffer(); int length = (int)buffer.Length;
                for (int i = scanned; i < length; i++)
                {
                    bool separator = raw[i] == 10 && (i > 0 && raw[i - 1] == 10
                        || i >= 3 && raw[i - 1] == 13 && raw[i - 2] == 10 && raw[i - 3] == 13);
                    if (!separator) continue;
                    string block = Encoding.UTF8.GetString(raw, eventStart, i + 1 - eventStart);
                    eventStart = i + 1;
                    string data = string.Join("\n", block.Replace("\r\n", "\n").Split('\n')
                        .Where(l => l.StartsWith("data:", StringComparison.Ordinal)).Select(l => l[5..].TrimStart()));
                    if (string.IsNullOrWhiteSpace(data)) continue;
                    var completed = RpcMessage(data, id);
                    if (completed.HasValue) return completed.Value; // Do not wait for a server to close its SSE stream.
                }
                scanned = length;
            }
            string text = Encoding.UTF8.GetString(buffer.ToArray());
            IEnumerable<string> messages = response.Content.Headers.ContentType?.MediaType == "text/event-stream"
                ? text.Replace("\r\n", "\n").Split("\n\n").Select(block => string.Join("\n", block.Split('\n').Where(l => l.StartsWith("data:", StringComparison.Ordinal)).Select(l => l[5..].TrimStart())))
                : [text];
            foreach (string message in messages.Where(s => !string.IsNullOrWhiteSpace(s)))
            {
                var result = RpcMessage(message, id);
                if (result.HasValue) return result.Value;
            }
            throw new InvalidDataException("腾讯未返回当前请求的结果。");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException) { throw new IOException("腾讯连接中断或超时，稍后重试。"); }
        catch (JsonException) { throw new InvalidDataException("腾讯响应格式无效。"); }
    }
    static JsonElement? RpcMessage(string message, int id)
    {
        using var doc = JsonDocument.Parse(message, new JsonDocumentOptions { MaxDepth = 64 }); var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object) throw new InvalidDataException("腾讯响应格式无效。");
        if (!root.TryGetProperty("id", out var replyId) || replyId.ValueKind != JsonValueKind.Number || !replyId.TryGetInt32(out int reply) || reply != id) return null;
        if (root.TryGetProperty("error", out var error))
        {
            if (error.ValueKind==JsonValueKind.Object && error.TryGetProperty("code",out var value))
            {
                if(value.ValueKind==JsonValueKind.Number && value.TryGetInt32(out int number)) throw new TencentServiceException(number);
                if(value.ValueKind==JsonValueKind.String && int.TryParse(value.GetString(),out number)) throw new TencentServiceException(number);
            }
            throw new IOException("腾讯接口拒绝请求，未提供有效错误码；本机评价已保留。");
        }
        if (!root.TryGetProperty("result", out var result) || result.ValueKind != JsonValueKind.Object) throw new InvalidDataException("腾讯响应缺少结果。");
        return result.Clone();
    }
    async Task Initialize(CancellationToken ct)
    {
        if (tools != null) return;
        var init = await Rpc("initialize", new { protocolVersion = "2025-03-26", capabilities = new { }, clientInfo = new { name = "NightReignRecorder", version = "2.9.0" } }, ct);
        string version = Text(init, "protocolVersion");
        if (version is not ("2025-03-26" or "2024-11-05" or "2025-06-18")) throw new InvalidDataException("腾讯 MCP 协议版本暂不受支持。");
        http.DefaultRequestHeaders.Add("MCP-Protocol-Version", version);
        await Rpc("notifications/initialized", new { }, ct, true);
        var discovered = new HashSet<string>(StringComparer.Ordinal); string? cursor = null;
        for (int page = 0; page < 10; page++)
        {
            var result = await Rpc("tools/list", cursor == null ? new { } : (object)new { cursor }, ct);
            if (!result.TryGetProperty("tools", out var list) || list.ValueKind != JsonValueKind.Array || list.GetArrayLength() > 1000) throw new InvalidDataException("腾讯未返回工具列表。");
            foreach (var item in list.EnumerateArray()) discovered.Add(Text(item, "name"));
            cursor = Text(result, "nextCursor"); if (cursor.Length == 0) { tools = discovered; return; }
        }
        throw new InvalidDataException("腾讯工具列表分页超出上限。");
    }
    async Task<JsonElement> Call(string name, object arguments, CancellationToken ct)
    {
        if (name is not ("sheet.get_sheet_info" or "sheet.get_cell_data" or "sheet.set_range_value" or "sheet.insert_dimension" or "sheet.set_link")) throw new InvalidOperationException("未允许的腾讯操作。");
        await Initialize(ct);
        string remoteName = tools!.Contains(name) ? name : name["sheet.".Length..];
        if (!tools.Contains(remoteName)) throw new InvalidDataException("腾讯当前账号没有所需的表格工具，请检查授权和账号权益。");
        var result = await Rpc("tools/call", new { name = remoteName, arguments }, ct);
        if (result.TryGetProperty("isError", out var error) && error.ValueKind == JsonValueKind.True) throw new IOException("腾讯表格操作未完成，请检查授权、编辑权限和账号权益。");
        JsonElement payload;
        if (result.TryGetProperty("structuredContent", out payload) && payload.ValueKind == JsonValueKind.Object) { }
        else
        {
            if (!result.TryGetProperty("content", out var content) || content.ValueKind != JsonValueKind.Array) throw new InvalidDataException("腾讯工具响应缺少数据。");
            string? text = content.EnumerateArray().Where(c => Text(c, "type") == "text").Select(c => Text(c, "text")).SingleOrDefault();
            if (text == null) throw new InvalidDataException("腾讯工具响应格式无效。");
            try { using var doc = JsonDocument.Parse(text); payload = doc.RootElement.Clone(); }
            catch (JsonException) { throw new InvalidDataException("腾讯工具数据格式无效。"); }
        }
        if (payload.ValueKind != JsonValueKind.Object) throw new InvalidDataException("腾讯工具未返回数据对象。");
        foreach (string field in new[] { "ret", "code" })
            if (payload.TryGetProperty(field, out var code))
            {
                if (code.ValueKind != JsonValueKind.Number || !code.TryGetInt32(out int value)) throw new InvalidDataException("腾讯业务状态无效。");
                if (value != 0) throw new TencentServiceException(value);
            }
        return payload.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Object ? data.Clone() : payload.Clone();
    }
    static int Integer(JsonElement value, string field, int maximum)
    {
        if (!value.TryGetProperty(field, out var n)) return 0; // proto3 omits numeric zero.
        if (n.ValueKind != JsonValueKind.Number || !n.TryGetInt32(out int result) || result < 0 || result > maximum) throw new InvalidDataException("腾讯表格区域超出读取上限。");
        return result;
    }
    internal static string Text(JsonElement value, string field) => value.ValueKind == JsonValueKind.Object && value.TryGetProperty(field, out var s) && s.ValueKind == JsonValueKind.String ? s.GetString() ?? "" : "";
    async Task<List<TencentTable>> Tables(bool onlyReviews, CancellationToken ct)
    {
        if (!onlyReviews && readSheets.Length == 0) return [];
        var info = await Call("sheet.get_sheet_info", new { file_id = fileId }, ct);
        if (!info.TryGetProperty("sheets", out var list) || list.ValueKind != JsonValueKind.Array || list.GetArrayLength() > 1000) throw new InvalidDataException("腾讯未返回子表信息。");
        var tables = new List<TencentTable>(); var names = new HashSet<string>(); var ids = new HashSet<string>();
        foreach (var item in list.EnumerateArray())
        {
            string title = Text(item, "sheet_name"), id = Text(item, "sheet_id");
            if (!(onlyReviews ? title == writeSheetName : readSheets.Any(s => s.Name == title))) continue;
            if (!names.Add(title) || !Regex.IsMatch(id, @"\A[A-Za-z0-9_-]{1,180}\z") || !ids.Add(id) || Text(item, "sheet_type") is not ("worksheet" or "")) throw new InvalidDataException("目标表名称、类型或 ID 无效。");
            int rows = Integer(item, "row_count", 1_048_576), cols = Integer(item, "col_count", 16384);
            bool used = item.TryGetProperty("used_range", out var area) && area.ValueKind == JsonValueKind.Object;
            int usedRows = used ? Integer(area, "row_count", 20_000) : rows;
            int usedCols = used ? Integer(area, "col_count", 200) : cols;
            if (usedRows > 20_000 || usedCols > 200 || usedRows > rows || usedCols > cols || (usedRows == 0) != (usedCols == 0)) throw new InvalidDataException("指定表超过读取上限（20,000行、200列）或区域信息不完整。");
            var cells = new List<TencentCell>();
            if (usedCols > 0)
                for (int start = 0; start < usedRows;)
                {
                    int end = Math.Min(usedRows, start + Math.Min(1000, 20_000 / usedCols)) - 1;
                    cells.AddRange(await Cells(id, start, end, usedCols, ct)); start = end + 1;
                }
            tables.Add(new(id, title, rows, cols, usedRows, usedCols, cells.ToArray()));
        }
        return tables;
    }
    async Task<TencentCell[]> Cells(string sheetId, int start, int end, int width, CancellationToken ct)
    {
        if (width <= 0) return [];
        var result = await Call("sheet.get_cell_data", new { file_id = fileId, sheet_id = sheetId, start_row = start, start_col = 0, end_row = end, end_col = width - 1, return_csv = false }, ct);
        if (!result.TryGetProperty("cells", out var list)) return [];
        if (list.ValueKind != JsonValueKind.Array || list.GetArrayLength() > 20_000) throw new InvalidDataException("腾讯返回单元格格式异常。");
        var cells = new List<TencentCell>(); var seen = new HashSet<(int, int)>();
        foreach (var item in list.EnumerateArray())
        {
            int row = Integer(item, "row", 1_048_575), col = Integer(item, "col", 16383);
            if (row < start || row > end || col >= width || !seen.Add((row, col))) throw new InvalidDataException("腾讯返回的单元格不在请求区域。");
            string type = Text(item, "value_type"); string text = Text(item, "string_value");
            if (type == "NUMBER" && item.TryGetProperty("number_value", out var number)) text = number.GetRawText();
            if (type == "FORMULA") text = Text(item, "formula");
            if (type == "BOOL" && item.TryGetProperty("bool_value", out var boolean)) text = boolean.GetRawText();
            if (text.Length == 0 && type == "RICH_STRING" && item.TryGetProperty("rich_string", out var segments) && segments.ValueKind == JsonValueKind.Array)
                text = string.Concat(segments.EnumerateArray().Select(s => Text(s, "text")));
            string[] profiles = item.TryGetProperty("hyperlinks", out var hyperlinks) && hyperlinks.ValueKind == JsonValueKind.Array
                ? hyperlinks.EnumerateArray().Take(64).Select(h => Text(h, "url")).Where(u => SteamIds.Direct(u) != null).Distinct(StringComparer.Ordinal).ToArray() : [];
            if (text.Length > 10000) throw new InvalidDataException("腾讯单元格内容过长。");
            if (text.Length != 0 || profiles.Length != 0) cells.Add(new(row, col, text, type is "STRING" or "RICH_STRING" or "TIME_STRING") { ProfileLinks = profiles });
        }
        return cells.ToArray();
    }
    public async Task<TencentReadResult> Read(CancellationToken ct = default)
    {
        await gate.WaitAsync(ct);
        try { readBytes = 0; return TencentTableParser.Parse(await Tables(false, ct), source, layout, readSheets); }
        finally { gate.Release(); }
    }
    public async Task<TencentUploadReceipt> Append(ReviewEvent review, bool uncertain, Action beforeWrite, CancellationToken ct = default,
        TencentUploadPlan? priorPlan = null, Action<TencentUploadPlan>? savePlan = null, int? roundSequence = null)
    {
        if (!Guid.TryParse(review.Id, out _) || !SteamIds.Valid(review.SteamId) || review.Comment.Length > 2000 || review.Name.Length > 500)
            throw new InvalidDataException("评价格式无效。");
        await gate.WaitAsync(ct);
        bool mutated = false;
        try
        {
            readBytes = 0;
            var table = (await Tables(true, ct)).SingleOrDefault() ?? throw new InvalidDataException($"没有找到写入工作表“{writeSheetName}”，未修改在线表格。");
            var map = TencentTableParser.ReviewColumns(table, layout, fileId);
            string rating = ReviewText.Format(review), profile = SteamIds.Url(review.SteamId);
            string marker = "[NR评价:" + review.Id + "]";
            var legacy = table.Cells.Where(c => c.Column == map.Rating && c.Text.Contains(marker, StringComparison.Ordinal)).ToArray();
            if (legacy.Length > 1) throw new TencentUploadUncertainException("发现重复旧评价标识，请人工核对在线记录。");
            int row; bool recovered = false; TencentUploadPlan plan;
            bool MatchesRow(int index, TencentCell[] cells, int? sequence) =>
                cells.Any(c => c.Row == index && c.Column == map.Name && c.Text == review.Name)
                && cells.Any(c => c.Row == index && c.Column == map.Link && (SteamIds.Direct(c.Text) == review.SteamId || c.ProfileLinks.Any(u => SteamIds.Direct(u) == review.SteamId)))
                && cells.Any(c => c.Row == index && c.Column == map.Rating && ReviewText.Clean(c.Text) == rating)
                && (map.Sequence < 0 || sequence == null || cells.Any(c => c.Row == index && c.Column == map.Sequence && c.Text == sequence.Value.ToString(CultureInfo.InvariantCulture)));
            if (uncertain && priorPlan != null)
            {
                plan = priorPlan; row = plan.Row - 1;
                if (plan.SheetId != table.Id || plan.NameColumn != map.Name || plan.RatingColumn != map.Rating || plan.LinkColumn != map.Link
                    || plan.SequenceColumn != map.Sequence || row < 0 || row >= 20_000 || !MatchesRow(row, table.Cells, plan.Sequence))
                    throw new TencentUploadUncertainException("上次预留行内容已改变或缺失，请人工核对后使用“核实后重试”。未重复追加。");
                recovered = true;
            }
            else if (legacy.Length == 1)
            {
                row = legacy[0].Row;
                if (!MatchesRow(row, table.Cells, null)) throw new TencentUploadUncertainException("旧评价标识对应内容不一致，请人工核对。");
                int? sequence = map.Sequence >= 0 && int.TryParse(table.Cells.FirstOrDefault(c => c.Row == row && c.Column == map.Sequence)?.Text, out int n) ? n : null;
                plan = new(table.Id, row + 1, map.Name, map.Rating, map.Link, map.Sequence, sequence);
                recovered = true;
            }
            else
            {
                if (uncertain) throw new TencentUploadUncertainException("上次上传结果待核实，未自动重复追加。请核对文档后使用“核实后重试”。");
                row = table.Cells.Select(c => c.Row).DefaultIfEmpty(-1).Max() + 1;
                if (row >= 20_000 || map.HeaderRow >= row) throw new InvalidDataException("追加位置无效或达到行数上限。");
                int? sequence = null;
                if (map.Sequence >= 0)
                {
                    string? last = table.Cells.Where(c => c.Column == map.Sequence).OrderByDescending(c => c.Row).FirstOrDefault()?.Text;
                    if (roundSequence.HasValue)
                    {
                        if (roundSequence.Value < 1) throw new InvalidDataException("同局序号无效。");
                        sequence = roundSequence;
                    }
                    else
                    {
                        if (last != null && (!int.TryParse(last, out int number) || number < 0 || number >= int.MaxValue))
                            throw new InvalidDataException("末尾对局序号无效，未追加评价。");
                        sequence = last == null ? 1 : int.Parse(last, CultureInfo.InvariantCulture) + 1;
                    }
                }
                plan = new(table.Id, row + 1, map.Name, map.Rating, map.Link, map.Sequence, sequence);
                savePlan?.Invoke(plan); beforeWrite(); mutated = true;
                if (row >= table.RowCount)
                    await Call("sheet.insert_dimension", new { file_id = fileId, sheet_id = table.Id, dimension_type = "row", index = Math.Max(0, table.RowCount - 1), count = 1, direction = "after" }, ct);
                var destination = await Cells(table.Id, row, row, Math.Max(table.UsedColumns, new[] { map.Name, map.Rating, map.Link, map.Sequence }.Max() + 1), ct);
                if (destination.Length != 0) throw new TencentUploadUncertainException("追加行已被其他编辑占用，请核对后重试。");
                var values = new[] { (map.Name, review.Name), (map.Rating, rating), (map.Link, profile) }
                    .Select(v => (object)new { row, col = v.Item1, value_type = "STRING", string_value = v.Item2 }).ToList();
                if (sequence.HasValue) values.Add(new { row, col = map.Sequence, value_type = "NUMBER", number_value = sequence.Value });
                await Call("sheet.set_range_value", new { file_id = fileId, sheet_id = table.Id, values }, ct);
            }
            savePlan?.Invoke(plan); beforeWrite(); mutated = true;
            await Call("sheet.set_link", new { file_id = fileId, sheet_id = table.Id, row, col = map.Link, url = profile, display_text = profile }, ct);
            var verified = await Cells(table.Id, row, row, Math.Max(table.UsedColumns, new[] { map.Name, map.Rating, map.Link, map.Sequence }.Max() + 1), ct);
            if (!MatchesRow(row, verified, plan.Sequence))
                throw new TencentUploadUncertainException("写后核对未通过，已保留本机评价，稍后继续核实。");
            return new(row + 1, recovered);
        }
        catch (TencentUploadUncertainException) { throw; }
        catch (Exception ex) when (mutated && ex is IOException or OperationCanceledException or InvalidDataException)
        { throw new TencentUploadUncertainException("上传已发出但结果未确认。本机评价及预留行回执已保留，下次会先核对预留行，避免重复追加。"); }
        finally { gate.Release(); }
    }

    // Explicit maintenance only. Preserve an exact local backup before changing any online cell.
    public async Task<TencentTextCleanupResult> CleanLegacyMetadata(Action<TencentTextChange[]> backup, CancellationToken ct = default)
    {
        await gate.WaitAsync(ct);
        try
        {
            readBytes = 0;
            var table = (await Tables(true, ct)).SingleOrDefault() ?? throw new InvalidDataException($"没有找到写入工作表“{writeSheetName}”。");
            var map = TencentTableParser.ReviewColumns(table, layout, fileId);
            var changes = table.Cells.Where(c => c.Column == map.Rating && c.IsText)
                .Select(c => new TencentTextChange(table.Id, c.Row + 1, c.Column, c.Text, ReviewText.Clean(c.Text)))
                .Where(c => c.Before != c.After && (c.Before.Contains("[NR评价:") || c.Before.Contains("[NR对局:")
                    || Regex.IsMatch(c.Before, @"[；;]\s*时间[：:]\s*\d{4}-\d{2}-\d{2}\s+\d{2}:\d{2}:\d{2}\s*UTC"))).ToArray();
            if (changes.Length == 0) return new(0, 0);
            backup(changes); int changed = 0, skipped = 0;
            foreach (var change in changes)
            {
                int row = change.Row - 1;
                var current = await Cells(table.Id, row, row, Math.Max(table.UsedColumns, map.Rating + 1), ct);
                if (!current.Any(c => c.Column == map.Rating && c.Text == change.Before)) { skipped++; continue; }
                await Call("sheet.set_range_value", new { file_id = fileId, sheet_id = table.Id,
                    values = new[] { new { row, col = map.Rating, value_type = "STRING", string_value = change.After } } }, ct);
                var verified = await Cells(table.Id, row, row, Math.Max(table.UsedColumns, map.Rating + 1), ct);
                if (!verified.Any(c => c.Column == map.Rating && c.Text == change.After))
                    throw new IOException("在线清理后核对未通过，原文已保存在本机备份。");
                changed++;
            }
            return new(changed, skipped);
        }
        finally { gate.Release(); }
    }

    public void Dispose() { http.Dispose(); gate.Dispose(); }
}
