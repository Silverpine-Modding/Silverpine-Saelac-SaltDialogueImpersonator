using System;
using System.Collections;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;
using Line = NeuralNPC.DialogElement;

namespace SaltDialogueImpersonator;

internal static partial class ImpersonationController
{
    // QueryExpression refreshes the portrait inside its own continuation,
    // before our await returns. Scope the guard to that specific request.
    private static readonly AsyncLocal<Turn> expressionOwner = new();
    internal static bool AllowPortraitRefresh() => expressionOwner.Value?.Current ?? true;

    internal static bool AllowPlayerSubmission(DialogBox box)
    {
        if (pending != null || PickerOpen) return false;
        if (ReferenceEquals(selected, null) || !dialogueInput) return true;
        if (!IsLive(box) || !IsParticipant(selected))
        {
            ClearSelection();
            portrait = null;
            RefreshPortrait();
            Notify("That NPC has left. Review your line before sending it as the player.");
            return false;
        }
        Submit(box, NativeDialogue.Input(box).text);
        return false;
    }

    private static bool Submit(DialogBox box, string draft)
    {
        var npc = CurrentActor();
        if (npc == null || pending != null || PickerOpen || box.isAnimatingText
            || !NativeDialogue.Canvas(box).blocksRaycasts || string.IsNullOrWhiteSpace(draft))
            return false;
        var talk = NativeDialogue.Talk(box);
        if (!talk.isActiveAndEnabled || !talk.IsInteractable()) return false;

        string name = npc.GetFinalName();
        string text = Clean(draft, name);
        if (text.Length == 0)
        {
            Notify("Type a line after the speaker's name.");
            return false;
        }
        var turn = new Turn(box, npc, name, draft, text);
        pending = turn;
        selected = null;
        editingContinuation = false;
        RefreshLabel();
        NativeDialogue.Input(box).text = "";
        turn.Begin();
        return true;
    }

    private static string Clean(string text, string name)
    {
        string trimmed = text?.Trim() ?? "";
        return trimmed.Length > name.Length && trimmed[name.Length] == ':'
            && trimmed.StartsWith(name, StringComparison.OrdinalIgnoreCase)
            ? trimmed.Substring(name.Length + 1).TrimStart() : trimmed;
    }

    // One owner per submitted line. A new prompt or session revokes ownership
    // so old async completions cannot write into a reused DialogBox.
    private sealed class Turn
    {
        private readonly DialogBox box;
        private readonly NeuralNPC speaker;
        private readonly NeuralNPC previous;
        private readonly List<NeuralNPC> group;
        private readonly string name;
        private readonly string draft;
        private readonly string text;
        private readonly List<(List<Line> history, int index, Line line)> entries;
        private bool committed;
        private bool locked;
        internal bool Displaying;
        internal bool MenuChanged;

        internal Turn(DialogBox box, NeuralNPC speaker, string name, string draft, string text)
        {
            this.box = box;
            this.speaker = speaker;
            this.name = name;
            this.draft = draft;
            this.text = text;
            previous = NeuralNPC.currentActiveDialogNeuralNPC;
            group = NeuralNPC.multiDialogParticipants;
            entries = new(group?.Count ?? 1);
        }

        internal bool Current => pending == this && IsLive(box)
            && ReferenceEquals(group, NeuralNPC.multiDialogParticipants)
            && IsParticipant(speaker) && NeuralNPC.currentActiveDialogNeuralNPC == speaker;

        internal void Begin()
        {
            if (layout != null && layout.GetComponent<CanvasGroup>().alpha == 1f)
                box.StartCoroutine(CollapseMenu());
            else
                _ = Run();
        }

        private IEnumerator CollapseMenu()
        {
            // Match Return with the menu expanded without starting a
            // coroutine for every submission from the normal text field.
            yield return box.StartCoroutine(NativeDialogue.AnimateMenu(box, true));
            if (pending == this) _ = Run();
        }

