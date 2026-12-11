using Sts2Launcher.Core.Lan;
using Sts2Launcher.Core.Mods;
using Sts2Launcher.Core.State;
using Sts2LauncherLan;
using Xunit;

namespace Sts2Launcher.Core.Tests;

public class BuiltinModTests
{
    [Fact]
    public void LanModIsInstalledOnceAndStaysDeleted()
    {
        using var temp = new TempDir();
        var paths = new LauncherPaths(temp.Sub("data"));

        var first = new LauncherService(paths);
        Assert.Contains("sts2launcher_lan", BuiltinMods.Folders());
        var mod = first.Mods.Find("sts2launcher_lan");
        Assert.NotNull(mod);
        Assert.True(mod!.Manifest.HasDll);
        Assert.True(File.Exists(Path.Combine(mod.Directory, "sts2launcher_lan.dll")));
        Assert.Equal(ModSourceKind.Builtin, first.ModSources.Get("sts2launcher_lan")!.Kind);
        Assert.Equal(3, first.BuiltinModsInstalled.Count);
        Assert.NotNull(first.Mods.Find(LauncherService.ToolsModId));
        // Changes the network format, so the game must require it of everyone in the room.
        string bigRoom = first.Mods.Find("sts2launcher_bigroom")!.Directory;
        Assert.Contains("\"affects_gameplay\": true", File.ReadAllText(Path.Combine(bigRoom, "sts2launcher_bigroom.json")));

        Assert.Empty(new LauncherService(paths).BuiltinModsInstalled);

        first.DeleteMod("sts2launcher_lan");
        var third = new LauncherService(paths);
        Assert.Empty(third.BuiltinModsInstalled);
        Assert.Null(third.Mods.Find("sts2launcher_lan"));
    }
}

public class LanEndpointTests
{
    [Theory]
    [InlineData("192.168.1.5", "", "192.168.1.5", 33771)]
    [InlineData(" 192.168.1.5 ", "40000", "192.168.1.5", 40000)]
    [InlineData("192.168.1.5:40001", "33771", "192.168.1.5", 40001)]
    [InlineData("192.168.1.5：40002", "", "192.168.1.5", 40002)]
    [InlineData("my-pc.local", "33771", "my-pc.local", 33771)]
    public void Parses(string hostText, string portText, string host, int port)
    {
        Assert.True(Endpoint.TryParse(hostText, portText, 33771, out string h, out ushort p, out _));
        Assert.Equal(host, h);
        Assert.Equal(port, p);
    }

    [Theory]
    [InlineData("", "33771")]
    [InlineData("192.168.1.5", "70000")]
    [InlineData("192.168.1.5", "0")]
    [InlineData("a b", "1")]
    public void Rejects(string hostText, string portText) =>
        Assert.False(Endpoint.TryParse(hostText, portText, 33771, out _, out _, out string error) || error.Length == 0);
}

public class LanSettingsTests
{
    [Theory]
    [InlineData("小明", 6863101390720938074UL)] // same as the Android launcher's custom player ID hash
    [InlineData(" 12345 ", 12345UL)]
    public void NamesMapToAndroidCompatibleIds(string name, ulong id) => Assert.Equal(id, LanIdentity.PeerIdFor(name));

    [Fact]
    public void NoNameMeansRandomIdAndNamesAreShort()
    {
        Assert.Null(LanIdentity.PeerIdFor("  "));
        Assert.Equal(32, LanIdentity.NormalizeName(new string('a', 40)).Length);
        Assert.Equal("玩家 0042", LanIdentity.DefaultName(990042, chinese: true));
        Assert.True(LanIdentity.NewRandomPeerId() > LanIdentity.ReservedMax);
    }

    [Fact]
    public void LauncherEditsKeepTheModsOwnFields()
    {
        using var temp = new TempDir();
        File.WriteAllText(Path.Combine(temp.Path, LanIdentity.SettingsFileName), "{\"peer_id\":\"987654321\",\"last_host\":\"10.0.0.2\",\"last_port\":40000}");
        var file = LanSettingsFile.Load(temp.Path);
        Assert.Equal(987654321UL, file.PeerId);
        file.PlayerName = "小明";
        file.CompatibilityModNames = ["AndroidOnlyMod", " ", "AndroidOnlyMod"];
        Assert.Equal(8, file.MaxPlayers);
        file.MaxPlayers = 12;
        file.Save();

        var again = LanSettingsFile.Load(temp.Path);
        Assert.Equal("小明", again.PlayerName);
        Assert.Equal(["AndroidOnlyMod"], again.CompatibilityModNames);
        Assert.Equal(6863101390720938074UL, again.PeerId);
        Assert.Equal(987654321UL, again.RandomPeerId);
        Assert.Equal(12, again.MaxPlayers);
        Assert.Contains("10.0.0.2", File.ReadAllText(file.FilePath));
    }

    [Theory]
    [InlineData("{}", 8)]
    [InlineData("{\"max_players\":6}", 6)]
    [InlineData("{\"max_players\":\"16\"}", 16)]
    [InlineData("{\"max_players\":2}", 5)]
    [InlineData("{\"max_players\":999}", 16)]
    [InlineData("{\"max_players\":\"many\"}", 8)]
    public void RoomSizeStaysInRange(string json, int expected)
    {
        using var temp = new TempDir();
        File.WriteAllText(Path.Combine(temp.Path, LanIdentity.SettingsFileName), json);
        Assert.Equal(expected, LanSettingsFile.Load(temp.Path).MaxPlayers);
    }
}
