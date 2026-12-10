using System.IO.Compression;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Sts2Launcher.Core.Llm;
using Sts2Launcher.Core.Logs;
using Sts2Launcher.Core.Saves;
using Sts2Launcher.Core.Steam.Cloud;
using Sts2Launcher.Core.WebDav;
using Xunit;

namespace Sts2Launcher.Core.Tests;

public class SnapshotTests
{
    private static void Write(string root, string relative, string text)
    {
        string path = Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    [Fact]
    public void CreateListRestore()
    {
        using var temp = new TempDir();
        string saves = Path.Combine(temp.Path, "default", "1");
        var snapshots = new SaveSnapshots(saves, temp.Sub("snapshots"), () => false);

        Assert.Null(snapshots.Create(SaveSnapshots.ManualReason));
        Assert.Throws<InvalidOperationException>(() => snapshots.Create(SaveSnapshots.ManualReason, requireFiles: true));

        Write(saves, "profile.save", "p1");
        Write(saves, "profile1/saves/progress.save", "old");
        var first = snapshots.Create(SaveSnapshots.ManualReason)!;
        Assert.Equal(2, first.FileCount);
        Assert.Equal("手动", first.ReasonText);

        Write(saves, "profile1/saves/progress.save", "new");
        Write(saves, "profile1/saves/current_run.save", "run");
        snapshots.Restore(first.Id);

        Assert.Equal("old", File.ReadAllText(Path.Combine(saves, "profile1", "saves", "progress.save")));
        Assert.False(File.Exists(Path.Combine(saves, "profile1", "saves", "current_run.save")));
        var list = snapshots.List();
        Assert.Equal(2, list.Count);
        Assert.Contains(list, s => s.Reason == SaveSnapshots.BeforeRestoreReason && s.FileCount == 3);
        Assert.DoesNotContain(Directory.GetDirectories(Path.Combine(temp.Path, "default")), d => d != saves);
    }

    [Fact]
    public void RetentionDeletesOldest()
    {
        using var temp = new TempDir();
        string saves = temp.Sub("saves");
        Write(saves, "profile.save", "x");
        var snapshots = new SaveSnapshots(saves, temp.Sub("snapshots"), () => false) { Retention = 2 };
        for (int i = 0; i < 4; i++) snapshots.Create("auto");
        Assert.Equal(2, snapshots.List().Count);
        Assert.Equal(2, snapshots.Retention);
    }

    [Fact]
    public void RefusesWhileGameRunning()
    {
        using var temp = new TempDir();
        string saves = temp.Sub("saves");
        Write(saves, "profile.save", "x");
        bool running = false;
        var snapshots = new SaveSnapshots(saves, temp.Sub("snapshots"), () => running);
        var snapshot = snapshots.Create("manual")!;
        running = true;
        Assert.Throws<InvalidOperationException>(() => snapshots.Restore(snapshot.Id));
        running = false;
        Assert.Throws<ArgumentException>(() => snapshots.Restore("..\\evil.zip"));
    }

    [Fact]
    public void RejectsTamperedArchives()
    {
        using var temp = new TempDir();
        string dir = temp.Sub("snapshots");
        string saves = temp.Sub("saves");
        Write(saves, "profile.save", "x");
        var snapshots = new SaveSnapshots(saves, dir, () => false);
        var good = snapshots.Create("manual")!;

        // An extra file not listed in the metadata, and a traversal path.
        string extra = Path.Combine(dir, "20990101-000000-extra.zip");
        File.Copy(good.FilePath, extra);
        using (var zip = ZipFile.Open(extra, ZipArchiveMode.Update))
        {
            zip.CreateEntry("../outside.txt");
        }
        Assert.Single(snapshots.List());
        Assert.Throws<InvalidDataException>(() => snapshots.Restore(Path.GetFileName(extra)));
        Assert.Equal("x", File.ReadAllText(Path.Combine(saves, "profile.save")));
    }
}

/// <summary>An in-memory WebDAV server: PROPFIND (Depth 0/1), GET, PUT, MKCOL.</summary>
internal sealed class FakeDav : HttpMessageHandler
{
    public readonly Dictionary<string, (byte[] Data, DateTimeOffset Modified, string ETag)> Files = new(StringComparer.Ordinal);
    public readonly HashSet<string> Folders = new(StringComparer.Ordinal) { "/dav/" };
    public int Gets;
    public string? LastAuth;
    private int _version;