        private async Task Run()
        {
            try
            {
                if (!IsLive(box) || previous != NeuralNPC.currentActiveDialogNeuralNPC
                    || !ReferenceEquals(group, NeuralNPC.multiDialogParticipants) || !IsParticipant(speaker))
                    return;
                CloseWindows();
                if (pending != this || !IsLive(box) || !IsParticipant(speaker)
                    || previous != NeuralNPC.currentActiveDialogNeuralNPC) return;
                NeuralNPC.currentActiveDialogNeuralNPC = speaker;
                speaker.DoStartNPCMode(DialogBox.SpriteSwitchMode.Instant);
                box.DisplayLoading("Processing " + name + "'s turn.", true);

                bool translate = SettingsUI.Instance.GetDialogLanguage() != Language.English;
                string english = text;
                if (translate)
                {
                    english = Clean(await InferenceServerSetupHandler.Instance.Translate(
                        PreviousLine(speaker.dialogElements), name, text, Language.English), name);
                    if (!Current) return;
                    if (english.Length == 0) throw new InvalidOperationException("Translation was empty.");
                }

                var participants = Participants();
                string namedLine = name + ": " + english;
                var copies = Record(participants, namedLine);
                await QueryExpression();
                if (!Current || !OwnsLatestLine(copies)) return;

                string shown = translate ? name + ": " + text : namedLine;
                // Build Trade and other native buttons before any NPC function
                // can wait on them, add choices, or replace the current prompt.
                ShowLine(shown, translate);
                if (!Current) return;
                committed = true;
                acted.Add(speaker);

                foreach (var npc in participants)
                {
                    if (!Current) return;
                    if (IsParticipant(npc))
                        npc.GetComponent<IDialogMechanic_GenerateDialogSuccess>()?
                            .OnAfterGenerateDialogSuccessCallback();
                }
                if (!Current) return;
                // Typed speech has no API tool tags. An empty explicit list
                // requests the normal LLM-based search of this NPC's abilities.
                await NativeDialogue.Actions(speaker, new List<NPCFunction>(), copies);
                FinishHistory();
                if (group == null || !CanAdvance()) return;
                while (pending == this && box != null && (box.isAnimatingText
                    || box.playerSwitchAnimationPlaying || box.npcSwitchAnimationPlaying))
                    await Task.Yield();
                if (!CanAdvance() || !OwnsLatestLine(copies)) return;

                locked = true;
                box.SetTalkAllowedState(false);
                // Conversation Observer appends a system boundary as part of
                // choosing the next speaker. Do not reject that valid choice.
                var next = await NativeDialogue.NextSpeaker(speaker, speaker);
                if (!CanAdvance() || next == null) return;
                if (next == speaker || !IsParticipant(next))
                    next = group.Find(npc => npc != null && npc != speaker);
                if (next == null) return;
                Unlock();
                if (!CanAdvance() || !IsParticipant(next)) return;
                // A failure in this separate, generated reply must never
                // roll back an already displayed and processed NPC turn.
                NativeDialogue.GenerateGroup(next, null, null);
            }
            catch (Exception error)
            {
                if (!committed) await Task.Yield(); // Let the input registry finish clearing its field.
                if (pending == this && IsLive(box))
                    Notify((committed ? "NPC line kept. Could not finish the turn. "
                        : "Could not submit the NPC line. ") + error.GetBaseException().Message);
            }
            finally
            {
                if (pending == this)
                {
                    CancelPending();
                    if (!committed && IsLive(box) && ReferenceEquals(group, NeuralNPC.multiDialogParticipants)
                        && (NeuralNPC.currentActiveDialogNeuralNPC == speaker
                            || NeuralNPC.currentActiveDialogNeuralNPC == previous))
                        RestoreDraft();
                }
            }
        }

        private bool CanAdvance() => Current && !MenuChanged && group.Count > 1
            && (InventoryUI.Instance == null || !InventoryUI.Instance.open);

