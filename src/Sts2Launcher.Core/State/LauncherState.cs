using System.Text.Json.Serialization;

namespace Sts2Launcher.Core.State;

[JsonConverter(typeof(JsonStringEnumConverter<GameSource>))]
public enum GameSource
{
    /// <summary>The copy Steam installed and updates.</summary>
    Steam,
    /// <summary>A copy the launcher extracted into its own data folder; the launcher owns these files.</summary>
    Imported,
    /// <summary>An existing folder the user pointed at; the launcher never deletes it.</summary>
    Folder,
    /// <summary>A copy the launcher downloaded from Steam into its own data folder; the launcher owns these files.</summary>
    Downloaded,
}

public sealed class GameRecord
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Directory { get; set; } = "";
    public GameSource Source { get; set; }
    public string? Version { get; set; }
    public string? Branch { get; set; }
    public string? MainAssemblySha256 { get; set; }
    public DateTimeOffset AddedAt { get; set; } = DateTimeOffset.Now;

    [JsonIgnore]
    public string SourceLabel => Source switch
    {
        GameSource.Steam => "Steam",
        GameSource.Imported => "已导入",
        GameSource.Downloaded => "已下载",
        _ => "本地文件夹",
    };
}

public sealed class LaunchProfile
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string? GameId { get; set; }

    /// <summary>MOD ids from the launcher's library, in load order.</summary>
    public List<string> EnabledMods { get; set; } = [];

    /// <summary>Extra command-line arguments passed to the game.</summary>
    public string LaunchArguments { get; set; } = "";

    /// <summary>Godot rendering driver passed as --rendering-driver; empty lets the game decide.</summary>
    public string RenderingDriver { get; set; } = GamePlatform.Current.DefaultRenderingDriver;

    /// <summary>Use its own saves, progress and game settings instead of the shared ones (see Saves.SaveSlots).</summary>
    public bool IsolatedSaves { get; set; }
}

public sealed class LauncherState
{
    public int Schema { get; set; } = 1;
    public List<GameRecord> Games { get; set; } = [];
    public List<LaunchProfile> Profiles { get; set; } = [];
    public string? SelectedProfileId { get; set; }

    /// <summary>Check GitHub for a newer launcher when it starts.</summary>
    public bool CheckForUpdates { get; set; } = true;

    /// <summary>The first-run guide has been completed or skipped.</summary>
    public bool FirstRunDone { get; set; }

    /// <summary>Download Workshop items through the third-party Spire Supply Station instead of a Steam login.</summary>
    public bool UseSupplyStation { get; set; }

    public GameRecord? FindGame(string? id) => id == null ? null : Games.FirstOrDefault(g => g.Id == id);
    public LaunchProfile? FindProfile(string? id) => id == null ? null : Profiles.FirstOrDefault(p => p.Id == id);
}
