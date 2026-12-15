using System;
using BepInEx;
using HarmonyLib;
using Silverpine.ModdingTools;
using UnityEngine;
using UnityEngine.UI;

namespace SaltDialogueImpersonator;

[BepInPlugin(PluginGuid, PluginName, PluginVersion)]
[BepInDependency(Silverpine.ModdingTools.Plugin.PluginGuid, "1.9.1")]
public sealed class Plugin : BaseUnityPlugin
{
    public const string PluginGuid = "salt.silverpine.dialogueimpersonator";
    public const string PluginName = "Salt Dialogue Impersonator";
    public const string PluginVersion = "1.4.1";

    private void Awake()
    {
        // Silverpine can destroy the BepInEx host during New Game. These hooks
        // belong to the process, and drawn menu rows keep their registration.
        var harmony = new Harmony(PluginGuid);
        try
        {
            NativeDialogue.Validate();
            harmony.PatchAll(typeof(Plugin).Assembly);
            ImpersonationController.RegisterHooks();
        }
        catch
        {
            DialogueActions.UnregisterOwner(PluginGuid);
            DialogueInputActors.UnregisterOwner(PluginGuid);
            harmony.UnpatchSelf();
            throw;
        }
    }
}

[HarmonyPatch]
internal static class DialoguePatches
{
    [HarmonyPostfix, HarmonyAfter(Silverpine.ModdingTools.Plugin.PluginGuid)]
    [HarmonyPatch(typeof(DialogBox), "DrawUpperButtons")]
    private static void ButtonsDrawn(LayoutGroup ___buttonOptionsLayoutGroup) =>
        ImpersonationController.ButtonsDrawn(___buttonOptionsLayoutGroup);

    [HarmonyPrefix]
    [HarmonyPatch(typeof(NeuralNPC), nameof(NeuralNPC.DoStartNPCMode))]
    private static bool RefreshPortrait() => ImpersonationController.AllowPortraitRefresh();

    [HarmonyPrefix, HarmonyPriority(Priority.Last)]
    [HarmonyPatch(typeof(DialogBox), nameof(DialogBox.StartNPCMode))]
    private static void Portrait(ref Sprite playerSprite, ref float playerSpriteScale,
        ref Vector2 playerSpriteOffset) =>
        ImpersonationController.OverridePlayerPortrait(
            ref playerSprite, ref playerSpriteScale, ref playerSpriteOffset);

    [HarmonyPrefix, HarmonyPriority(Priority.Last)]
    [HarmonyPatch(typeof(DialogBox), nameof(DialogBox.DisplayText))]
    private static void Display(Action<string> inputCallback, bool __runOriginal)
    {
        if (__runOriginal) ImpersonationController.OnDisplay(inputCallback);
    }

    // Bypass the entire player-only path before translation, language
    // validation, gold parsing, and playerInputAnything can run.
    [HarmonyPrefix, HarmonyPriority(Priority.Last)]
    [HarmonyPatch(typeof(DialogBox), nameof(DialogBox.SendInput))]
    private static bool Send(DialogBox __instance, bool __runOriginal) =>
        __runOriginal && ImpersonationController.AllowPlayerSubmission(__instance);

    [HarmonyPrefix, HarmonyPriority(Priority.Last)]
    [HarmonyPatch(typeof(NeuralNPC), "OnInputCallback")]
    private static void PlayerInput(string text, bool __runOriginal)
    {
        if (__runOriginal) ImpersonationController.PlayerSpoke(text);
    }

    [HarmonyPrefix, HarmonyPriority(Priority.Last)]
    [HarmonyPatch(typeof(NeuralNPC), nameof(NeuralNPC.OnMultiInputCallback))]
    private static void GroupInput(NeuralNPC nextSpeaker, string text, bool __runOriginal)
    {
        if (__runOriginal && nextSpeaker == null) ImpersonationController.PlayerSpoke(text);
    }

    [HarmonyPostfix]
    [HarmonyPatch(typeof(DialogBox), nameof(DialogBox.StopContinueOnlyMode))]
    private static void Interrupted(bool __runOriginal)
    {
        if (__runOriginal) ImpersonationController.Interrupted();
    }

    [HarmonyPostfix]
    [HarmonyPatch(typeof(DialogBox), nameof(DialogBox.CloseBox))]
    private static void Closed(DialogBox __instance)
    {
        // EndDialog can be denied, e.g. by Darian.
        if (!__instance.isOpen) ImpersonationController.Reset();
    }

    [HarmonyPostfix]
    [HarmonyPatch(typeof(NeuralNPC), nameof(NeuralNPC.EndOfDialogCleanup))]
    private static void EndActions(NeuralNPC __instance, bool playerInputAnything, bool __runOriginal)
    {
        if (__runOriginal) ImpersonationController.EndActions(__instance, playerInputAnything);
    }

    [HarmonyPrefix]
    [HarmonyPatch(typeof(NeuralNPC), "TriggerDialog")]
    private static void StartingSolo() => ImpersonationController.Reset();

    [HarmonyPrefix]
    [HarmonyPatch(typeof(NeuralNPC), "TriggerMultiDialog")]
    private static void StartingGroup() => ImpersonationController.Reset();

    [HarmonyPrefix]
    [HarmonyPatch(typeof(SerializationManager), nameof(SerializationManager.Load), typeof(string))]
    private static void LoadingSave() => ImpersonationController.Reset();

    [HarmonyPrefix]
    [HarmonyPatch(typeof(DialogBox), nameof(DialogBox.DisplayTextNoDialog), typeof(string), typeof(DialogOption[]))]
    private static void Options() => ImpersonationController.Suspend();

    [HarmonyPrefix]
    [HarmonyPatch(typeof(DialogBox), nameof(DialogBox.DisplayLoadingNoDialog))]
    private static void LoadingOptions() => ImpersonationController.Suspend();
}