    private static string Esc(string path) => string.Join("/", path.Split('/').Select(Uri.EscapeDataString));

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        LastAuth = request.Headers.Authorization?.ToString();
        string path = Uri.UnescapeDataString(request.RequestUri!.AbsolutePath);
        switch (request.Method.Method)
        {
            case "GET":
                Gets++;
                return Files.TryGetValue(path, out var f)
                    ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(f.Data) }
                    : new HttpResponseMessage(HttpStatusCode.NotFound);
            case "PUT":
                if (!Folders.Contains(path[..(path.LastIndexOf('/') + 1)])) return new HttpResponseMessage(HttpStatusCode.Conflict);
                Files[path] = (await request.Content!.ReadAsByteArrayAsync(ct), DateTimeOffset.UtcNow.AddSeconds(++_version), "e" + _version);
                return new HttpResponseMessage(HttpStatusCode.Created);
            case "MKCOL":
                if (!path.EndsWith('/')) path += "/";
                return Folders.Add(path) ? new HttpResponseMessage(HttpStatusCode.Created) : new HttpResponseMessage(HttpStatusCode.MethodNotAllowed);
            case "PROPFIND":
                if (!path.EndsWith('/')) path += "/";
                if (!Folders.Contains(path)) return new HttpResponseMessage(HttpStatusCode.NotFound);
                var xml = new StringBuilder("<?xml version=\"1.0\"?><d:multistatus xmlns:d=\"DAV:\">");
                xml.Append($"<d:response><d:href>{Esc(path)}</d:href><d:propstat><d:prop><d:resourcetype><d:collection/></d:resourcetype></d:prop><d:status>HTTP/1.1 200 OK</d:status></d:propstat></d:response>");
                if (request.Headers.GetValues("Depth").First() == "1")
                {
                    foreach (string folder in Folders.Where(d => d != path && d.StartsWith(path, StringComparison.Ordinal) && !d[path.Length..].TrimEnd('/').Contains('/')))
                    {
                        xml.Append($"<d:response><d:href>http://example.test{Esc(folder)}</d:href><d:propstat><d:prop><d:resourcetype><d:collection/></d:resourcetype></d:prop><d:status>HTTP/1.1 200 OK</d:status></d:propstat></d:response>");
                    }
                    foreach (var (file, info) in Files.Where(kv => kv.Key.StartsWith(path, StringComparison.Ordinal) && !kv.Key[path.Length..].Contains('/')))
                    {
                        xml.Append($"<d:response><d:href>{Esc(file)}</d:href><d:propstat><d:prop><d:resourcetype/><d:getcontentlength>{info.Data.Length}</d:getcontentlength>"
                            + $"<d:getlastmodified>{info.Modified:R}</d:getlastmodified><d:getetag>\"{info.ETag}\"</d:getetag></d:prop><d:status>HTTP/1.1 200 OK</d:status></d:propstat></d:response>");
                    }
                }
                xml.Append("</d:multistatus>");
                return new HttpResponseMessage((HttpStatusCode)207) { Content = new StringContent(xml.ToString(), Encoding.UTF8, "application/xml") };
            default:
                return new HttpResponseMessage(HttpStatusCode.MethodNotAllowed);
        }
    }
}

