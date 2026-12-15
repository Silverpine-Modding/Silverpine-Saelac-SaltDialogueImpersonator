using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Silverpine.ModdingTools;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace SaltDialogueImpersonator;

internal static partial class ImpersonationController
{
    private const string ButtonText = "Impersonate";
    private const string Active = "<color=#70e070>ACTIVE</color>";
    private static NeuralNPC selected;
    private static NeuralNPC portrait;
    private static LayoutGroup layout;
    private static TextMeshProUGUI buttonLabel;
    private static bool dialogueInput;
    private static bool editingContinuation;
    private static int pickerId;
    private static bool interruptedSwitch;
    private static GameObject pickerRow;
    private static Turn pending;
    private static readonly HashSet<NeuralNPC> acted = new();

    internal static void RegisterHooks()
    {
        DialogueActions.Register(Plugin.PluginGuid, new DialogueActionDefinition
        {
            Id = Plugin.PluginGuid + ".impersonate",
            Label = ButtonText,
            Order = -100,
            RequireNpc = true,
            IsVisible = _ => dialogueInput,
            AllowInContinueOnlyMode = true,
            ReplacesNativeLabel = ButtonText,
            OnSelected = context => OpenNpcPicker(context.DialogBox)
        });
        DialogueInputActors.Register(Plugin.PluginGuid, new DialogueInputActorDefinition
        {
            Id = Plugin.PluginGuid + ".input-actor",
            Order = 0,
            GetNpc = CurrentActor,
            TrySubmit = text => Submit(DialogBox.Instance, text),
            Clear = ClearActor
        });
    }

    private static bool IsParticipant(NeuralNPC npc) =>
        npc != null && (NeuralNPC.multiDialogParticipants?.Contains(npc)
            ?? (npc == NeuralNPC.currentActiveDialogNeuralNPC));

    private static bool IsLive(DialogBox box) =>
        box != null && box == DialogBox.Instance && box.isOpen && !box.endDialogQueued
        && !SerializationManager.loadingSave && NeuralNPC.currentActiveDialogNeuralNPC != null;

    private static NeuralNPC CurrentActor() =>
        !ReferenceEquals(selected, null) && dialogueInput && IsLive(DialogBox.Instance) && IsParticipant(selected)
            ? selected : null;

    // Law, proposal and other custom forms can share the NPC dialog box.
    // Only a native dialogue callback may be replaced by an authored turn.
    internal static void OnDisplay(Action<string> callback)
    {
        Type owner = callback?.Method.DeclaringType;
        while (owner?.DeclaringType != null) owner = owner.DeclaringType;
        bool native = owner == typeof(NeuralNPC) || owner == typeof(DialogBox);
        if (!native || pending?.Displaying != true) Suspend();
        dialogueInput = native;
        if (interruptedSwitch && native)
        {
            interruptedSwitch = false;
            var box = DialogBox.Instance;
            if (box != null && (box.playerSwitchAnimationPlaying || box.npcSwitchAnimationPlaying))
                box.StartCoroutine(RefreshAfterSwitch(box, NeuralNPC.currentActiveDialogNeuralNPC, pickerId));
        }
    }

    internal static void Suspend()
    {
        CancelPending();
        ClosePicker();
        if (!ReferenceEquals(selected, null) && IsLive(DialogBox.Instance))
            NativeDialogue.Input(DialogBox.Instance).text = "";
        dialogueInput = editingContinuation = false;
        selected = null;
    }

    internal static void Reset()
    {
        var box = DialogBox.Instance;
        // Silverpine ignores a replacement sprite until its preceding
        // transition ends, including when CloseBox and reopen share a frame.
        interruptedSwitch = (interruptedSwitch || pending != null || portrait != null)
            && box != null && (box.playerSwitchAnimationPlaying || box.npcSwitchAnimationPlaying);
        Suspend();
        acted.Clear();
        portrait = null;
        layout = null;
        buttonLabel = null;
    }

