using System.IO.Compression;
using System.Net;
using System.Text;
using Sts2Launcher.Core.Launch;
using Sts2Launcher.Core.Mods;
using Sts2Launcher.Core.Saves;
using Sts2Launcher.Core.State;
using Sts2Launcher.Core.Steam;
using Sts2Launcher.Core.Updates;
using SteamKit2;

namespace Sts2Launcher.Core.Tests;

/// <summary>Answers each request with the given function; records the URLs asked for.</summary>
internal sealed class LambdaHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
{
    public List<string> Urls { get; } = [];

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        lock (Urls) Urls.Add(request.RequestUri!.ToString());
        return Task.FromResult(respond(request));
    }

    public static HttpResponseMessage Json(string json, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
}

public class SaveTransferTests
{
    private static SaveSnapshots Snapshots(TempDir temp, out string saves)
    {
        saves = temp.Sub("saves");
        return new SaveSnapshots(saves, temp.Sub("snapshots"), () => false);
    }

    private static void Write(string root, string relative, string content)
    {
        string file = Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, content);
    }

    [Fact]
    public void CopiesProfilesBetweenNormalAndModdedSavesAfterASnapshot()
    {
        using var temp = new TempDir();
        var snapshots = Snapshots(temp, out string saves);
        Write(saves, "settings.save", "{}");
        Write(saves, "profile1/saves/progress.save", "normal-1");
        Write(saves, "profile2/saves/progress.save", "normal-2");
        Write(saves, "modded/profile1/saves/progress.save", "modded-old");

        Assert.Equal((2, 1), snapshots.ProfileCounts());
        Assert.Equal(2, snapshots.TransferProfiles(fromModded: false));

        Assert.Equal("normal-1", File.ReadAllText(Path.Combine(saves, "modded", "profile1", "saves", "progress.save")));
        Assert.Equal("normal-2", File.ReadAllText(Path.Combine(saves, "modded", "profile2", "saves", "progress.save")));
        Assert.Equal((2, 2), snapshots.ProfileCounts());
        Assert.Contains(snapshots.List(), s => s.Reason == SaveSnapshots.BeforeTransferReason);
    }

    [Fact]
    public void TransferWithEmptySourceChangesNothing()
    {
        using var temp = new TempDir();
        var snapshots = Snapshots(temp, out string saves);
        Write(saves, "profile1/saves/progress.save", "normal");

        Assert.Equal(0, snapshots.TransferProfiles(fromModded: true));
        Assert.Empty(snapshots.List());
    }

    [Fact]
    public void ExportedZipImportsBackAndSnapshotsTheReplacedSaves()
    {
        using var temp = new TempDir();
        var snapshots = Snapshots(temp, out string saves);
        Write(saves, "settings.save", "{\"a\":1}");
        Write(saves, "profile1/saves/progress.save", "original");
        string zip = Path.Combine(temp.Path, "export.zip");

        Assert.Equal(2, snapshots.ExportZip(zip));
        Write(saves, "profile1/saves/progress.save", "changed");
        Write(saves, "profile2/extra.save", "extra");

        Assert.Equal(2, snapshots.ImportZip(zip));
        Assert.Equal("original", File.ReadAllText(Path.Combine(saves, "profile1", "saves", "progress.save")));
        Assert.False(File.Exists(Path.Combine(saves, "profile2", "extra.save")));
        Assert.Contains(snapshots.List(), s => s.Reason == SaveSnapshots.BeforeImportReason && s.FileCount == 3);
    }

    [Fact]
    public void ImportAcceptsOneWrappingFolderAndRejectsOtherArchives()
    {
        using var temp = new TempDir();
        var snapshots = Snapshots(temp, out string saves);
        Write(saves, "profile1/saves/progress.save", "keep");

        string wrapped = temp.Sub("wrapped");
        Write(wrapped, "1/profile3/saves/progress.save", "from-phone");
        snapshots.ImportZip(TestFiles.Zip(wrapped, Path.Combine(temp.Path, "wrapped.zip")));
        Assert.Equal("from-phone", File.ReadAllText(Path.Combine(saves, "profile3", "saves", "progress.save")));

        string other = TestFiles.ZipWithEntry(Path.Combine(temp.Path, "other.zip"), "readme.txt", "not a save");
        Assert.Throws<InvalidDataException>(() => snapshots.ImportZip(other));
        Assert.True(File.Exists(Path.Combine(saves, "profile3", "saves", "progress.save")));
    }
}