public class WebDavTests
{
    [Fact]
    public void ParsesPropfindChildrenOnly()
    {
        string xml = """
            <?xml version="1.0" encoding="utf-8"?>
            <D:multistatus xmlns:D="DAV:">
              <D:response><D:href>/dav/saves/</D:href><D:propstat><D:prop><D:resourcetype><D:collection/></D:resourcetype></D:prop><D:status>HTTP/1.1 200 OK</D:status></D:propstat></D:response>
              <D:response><D:href>https://h.test/dav/saves/profile1/</D:href><D:propstat><D:prop><D:resourcetype><D:collection/></D:resourcetype></D:prop><D:status>HTTP/1.1 200 OK</D:status></D:propstat></D:response>
              <D:response><D:href>/dav/saves/my%20file.save</D:href><D:propstat><D:prop><D:resourcetype/><D:getcontentlength>12</D:getcontentlength>
                <D:getlastmodified>Wed, 09 Dec 2026 10:00:00 GMT</D:getlastmodified><D:getetag>W/"abc"</D:getetag></D:prop><D:status>HTTP/1.1 200 OK</D:status></D:propstat></D:response>
              <D:response><D:href>/other/escape.save</D:href></D:response>
              <D:response><D:href>/dav/saves/a/b.save</D:href></D:response>
            </D:multistatus>
            """;
        var items = WebDavClient.ParsePropfind(xml.Trim(), new Uri("https://h.test/dav/saves/"));
        Assert.Equal(2, items.Count);
        Assert.True(items[0].IsFolder);
        Assert.Equal("profile1", items[0].Name);
        Assert.Equal("my file.save", items[1].Name);
        Assert.Equal(12, items[1].Size);
        Assert.Equal("abc", items[1].ETag);
        Assert.Equal(new DateTimeOffset(2026, 12, 9, 10, 0, 0, TimeSpan.Zero), items[1].Modified);
    }

    [Fact]
    public void RejectsDtdAndBadUrls()
    {
        string xml = "<?xml version=\"1.0\"?><!DOCTYPE x [<!ENTITY e SYSTEM \"file:///etc/passwd\">]><x>&e;</x>";
        Assert.ThrowsAny<System.Xml.XmlException>(() => WebDavClient.ParsePropfind(xml, new Uri("https://h.test/")));
        Assert.Throws<WebDavException>(() => WebDavClient.ParseBaseUrl("ftp://h.test/"));
        Assert.Throws<WebDavException>(() => WebDavClient.ParseBaseUrl("https://user:pw@h.test/"));
        Assert.Equal("https://h.test/dav/", WebDavClient.ParseBaseUrl("https://h.test/dav").ToString());
    }

    [Theory]
    [InlineData("default", "default")]
    [InlineData(" My Phone! ", "my-phone")]
    [InlineData("..", "global")]
    [InlineData("", "global")]
    public void SanitizesSlotLikeAndroid(string input, string expected) => Assert.Equal(expected, WebDavRemote.SanitizeSlot(input));