    private static IEnumerator RefreshAfterSwitch(DialogBox box, NeuralNPC speaker, int id)
    {
        while (id == pickerId && box != null &&
            (box.playerSwitchAnimationPlaying || box.npcSwitchAnimationPlaying)) yield return null;
        if (id == pickerId && dialogueInput && IsLive(box) && speaker == NeuralNPC.currentActiveDialogNeuralNPC)
            RefreshPortrait();
    }

    internal static void EndActions(NeuralNPC npc, bool playerInputAnything)
    {
        // Silverpine only resets once-per-dialog actions inside the branch
        // that also creates player rumors. An NPC-only exchange needs the
        // reset without generating a rumor about the player.
        if (!acted.Remove(npc) || playerInputAnything) return;
        npc.calledFunctions.Clear();
        npc.turnsSincePlayerBoughtSomethingCount = 10;
    }

    private static void CancelPending()
    {
        Turn previous = pending;
        pending = null;
        previous?.Cancel();
    }

    internal static void ButtonsDrawn(LayoutGroup group)
    {
        layout = group;
        buttonLabel = null;
        if (pending != null && !pending.Displaying) pending.MenuChanged = true;
        if (!ReferenceEquals(selected, null)) RefreshLabel();
    }

    private static void RefreshLabel()
    {
        if (layout == null) return;
        if (buttonLabel == null)
        {
            // A redraw can leave retired rows alive until the end of this frame.
            Transform rows = layout.transform;
            for (int i = rows.childCount - 1; i >= 0; i--)
            {
                var label = rows.GetChild(i).GetComponentInChildren<TextMeshProUGUI>(true);
                if (label != null && label.text == ButtonText)
                {
                    buttonLabel = label;
                    break;
                }
            }
        }
        if (buttonLabel != null)
            buttonLabel.text = selected == null ? ButtonText : ButtonText + ": " + selected.GetFinalName();
    }

    private static List<NeuralNPC> Participants()
    {
        var group = NeuralNPC.multiDialogParticipants;
        if (group == null) return new List<NeuralNPC> { NeuralNPC.currentActiveDialogNeuralNPC };
        var result = new List<NeuralNPC>(group.Count);
        var seen = new HashSet<NeuralNPC>();
        foreach (NeuralNPC npc in group)
            if (npc != null && seen.Add(npc)) result.Add(npc);
        return result;
    }

    private static bool PickerOpen => !ReferenceEquals(pickerRow, null)
        && pickerRow != null && pickerRow.activeInHierarchy;

    private static void ClosePicker()
    {
        pickerId++;
        if (PickerOpen && GenericListUI.Instance != null) GenericListUI.Instance.Close();
        pickerRow = null;
    }

    private static void OpenNpcPicker(DialogBox box)
    {
        var picker = GenericListUI.Instance;
        if (picker == null || !IsLive(box) || !dialogueInput || pending != null
            || !NativeDialogue.Talk(box).interactable) return;
        int id = ++pickerId;
        var choices = new List<ListUIItem_Generic>
        {
            new ListUIItem_Generic("Speak as Player", null, selected == null ? Active : "",
                () => Choose(null))
        };
        foreach (var npc in Participants().OrderBy(n => n.GetFinalName()))
        {
            choices.Add(new ListUIItem_Generic(npc.GetFinalName(),
                ListUIItem_Generic.GameObjectToIcon(npc.gameObject),
                npc == selected ? Active : "<color=#d0d070>IN DIALOGUE</color>", () => Choose(npc)));
        }
        pickerRow = picker.Draw(choices)[0];
        picker.Open();

        void Choose(NeuralNPC npc)
        {
            if (id != pickerId || !PickerOpen) return;
            ClosePicker();
            if (!IsLive(box) || !dialogueInput || pending != null
                || !NativeDialogue.Talk(box).interactable) return;
            if (ReferenceEquals(npc, null))
            {
                ClearSelection();
                Notify("NPC impersonation disabled.");
                return;
            }
            if (!IsParticipant(npc))
            {
                Notify("That NPC has left the conversation.");
                return;
            }
            selected = npc;
            bool changed = portrait != npc;
            portrait = npc;
            RefreshLabel();
            var input = NativeDialogue.Input(box);
            var talk = NativeDialogue.Talk(box).GetComponentInChildren<TextMeshProUGUI>(true);
            if (talk.text == "Continue" || editingContinuation)
            {
                // Keep the original Continue callback intact. Calling Interrupt
                // here would also rejoin an away player in Conversation Observer.
                editingContinuation = true;
                talk.text = "Speak as " + npc.GetFinalName();
                input.gameObject.SetActive(true);
            }
            input.ActivateInputField();
            if (changed) RefreshPortrait();
            Notify("Speaking as " + npc.GetFinalName() + " for the next line.");
        }
    }