public class AutoFixTests
{
    private static InstalledMod Mod(TempDir temp, string id, object[]? deps = null) =>
        new(ModManifest.TryParse(File.ReadAllText(Path.Combine(TestFiles.Mod(temp.Sub("lib", id), id, "1.0", deps), id + ".json")))!,
            Path.Combine(temp.Path, "lib", id));

    [Fact]
    public void EnablesDependenciesOrdersThemFirstAndDropsDeletedMods()
    {
        using var temp = new TempDir();
        var library = new[] { Mod(temp, "A", ["Base"]), Mod(temp, "Base", ["Core"]), Mod(temp, "Core"), Mod(temp, "B", ["Base"]) };
        var profile = new LaunchProfile { EnabledMods = ["A", "Gone", "B", "Base"] };

        var changes = ProfileValidator.AutoFix(profile, library);

        Assert.Equal(["Core", "Base", "A", "B"], profile.EnabledMods);
        Assert.Contains(changes, c => c.Contains("Gone"));
        Assert.Contains(changes, c => c.Contains("Core"));
        Assert.Contains(changes, c => c.Contains("加载顺序"));
        Assert.Empty(ProfileValidator.AutoFix(profile, library));
    }

    [Fact]
    public void LeavesMissingDependenciesForTheUserAndSurvivesCycles()
    {
        using var temp = new TempDir();
        var library = new[] { Mod(temp, "A", ["B", "Missing"]), Mod(temp, "B", ["A"]) };
        var profile = new LaunchProfile { EnabledMods = ["A"] };

        ProfileValidator.AutoFix(profile, library);

        Assert.Equal(2, profile.EnabledMods.Count);
        Assert.Contains("B", profile.EnabledMods);
        Assert.Contains(ProfileValidator.Validate(profile, null, library), i => i.Message.Contains("Missing"));
    }

    [Fact]
    public void FlagsDeclaredDllThatIsMissing()
    {
        using var temp = new TempDir();
        var mod = Mod(temp, "A");
        File.Delete(Path.Combine(mod.Directory, "A.dll"));
        var profile = new LaunchProfile { EnabledMods = ["A"] };

        Assert.Contains(ProfileValidator.Validate(profile, null, [mod]), i => i.Message.Contains("A.dll"));
    }
}

public class UpdateCheckerTests
{
    [Theory]
    [InlineData("v0.5.0", "0.5.0")]
    [InlineData("0.6.1+abc", "0.6.1")]
    [InlineData("v1.2", "1.2.0")]
    [InlineData("1.0.0-beta", "1.0.0")]
    public void ParsesReleaseTags(string tag, string expected) =>
        Assert.Equal(Version.Parse(expected), UpdateChecker.ParseVersion(tag));

    [Fact]
    public async Task ReportsOnlyNewerReleases()
    {
        string tag = "v999.0.0";
        var handler = new LambdaHandler(_ => LambdaHandler.Json(
            $$"""{"tag_name":"{{tag}}","html_url":"https://github.com/{{UpdateChecker.Repository}}/releases/tag/{{tag}}","body":"notes","published_at":"2026-12-01T00:00:00Z"}"""));
        var checker = new UpdateChecker(handler);

        var newer = await checker.NewerAsync();
        Assert.NotNull(newer);
        Assert.Equal(new Version(999, 0, 0), newer!.Version);
        Assert.StartsWith("https://github.com/" + UpdateChecker.Repository, newer.PageUrl);

        tag = "v0.0.1";
        Assert.Null(await checker.NewerAsync());
    }

    [Fact]
    public async Task IgnoresReleasePagesOutsideTheRepository()
    {
        var handler = new LambdaHandler(_ => LambdaHandler.Json("""{"tag_name":"v999.0.0","html_url":"https://evil.example/x"}"""));
        var latest = await new UpdateChecker(handler).LatestAsync();
        Assert.Equal(UpdateChecker.ReleasesPage, latest!.PageUrl);
    }
}

public class SupplyStationTests
{
    private const string FileId = "3747509118";

    private static string Descriptor(string mode = "DIRECT", string fileId = FileId, string branch = "public", string? directUrl = "https://files.example/mod.zip") =>
        $$"""
        {"mode":"{{mode}}","appId":2868840,"publishedFileId":"{{fileId}}","title":"Fixture MOD","fileName":"mod.zip",
         "contentVersion":"v1","gameBranch":"{{branch}}","versionId":"manifest:42","directUrl":{{(directUrl == null ? "null" : $"\"{directUrl}\"")}},
         "manifestId":"42","depotId":2868840,"endpoints":[],"expiresAt":"2100-01-01T00:00:00Z"}
        """;

