namespace Sts2Launcher.Core;

/// <summary>What the home page shows for the selected launch profile.</summary>
public sealed record DashboardStats(
    int GameCount, string? GameName, string? GameVersion,
    int EnabledMods, int InstalledMods,
    int NormalSaveSlots, int ModdedSaveSlots, int SaveFiles, long SaveBytes,
    int Snapshots, DateTimeOffset? LastSnapshot,
    string SaveLabel, int Errors);