    private static void ClearSelection()
    {
        if (ReferenceEquals(selected, null)) return;
        selected = null;
        RefreshLabel();
        var box = DialogBox.Instance;
        if (editingContinuation && IsLive(box))
        {
            var talk = NativeDialogue.Talk(box).GetComponentInChildren<TextMeshProUGUI>(true);
            if (talk.text.StartsWith("Speak as ", StringComparison.Ordinal))
            {
                talk.text = "Continue";
                var input = NativeDialogue.Input(box);
                input.text = "";
                input.gameObject.SetActive(false);
            }
        }
        editingContinuation = false;
    }

    private static void ClearActor()
    {
        ClosePicker();
        ClearSelection();
        if (portrait != null)
        {
            portrait = null;
            RefreshPortrait();
        }
    }

    internal static void Interrupted()
    {
        // Interrupt changes the native input callback to a real player turn.
        // Preserve the pending portrait until the player actually speaks.
        if (editingContinuation) ClearSelection();
    }

    internal static void PlayerSpoke(string text)
    {
        if (portrait == null || string.IsNullOrWhiteSpace(text)) return;
        portrait = null;
        RefreshPortrait();
    }

    private static void RefreshPortrait()
    {
        if (IsLive(DialogBox.Instance))
            NeuralNPC.currentActiveDialogNeuralNPC.DoStartNPCMode(DialogBox.SpriteSwitchMode.Instant);
    }

    internal static void OverridePlayerPortrait(ref Sprite sprite, ref float scale, ref Vector2 offset)
    {
        var npc = portrait;
        if (ReferenceEquals(npc, null)) return;
        if (!IsParticipant(npc))
        {
            portrait = null;
            return;
        }
        if (npc == NeuralNPC.currentActiveDialogNeuralNPC || NativeDialogue.Portrait(npc) == null)
            return;
        Sprite image = npc.GetDialogSprite();
        if (image == null) return;
        sprite = image;
        if (CustomContentDefinition_NPC.loaded.TryGetValue(npc.GetFinalName(), out var definition)
            && definition.enabled && (npc.IsCustomNPC() || definition.overrideExisting)
            && !string.IsNullOrWhiteSpace(definition.customPlayerCharacterDefinitionName)
            && CustomContentDefinition_PlayerCharacter.loaded.TryGetValue(
                definition.customPlayerCharacterDefinitionName, out var character)
            && character.assets != null)
        {
            var assets = character.assets;
            offset = new Vector2(assets.dialogSpriteOffsetX, assets.dialogSpriteOffsetY);
            scale = assets.dialogSpriteScale;
            return;
        }
        // Silverpine's player-to-NPC coordinate conversion is its own inverse.
        offset = new Vector2(177f - npc.dialogSpriteOffset.x, npc.dialogSpriteOffset.y);
        scale = npc.dialogSpriteScale;
    }

    private static void Notify(string message)
    {
        if (UpperNotificationUI.Instance != null) UpperNotificationUI.Instance.OneOff(message);
    }
}
