using System.Text.Json;
using Sts2Launcher.Core.IO;

namespace Sts2Launcher.Core.State;

public sealed class LauncherStore
{
    internal static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    private readonly LauncherPaths _paths;

    public LauncherStore(LauncherPaths paths)
    {
        _paths = paths;
    }

    /// <summary>Set when the state file could not be read and was set aside.</summary>
    public string? SetAsideBrokenFile { get; private set; }

    public LauncherState Load()
    {
        LauncherState? state = null;
        if (File.Exists(_paths.StateFile))
        {
            try
            {
                state = JsonSerializer.Deserialize<LauncherState>(File.ReadAllText(_paths.StateFile), JsonOptions);
            }
            catch (JsonException)
            {
                // Keep the unreadable file for inspection instead of overwriting it.
                string aside = _paths.StateFile + ".broken-" + DateTime.Now.ToString("yyyyMMdd-HHmmss");
                File.Move(_paths.StateFile, aside);
                SetAsideBrokenFile = aside;
            }
        }
        state ??= new LauncherState();
        Normalize(state);
        return state;
    }

    public void Save(LauncherState state)
    {
        Directory.CreateDirectory(_paths.DataRoot);
        FileUtil.WriteAllTextAtomic(_paths.StateFile, JsonSerializer.Serialize(state, JsonOptions));
    }

    private static void Normalize(LauncherState state)
    {
        state.Games.RemoveAll(g => string.IsNullOrWhiteSpace(g.Id));
        state.Profiles.RemoveAll(p => string.IsNullOrWhiteSpace(p.Id));
        foreach (var profile in state.Profiles)
        {
            profile.EnabledMods = profile.EnabledMods
                .Where(id => !string.IsNullOrWhiteSpace(id))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            profile.LaunchArguments ??= "";
            profile.RenderingDriver ??= GamePlatform.Current.DefaultRenderingDriver;
        }
        if (state.Profiles.Count == 0)
        {
            state.Profiles.Add(new LaunchProfile { Id = NewId(), Name = "默认配置" });
        }
        if (state.FindProfile(state.SelectedProfileId) == null)
        {
            state.SelectedProfileId = state.Profiles[0].Id;
        }
    }

    public static string NewId() => Guid.NewGuid().ToString("N")[..12];
}
