using SteamKit2;
using SteamKit2.Authentication;

namespace Sts2Launcher.Core.Steam;

public sealed class SteamLoginException(string message, EResult result = EResult.Fail) : Exception(message)
{
    public EResult Result { get; } = result;

    /// <summary>The saved login can no longer be used and the user has to sign in again.</summary>
    public bool TokenRejected => Result is EResult.InvalidPassword or EResult.InvalidSignature or EResult.AccessDenied
        or EResult.Expired or EResult.Revoked;
}

/// <summary>What a successful interactive sign-in gives us to remember.</summary>
public sealed record SteamLoginResult(string AccountName, string RefreshToken, string? NewGuardData);

/// <summary>
/// One connection to Steam's servers as the signed-in user. Callbacks are pumped on a background task;
/// every public method is safe to await from the UI thread.
/// </summary>
public sealed class SteamSession : IAsyncDisposable
{
    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan LogOnTimeout = TimeSpan.FromSeconds(60);

    private readonly CallbackManager _callbacks;
    private readonly CancellationTokenSource _pump = new();
    private readonly Task _pumpTask;
    private readonly object _gate = new();
    private TaskCompletionSource _connected = NewSource();
    private TaskCompletionSource<SteamUser.LoggedOnCallback> _loggedOn = NewSource<SteamUser.LoggedOnCallback>();
    private bool _isConnected;

    public SteamSession()
    {
        var config = SteamConfiguration.Create(b => b.WithConnectionTimeout(ConnectTimeout));
        Client = new SteamClient(config);
        User = Client.GetHandler<SteamUser>()!;
        Apps = Client.GetHandler<SteamApps>()!;
        Content = Client.GetHandler<SteamContent>()!;
        Unified = Client.GetHandler<SteamUnifiedMessages>()!;

        _callbacks = new CallbackManager(Client);
        _callbacks.Subscribe<SteamClient.ConnectedCallback>(_ =>
        {
            lock (_gate) { _isConnected = true; _connected.TrySetResult(); }
        });
        _callbacks.Subscribe<SteamClient.DisconnectedCallback>(OnDisconnected);
        _callbacks.Subscribe<SteamUser.LoggedOnCallback>(cb =>
        {
            if (cb.Result == EResult.OK)
            {
                IsLoggedOn = true;
                CellId = cb.CellID;
            }
            lock (_gate) _loggedOn.TrySetResult(cb);
        });
        _callbacks.Subscribe<SteamUser.LoggedOffCallback>(cb =>
        {
            IsLoggedOn = false;
            StateChanged?.Invoke($"已从 Steam 登出（{cb.Result}）");
        });
        _callbacks.Subscribe<SteamApps.LicenseListCallback>(cb =>
        {
            if (cb.Result != EResult.OK) return;
            lock (_gate)
            {
                PackageTokens.Clear();
                foreach (var license in cb.LicenseList)
                {
                    PackageIds.Add(license.PackageID);
                    if (license.AccessToken > 0) PackageTokens[license.PackageID] = license.AccessToken;
                }
            }
        });

        _pumpTask = Task.Run(PumpAsync);
    }

    public SteamClient Client { get; }
    public SteamUser User { get; }
    public SteamApps Apps { get; }
    public SteamContent Content { get; }
    public SteamUnifiedMessages Unified { get; }
    public bool IsLoggedOn { get; private set; }
    public uint CellId { get; private set; }
    public string? AccountName { get; private set; }
    public SteamID? SteamId => Client.SteamID;
    internal HashSet<uint> PackageIds { get; } = [];
    internal Dictionary<uint, ulong> PackageTokens { get; } = [];

    /// <summary>Raised from a background thread when the connection drops or the user is logged off.</summary>
    public event Action<string>? StateChanged;

    /// <summary>Signs in with account name and password. Steam Guard codes are asked through <paramref name="authenticator"/>.</summary>
    public async Task<SteamLoginResult> LogOnWithPasswordAsync(
        string accountName, string password, string? guardData, IAuthenticator authenticator, CancellationToken ct)
    {
        await EnsureConnectedAsync(ct);
        CredentialsAuthSession auth;
        try
        {
            auth = await Client.Authentication.BeginAuthSessionViaCredentialsAsync(new AuthSessionDetails
            {
                Username = accountName,
                Password = password,
                IsPersistentSession = true,
                GuardData = guardData,
                Authenticator = authenticator,
                DeviceFriendlyName = DeviceName,
            });
        }
        catch (AuthenticationException ex)
        {
            throw new SteamLoginException(DescribeAuthFailure(ex.Result), ex.Result);
        }
        return await FinishAuthAsync(auth, ct);
    }

