using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using NightReignRecorder.Core;

public static class TencentReadOnlyTests
{
    const string ShareId = "DTEST_NIGHTREIGN", FileId = "300000000$READONLY";
    const string Client = "mock-client-secret", Open = "mock-open-secret", Token = "mock-token-secret";
    static readonly string[] Titles = ["野排记录", "红黑榜", "社区被挂的人"];
    static TencentCredentials Credentials => new(Client, Open, Token);
    static TencentSettings Settings => new() { DocumentUrl = "https://docs.qq.com/sheet/" + ShareId + "?tab=BB08J2" };
    static string Id(uint value) => SteamIds.FromAccount(value);
    static object Text(string value) => new { cellValue = new { text = value } };
    static object Number(long value) => new { cellValue = new { number = value } };
    static object Link(string name, string url) => new { cellValue = new { link = new { text = name, url } } };
    static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
    static async Task<Exception> Failure(Func<Task> action)
    {
        try { await action(); }
        catch (Exception ex) { return ex; }
        throw new Exception("Expected the operation to reject the response.");
    }
    static void Redacted(Exception ex)
    {
        foreach (var secret in new[] { Client, Open, Token }) Check(!ex.ToString().Contains(secret, StringComparison.Ordinal), "Credentials leaked through an exception.");
    }

