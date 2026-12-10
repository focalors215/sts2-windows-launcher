using System.IO.Compression;
using System.Text.Json.Nodes;
using Sts2Launcher.Core.IO;
using Sts2Launcher.Core.Mods;
using Sts2Launcher.Core.Nexus;
using Sts2Launcher.Core.Steam;
using Xunit;

namespace Sts2Launcher.Core.Tests;

public class NexusParsingTests
{
    [Fact]
    public void ParsesNxmLinks()
    {
        var link = NxmLink.TryParse("nxm://SlayTheSpire2/mods/103/files/2077?key=abc%2Bdef&expires=1765000000&user_id=1");
        Assert.NotNull(link);
        Assert.Equal("slaythespire2", link.GameDomain);
        Assert.Equal(103, link.ModId);
        Assert.Equal(2077, link.FileId);
        Assert.Equal("abc+def", link.Key);
        Assert.Equal("1765000000", link.Expires);
    }

    [Theory]
    [InlineData("https://www.nexusmods.com/slaythespire2/mods/103")]
    [InlineData("nxm://slaythespire2/mods/103")]
    [InlineData("not a link")]
    public void RejectsOtherText(string text)
    {
        Assert.Null(NxmLink.TryParse(text));
    }

    [Theory]
    [InlineData("103", 103)]
    [InlineData("https://www.nexusmods.com/slaythespire2/mods/103?tab=files", 103)]
    [InlineData("https://www.nexusmods.com/skyrim/mods/103", null)]
    [InlineData("base lib", null)]
    public void ParsesModIdsOnlyForThisGame(string text, int? expected)
    {
        Assert.Equal(expected, NexusClient.TryParseModId(text));
    }

    [Fact]
    public void ParsesGraphQlNodes()
    {
        var mod = NexusClient.ParseMod(JsonNode.Parse("""
            {"modId":103,"name":"BaseLib","summary":"lib","author":"A","version":"3.3.8","downloads":302687,
             "endorsements":2830,"updatedAt":"2026-07-21T10:08:56Z","pictureUrl":"https://x/y.gif","adultContent":false}
            """))!;
        Assert.Equal(103, mod.ModId);
        Assert.Equal(302687, mod.Downloads);
        Assert.Equal(2026, mod.Updated!.Value.Year);

        var file = NexusClient.ParseFile(JsonNode.Parse("""
            {"fileId":293,"name":"Download","version":"0.1.3","category":"MAIN","sizeInBytes":"76353","size":75,
             "date":1773651907,"description":"","primary":1,"uri":"Download-103-0-1-3.zip"}
            """))!;
        Assert.Equal(76353, file.SizeBytes);
        Assert.True(file.Primary);
        Assert.Equal("主文件", file.CategoryText);
        Assert.Equal("Download-103-0-1-3.zip", file.FileName);
    }
}

public class WorkshopHelperTests
{
    [Theory]
    [InlineData("mod.zip", "mod.zip")]
    [InlineData("folder/sub/mod.zip", "mod.zip")]
    [InlineData("..\\..\\evil.zip", "evil.zip")]
    [InlineData("", "fallback.zip")]
    [InlineData("CON", "fallback.zip")]
    public void SanitisesFileNames(string name, string expected)
    {
        Assert.Equal(expected, WorkshopClient.SafeFileName(name, "fallback.zip"));
    }

    [Fact]
    public void TextSearchUsesRelevanceOrder()
    {
        Assert.Equal(12u, WorkshopClient.QueryType(WorkshopSort.Trending, hasSearch: true));
        Assert.Equal(3u, WorkshopClient.QueryType(WorkshopSort.Trending, hasSearch: false));
        Assert.Equal(21u, WorkshopClient.QueryType(WorkshopSort.RecentlyUpdated, hasSearch: true));
    }
}

public class ModSourceStoreTests
{
    [Fact]
    public void RemembersAndForgetsSources()
    {
        using var dir = new TempDir();
        string file = Path.Combine(dir.Path, "mod-sources.json");
        var store = new ModSourceStore(file);
        var source = new ModSource(ModSourceKind.Nexus, "103", "2077", "BaseLib", 1000, "3.3.8", DateTimeOffset.Now);
        store.Set(["BaseLib", "BaseLibExtras"], source);

        var reloaded = new ModSourceStore(file);
        Assert.Equal("2077", reloaded.Get("baselib")!.FileId);
        Assert.Equal(2, reloaded.All().Count);

        reloaded.Remove("BaseLib");
        Assert.Null(new ModSourceStore(file).Get("BaseLib"));
    }

    [Fact]
    public void BrokenFileMeansNoSources()
    {
        using var dir = new TempDir();
        string file = Path.Combine(dir.Path, "mod-sources.json");
        File.WriteAllText(file, "{broken");
        Assert.Empty(new ModSourceStore(file).All());
    }
}

public class ArchiveTests
{
    [Fact]
    public void ExtractAnyHandlesZipAndRejectsUnknownFormats()
    {
        using var dir = new TempDir();
        string zip = Path.Combine(dir.Path, "a.zip");
        using (var archive = ZipFile.Open(zip, ZipArchiveMode.Create))
        {
            using var writer = new StreamWriter(archive.CreateEntry("m/m.json").Open());
            writer.Write("{}");
        }
        SafeZip.ExtractAny(zip, Path.Combine(dir.Path, "out"), SafeZip.Limits.Mod);
        Assert.True(File.Exists(Path.Combine(dir.Path, "out", "m", "m.json")));

        string fake = Path.Combine(dir.Path, "b.7z");
        File.WriteAllText(fake, "this is not an archive");
        Assert.Throws<InvalidDataException>(() => SafeZip.ExtractAny(fake, Path.Combine(dir.Path, "out2"), SafeZip.Limits.Mod));
        Assert.True(SafeZip.IsArchive("x.RAR"));
        Assert.False(SafeZip.IsArchive("x.dll"));
    }
}