    /// <summary>
    /// Signs in by scanning a QR code with the Steam mobile app. <paramref name="showChallenge"/> receives the URL to encode,
    /// again whenever Steam refreshes it.
    /// </summary>
    public async Task<SteamLoginResult> LogOnWithQrAsync(Action<string> showChallenge, CancellationToken ct)
    {
        await EnsureConnectedAsync(ct);
        var auth = await Client.Authentication.BeginAuthSessionViaQRAsync(new AuthSessionDetails
        {
            IsPersistentSession = true,
            DeviceFriendlyName = DeviceName,
        });
        auth.ChallengeURLChanged = () => showChallenge(auth.ChallengeURL);
        showChallenge(auth.ChallengeURL);
        return await FinishAuthAsync(auth, ct);
    }

    /// <summary>Signs in with a refresh token saved from an earlier sign-in.</summary>
    public async Task LogOnWithTokenAsync(string accountName, string refreshToken, CancellationToken ct)
    {
        await EnsureConnectedAsync(ct);
        Task<SteamUser.LoggedOnCallback> wait;
        lock (_gate)
        {
            _loggedOn = NewSource<SteamUser.LoggedOnCallback>();
            wait = _loggedOn.Task;
        }
        User.LogOn(new SteamUser.LogOnDetails
        {
            Username = accountName,
            AccessToken = refreshToken,
            ShouldRememberPassword = true,
            MachineName = DeviceName,
        });
        var result = await wait.WaitAsync(LogOnTimeout, ct);
        if (result.Result != EResult.OK)
        {
            throw new SteamLoginException($"Steam 拒绝了登录：{DescribeAuthFailure(result.Result)}", result.Result);
        }
        AccountName = accountName;
    }

    public void LogOff()
    {
        if (IsLoggedOn) User.LogOff();
        IsLoggedOn = false;
        AccountName = null;
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            LogOff();
            Client.Disconnect();
        }
        catch (Exception)
        {
            // Already gone.
        }
        _pump.Cancel();
        try { await _pumpTask.ConfigureAwait(false); } catch (OperationCanceledException) { }
        _pump.Dispose();
    }

    internal void EnsureLoggedOn()
    {
        if (!IsLoggedOn) throw new SteamLoginException("还没有登录 Steam，或者连接已经断开。请重新登录。");
    }

    private static string DeviceName => $"Sts2Launcher ({Environment.MachineName})";

    private async Task<SteamLoginResult> FinishAuthAsync(AuthSession auth, CancellationToken ct)
    {
        AuthPollResult poll;
        try
        {
            poll = await auth.PollingWaitForResultAsync(ct);
        }
        catch (AuthenticationException ex)
        {
            throw new SteamLoginException(DescribeAuthFailure(ex.Result), ex.Result);
        }
        await LogOnWithTokenAsync(poll.AccountName, poll.RefreshToken, ct);
        return new SteamLoginResult(poll.AccountName, poll.RefreshToken, poll.NewGuardData);
    }

    private async Task EnsureConnectedAsync(CancellationToken ct)
    {
        Task wait;
        lock (_gate)
        {
            if (_isConnected) return;
            if (_connected.Task.IsCompleted) _connected = NewSource();
            wait = _connected.Task;
        }
        Client.Connect();
        try
        {
            await wait.WaitAsync(ConnectTimeout, ct);
        }
        catch (TimeoutException)
        {
            throw new SteamLoginException("连接 Steam 服务器超时。请检查网络或代理设置。", EResult.Timeout);
        }
    }

    private void OnDisconnected(SteamClient.DisconnectedCallback cb)
    {
        bool wasLoggedOn = IsLoggedOn;
        IsLoggedOn = false;
        lock (_gate)
        {
            _isConnected = false;
            var error = new SteamLoginException("与 Steam 的连接断开了。", EResult.NoConnection);
            _connected.TrySetException(error);
            _loggedOn.TrySetException(error);
        }
        if (wasLoggedOn && !cb.UserInitiated) StateChanged?.Invoke("与 Steam 的连接断开了");
    }

    private async Task PumpAsync()
    {
        var token = _pump.Token;
        while (!token.IsCancellationRequested)
        {
            try
            {
                await _callbacks.RunWaitCallbackAsync(token);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception ex)
            {
                StateChanged?.Invoke("处理 Steam 消息时出错：" + ex.Message);
            }
        }
    }

    internal static string DescribeAuthFailure(EResult result) => result switch
    {
        EResult.InvalidPassword => "账号或密码不对",
        EResult.RateLimitExceeded or EResult.AccountLoginDeniedThrottle => "尝试次数太多，Steam 暂时拒绝登录，请过一段时间再试",
        EResult.Expired or EResult.Revoked or EResult.InvalidSignature or EResult.AccessDenied => "保存的登录已失效，请重新登录",
        EResult.FileNotFound => "二维码已过期，请重新开始",
        EResult.Timeout or EResult.ServiceUnavailable or EResult.TryAnotherCM => "Steam 服务器暂时不可用，请稍后再试",
        _ => result.ToString(),
    };

    private static TaskCompletionSource NewSource() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    private static TaskCompletionSource<T> NewSource<T>() => new(TaskCreationOptions.RunContinuationsAsynchronously);
}
