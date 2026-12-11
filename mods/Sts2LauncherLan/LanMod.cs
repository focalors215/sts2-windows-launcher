using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Modding;
using MegaCrit.Sts2.Core.Multiplayer;
using MegaCrit.Sts2.Core.Multiplayer.Connection;
using MegaCrit.Sts2.Core.Multiplayer.Game;
using MegaCrit.Sts2.Core.Platform.Null;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Saves.Managers;
using MegaCrit.Sts2.Core.Nodes.CommonUi;
using MegaCrit.Sts2.Core.Nodes.Screens.MainMenu;
using MegaCrit.Sts2.Core.Platform.Steam;

namespace Sts2LauncherLan;

/// <summary>
/// LAN play without Steam. Without Steam the game already hosts over ENet on 0.0.0.0:33771 (host net ID 1), but its
/// join screen only connects to 127.0.0.1 with a fixed client ID. This MOD replaces that with an address/port form,
/// gives each computer a persistent unique client ID (two clients with the same ID cannot both join), and shows the
/// host's LAN addresses after hosting. The game's own protocol, handshake and version/MOD checks are untouched.
/// </summary>
[ModInitializer(nameof(Initialize))]
public static class LanMod
{
    public const ushort DefaultPort = 33771;
    private const string ContainerName = "Sts2LauncherLanJoin";

    public static void Initialize()
    {
        var harmony = new Harmony("sts2launcher.lan");
        Patch(harmony, typeof(NJoinFriendScreen), "FastMpJoin", prefix: nameof(FastMpJoinPrefix));
        Patch(harmony, typeof(NJoinFriendScreen), "RefreshButtonClicked", prefix: nameof(RefreshButtonPrefix));
        Patch(harmony, typeof(NMultiplayerHostSubmenu), "StartHostAsync", postfix: nameof(HostStartedPostfix));
        Patch(harmony, typeof(NMultiplayerSubmenu), "StartHostAsync", postfix: nameof(HostStartedPostfix));
        Patch(harmony, typeof(ProgressSaveManager), "UpdateWithRunData", prefix: nameof(ProgressPrefix), finalizer: nameof(ProgressFinalizer));
        Patch(harmony, typeof(NullPlatformUtilStrategy), "GetLocalPlayerId", prefix: nameof(LocalPlayerIdPrefix));
        Patch(harmony, typeof(NullPlatformUtilStrategy), "GetPlayerName", prefix: nameof(PlayerNamePrefix));
        Patch(harmony, typeof(ModManager), "GetGameplayRelevantModNameList", postfix: nameof(ModNameListPostfix));
        Log("LAN multiplayer MOD loaded.");
    }

    private static void Patch(Harmony harmony, Type type, string method, string prefix = null, string postfix = null, string finalizer = null)
    {
        try
        {
            var target = AccessTools.Method(type, method);
            if (target == null)
            {
                Log($"Skipped {type.Name}.{method}: not found in this game version.");
                return;
            }
            harmony.Patch(target,
                prefix: prefix == null ? null : new HarmonyMethod(typeof(LanMod), prefix),
                postfix: postfix == null ? null : new HarmonyMethod(typeof(LanMod), postfix),
                finalizer: finalizer == null ? null : new HarmonyMethod(typeof(LanMod), finalizer));
        }
        catch (Exception exception)
        {
            Log($"Failed to patch {type.Name}.{method}: {exception}");
        }
    }

    private static bool UsingSteam => SteamInitializer.Initialized && !CommandLineHelper.HasArg("fastmp");

    // ----- Join -----

    /// <summary>Called by the game when the join screen opens without Steam. Show our form instead of joining localhost.</summary>
    public static bool FastMpJoinPrefix(NJoinFriendScreen __instance, ref Task __result)
    {
        if (CommandLineHelper.HasArg("fastmp")) return true; // the developers' local test flow
        try
        {
            ShowJoinForm(__instance);
            __result = Task.CompletedTask;
            return false;
        }
        catch (Exception exception)
        {
            Log("Could not show the LAN join form, falling back to the original: " + exception);
            return true;
        }
    }

    /// <summary>The refresh button doubles as "Join" while the form is shown.</summary>
    public static bool RefreshButtonPrefix(NJoinFriendScreen __instance)
    {
        if (UsingSteam || !TryGetInputs(__instance, out var host, out var port)) return true;
        TaskHelper.RunSafely(JoinAsync(__instance, host, port));
        return false;
    }