        private Task QueryExpression()
        {
            var previousOwner = expressionOwner.Value;
            expressionOwner.Value = this;
            try { return NativeDialogue.Expression(speaker, false); }
            finally { expressionOwner.Value = previousOwner; }
        }

        private bool OwnsLatestLine(List<Line> copies)
        {
            var history = speaker.dialogElements;
            return history != null && history.Count > 0 && copies.Contains(history[history.Count - 1]);
        }

        private void ShowLine(string shown, bool translate)
        {
            // Resume plugins inspect this field inside DisplayMultiDialogText.
            string previousTranslation = NativeDialogue.LastTranslation(speaker);
            NativeDialogue.LastTranslation(speaker) = translate ? shown : "";
            Displaying = true;
            try
            {
                if (group == null) NativeDialogue.Display(speaker, shown);
                else NativeDialogue.DisplayGroup(speaker, null, shown);
            }
            catch
            {
                if (pending == this && speaker != null)
                    NativeDialogue.LastTranslation(speaker) = previousTranslation;
                throw;
            }
            finally { Displaying = false; }
        }

        private void CloseWindows()
        {
            Action close = NativeDialogue.CloseWindows(box);
            if (close == null) return;
            foreach (Action handler in close.GetInvocationList())
            {
                try { handler(); }
                catch (Exception) { Notify("A dialogue window could not close."); }
                if (pending != this) return;
            }
        }

        private static string PreviousLine(List<Line> history)
        {
            for (int i = history.Count - 1; i >= 0; i--)
            {
                var item = history[i];
                if (item.speakerType == SpeakerType.System || item.speakerType == SpeakerType.NewDialogMarker)
                    break;
                if (item.speakerType == SpeakerType.Player || item.speakerType == SpeakerType.NPC)
                    return item.GetNamedContents();
            }
            return "";
        }

        private List<Line> Record(List<NeuralNPC> participants, string namedLine)
        {
            // Multiple participants may share a single history. Give each
            // distinct history its own line for usedNPCActions, just once.
            var seen = participants.Count > 1 ? new HashSet<List<Line>>() : null;
            var copies = new List<Line>(participants.Count);
            foreach (var npc in participants)
            {
                var history = npc.dialogElements;
                if (history == null) throw new InvalidOperationException("Missing dialogue history.");
                if (seen != null && !seen.Add(history)) continue;
                var line = history.AddToDialog(SpeakerType.NPC, namedLine);
                entries.Add((history, history.Count - 1, line));
                copies.Add(line);
            }
            return copies;
        }

        internal void Cancel()
        {
            Unlock();
            FinishHistory();
        }

        private void FinishHistory()
        {
            // The native expression and first action queries take only the
            // last two entries. Preserve the preceding speech for those
            // checks, then supply attribution and a memory-pruning boundary
            // before the next speaker is chosen. Keep the NPC line last.
            string attribution = null;
            foreach (var (history, index, line) in entries)
            {
                int position = index < history.Count && history[index] == line ? index : history.LastIndexOf(line);
                if (position < 0) continue;
                if (committed)
                {
                    attribution ??= name + " speaks the following line in their own voice.";
                    history.Insert(position, new Line(SpeakerType.System, attribution, line.turnCount));
                }
                else history.RemoveAt(position);
            }
            entries.Clear();
        }

        private void Unlock()
        {
            if (!locked) return;
            locked = false;
            if (box != null) box.SetTalkAllowedState(true);
        }

        private void RestoreDraft()
        {
            var active = IsParticipant(previous) ? previous : group?.Find(npc => npc != null);
            if (active == null) return;
            NeuralNPC.currentActiveDialogNeuralNPC = active;
            const string retry = "NPC line was not sent. Please try again.";
            if (group == null) NativeDialogue.Display(active, retry);
            else NativeDialogue.DisplayGroup(active, null, retry);
            if (IsParticipant(speaker))
            {
                selected = speaker;
                RefreshLabel();
            }
            NativeDialogue.Input(box).text = draft;
            RefreshPortrait();
        }
    }
}
