using System.Text.Json;
using Sts2Launcher.Core.IO;
using Sts2Launcher.Core.State;
using Sts2Launcher.Core.Steam;
using Sts2Launcher.Core.Steam.Cloud;

namespace Sts2Launcher.Core.WebDav;

public enum WebDavMode
{
    /// <summary>WebDAV is not used.</summary>
    Off,

    /// <summary>Only the buttons on the saves page.</summary>
    Manual,

    /// <summary>Download changed saves before each launch.</summary>
    PullOnLaunch,

    /// <summary>Download before each launch and upload after the game exits.</summary>
    FullAuto,
}

public sealed class WebDavSettings
{
    public string Url { get; set; } = "";
    public string Username { get; set; } = "";

    /// <summary>Folder name on the server. Use the same one on the phone to share saves.</summary>
    public string Slot { get; set; } = "default";

    public WebDavMode Mode { get; set; } = WebDavMode.Manual;
    public bool IncludeSettings { get; set; }
    public DateTimeOffset? LastPull { get; set; }
    public DateTimeOffset? LastPush { get; set; }
}

/// <summary>WebDAV settings (password encrypted separately) and the sync built from them.</summary>
public sealed class WebDavService(LauncherPaths paths, ISecretProtector protector)
{
    private string Folder => Path.Combine(paths.DataRoot, "webdav");
    private string SettingsFile => Path.Combine(Folder, "settings.json");
    private SecretFile Password => new(Path.Combine(Folder, "password.dat"), protector);

    public WebDavSettings Load()
    {
        try
        {
            if (File.Exists(SettingsFile)) return JsonSerializer.Deserialize<WebDavSettings>(File.ReadAllText(SettingsFile)) ?? new();
        }
        catch (JsonException)
        {
        }
        return new WebDavSettings();
    }

    public void Save(WebDavSettings settings)
    {
        Directory.CreateDirectory(Folder);
        FileUtil.WriteAllTextAtomic(SettingsFile, JsonSerializer.Serialize(settings, new JsonSerializerOptions { WriteIndented = true }));
    }

    public bool HasPassword => Password.Exists;

    public void SavePassword(string password) => Password.Save(password);

    public void ClearPassword() => Password.Clear();

    public bool IsConfigured(WebDavSettings settings) => settings.Mode != WebDavMode.Off && settings.Url.Trim().Length > 0;

    public WebDavClient Client(WebDavSettings settings) => new(settings.Url, settings.Username.Trim(), Password.Load());

    /// <summary>A sync between the offline save folder and the configured slot. Dispose the client when done.</summary>
    public (CloudSync Sync, WebDavClient Client) Sync(WebDavSettings settings, Saves.SaveTarget saves)
    {
        if (!IsConfigured(settings)) throw new WebDavException("还没有设置 WebDAV。");
        var client = Client(settings);
        var remote = new WebDavRemote(client, WebDavRemote.SanitizeSlot(settings.Slot) + saves.RemoteSlotSuffix);
        var snapshots = saves.Snapshots();
        string state = Path.Combine(Folder, "state", remote.Slot + saves.StateSuffix);
        var sync = new CloudSync(remote, saves.Folder, state, settings.IncludeSettings,
            () => snapshots.Create("before-webdav-pull")?.FilePath);
        return (sync, client);
    }
}