    [Fact]
    public async Task PushThenPullBetweenTwoComputers()
    {
        using var temp = new TempDir();
        var dav = new FakeDav();
        string pcA = temp.Sub("a"), pcB = temp.Sub("b");
        File.WriteAllText(Path.Combine(pcA, "profile.save"), "A1");
        Directory.CreateDirectory(Path.Combine(pcA, "profile1", "saves", "history"));
        File.WriteAllText(Path.Combine(pcA, "profile1", "saves", "history", "1.run"), "run");
        File.WriteAllText(Path.Combine(pcA, "not-a-save.txt"), "ignored");

        using (var client = new WebDavClient("https://example.test/dav/", "u", "p", dav))
        {
            var sync = new CloudSync(new WebDavRemote(client, "default"), pcA, temp.Sub("stateA"));
            var pushed = await sync.PushAsync(false, null, CancellationToken.None);
            Assert.Equal(2, pushed.Transferred);
        }
        Assert.StartsWith("Basic ", dav.LastAuth);
        Assert.True(dav.Files.ContainsKey("/dav/SlayTheSpire2/saves/default/profile.save"));
        Assert.True(dav.Files.ContainsKey("/dav/SlayTheSpire2/saves/default/profile1/saves/history/1.run"));
        Assert.DoesNotContain(dav.Files.Keys, k => k.EndsWith("not-a-save.txt"));
        var manifest = JsonNode.Parse(dav.Files["/dav/SlayTheSpire2/saves/default/.sts2re/manifest.json"].Data)!;
        Assert.Equal(1, manifest["schema"]!.GetValue<int>());
        Assert.Equal(2, manifest["entries"]!.AsArray().Count);

        dav.Gets = 0;
        using (var client = new WebDavClient("https://example.test/dav/", "u", "p", dav))
        {
            var sync = new CloudSync(new WebDavRemote(client, "default"), pcB, temp.Sub("stateB"));
            var pulled = await sync.PullAsync(false, null, CancellationToken.None);
            Assert.Equal(2, pulled.Transferred);
        }
        // Manifest + two files; no extra downloads just to hash.
        Assert.Equal(3, dav.Gets);
        Assert.Equal("A1", File.ReadAllText(Path.Combine(pcB, "profile.save")));

        // Both sides change the same file: conflict, nothing overwritten.
        File.WriteAllText(Path.Combine(pcA, "profile.save"), "A2");
        using (var client = new WebDavClient("https://example.test/dav/", "u", "p", dav))
        {
            await new CloudSync(new WebDavRemote(client, "default"), pcA, temp.Path + "/stateA").PushAsync(false, null, CancellationToken.None);
        }
        File.WriteAllText(Path.Combine(pcB, "profile.save"), "B2");
        using (var client = new WebDavClient("https://example.test/dav/", "u", "p", dav))
        {
            var sync = new CloudSync(new WebDavRemote(client, "default"), pcB, temp.Path + "/stateB");
            await Assert.ThrowsAsync<CloudConflictException>(() => sync.PullAsync(false, null, CancellationToken.None));
            Assert.Equal("B2", File.ReadAllText(Path.Combine(pcB, "profile.save")));
        }
    }

    [Fact]
    public async Task HashesFilesWithoutManifest()
    {
        using var temp = new TempDir();
        var dav = new FakeDav();
        dav.Folders.UnionWith(["/dav/SlayTheSpire2/", "/dav/SlayTheSpire2/saves/", "/dav/SlayTheSpire2/saves/phone/"]);
        dav.Files["/dav/SlayTheSpire2/saves/phone/profile.save"] = ("from-phone"u8.ToArray(), DateTimeOffset.UtcNow, "x1");
        using var client = new WebDavClient("https://example.test/dav/", null, null, dav);
        var files = await new WebDavRemote(client, "phone").ListAsync(CancellationToken.None);
        Assert.Single(files);
        Assert.Equal(40, files[0].Sha1.Length);
        Assert.True(dav.Files.ContainsKey("/dav/SlayTheSpire2/saves/phone/.sts2re/manifest.json"));
        Assert.Null(dav.LastAuth);
    }
}