    private static void ShowJoinForm(NJoinFriendScreen screen)
    {
        foreach (string path in new[] { "%ButtonContainer", "%LoadingIndicator", "%NoFriendsText", "%LoadingOverlay" })
        {
            if (screen.GetNodeOrNull<Control>(path) is { } control) control.Visible = false;
        }
        if (screen.GetNodeOrNull<Node>("TitleLabel") is { } title) SetText(title, T("加入局域网游戏", "Join LAN Game"));

        var parent = screen.GetNodeOrNull<Control>("Panel") ?? (Control)screen;
        var form = parent.GetNodeOrNull<VBoxContainer>(ContainerName) ?? CreateForm(parent);
        form.Visible = true;

        var settings = Settings.Load();
        var hostInput = form.GetNode<LineEdit>("HostRow/Input");
        var portInput = form.GetNode<LineEdit>("PortRow/Input");
        if (hostInput.Text.Length == 0) hostInput.Text = settings.LastHost;
        if (portInput.Text.Length == 0) portInput.Text = settings.LastPort.ToString();

        if (screen.GetNodeOrNull<Node>("%RefreshButton") is { } refresh)
        {
            if (refresh.GetNodeOrNull<Node>("Label") is { } label) SetText(label, T("加入", "Join"));
            if (refresh.GetNodeOrNull<Control>("ControllerIcon") is { } icon) icon.Visible = false;
        }

        if (!hostInput.HasMeta("sts2launcher_connected"))
        {
            hostInput.SetMeta("sts2launcher_connected", true);
            hostInput.TextSubmitted += _ => TaskHelper.RunSafely(JoinAsync(screen, hostInput, portInput));
            portInput.TextSubmitted += _ => TaskHelper.RunSafely(JoinAsync(screen, hostInput, portInput));
        }
        hostInput.CallDeferred(Control.MethodName.GrabFocus);
    }

    private static VBoxContainer CreateForm(Control parent)
    {
        var form = new VBoxContainer
        {
            Name = ContainerName,
            AnchorLeft = 0.5f, AnchorTop = 0.5f, AnchorRight = 0.5f, AnchorBottom = 0.5f,
            OffsetLeft = -332, OffsetTop = -40, OffsetRight = 332, OffsetBottom = 200,
            GrowHorizontal = Control.GrowDirection.Both,
            GrowVertical = Control.GrowDirection.Both,
        };
        form.AddThemeConstantOverride("separation", 18);
        var help = MakeLabel(T($"请房主先开房，然后在这里输入房主的 IP 和端口（默认 {DefaultPort}），也可以直接输入 IP:端口。",
            $"Ask the host to start a game, then enter their IP and port (default {DefaultPort}), or IP:port."), 24, Colors.White);
        help.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        help.CustomMinimumSize = new Vector2(0, 72);
        form.AddChild(help);
        form.AddChild(MakeRow("HostRow", T("房主 IP", "Host IP"), "192.168.1.23", 128));
        form.AddChild(MakeRow("PortRow", T("端口", "Port"), DefaultPort.ToString(), 5));
        parent.AddChild(form);
        return form;
    }

    private static HBoxContainer MakeRow(string name, string caption, string placeholder, int maxLength)
    {
        var row = new HBoxContainer { Name = name };
        row.AddThemeConstantOverride("separation", 18);
        var label = MakeLabel(caption, 26, new Color(0.937f, 0.784f, 0.318f));
        label.CustomMinimumSize = new Vector2(120, 0);
        label.VerticalAlignment = VerticalAlignment.Center;
        row.AddChild(label);
        var input = new LineEdit
        {
            Name = "Input",
            PlaceholderText = placeholder,
            MaxLength = maxLength,
            CustomMinimumSize = new Vector2(0, 48),
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
        };
        input.AddThemeFontSizeOverride("font_size", 24);
        row.AddChild(input);
        return row;
    }

    private static Label MakeLabel(string text, int size, Color color)
    {
        var label = new Label { Text = text };
        label.AddThemeColorOverride("font_color", color);
        label.AddThemeColorOverride("font_outline_color", Colors.Black);
        label.AddThemeConstantOverride("outline_size", 6);
        label.AddThemeFontSizeOverride("font_size", size);
        return label;
    }

    private static bool TryGetInputs(NJoinFriendScreen screen, out LineEdit host, out LineEdit port)
    {
        host = port = null;
        var form = (screen.GetNodeOrNull<Control>("Panel") ?? (Control)screen).GetNodeOrNull<VBoxContainer>(ContainerName);
        if (form?.Visible != true) return false;
        host = form.GetNodeOrNull<LineEdit>("HostRow/Input");
        port = form.GetNodeOrNull<LineEdit>("PortRow/Input");
        return host != null && port != null;
    }