    [Fact]
    public async Task ListsMatchingBranchesAndFallsBackWhenDisabled()
    {
        bool enabled = true;
        var handler = new LambdaHandler(_ => LambdaHandler.Json(enabled
            ? """{"enabled":true,"choices":[{"gameBranch":"public","status":"MATCH","manifestId":"42","publishedAt":"2026-11-01T00:00:00Z"},{"gameBranch":"public-beta","status":"NO_MATCH"},{"gameBranch":"supply-station-default","status":"MATCH"}]}"""
            : """{"enabled":false}"""));
        var station = new SupplyStationClient(new SteamClient(), handler);

        var branches = await station.BranchesAsync(ulong.Parse(FileId), CancellationToken.None);
        var only = Assert.Single(branches);
        Assert.Equal("public", only.Branch);
        Assert.Equal(42UL, only.ManifestId);
        Assert.True(only.Verified);
        Assert.Contains("/api/workshop/versions?appId=2868840&publishedFileId=" + FileId, handler.Urls[0]);

        enabled = false;
        branches = await station.BranchesAsync(ulong.Parse(FileId), CancellationToken.None);
        Assert.Equal(["public", "public-beta"], branches.Select(b => b.Branch));
        Assert.All(branches, b => Assert.False(b.Verified));
    }

    [Fact]
    public async Task DownloadsDirectFilesWithoutSendingCredentials()
    {
        using var temp = new TempDir();
        var handler = new LambdaHandler(_ => LambdaHandler.Json(Descriptor()));
        string? fetched = null;
        var station = new SupplyStationClient(new SteamClient(), handler, (url, file, _, _) =>
        {
            fetched = url;
            File.WriteAllText(file, "zip");
            return Task.CompletedTask;
        });

        var result = await station.DownloadAsync(ulong.Parse(FileId), null, temp.Sub("out"), null, CancellationToken.None);

        Assert.Equal("https://files.example/mod.zip", fetched);
        Assert.True(File.Exists(Path.Combine(temp.Path, "out", "mod.zip")));
        Assert.Equal(("Fixture MOD", "v1", "public"), (result.Title, result.ContentVersion, result.Branch));
        string url = Assert.Single(handler.Urls);
        Assert.StartsWith(SupplyStationClient.BaseUrl + "/api/downloads/browser/descriptor?", url);
        Assert.Contains("gameBranch=public", url);
    }

    [Theory]
    [InlineData("DIRECT", "111", "public", "https://files.example/mod.zip")] // another item
    [InlineData("DIRECT", FileId, "public-beta", "https://files.example/mod.zip")] // another branch
    [InlineData("DIRECT", FileId, "public", "http://files.example/mod.zip")] // not HTTPS
    [InlineData("TORRENT", FileId, "public", null)] // unknown mode
    public async Task RejectsDescriptorsThatDoNotMatchTheRequest(string mode, string fileId, string branch, string? directUrl)
    {
        using var temp = new TempDir();
        var handler = new LambdaHandler(_ => LambdaHandler.Json(Descriptor(mode, fileId, branch, directUrl)));
        var station = new SupplyStationClient(new SteamClient(), handler, (_, _, _, _) => throw new InvalidOperationException("must not download"));

        await Assert.ThrowsAsync<SteamDownloadException>(() =>
            station.DownloadAsync(ulong.Parse(FileId), null, temp.Sub("out"), null, CancellationToken.None));
    }

    [Fact]
    public async Task ReportsHttpErrorsAsDownloadErrors()
    {
        using var temp = new TempDir();
        var station = new SupplyStationClient(new SteamClient(), new LambdaHandler(_ => LambdaHandler.Json("{}", HttpStatusCode.Conflict)));
        var error = await Assert.ThrowsAsync<SteamDownloadException>(() =>
            station.DownloadAsync(ulong.Parse(FileId), null, temp.Sub("out"), null, CancellationToken.None));
        Assert.Contains("409", error.Message);
    }

    [Theory]
    [InlineData("https://cdn.example/", "cdn.example")]
    [InlineData("http://cdn.example", "cdn.example")]
    public void AcceptsBareCdnOrigins(string origin, string host) => Assert.Equal(host, SupplyStationClient.CheckedOrigin(origin));