public class LogTests
{
    [Fact]
    public void DiscoversLogsOnly()
    {
        using var temp = new TempDir();
        string game = temp.Sub("game");
        File.WriteAllText(Path.Combine(temp.Sub("game", "logs"), "godot.log"), "a");
        File.WriteAllText(Path.Combine(temp.Sub("game", "logs"), "godot2026.txt"), "b");
        File.WriteAllText(Path.Combine(game, "crash.log.1"), "c");
        File.WriteAllText(Path.Combine(game, "profile.save"), "d");
        File.WriteAllText(Path.Combine(temp.Sub("game", "sentry", "reports"), "r1.json"), "e");
        var entries = new LogCatalog([("game-data", game)]).Discover();
        Assert.Equal(
            ["game-data/crash.log.1", "game-data/logs/godot.log", "game-data/logs/godot2026.txt", "game-data/sentry/reports/r1.json"],
            entries.Select(e => e.Id).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void ToolsListSearchAndRead()
    {
        using var temp = new TempDir();
        string logs = temp.Sub("logs");
        File.WriteAllLines(Path.Combine(logs, "godot.log"), Enumerable.Range(1, 100).Select(i => i == 42 ? "ERROR: Mod BadMod failed" : $"line {i}"));
        var tools = new LogTools(new LogCatalog([("game-data", temp.Path)]), "game-data/logs/godot.log");

        var list = tools.Execute("search_logs", [], CancellationToken.None);
        Assert.Equal(1, list["total"]!.GetValue<int>());
        Assert.True(list["files"]![0]!["current"]!.GetValue<bool>());

        var hits = tools.Execute("search_logs", new JsonObject { ["file_id"] = "game-data/logs/godot.log", ["keyword"] = "BadMod" }, CancellationToken.None);
        Assert.Equal(42, hits["lines"]![0]!["line"]!.GetValue<long>());

        var page = tools.Execute("read_lines", new JsonObject { ["file_id"] = "game-data/logs/godot.log", ["start_line"] = 30 }, CancellationToken.None);
        Assert.Equal(60, page["lines"]!.AsArray().Count);
        Assert.Equal(90, page["next_line"]!.GetValue<long>());
        Assert.False(page["eof"]!.GetValue<bool>());

        var last = tools.Execute("read_lines", new JsonObject { ["file_id"] = "game-data/logs/godot.log", ["start_line"] = 90 }, CancellationToken.None);
        Assert.True(last["eof"]!.GetValue<bool>());
        Assert.Equal(100, last["total_lines"]!.GetValue<long>());

        Assert.NotNull(tools.Execute("read_lines", new JsonObject { ["file_id"] = "../../secret.txt" }, CancellationToken.None)["error"]);
        Assert.NotNull(tools.Execute("read_lines", new JsonObject { ["file_id"] = "game-data/logs/godot.log", ["start_line"] = 0 }, CancellationToken.None)["error"]);
        Assert.NotNull(tools.Execute("delete_file", [], CancellationToken.None)["error"]);
    }

    [Theory]
    [InlineData("https://api.deepseek.com", "https://api.deepseek.com/v1/chat/completions")]
    [InlineData("https://api.openai.com/v1/", "https://api.openai.com/v1/chat/completions")]
    [InlineData("http://localhost:11434/v1/chat/completions", "http://localhost:11434/v1/chat/completions")]
    public void BuildsEndpoint(string input, string expected) =>
        Assert.Equal(expected, new LlmConfig { BaseUrl = input, Model = "m" }.Endpoint().ToString());

    private sealed class FakeLlm : HttpMessageHandler
    {
        public readonly List<JsonNode> Requests = [];
        public string? Auth;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Auth = request.Headers.Authorization?.ToString();
            var body = JsonNode.Parse(await request.Content!.ReadAsStringAsync(ct))!;
            Requests.Add(body);
            string reply = Requests.Count == 1
                ? """{"choices":[{"message":{"role":"assistant","content":null,"tool_calls":[{"id":"c1","type":"function","function":{"name":"search_logs","arguments":"{}"}}]}}]}"""
                : """{"choices":[{"message":{"role":"assistant","content":"BadMod 加载失败（game-data/logs/godot.log:42）。"}}]}""";
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(reply, Encoding.UTF8, "application/json") };
        }
    }

    [Fact]
    public async Task ChatRunsToolsThenAnswers()
    {
        using var temp = new TempDir();
        File.WriteAllText(Path.Combine(temp.Sub("logs"), "godot.log"), "x");
        var llm = new FakeLlm();
        var chat = new ChatSession(new LlmConfig { BaseUrl = "https://llm.test", Model = "m" }, "k", new LogTools(new LogCatalog([("game-data", temp.Path)])), new HttpMessageInvoker(llm));
        var statuses = new List<string>();
        string answer = await chat.AskAsync("为什么崩溃？", statuses.Add, CancellationToken.None);

        Assert.Contains("BadMod", answer);
        Assert.Equal("Bearer k", llm.Auth);
        Assert.Equal(["找到 1 个日志"], statuses);
        var messages = llm.Requests[1]["messages"]!.AsArray();
        Assert.Equal("tool", messages[^1]!["role"]!.GetValue<string>());
        Assert.Equal("c1", messages[^1]!["tool_call_id"]!.GetValue<string>());
        Assert.Equal(2, llm.Requests[0]["tools"]!.AsArray().Count);
    }
}