    private static async Task JoinAsync(NJoinFriendScreen screen, LineEdit hostInput, LineEdit portInput)
    {
        if (!Endpoint.TryParse(hostInput.Text, portInput.Text, DefaultPort, out string host, out ushort port, out string error))
        {
            Popup(T("无法加入", "Cannot join"), T(error, error));
            return;
        }
        hostInput.Text = host;
        portInput.Text = port.ToString();
        var settings = Settings.Load();
        _settings = settings;
        _localNetId = settings.PeerId;
        settings.LastHost = host;
        settings.LastPort = port;
        settings.Save();
        Log($"Joining {host}:{port} as peer {settings.PeerId}");
        // The game owns the rest: join flow, handshake, version and MOD checks, error popups.
        await screen.JoinGameAsync(new ENetClientConnectionInitializer(settings.PeerId, host, port));
    }

    // ----- Host -----

    /// <summary>After hosting without Steam, tell the host which address to give the others.</summary>
    public static void HostStartedPostfix(ref Task __result)
    {
        if (UsingSteam || __result == null) return;
        _settings = Settings.Load();
        _localNetId = 1; // the ENet host's net ID
        __result = ShowHostInfoAfter(__result);
    }

    private static async Task ShowHostInfoAfter(Task hosting)
    {
        await hosting;
        if (NModalContainer.Instance?.OpenModal != null) return; // hosting failed and the game is already showing why
        var addresses = LocalAddresses().ToList();
        var body = new StringBuilder();
        body.AppendLine(T("房间已开启。让其他玩家在“加入”页面输入下面任一地址：", "Your game is open. Others can join with any of these addresses:"));
        body.AppendLine();
        if (addresses.Count == 0) body.AppendLine(T($"（没找到本机局域网地址）端口 {DefaultPort}", $"(no LAN address found) port {DefaultPort}"));
        foreach (string address in addresses) body.AppendLine($"{address}:{DefaultPort}");
        body.AppendLine();
        body.Append(OS.GetName() == "macOS"
            ? T("如果系统询问是否允许游戏接受传入的网络连接，请点“允许”。", "If macOS asks whether the game may accept incoming connections, allow it. ")
            : T("如果 Windows 弹出防火墙提示，请允许“专用网络”访问。", "If Windows Firewall asks, allow access on private networks. "));
        body.Append(T("不在同一局域网时，可以用 Tailscale、ZeroTier 等虚拟局域网工具。", "Across the internet, use a virtual LAN such as Tailscale or ZeroTier."));
        Popup(T("局域网房间已开启", "LAN game ready"), body.ToString());
    }