    public static async Task Run(string outputDirectory)
    {
        Directory.CreateDirectory(outputDirectory);
        var passed = new List<string>();
        async Task Test(string name, Func<Task> action) { await action(); passed.Add("PASS " + name); }
        try
        {
            await Test("GET converter, exact title whitelist, typed values and pagination", async () =>
            {
                var handler = new ReadHandler();
                var normal = new Sheet(Titles[0], "BB08J2", 1001, 10);
                normal.Rows[0] = [Text("SteamID64"), Text("Steam昵称"), Text("评价"), Text("监牢数量"), Text("资料"), Text(""), Text("")];
                normal.Rows[1] = [Text(Id(123)), Text("玩家 A"), Text("愿意救援"), Number(2), Link("证据", "https://example.test/evidence"), Text(""), Text("空表头之后的备注")];
                normal.Rows[2] = [Text(Id(124)), Text(Id(125)), Text("17 位数字昵称必须保留，不可当作账号")];
                normal.Rows[1000] = [Link("玩家 B", SteamIds.Url(Id(456))), Text(""), Text("配合很好")];
                var community = new Sheet(Titles[2], "COMMUNITY", 2, 3);
                community.Rows[0] = [Text("SteamID"), Text("昵称"), Text("备注")];
                community.Rows[1] = [Text(""), Text(Id(126)), Text("不能用 17 位数字昵称关联")];
                handler.Sheets.AddRange([normal, new(Titles[1], "BOARD", 0, 0), community,
                    new("野排记录 ", "TRAILING", 999999, 999), new("其他表", "PRIVATE", 999999, 999), new("红黑榜备份", "BACKUP", 999999, 999)]);
                var settings = Settings;
                using var client = new TencentReadOnlyClient(settings, Credentials, handler);
                var result = await client.Read();
                Check(settings.FileId.Length == 0 && settings.SheetId.Length == 0 && settings.DocumentUrl == Settings.DocumentUrl, "Reader mutated settings.");
                Check(handler.ConverterTypes.SequenceEqual([2]) && handler.ConverterValues.SequenceEqual([ShareId]), "Official encodedID converter was not used.");
                Check(handler.RangeRequests.Count == 3 && handler.RangeRequests[0].Range == "A1:J1000" && handler.RangeRequests[1].Range == "A1001:J1001", "Incorrect page boundaries.");
                Check(handler.RangeRequests.All(r => r.Id is "BB08J2" or "COMMUNITY"), "An unapproved sheet range was read.");
                Check(result.ReadSheets.SequenceEqual(Titles) && result.MissingSheets.Length == 0, "Read sheet names differ from exact whitelist.");
                Check(result.Entries.Length == 3 && result.UnmatchedRows == 1, "Nickname-only rows were imported or valid entries were lost.");
                Check(result.Entries.Single(e => e.SteamId == Id(124)).Name == Id(125) && result.Entries.All(e => e.SteamId != Id(125) && e.SteamId != Id(126)), "A numeric nickname was used as an account identity or changed.");
                var a = result.Entries.Single(e => e.SteamId == Id(123));
                Check(a.Name == "玩家 A" && a.Row == 2 && a.SourceSheet == Titles[0] && a.SourceUrl == Settings.DocumentUrl, "Entry attribution was not retained.");
                Check(a.Content.Contains("评价：愿意救援") && a.Content.Contains("监牢数量：2") && a.Content.Contains("资料：证据 (https://example.test/evidence)") && a.Content.Contains("G列：空表头之后的备注"), "Typed values or blank header tails were lost.");
                Check(!a.Content.Contains("SteamID") && !a.Content.Contains("玩家 A") && !a.Content.Contains(Id(123)), "Clear identity columns were copied into content.");
                var b = result.Entries.Single(e => e.SteamId == Id(456));
                Check(b.Name == "玩家 B" && b.Row == 1001 && b.Content == "评价：配合很好", "Typed profile link did not identify the exact account.");
                Check(handler.Methods.All(m => m == "GET") && handler.MetadataRequests == 1, "A write or redundant metadata request was made.");
            });
            await Test("Custom read titles and empty selection also apply to legacy GET access", async () =>
            {
                var handler=new ReadHandler{PermittedTitles=["我的联机记录"]};var custom=new Sheet("我的联机记录","CUSTOM",2,3);
                custom.Rows[0]=[Text("SteamID64"),Text("昵称"),Text("评价")];custom.Rows[1]=[Text(Id(1001)),Text("玩家"),Text("自定义评价")];
                handler.Sheets.AddRange([custom,new("我的联机记录备份","UNSELECTED",999999,999)]);
                var settings=Settings;settings.ReadSheets=[new("我的联机记录",TencentWorksheets.Reviews)];settings.WriteSheetName="点评归档";
                using(var client=new TencentReadOnlyClient(settings,Credentials,handler))
                {
                    var read=await client.Read();Check(read.ReadSheets.SequenceEqual(["我的联机记录"]) && handler.RangeRequests.All(r=>r.Id=="CUSTOM"),"Legacy reader fetched an unselected custom table");
                    Check(read.Entries.Single().Role==TencentWorksheets.Reviews && read.Entries.Single().ReviewText=="自定义评价","Legacy custom source lost evaluation role");
                }
                var emptyHandler=new ReadHandler();settings.ReadSheets=[];
                using var empty=new TencentReadOnlyClient(settings,Credentials,emptyHandler);
                Check((await empty.Read()).Entries.Length==0 && emptyHandler.Methods.Count==0,"No-read legacy selection consumed API quota");
            });
            await Test("All missing sheet names and no near-match range requests", async () =>
            {
                var handler = new ReadHandler();
                handler.Sheets.AddRange([new(" 野排记录", "OTHER1", 3, 3), new("红黑榜备份", "OTHER2", 3, 3), new("社区被挂的人。", "OTHER3", 3, 3)]);
                using var client = new TencentReadOnlyClient(Settings, Credentials, handler);
                var result = await client.Read();
                Check(result.MissingSheets.SequenceEqual(Titles) && result.ReadSheets.Length == 0 && result.Entries.Length == 0 && handler.RangeRequests.Count == 0, "Missing or near-match handling failed.");
            });
            await Test("No header, exact profile identities, numeric precision and ambiguous IDs", async () =>
            {
                var handler = new ReadHandler();
                var sheet = new Sheet(Titles[1], "BOARD", 6, 3);
                sheet.Rows[0] = [Text(Id(101)), Text("没有表头的备注"), Number(12)];
                sheet.Rows[1] = [Link("主页昵称", SteamIds.Url(Id(102)) + "?l=schinese"), Text("主页超链接备注")];
                sheet.Rows[2] = [Number(long.Parse(Id(103))), Text("数字账号不能精确关联")];
                sheet.Rows[3] = [Text("昵称相同"), Text("不能关联")];
                sheet.Rows[4] = [Text(Id(104)), Text(Id(105)), Text("两个账号存在歧义")];
                sheet.Rows[5] = [Text("https://steamcommunity.com.evil.test/profiles/" + Id(106)), Text("伪造主机不能关联")];
                handler.Sheets.Add(sheet);
                using var client = new TencentReadOnlyClient(Settings, Credentials, handler);
                var result = await client.Read();
                Check(result.Entries.Length == 2 && result.UnmatchedRows == 4, "Unsafe account identity was accepted.");
                Check(result.Entries[0].Content == "B列：没有表头的备注；C列：12" && result.Entries[1].Name == "主页昵称", "Headerless content or link name lost.");
                Check(result.Entries.All(e => SteamIds.Valid(e.SteamId) && e.Content.Length > 0 && e.Content.Length <= 2000), "Invalid imported entry.");
            });
            await Test("Column-based page size, full used width and content length", async () =>
            {
                var handler = new ReadHandler();
                var sheet = new Sheet(Titles[0], "WIDE", 51, 200);
                sheet.Rows[0] = [Text("SteamID64"), Text("备注")];
                sheet.Rows[50] = [Text(Id(107)), Text(new string('长', 3000))];
                handler.Sheets.Add(sheet);
                using var client = new TencentReadOnlyClient(Settings, Credentials, handler);
                var result = await client.Read();
                Check(handler.RangeRequests.Select(r => r.Range).SequenceEqual(["A1:GR50", "A51:GR51"]), "Page exceeded the 10,000-cell bound.");
                Check(result.Entries.Single().Content.Length == 2000, "Content was not bounded to 2000 characters.");
            });
            await Test("Hard row and column caps return no partial result", async () =>
            {
                foreach (var dimensions in new[] { (Rows: 20001, Columns: 3), (Rows: 2, Columns: 201) })
                {
                    var handler = new ReadHandler(); handler.Sheets.Add(new(Titles[0], "LIMIT", dimensions.Rows, dimensions.Columns));
                    using var client = new TencentReadOnlyClient(Settings, Credentials, handler);
                    var ex = await Failure(async () => { await client.Read(); });
                    Check(ex is InvalidDataException && ex.Message.Contains("上限") && handler.RangeRequests.Count == 0, "Oversized sheet was partially read.");
                    Redacted(ex);
                }
            });
            await Test("FileID mode resolves a valid source share URL without changing settings", async () =>
            {
                var settings = new TencentSettings { FileId = FileId };
                var handler = new ReadHandler(); var sheet = new Sheet(Titles[0], "FILEMODE", 1, 2);
                sheet.Rows[0] = [Text(Id(108)), Text("明确备注")]; handler.Sheets.Add(sheet);
                using var client = new TencentReadOnlyClient(settings, Credentials, handler);
                var result = await client.Read();
                Check(handler.ConverterTypes.SequenceEqual([1]) && handler.ConverterValues.SequenceEqual([FileId]), "FileID conversion direction was wrong.");
                Check(result.Entries.Single().SourceUrl == "https://docs.qq.com/sheet/" + ShareId + "?tab=FILEMODE" && settings.DocumentUrl.Length == 0, "Source URL invalid or settings changed.");
            });
            await Test("Business errors, HTTP failures and transport errors redact secrets", async () =>
            {
                foreach (var mode in new[] { "business-ret", "business-code", "http", "transport", "json", "bad-code" })
                {
                    var handler = new ReadHandler { FailureMode = mode };
                    using var client = new TencentReadOnlyClient(Settings, Credentials, handler);
                    var ex = await Failure(async () => { await client.Read(); });
                    Check(ex is IOException or InvalidDataException, "API failure did not produce a safe IO/data error.");
                    if (mode.StartsWith("business", StringComparison.Ordinal)) Check(ex.Message.Contains("37019"), "Business error was ignored.");
                    Redacted(ex); Check(handler.Methods.SequenceEqual(["GET"]), "Failure caused another request or a write.");
                }
            });
            await Test("Response size is bounded before parsing", async () =>
            {
                var handler = new ReadHandler { FailureMode = "oversize" };
                using var client = new TencentReadOnlyClient(Settings, Credentials, handler);
                var ex = await Failure(async () => { await client.Read(); });
                Check(ex is InvalidDataException && ex.Message.Contains("8 MiB"), "Unbounded response accepted."); Redacted(ex);
            });
            await Test("Reject non-Tencent, non-HTTPS and non-sheet URLs before requests", async () =>
            {
                foreach (var url in new[] { "http://docs.qq.com/sheet/ABC", "https://docs.qq.com.evil.test/sheet/ABC", "https://user@docs.qq.com/sheet/ABC", "https://docs.qq.com:444/sheet/ABC", "https://docs.qq.com/smartsheet/ABC", "https://evil.test/sheet/ABC" })
                {
                    var handler = new ReadHandler();
                    var ex = await Failure(() => { using var client = new TencentReadOnlyClient(new() { DocumentUrl = url, FileId = FileId }, Credentials, handler); return Task.CompletedTask; });
                    Check(ex is ArgumentException && handler.Methods.Count == 0, "Invalid destination was accepted."); Redacted(ex);
                }
            });
        }
        finally { await File.WriteAllLinesAsync(Path.Combine(outputDirectory, "tencent-readonly-tests.txt"), passed); }
    }

