using System.Security.Cryptography;
using System.Text;
using SteamKit2;
using Sts2Launcher.Core.Steam;
using Sts2Launcher.Core.Steam.Cloud;
using Xunit;

namespace Sts2Launcher.Core.Tests;

public class SteamAppInfoTests
{
    private const string AppInfoText = """
        "appinfo"
        {
            "common" { "name" "Slay the Spire 2" }
            "depots"
            {
                "2868841"
                {
                    "config" { "oslist" "windows" }
                    "manifests"
                    {
                        "public" { "gid" "1111111111111111111" "size" "100" }
                        "beta" { "gid" "2222222222222222222" }
                    }
                }
                "2868842"
                {
                    "config" { "oslist" "macos" }
                    "manifests" { "public" { "gid" "333" } }
                }
                "branches"
                {
                    "public" { "buildid" "20001" "timeupdated" "1760000000" }
                    "beta" { "buildid" "20002" "timeupdated" "1765000000" "description" "Beta" }
                    "secret" { "buildid" "20003" "pwdrequired" "1" }
                }
            }
        }
        """;

    [Fact]
    public void ParsesBranchesAndWindowsManifests()
    {
        var kv = KeyValue.LoadFromString(AppInfoText)!;
        var info = SteamAppInfo.Parse(2868840, kv, 2868841);

        Assert.Equal("Slay the Spire 2", info.Name);
        Assert.Equal(2868841u, info.DepotId);
        Assert.Equal("public", info.Branches[0].Name);
        Assert.Equal(1111111111111111111UL, info.FindBranch("public")!.ManifestId);
        Assert.Equal(2222222222222222222UL, info.FindBranch("beta")!.ManifestId);
        Assert.Equal(20002u, info.FindBranch("beta")!.BuildId);
        Assert.True(info.FindBranch("secret")!.PasswordRequired);
        Assert.Null(info.FindBranch("secret")!.ManifestId);
    }

    [Fact]
    public void FallsBackToAnyWindowsDepot()
    {
        var kv = KeyValue.LoadFromString(AppInfoText.Replace("2868841", "999"))!;
        var info = SteamAppInfo.Parse(2868840, kv, 2868841);
        Assert.Equal(999u, info.DepotId);
    }
}

public class DepotPlanTests
{
    [Theory]
    [InlineData("../evil.dll")]
    [InlineData("a/../../evil.dll")]
    [InlineData("C:/Windows/evil.dll")]
    [InlineData("a//b")]
    public void RejectsUnsafePaths(string path)
    {
        using var dir = new TempDir();
        Assert.Throws<DepotPathException>(() => DepotPlan.LocalPath(dir.Path, path));
    }

    [Fact]
    public void OnlyFetchesMissingOrChangedFiles()
    {
        using var dir = new TempDir();
        byte[] good = Encoding.UTF8.GetBytes("good");
        File.WriteAllBytes(Path.Combine(dir.Path, "ok.bin"), good);
        File.WriteAllBytes(Path.Combine(dir.Path, "changed.bin"), Encoding.UTF8.GetBytes("bad!"));

        var files = new[]
        {
            new DepotFile("ok.bin", 4, SHA1.HashData(good), false),
            new DepotFile("changed.bin", 4, SHA1.HashData(good), false),
            new DepotFile("sub\\missing.bin", 4, SHA1.HashData(good), false),
            new DepotFile("sub", 0, [], true),
        };
        var fetch = DepotPlan.FilesToFetch(dir.Path, files).Select(f => f.Path).ToList();
        Assert.Equal(new[] { "changed.bin", "sub\\missing.bin" }, fetch);
    }
}

public class SteamAccountStoreTests
{
    private sealed class XorProtector : ISecretProtector
    {
        public byte[] Protect(byte[] plain) => plain.Select(b => (byte)(b ^ 0x5A)).ToArray();
        public byte[] Unprotect(byte[] data) => Protect(data);
    }

    [Fact]
    public void SavesEncryptedAndKeepsGuardDataAfterSignOut()
    {
        using var dir = new TempDir();
        var store = new SteamAccountStore(Path.Combine(dir.Path, "account.dat"), new XorProtector());
        store.Save(new SteamAccount { AccountName = "player", RefreshToken = "token-123", GuardData = "guard" });

        Assert.DoesNotContain("token-123", File.ReadAllText(store.FilePath));
        Assert.Equal("token-123", store.Load()!.RefreshToken);

        store.SignOut();
        Assert.Null(store.Load());
        Assert.Equal("guard", store.GuardDataFor("PLAYER"));
        Assert.Null(store.GuardDataFor("someone-else"));
    }

    [Fact]
    public void UnreadableFileMeansSignedOut()
    {
        using var dir = new TempDir();
        string path = Path.Combine(dir.Path, "account.dat");
        File.WriteAllText(path, "not json at all");
        Assert.Null(new SteamAccountStore(path, new XorProtector()).Load());
    }
}

public class CloudPathsTests
{
    [Theory]
    [InlineData("profile1/saves/progress.save", "profile1/saves/progress.save")]
    [InlineData("%GameInstall%/profile2/saves/current_run.save", "profile2/saves/current_run.save")]
    [InlineData("modded/profile3/saves/history/123.run", "modded/profile3/saves/history/123.run")]
    [InlineData("profile.save", "profile.save")]
    [InlineData("profile4/saves/progress.save", null)]
    [InlineData("profile1/saves/../../evil.save", null)]
    [InlineData("profile1/saves/history/a/b.run", null)]
    [InlineData("settings.save", null)]
    [InlineData("C:/profile1/saves/progress.save", null)]
    public void MapsOnlyGameSaves(string remote, string? expected)
    {
        Assert.Equal(expected, CloudPaths.ToLocal(remote, includeSettings: false));
    }