    [Theory]
    [InlineData("https://cdn.example:8443/")]
    [InlineData("https://cdn.example/path")]
    [InlineData("https://user:pw@cdn.example/")]
    [InlineData("ftp://cdn.example/")]
    public void RejectsOtherCdnOrigins(string origin) =>
        Assert.Throws<SteamDownloadException>(() => SupplyStationClient.CheckedOrigin(origin));
}

public class AnonymousWorkshopTests
{
    [Theory]
    [InlineData("3747509118", 3747509118UL)]
    [InlineData(" https://steamcommunity.com/sharedfiles/filedetails/?id=3747509118&searchtext= ", 3747509118UL)]
    [InlineData("steamcommunity.com/workshop/filedetails/?l=schinese&id=42", 42UL)]
    public void ParsesIdsAndLinks(string text, ulong expected) => Assert.Equal(expected, AnonymousWorkshop.ParseItemId(text));

    [Theory]
    [InlineData("")]
    [InlineData("abc")]
    [InlineData("0")]
    public void RejectsNonIds(string text) => Assert.Null(AnonymousWorkshop.ParseItemId(text));

    [Fact]
    public async Task ReadsPublicDetailsForThisGameOnly()
    {
        using var temp = new TempDir();
        var handler = new LambdaHandler(_ => LambdaHandler.Json("""
            {"response":{"result":1,"resultcount":3,"publishedfiledetails":[
              {"publishedfileid":"42","result":1,"consumer_app_id":2868840,"title":"Fixture","time_updated":1700000000,"file_size":"2048","hcontent_file":"99","tags":[{"tag":"Content"}]},
              {"publishedfileid":"43","result":1,"consumer_app_id":646570,"title":"Other game"},
              {"publishedfileid":"44","result":9}]}}
            """));
        var paths = new LauncherPaths(temp.Sub("data"));
        var workshop = new AnonymousWorkshop(paths, new ModLibrary(paths), new ModSourceStore(Path.Combine(temp.Path, "src.json")), handler);

        var items = await workshop.DetailsAsync([42, 43, 44], CancellationToken.None);

        var item = Assert.Single(items);
        Assert.Equal(("Fixture", 2048UL, 99UL), (item.Title, item.FileSize, item.ManifestId));
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1700000000), item.Updated);
        Assert.Equal(["Content"], item.Tags);
    }
}

public class DashboardTests
{
    [Fact]
    public void CountsModsSavesAndSnapshots()
    {
        using var temp = new TempDir();
        var env = new GameLauncherTests.FakeEnvironment { UserDataDir = temp.Sub("appdata") };
        var service = new LauncherService(new LauncherPaths(temp.Sub("data")), environment: env);
        var game = service.AddGame(new GameRecord
        {
            Id = "g1", Name = "g", Version = "v0.113.1", Source = GameSource.Imported, Directory = TestFiles.Game(temp.Sub("game")),
        });
        service.Mods.Import(TestFiles.Mod(temp.Sub("src"), "ModA"), false);
        var profile = service.SelectedProfile;
        profile.GameId = game.Id;
        service.SetModEnabled(profile, "ModA", true);
        var saves = service.SavesOf(profile);
        Directory.CreateDirectory(Path.Combine(saves.Folder, "profile1"));
        File.WriteAllText(Path.Combine(saves.Folder, "profile1", "progress.save"), "12345");
        Directory.CreateDirectory(Path.Combine(saves.Folder, "modded", "profile1"));
        File.WriteAllText(Path.Combine(saves.Folder, "modded", "profile1", "progress.save"), "123");
        saves.Snapshots().Create(SaveSnapshots.ManualReason);

        var stats = service.Stats(profile);

        Assert.Equal(1, stats.GameCount);
        Assert.Equal("v0.113.1", stats.GameVersion);
        Assert.Equal(1, stats.EnabledMods);
        Assert.True(stats.InstalledMods >= 1);
        Assert.Equal((1, 1, 2, 8L), (stats.NormalSaveSlots, stats.ModdedSaveSlots, stats.SaveFiles, stats.SaveBytes));
        Assert.Equal(1, stats.Snapshots);
    }
}

public class MultiplayerWarningTests
{
    private static InstalledMod Mod(TempDir temp, string id) =>
        new(ModManifest.TryParse(File.ReadAllText(Path.Combine(TestFiles.Mod(temp.Sub("lib", id), id), id + ".json")))!,
            Path.Combine(temp.Path, "lib", id));

