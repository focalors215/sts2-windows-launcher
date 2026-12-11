using System;
using System.IO;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.DevConsole.ConsoleCommands;
using MegaCrit.Sts2.Core.Modding;
using MegaCrit.Sts2.Core.Saves;

namespace Sts2LauncherTools;

/// <summary>
/// Small helpers: the pause menu's retry button (<see cref="QuickRestart"/>), and carrying out requests the launcher
/// leaves as flag files in the save account folder (the one the launcher swaps per profile, so a request follows the
/// profile it was made for).
/// <list type="bullet">
/// <item><c>sts2launcher_unlock_all.flag</c>: when progress loads, run the game's own developer command <c>unlock all</c>
/// (cards, relics, potions, monsters, events, acts, epochs, ascensions) and save. Current runs are kept.</item>
/// </list>
/// </summary>
[ModInitializer(nameof(Initialize))]
public static class ToolsMod
{
    public const string UnlockAllFlag = "sts2launcher_unlock_all.flag";

    public static void Initialize()
    {
        var harmony = new Harmony("sts2launcher.tools");
        var target = AccessTools.Method(typeof(SaveManager), "InitProgressData");
        if (target == null) Log("SaveManager.InitProgressData not found in this game version; unlock-all is unavailable.");
        else harmony.Patch(target, postfix: new HarmonyMethod(typeof(ToolsMod), nameof(ProgressLoadedPostfix)));
        try
        {
            QuickRestart.Apply(harmony);
        }
        catch (Exception exception)
        {
            Log("Quick restart is unavailable: " + exception);
        }
        Log("Launcher tools MOD loaded.");
    }

    public static void ProgressLoadedPostfix()
    {
        try
        {
            string account = ProjectSettings.GlobalizePath(UserDataPathProvider.GetAccountScopedBasePath(null));
            string flag = Path.Combine(account, UnlockAllFlag);
            if (!File.Exists(flag)) return;
            File.Delete(flag); // never repeat, even if the unlock below fails
            var result = new UnlockConsoleCmd().Process(null, new[] { "all" });
            Log("Unlock all: " + (result.success ? "done" : "failed") + " " + result.msg);
        }
        catch (Exception exception)
        {
            Log("Unlock all failed: " + exception);
        }
    }

    internal static void Log(string message) => GD.Print("[sts2launcher_tools] " + message);
}