    sealed class Sheet(string title, string id, int rows, int columns)
    {
        public string Title { get; } = title;
        public string Id { get; } = id;
        public int RowCount { get; } = rows;
        public int ColumnCount { get; } = columns;
        public Dictionary<int, object[]> Rows { get; } = [];
    }
    sealed record RangeRequest(string Id, string Range);

    sealed class ReadHandler : HttpMessageHandler
    {
        public string[] PermittedTitles { get; init; } = Titles;
        public List<Sheet> Sheets { get; } = [];
        public List<string> Methods { get; } = [];
        public List<int> ConverterTypes { get; } = [];
        public List<string> ConverterValues { get; } = [];
        public List<RangeRequest> RangeRequests { get; } = [];
        public int MetadataRequests { get; private set; }
        public string FailureMode { get; init; } = "";
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Methods.Add(request.Method.Method);
            var uri = request.RequestUri!;
            Check(request.Method == HttpMethod.Get && request.Content == null, "Only bodyless GET requests are authorized.");
            Check(uri.Scheme == "https" && uri.Host == "docs.qq.com" && uri.Port == 443 && uri.UserInfo.Length == 0, "Unauthorized Tencent destination.");
            Check(request.Headers.GetValues("Client-Id").Single() == Client && request.Headers.GetValues("Open-Id").Single() == Open && request.Headers.GetValues("Access-Token").Single() == Token, "Missing authentication headers.");
            if (FailureMode == "business-ret") return Result(new { ret = 37019, msg = Token + Client + Open });
            if (FailureMode == "business-code") return Result(new { code = 37019, message = Token + Client + Open });
            if (FailureMode == "bad-code") return Result(new { ret = Token });
            if (FailureMode == "http") return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Found) { ReasonPhrase = Token, Headers = { Location = new Uri("https://evil.test/" + Token) } });
            if (FailureMode == "transport") throw new HttpRequestException(Token + Client + Open);
            if (FailureMode == "json") return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("invalid " + Token + Client + Open) });
            if (FailureMode == "oversize") return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(new string('x', 8 * 1024 * 1024 + 1)) });
            if (uri.AbsolutePath == "/openapi/drive/v2/util/converter")
            {
                var query = uri.Query.TrimStart('?').Split('&').Select(p => p.Split('=', 2)).ToDictionary(p => p[0], p => Uri.UnescapeDataString(p[1]));
                int type = int.Parse(query["type"]); ConverterTypes.Add(type); ConverterValues.Add(query["value"]);
                Check(type == 2 ? query["value"] == ShareId : type == 1 && query["value"] == FileId, "Converter parameters invalid.");
                return type == 2 ? Result(new { ret = 0, msg = "Succeed", data = new { fileID = FileId } }) : Result(new { ret = 0, data = new { encodedID = ShareId } });
            }
            var segments = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries).Select(Uri.UnescapeDataString).ToArray();
            Check(segments.Length is 5 or 7 && segments[0] == "openapi" && segments[1] == "spreadsheet" && segments[2] == "v3" && segments[3] == "files" && segments[4] == FileId, "Unverified endpoint used.");
            if (segments.Length == 5)
            {
                MetadataRequests++;
                Check(!uri.Query.Contains("concise=1"), "Used bounds were omitted.");
                return Result(new { code = 0, message = "Succeed", data = new { properties = Sheets.Select(s => new { sheetId = s.Id, title = s.Title, rowCount = s.RowCount, columnCount = s.ColumnCount, rowTotal = Math.Max(s.RowCount, 100000), columnTotal = Math.Max(s.ColumnCount, 200) }).ToArray() } });
            }
            var sheet = Sheets.Single(s => s.Id == segments[5]);
            Check(PermittedTitles.Contains(sheet.Title, StringComparer.Ordinal), "A non-whitelisted sheet range was requested.");
            var range = Regex.Match(segments[6], @"\AA(\d+):([A-Z]+)(\d+)\z");
            Check(range.Success, "Invalid A1 range.");
            int first = int.Parse(range.Groups[1].Value) - 1, last = int.Parse(range.Groups[3].Value), width = 0;
            foreach (char c in range.Groups[2].Value) width = width * 26 + c - 'A' + 1;
            Check(first >= 0 && last > first && last <= sheet.RowCount && last - first <= 1000 && width <= 200 && (last - first) * width <= 10000 && width == sheet.ColumnCount, "Unsafe range size or omitted trailing columns.");
            RangeRequests.Add(new(sheet.Id, segments[6]));
            var rows = Enumerable.Range(first, last - first).Select(r => sheet.Rows.TryGetValue(r, out var values) ? (object)new { values } : new { }).ToArray();
            // Both direct V3 payloads and documented ret/data envelopes must be accepted.
            return RangeRequests.Count % 2 == 0 ? Result(new { gridData = new { startRow = first, startColumn = 0, rows } })
                : Result(new { ret = 0, msg = "Succeed", data = new { gridData = new { startRow = first, startColumn = 0, rows } } });
        }
        static Task<HttpResponseMessage> Result(object body) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        { Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json") });
    }
}
