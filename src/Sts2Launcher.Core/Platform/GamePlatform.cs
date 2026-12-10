namespace Sts2Launcher.Core;

/// <summary>A rendering driver the launch page offers.</summary>
public sealed record RenderingDriverOption(string Value, string Label);

/// <summary>
/// Everything that differs between the Windows and the macOS build of the game and of the launcher.
/// Code asks <see cref="Current"/> instead of checking the operating system itself, so tests can run either one anywhere.
/// </summary>
public sealed class GamePlatform
{
    private static readonly AsyncLocal<GamePlatform?> Override = new();
    private static GamePlatform? _default;

    private GamePlatform()
    {
    }

    public static GamePlatform Windows { get; } = new()
    {
        IsMac = false,
        Name = "Windows",
        SteamDepotId = 2868841,
        SteamOsName = "windows",
        ProcessNames = [GameConstants.ProcessName],
        DefaultRenderingDriver = "vulkan",
        RenderingDrivers =
        [
            new("vulkan", "Vulkan（默认）"),
            new("d3d12", "Direct3D 12"),
            new("opengl3", "OpenGL（兼容模式）"),
            new("", "不指定，由游戏决定"),
        ],
        SecretStoreName = "Windows 账户",
        FileManagerName = "资源管理器",
    };

    public static GamePlatform MacOS { get; } = new()
    {
        IsMac = true,
        Name = "macOS",
        SteamDepotId = 2868842,
        SteamOsName = "macos",
        ProcessNames = ["Slay the Spire 2", GameConstants.ProcessName],
        DefaultRenderingDriver = "",
        RenderingDrivers =
        [
            new("", "不指定，由游戏决定（默认）"),
            new("metal", "Metal"),
            new("vulkan", "Vulkan"),
            new("opengl3", "OpenGL（兼容模式，Intel Mac 黑屏时试这个）"),
        ],
        SecretStoreName = "macOS 钥匙串",
        FileManagerName = "访达",
    };

    public static GamePlatform Current => Override.Value ?? _default ?? (OperatingSystem.IsMacOS() ? MacOS : Windows);

    public bool IsMac { get; private init; }
    public string Name { get; private init; } = "";
    public uint SteamDepotId { get; private init; }

    /// <summary>The value Steam uses in a depot's "oslist".</summary>
    public string SteamOsName { get; private init; } = "";

    public IReadOnlyList<string> ProcessNames { get; private init; } = [];
    public string DefaultRenderingDriver { get; private init; } = "";
    public IReadOnlyList<RenderingDriverOption> RenderingDrivers { get; private init; } = [];

    /// <summary>What protects saved passwords and keys, for messages.</summary>
    public string SecretStoreName { get; private init; } = "";

    public string FileManagerName { get; private init; } = "";

    /// <summary>Sets the platform for the whole process (tests use this so they behave the same on every machine).</summary>
    internal static void SetDefault(GamePlatform platform) => _default = platform;

    /// <summary>Switches platform for the current async flow until the returned object is disposed.</summary>
    internal static IDisposable Use(GamePlatform platform)
    {
        var previous = Override.Value;
        Override.Value = platform;
        return new Restore(previous);
    }

    private sealed class Restore(GamePlatform? previous) : IDisposable
    {
        public void Dispose() => Override.Value = previous;
    }
}