    private static ModManifest Manifest(string id, string? name = null) => new(id, name ?? id, "1.0.0", null, null, null, null, null, null, []);

    [Fact]
    public void WarnsAboutOtherLanModsNextToTheLaunchersOwn()
    {
        using var temp = new TempDir();
        var library = new[] { Mod(temp, ProfileValidator.LanModId), Mod(temp, "SlayTheSpire2.LAN.Multiplayer.Reforged"), Mod(temp, "PlantMod") };
        var profile = new LaunchProfile { EnabledMods = [ProfileValidator.LanModId, "SlayTheSpire2.LAN.Multiplayer.Reforged", "PlantMod"] };

        var issues = ProfileValidator.Validate(profile, null, library, [Manifest("sts2_lan_connect")]);

        var warnings = issues.Where(i => i.Level == IssueLevel.Warning).ToList();
        Assert.Equal(2, warnings.Count);
        Assert.Contains(warnings, w => w.ModId == "SlayTheSpire2.LAN.Multiplayer.Reforged");
        Assert.Contains(warnings, w => w.Message.Contains("sts2_lan_connect") && w.Message.Contains("mods 文件夹"));

        profile.EnabledMods.Remove(ProfileValidator.LanModId);
        Assert.DoesNotContain(ProfileValidator.Validate(profile, null, library), i => i.Level == IssueLevel.Warning);
    }

    [Fact]
    public void WarnsThatBigRoomLocksOutAndroid()
    {
        using var temp = new TempDir();
        var library = new[] { Mod(temp, ProfileValidator.BigRoomModId) };
        var profile = new LaunchProfile { EnabledMods = [ProfileValidator.BigRoomModId] };

        var warning = Assert.Single(ProfileValidator.Validate(profile, null, library), i => i.Level == IssueLevel.Warning);
        Assert.Contains("安卓", warning.Message);
    }

    [Theory]
    [InlineData("SlayTheSpire2.LAN.Multiplayer.Reforged", null, true)]
    [InlineData("sts2_lan_connect", null, true)]
    [InlineData("LanternMod", null, false)]
    [InlineData("PlantMod", "局域网大厅", true)]
    [InlineData("sts2launcher_lan", null, false)]
    public void RecognisesLanMods(string id, string? name, bool expected) =>
        Assert.Equal(expected, ProfileValidator.IsOtherLanMod(Manifest(id, name)));
}

public class AnonymousBrowseTests
{
    private const string SsrPage = """
        <html><body><script id="valve-ssr-data" type="application/json">{"renderContext":{"queryData":"{\"queries\":[{\"queryKey\":[\"PlayerLinkDetails\",\"1\"],\"state\":{\"data\":{\"public_data\":{\"persona_name\":\"A\"}}}},{\"queryKey\":[\"WorkshopBrowse\"],\"state\":{\"data\":{\"current_page\":1,\"total_pages\":5,\"total_count\":142,\"results\":[{\"publishedfileid\":\"42\",\"title\":\"Second in API\",\"short_description\":\"<b>Hi</b> there\",\"preview_url\":\"https://img/42\",\"time_updated\":1700000000},{\"publishedfileid\":\"7\",\"title\":\"First\"}]}}}]}"}}</script></body></html>
        """;

    private const string GridPage = """
        <div class="workshopItem">
          <a href="https://steamcommunity.com/sharedfiles/filedetails/?id=11&amp;searchtext=" class="ugc"><img class="workshopItemPreviewImage aspect" src="https://img/11"></a>
          <a href="https://steamcommunity.com/sharedfiles/filedetails/?id=11"><div class="workshopItemTitle ellipsis">Old &amp; Gold</div></a>
          <div class="workshopItemAuthorName ellipsis">by&nbsp;<a href="https://steamcommunity.com/id/someone/">Someone</a></div>
        </div>
        <script>SharedFileBindMouseHover( "sharedfile_11", false, {"id":"11","title":"Old","description":"Line<br>two"} );</script>
        <a class="pagebtn" href="?appid=2868840&amp;p=2">&gt;</a>
        """;

    private static (AnonymousWorkshop Workshop, LambdaHandler Handler) Make(TempDir temp, Func<HttpRequestMessage, HttpResponseMessage> respond)
    {
        var handler = new LambdaHandler(respond);
        var paths = new LauncherPaths(temp.Sub("data"));
        return (new AnonymousWorkshop(paths, new ModLibrary(paths), new ModSourceStore(Path.Combine(temp.Path, "src.json")), handler), handler);
    }