    [Fact]
    public void SettingsOnlyWhenAsked()
    {
        Assert.Equal("settings.save", CloudPaths.ToLocal("settings.save", includeSettings: true));
    }
}

public class CloudSyncTests
{
    private sealed class FakeCloud : ICloudRemote
    {
        public Dictionary<string, byte[]> Files { get; } = new(StringComparer.OrdinalIgnoreCase);
        public int Uploads { get; private set; }

        public Task<IReadOnlyList<RemoteCloudFile>> ListAsync(CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<RemoteCloudFile>>(Files
                .Select(kv => new RemoteCloudFile(kv.Key, CloudPaths.ToLocal(kv.Key, false)!, kv.Value.Length,
                    DateTimeOffset.FromUnixTimeSeconds(1_700_000_000), Convert.ToHexStringLower(SHA1.HashData(kv.Value)), "pc"))
                .ToList());

        public Task DownloadAsync(RemoteCloudFile file, string destination, CancellationToken ct)
        {
            File.WriteAllBytes(destination, Files[file.RemotePath]);
            return Task.CompletedTask;
        }

        public Task UploadAsync(IReadOnlyList<(string RemotePath, string LocalFile)> files, CancellationToken ct)
        {
            foreach (var (remote, local) in files) Files[remote] = File.ReadAllBytes(local);
            Uploads += files.Count;
            return Task.CompletedTask;
        }
    }

    private const string Progress = "profile1/saves/progress.save";
    private const string Run = "profile1/saves/current_run.save";

    private static void WriteLocal(string root, string rel, string text)
    {
        string path = Path.Combine(root, rel.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    private static string ReadLocal(string root, string rel) =>
        File.ReadAllText(Path.Combine(root, rel.Replace('/', Path.DirectorySeparatorChar)));

    [Fact]
    public async Task PullBacksUpAndInstallsCloudFiles()
    {
        using var saves = new TempDir();
        using var state = new TempDir();
        var cloud = new FakeCloud();
        cloud.Files[Progress] = "cloud"u8.ToArray();
        WriteLocal(saves.Path, "profile1/saves/prefs.save", "local only");
        var sync = new CloudSync(cloud, saves.Path, state.Path);

        var result = await sync.PullAsync(force: false, null, default);

        Assert.Equal(1, result.Transferred);
        Assert.Equal("cloud", ReadLocal(saves.Path, Progress));
        Assert.Equal("local only", ReadLocal(saves.Path, "profile1/saves/prefs.save"));
        Assert.True(File.Exists(result.BackupFile));
    }

    [Fact]
    public async Task ChangesOnBothSidesAreAConflictUnlessForced()
    {
        using var saves = new TempDir();
        using var state = new TempDir();
        var cloud = new FakeCloud();
        cloud.Files[Progress] = "v1"u8.ToArray();
        var sync = new CloudSync(cloud, saves.Path, state.Path);
        await sync.PullAsync(false, null, default);

        WriteLocal(saves.Path, Progress, "local v2");
        cloud.Files[Progress] = "cloud v2"u8.ToArray();

        var pull = await Assert.ThrowsAsync<CloudConflictException>(() => sync.PullAsync(false, null, default));
        Assert.Equal(new[] { Progress }, pull.Paths);
        await Assert.ThrowsAsync<CloudConflictException>(() => sync.PushAsync(false, null, default));
        Assert.Equal(CloudFileState.Conflict, (await sync.CompareAsync(default)).Single().State);

        await sync.PushAsync(force: true, null, default);
        Assert.Equal("local v2", Encoding.UTF8.GetString(cloud.Files[Progress]));
    }

    [Fact]
    public async Task LocalChangeSkippedByPullIsStillPushedLater()
    {
        using var saves = new TempDir();
        using var state = new TempDir();
        var cloud = new FakeCloud();
        cloud.Files[Progress] = "v1"u8.ToArray();
        var sync = new CloudSync(cloud, saves.Path, state.Path);
        await sync.PullAsync(false, null, default);

        WriteLocal(saves.Path, Progress, "played locally");
        var pull = await sync.PullAsync(false, null, default);
        Assert.Equal(0, pull.Transferred);
        Assert.Equal("played locally", ReadLocal(saves.Path, Progress));

        var push = await sync.PushAsync(false, null, default);
        Assert.Equal(1, push.Transferred);
        Assert.Equal("played locally", Encoding.UTF8.GetString(cloud.Files[Progress]));
    }

    [Fact]
    public async Task PushUploadsNewLocalFilesOnly()
    {
        using var saves = new TempDir();
        using var state = new TempDir();
        var cloud = new FakeCloud();
        cloud.Files[Progress] = "same"u8.ToArray();
        WriteLocal(saves.Path, Progress, "same");
        WriteLocal(saves.Path, Run, "new run");
        var sync = new CloudSync(cloud, saves.Path, state.Path);

        var result = await sync.PushAsync(false, null, default);

        Assert.Equal(1, cloud.Uploads);
        Assert.Equal(1, result.Transferred);
        Assert.True(cloud.Files.ContainsKey(Run));
    }

    [Fact]
    public async Task IgnoresUnrelatedLocalFiles()
    {
        using var saves = new TempDir();
        using var state = new TempDir();
        WriteLocal(saves.Path, "logs/godot.log", "log");
        WriteLocal(saves.Path, "settings.save", "{}");
        var cloud = new FakeCloud();

        var result = await new CloudSync(cloud, saves.Path, state.Path).PushAsync(false, null, default);

        Assert.Equal(0, result.Transferred);
        Assert.Empty(cloud.Files);
    }
}
