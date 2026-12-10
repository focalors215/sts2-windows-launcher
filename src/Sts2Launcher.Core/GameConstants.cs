namespace Sts2Launcher.Core;

/// <summary>Facts about the PC build of Slay the Spire 2 that the launcher relies on. See also <see cref="GamePlatform"/>.</summary>
public static class GameConstants
{
    public const int SteamAppId = 2868840;
    public const string ExeName = "SlayTheSpire2.exe";
    public const string ProcessName = "SlayTheSpire2";
    public const string PckName = "SlayTheSpire2.pck";
    public const string DataDirName = "data_sts2_windows_x86_64";
    public const string MainAssemblyName = "sts2.dll";
    public const string ReleaseInfoName = "release_info.json";
    public const string ModsDirName = "mods";

    /// <summary>The macOS application bundle Steam installs.</summary>
    public const string MacAppName = "SlayTheSpire2.app";

    /// <summary>Used only when the bundle's Info.plist does not name its executable.</summary>
    public const string MacExecutableName = "Slay the Spire 2";

    public const string DataDirPrefix = "data_sts2_";
    public const string MacDataDirPrefix = "data_sts2_macos_";

    /// <summary>Marker written by the upstream project's Android-optimised body zip.</summary>
    public const string AndroidBodyManifestName = ".android_body_manifest.json";

    /// <summary>Godot user data folder name under %APPDATA% (macOS: ~/Library/Application Support).</summary>
    public const string UserDataDirName = "SlayTheSpire2";
    public const string SettingsFileName = "settings.save";
}