    private static HttpResponseMessage Html(string html) => new(HttpStatusCode.OK) { Content = new StringContent(html, Encoding.UTF8, "text/html") };

    [Theory]
    [InlineData("", WorkshopSort.Trending, "browsesort=trend", "days=7")]
    [InlineData("卡牌 mod", WorkshopSort.Trending, "browsesort=textsearch", "searchtext=%E5%8D%A1%E7%89%8C%20mod")]
    [InlineData("", WorkshopSort.MostSubscribed, "browsesort=totaluniquesubscribers", "days=-1")]
    [InlineData("", WorkshopSort.Newest, "browsesort=mostrecent", "p=3")]
    public void BuildsPublicBrowseUrls(string search, WorkshopSort sort, string expected, string alsoExpected)
    {
        string url = AnonymousWorkshop.BrowsePageUrl(search, sort, 3 - (alsoExpected == "p=3" ? 0 : 2));
        Assert.StartsWith("https://steamcommunity.com/workshop/browse/?appid=2868840&", url);
        Assert.Contains(expected, url);
        Assert.Contains(alsoExpected, url);
        Assert.Contains("section=readytouseitems", url);
    }

    [Fact]
    public void ParsesServerRenderedPage()
    {
        var page = AnonymousWorkshop.ParseBrowsePage(SsrPage, 1, 30);

        Assert.False(page.TotalIsEstimate);
        Assert.Equal(142u, page.Total);
        Assert.Equal([42UL, 7UL], page.Items.Select(i => i.Id));
        Assert.Equal(("Hi there", "https://img/42"), (page.Items[0].Description, page.Items[0].PreviewUrl));
    }

    [Fact]
    public void ParsesRenderContextLiteral()
    {
        string json = """{"queryData":"{\"queries\":[{\"state\":{\"data\":{\"current_page\":2,\"total_pages\":2,\"results\":[{\"publishedfileid\":\"5\",\"title\":\"X\"}]}}}]}"}""";
        string literal = System.Text.Json.JsonSerializer.Serialize(json)[1..^1];
        var page = AnonymousWorkshop.ParseBrowsePage($"<script>window.SSR.renderContext=JSON.parse(\"{literal}\");</script>", 2, 30);

        Assert.True(page.TotalIsEstimate);
        Assert.Equal(31u, page.Total); // page 2, no next page, one item
        Assert.Equal("X", Assert.Single(page.Items).Title);
    }

    [Fact]
    public void ParsesOldItemGrid()
    {
        var page = AnonymousWorkshop.ParseBrowsePage(GridPage, 1, 30);

        var item = Assert.Single(page.Items);
        Assert.Equal((11UL, "Old & Gold", "Line two", "https://img/11"), (item.Id, item.Title, item.Description, item.PreviewUrl));
        Assert.True(page.TotalIsEstimate);
        Assert.Equal(31u, page.Total); // a next page exists
    }

    [Fact]
    public async Task BrowseKeepsPageOrderAndAddsApiDetails()
    {
        using var temp = new TempDir();
        var (workshop, handler) = Make(temp, request => request.Method == HttpMethod.Get
            ? Html(SsrPage)
            : LambdaHandler.Json("""
                {"response":{"publishedfiledetails":[
                  {"publishedfileid":"7","result":1,"consumer_app_id":2868840,"title":"First (API)","file_size":"4096","hcontent_file":"55"},
                  {"publishedfileid":"42","result":1,"consumer_app_id":2868840,"title":"Second (API)","description":""}]}}
                """));

        var page = await workshop.BrowseAsync("", WorkshopSort.Trending, 1, CancellationToken.None);

        Assert.Equal(["Second (API)", "First (API)"], page.Items.Select(i => i.Title));
        Assert.Equal("Hi there", page.Items[0].Description); // API left it empty
        Assert.Equal(55UL, page.Items[1].ManifestId);
        Assert.Contains(handler.Urls, u => u.StartsWith("https://steamcommunity.com/workshop/browse/", StringComparison.Ordinal));
    }

    [Fact]
    public async Task BrowseFallsBackToPageFieldsWhenDetailsFail()
    {
        using var temp = new TempDir();
        var (workshop, _) = Make(temp, request => request.Method == HttpMethod.Get
            ? Html(GridPage)
            : new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));

        var page = await workshop.BrowseAsync("gold", WorkshopSort.Trending, 1, CancellationToken.None);

        Assert.Equal("Old & Gold", Assert.Single(page.Items).Title);
    }
}
