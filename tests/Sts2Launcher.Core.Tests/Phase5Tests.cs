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
        Assert.Single(first.BuiltinModsInstalled);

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
