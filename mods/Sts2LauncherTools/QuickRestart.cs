using System;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Localization;
using MegaCrit.Sts2.Core.Modding;
using MegaCrit.Sts2.Core.Multiplayer;
using MegaCrit.Sts2.Core.Multiplayer.Game;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Nodes.Audio;
using MegaCrit.Sts2.Core.Nodes.GodotExtensions;
using MegaCrit.Sts2.Core.Nodes.Screens.PauseMenu;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Saves;
using MegaCrit.Sts2.addons.mega_text;

namespace Sts2LauncherTools;

/// <summary>
/// A "retry" button in the singleplayer pause menu: reloads the run's autosave, like save-and-quit followed by
/// continue but without the trip through the main menu. Adapted from the Android launcher's compatibility pack
/// (QuickRestartPatches, MIT); the loading steps are the ones the game's own continue button takes.
/// </summary>
internal static class QuickRestart
{
    private const string ButtonName = "Retry";

    /// <summary>A MOD with the same feature; do not add a second button next to its own.</summary>
    private const string OtherModId = "quickRestart2";

    public static void Apply(Harmony harmony)
    {
        var ready = AccessTools.Method(typeof(NPauseMenu), nameof(NPauseMenu._Ready));
        if (ready == null)
        {
            ToolsMod.Log("NPauseMenu._Ready not found in this game version; quick restart is unavailable.");
            return;
        }
        harmony.Patch(ready, postfix: new HarmonyMethod(typeof(QuickRestart), nameof(PauseMenuReadyPostfix)));
    }

    public static void PauseMenuReadyPostfix(NPauseMenu __instance)
    {
        try
        {
            // In multiplayer everyone would have to reload together; the game offers no way to do that.
            if (RunManager.Instance.NetService.Type != NetGameType.Singleplayer) return;
            if (ModManager.GetLoadedMods().Any(m => OtherModId.Equals(m.manifest?.id, StringComparison.OrdinalIgnoreCase))) return;

            var buttons = __instance.GetNodeOrNull<Control>("%ButtonContainer");
            var saveAndQuit = buttons?.GetNodeOrNull<NPauseMenuButton>("SaveAndQuit");
            var giveUp = buttons?.GetNodeOrNull<NPauseMenuButton>("GiveUp");
            if (saveAndQuit == null || giveUp == null || buttons.GetNodeOrNull(ButtonName) != null) return;

            var retry = (NPauseMenuButton)saveAndQuit.Duplicate();
            retry.Name = ButtonName;
            // The hover effect animates the material; without a copy both buttons would light up together.
            if (retry.GetNodeOrNull<TextureRect>("ButtonImage") is { Material: ShaderMaterial material } image)
            {
                image.Material = (ShaderMaterial)material.Duplicate();
            }
            buttons.AddChild(retry);
            buttons.MoveChild(retry, giveUp.GetIndex());
            retry.GetNode<MegaLabel>("Label").SetTextAutoSize(IsChinese() ? "重打" : "Retry");
            retry.Connect(NClickableControl.SignalName.Released, Callable.From<NButton>(_ => OnPressed(buttons)));
            if (!SaveManager.Instance.HasRunSave) retry.Disable();
            LinkFocus(buttons);
        }
        catch (Exception exception)
        {
            ToolsMod.Log("Could not add the retry button: " + exception);
        }
    }

    private static void OnPressed(Control buttons)
    {
        foreach (var button in buttons.GetChildren().OfType<NPauseMenuButton>()) button.Disable();
        TaskHelper.RunSafely(RestartAsync());
    }

    private static async Task RestartAsync()
    {
        try
        {
            // A save may still be on its way to disk (the game saves on entering each room).
            if (SaveManager.Instance.CurrentRunSaveTask is { } saving) await saving;

            // Read everything before tearing the current run down, so a bad save leaves it untouched.
            var loaded = SaveManager.Instance.LoadRunSave();
            if (!loaded.Success || loaded.SaveData == null)
            {
                throw new InvalidOperationException("Could not read the autosave: " + loaded.Status);
            }
            var save = loaded.SaveData;
            var runState = RunState.FromSerializable(save);

            RunManager.Instance.ActionQueueSet.Reset();
            NRunMusicController.Instance?.StopMusic();
            await NGame.Instance.Transition.FadeOut();
            RunManager.Instance.CleanUp();
            await RunManager.Instance.SetUpSavedSingleplayer(runState, save);
            NGame.Instance.ReactionContainer.InitializeNetworking(new NetSingleplayerGameService());
            await NGame.Instance.LoadRun(runState, save.PreFinishedRoom);
            await NGame.Instance.Transition.FadeIn();
            ToolsMod.Log("Restarted from the autosave.");
        }
        catch (Exception exception)
        {
            ToolsMod.Log("Quick restart failed: " + exception);
            // The run may be half loaded. The main menu is always safe, and "continue" still has the autosave.
            await NGame.Instance.ReturnToMainMenuWithInternalError(exception);
            await NGame.Instance.Transition.FadeIn();
        }
    }

    private static void LinkFocus(Control buttons)
    {
        var visible = buttons.GetChildren().OfType<NPauseMenuButton>().Where(b => b.Visible).ToArray();
        for (int i = 0; i < visible.Length; i++)
        {
            visible[i].FocusNeighborLeft = visible[i].GetPath();
            visible[i].FocusNeighborRight = visible[i].GetPath();
            visible[i].FocusNeighborTop = visible[(i + visible.Length - 1) % visible.Length].GetPath();
            visible[i].FocusNeighborBottom = visible[(i + 1) % visible.Length].GetPath();
        }
    }

    private static bool IsChinese()
    {
        try
        {
            string language = LocManager.Instance?.Language ?? "";
            return language.Length == 0 || language.StartsWith("zh", StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return true;
        }
    }
}