    internal static IEnumerable<string> LocalAddresses()
    {
        var result = new SortedSet<string>(StringComparer.Ordinal);
        try
        {
            foreach (var network in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (network.OperationalStatus != OperationalStatus.Up || network.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                foreach (var info in network.GetIPProperties().UnicastAddresses)
                {
                    var address = info.Address;
                    if (address.AddressFamily != AddressFamily.InterNetwork || IPAddress.IsLoopback(address)) continue;
                    string text = address.ToString();
                    if (!text.StartsWith("169.254.", StringComparison.Ordinal)) result.Add(text);
                }
            }
        }
        catch (Exception exception)
        {
            Log("Could not list network addresses: " + exception.Message);
        }
        return result;
    }

    // ----- Progress after multiplayer runs -----

    // After a multiplayer run the game updates unlock progress for the player whose ID equals the platform's local player
    // ID. Without Steam that ID is fixed (1, which is also the host's net ID) and also names the save folder, so it must not
    // change. A client joins with its own peer ID, so without this the client's progress was never updated. While the
    // progress update runs, report the ID this computer actually used in the game.
    [ThreadStatic] private static ulong? _progressPlayerId;

    public static void ProgressPrefix()
    {
        try
        {
            var net = RunManager.Instance?.NetService;
            if (!UsingSteam && net != null && net.Type != NetGameType.Singleplayer) _progressPlayerId = net.NetId;
        }
        catch (Exception exception)
        {
            Log("Could not read the multiplayer net ID: " + exception.Message);
        }
    }

    public static Exception ProgressFinalizer(Exception __exception)
    {
        _progressPlayerId = null;
        return __exception;
    }

    public static bool LocalPlayerIdPrefix(ref ulong __result)
    {
        if (_progressPlayerId is not { } id) return true;
        __result = id;
        return false;
    }

    // ----- Names and MOD list -----

    private static Settings _settings;
    private static ulong? _localNetId;

    private static Settings Current => _settings ??= Settings.Load();

    /// <summary>Without Steam the game shows raw IDs; show "Host" / "Player 1234", and this player's own name if set.</summary>
    public static bool PlayerNamePrefix(ulong playerId, ref string __result)
    {
        try
        {
            string own = Current.PlayerName;
            __result = own.Length > 0 && playerId == _localNetId ? own : LanIdentity.DefaultName(playerId, IsChinese());
            return false;
        }
        catch (Exception exception)
        {
            Log("Could not name player: " + exception.Message);
            return true;
        }
    }

    /// <summary>
    /// The game refuses players whose gameplay MOD lists differ. Names configured in the launcher are reported as if
    /// installed, for MODs that exist only on the other side's platform (same as the Android launcher's option).
    /// </summary>
    public static void ModNameListPostfix(ref List<string> __result)
    {
        try
        {
            var extra = Current.CompatibilityModNames;
            if (extra.Count == 0) return;
            __result ??= new List<string>();
            foreach (string name in extra)
            {
                if (!__result.Contains(name)) __result.Add(name);
            }
        }
        catch (Exception exception)
        {
            Log("Could not add compatibility MOD names: " + exception.Message);
        }
    }

    // ----- Helpers -----

    private static void Popup(string title, string body)
    {
        var popup = NErrorPopup.Create(title, body, false);
        if (popup != null) NModalContainer.Instance?.Add(popup);
    }

    private static void SetText(Node label, string text)
    {
        var method = label.GetType().GetMethod("SetTextAutoSize", BindingFlags.Public | BindingFlags.Instance, null, new[] { typeof(string) }, null);
        if (method != null) method.Invoke(label, new object[] { text });
        else if (label is Label plain) plain.Text = text;
    }

    private static string T(string zh, string en) => IsChinese() ? zh : en;

    private static bool IsChinese()
    {
        try
        {
            var type = typeof(NErrorPopup).Assembly.GetType("MegaCrit.Sts2.Core.Localization.LocManager");
            var instance = type?.GetProperty("Instance", BindingFlags.Public | BindingFlags.Static)?.GetValue(null);
            string language = type?.GetProperty("Language", BindingFlags.Public | BindingFlags.Instance)?.GetValue(instance) as string ?? "";
            return language.Length == 0 || language.StartsWith("zh", StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return true;
        }
    }

    internal static void Log(string message) => GD.Print("[sts2launcher_lan] " + message);
}

/// <summary>
/// Kept in the game's user folder (sts2launcher_lan.json): this computer's random LAN peer ID (stable, so multiplayer
/// saves keep matching), the last address joined, and options the launcher edits: a player name (which, like the Android
/// launcher's custom player ID, also fixes the peer ID, so the same name means the same player on any device) and extra
/// MOD names to report as installed. Unknown fields are preserved.
/// </summary>
public sealed class Settings
{
    private JsonObject _json = new();

    public ulong RandomPeerId { get; private set; }
    public string LastHost { get; set; } = "";
    public ushort LastPort { get; set; } = LanMod.DefaultPort;
    public string PlayerName { get; private set; } = "";
    public List<string> CompatibilityModNames { get; } = new();

    /// <summary>The ID used when joining: derived from the player name when one is set, otherwise the random one.</summary>
    public ulong PeerId => LanIdentity.PeerIdFor(PlayerName) ?? RandomPeerId;

    private static string FilePath => Path.Combine(OS.GetUserDataDir(), LanIdentity.SettingsFileName);

    public static Settings Load()
    {
        var settings = new Settings();
        try
        {
            if (File.Exists(FilePath) && JsonNode.Parse(File.ReadAllText(FilePath)) is JsonObject json)
            {
                settings._json = json;
                if (ulong.TryParse(json["peer_id"]?.ToString(), out ulong id)) settings.RandomPeerId = id;
                settings.LastHost = json["last_host"]?.ToString() ?? "";
                if (ushort.TryParse(json["last_port"]?.ToString(), out ushort port) && port > 0) settings.LastPort = port;
                settings.PlayerName = LanIdentity.NormalizeName(json["player_name"]?.ToString());
                if (json["compatibility_mod_names"] is JsonArray names)
                {
                    foreach (var name in names)
                    {
                        string value = (name?.ToString() ?? "").Trim();
                        if (value.Length > 0 && !settings.CompatibilityModNames.Contains(value)) settings.CompatibilityModNames.Add(value);
                    }
                }
            }
        }
        catch (Exception exception)
        {
            LanMod.Log("Could not read LAN settings: " + exception.Message);
        }
        if (settings.RandomPeerId <= LanIdentity.ReservedMax)
        {
            settings.RandomPeerId = LanIdentity.NewRandomPeerId();
            settings.Save();
        }
        return settings;
    }

    public void Save()
    {
        try
        {
            _json["peer_id"] = RandomPeerId.ToString();
            _json["last_host"] = LastHost;
            _json["last_port"] = LastPort;
            File.WriteAllText(FilePath, _json.ToJsonString());
        }
        catch (Exception exception)
        {
            LanMod.Log("Could not save LAN settings: " + exception.Message);
        }
    }
}
