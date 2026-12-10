using SteamKit2.Authentication;
using Sts2Launcher.Core.Launch;
using Sts2Launcher.Core.State;
using Sts2Launcher.Core.Steam.Cloud;

namespace Sts2Launcher.Core.Steam;

/// <summary>Steam sign-in, game downloads and cloud saves, for the UI. One live connection at a time.</summary>
public sealed class SteamService(LauncherPaths paths, ISecretProtector protector) : IAsyncDisposable
{
    private readonly SteamAccountStore _accounts = new(Path.Combine(paths.DataRoot, "steam", "account.dat"), protector);
    private SteamSession? _session;

    public bool IsLoggedOn => _session?.IsLoggedOn == true;
    public string? AccountName => _session?.AccountName;
    public ulong? SteamId64 => _session?.SteamId?.ConvertToUInt64();
    public bool HasSavedLogin => _accounts.Load() != null;
    public string? SavedAccountName => _accounts.Load()?.AccountName;

    /// <summary>Raised from a background thread when the connection state changes unexpectedly.</summary>
    public event Action<string>? StateChanged;

    /// <summary>Signs in with the saved token. Returns false when there is none or it was rejected (then it is forgotten).</summary>
    public async Task<bool> ResumeAsync(CancellationToken ct)
    {
        var saved = _accounts.Load();
        if (saved == null) return false;
        var session = await NewSessionAsync();
        try
        {
            await session.LogOnWithTokenAsync(saved.AccountName, saved.RefreshToken, ct);
            return true;
        }
        catch (SteamLoginException ex) when (ex.TokenRejected)
        {
            _accounts.SignOut();
            await DropSessionAsync();
            return false;
        }
        catch
        {
            await DropSessionAsync();
            throw;
        }
    }

    public Task LogOnWithPasswordAsync(string accountName, string password, IAuthenticator authenticator, CancellationToken ct) =>
        LogOnAsync(s => s.LogOnWithPasswordAsync(accountName, password, _accounts.GuardDataFor(accountName), authenticator, ct));

    public Task LogOnWithQrAsync(Action<string> showChallenge, CancellationToken ct) =>
        LogOnAsync(s => s.LogOnWithQrAsync(showChallenge, ct));

    public async Task SignOutAsync()
    {
        _accounts.SignOut();
        await DropSessionAsync();
    }

    public GameDownloader Downloader() => new(RequireSession(), paths);

    public WorkshopClient Workshop(Mods.ModLibrary library, Mods.ModSourceStore sources) => new(RequireSession(), paths, library, sources);

    /// <summary>A sync between the Steam account's cloud saves and the given set of local saves.</summary>
    public CloudSync CloudSync(bool includeSettings, Saves.SaveTarget saves)
    {
        var session = RequireSession();
        ulong id = SteamId64!.Value;
        string state = Path.Combine(paths.DataRoot, "steam", "cloud",
            id.ToString(System.Globalization.CultureInfo.InvariantCulture) + saves.StateSuffix);
        var snapshots = saves.Snapshots();
        return new CloudSync(new SteamCloudRemote(session, includeSettings), saves.Folder, state, includeSettings,
            () => snapshots.Create("before-steam-pull")?.FilePath);
    }

    public async ValueTask DisposeAsync() => await DropSessionAsync();

    private async Task LogOnAsync(Func<SteamSession, Task<SteamLoginResult>> login)
    {
        var session = await NewSessionAsync();
        try
        {
            var result = await login(session);
            _accounts.Save(new SteamAccount
            {
                AccountName = result.AccountName,
                RefreshToken = result.RefreshToken,
                GuardData = result.NewGuardData ?? _accounts.GuardDataFor(result.AccountName),
            });
        }
        catch
        {
            await DropSessionAsync();
            throw;
        }
    }

    private SteamSession RequireSession()
    {
        if (_session is not { IsLoggedOn: true } session) throw new SteamLoginException("还没有登录 Steam，或者连接已经断开。请重新登录。");
        return session;
    }

    private async Task<SteamSession> NewSessionAsync()
    {
        await DropSessionAsync();
        var session = new SteamSession();
        session.StateChanged += message => StateChanged?.Invoke(message);
        _session = session;
        return session;
    }

    private async Task DropSessionAsync()
    {
        var old = _session;
        _session = null;
        if (old != null) await old.DisposeAsync();
    }
}
