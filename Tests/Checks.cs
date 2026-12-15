using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using BepInEx;
using HarmonyLib;
using Silverpine.ModdingTools;
using TMPro;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UI;
using Line = NeuralNPC.DialogElement;

namespace SaltDialogueImpersonator.Checks;

[BepInPlugin("salt.silverpine.impersonator.checks", "Impersonator checks", "1.0.0")]
[BepInDependency("salt.silverpine.dialogueimpersonator")]
[BepInDependency("salt.silverpine.conversationobserver", BepInDependency.DependencyFlags.SoftDependency)]
public sealed class Checks : BaseUnityPlugin
{
    private static int checks, actions, expressions, paymentsChecked, requests;
    private static string lastAction, translationName, translated, playerLine, actionPrompt;
    private static int probeInvocations;
    private static string timingReport;
    private static Action actionEffect;
    private static NeuralNPC next, generated, merchant;
    private static TaskCompletionSource<bool> hold;
    private static TaskCompletionSource<NeuralNPC> choose;
    private static bool failNext, failAction, allowActions, allowExpression, allowReply, denyExit, tradeDrawn;
    private static int copies;
    private static DialogBox Box => DialogBox.Instance;
    private static TMP_InputField InputField => Field<TMP_InputField>(Box, "inputField");
    private static Button Talk => Field<Button>(Box, "talkButton");
    private static T Field<T>(object obj, string name) => Traverse.Create(obj).Field(name).GetValue<T>();
    private static void Set(object obj, string name, object value) => Traverse.Create(obj).Field(name).SetValue(value);
    private static void Progress(string message) => File.AppendAllText(Path.Combine(Paths.GameRootPath, "progress.txt"), message + "\n");

    private void Awake()
    {
        if (!Application.isBatchMode || !File.Exists(Path.Combine(Paths.GameRootPath, "impersonator-test.instance"))) return;
        if (!string.Equals(Path.GetFullPath(Application.persistentDataPath),
            Path.Combine(Paths.GameRootPath, "TestData"), StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Test profile isolation required.");
        var harmony = new Harmony("salt.silverpine.impersonator.checks");
        void Stub(Type type, string method, string replacement) => harmony.Patch(AccessTools.Method(type, method),
            prefix: new HarmonyMethod(typeof(Checks), replacement) { priority = Priority.Last });
        Stub(typeof(InferenceServerSetupHandler), "SetUp", nameof(Offline));
        Stub(typeof(InferenceServerSetupHandler), "Translate", nameof(Translate));
        Stub(typeof(InferenceServerSetupHandler), "GenerateSimple_BoolQuestion", nameof(LanguageCheck));
        Stub(typeof(InferenceServerSetupHandler), "GenerateSimpleLowTemp", nameof(OfflineModel));
        Stub(typeof(NeuralNPC), "QueryExpression", nameof(Expression));
        Stub(typeof(NeuralNPC), "QueryNPCFunctions", nameof(Actions));
        Stub(typeof(NeuralNPC), "GetNextMultiSpeaker", nameof(Next));
        Stub(typeof(NeuralNPC), "GenerateMultiDialog", nameof(Generate));
        Stub(typeof(NeuralNPC), "Generate", nameof(OfflineReply));
        Stub(typeof(NeuralNPC), "GenerateDialog", nameof(Offline));
        Stub(typeof(NeuralNPC), "OnInputCallback", nameof(PlayerLine));
        Stub(typeof(NeuralNPC), "IsVendorActive", nameof(Vendor));
        Stub(typeof(DialogBox), "IsEndDialogAllowed", nameof(Exit));
        SceneManager.sceneLoaded += StartChecks;
    }

    private static bool Offline() => false;
    private static bool OfflineModel(string systemPrompt, List<string> dialog, ref Task<string> __result)
    {
        var prompt = dialog.Last();
        bool probe = prompt.Contains("Check probe action");
        if (probe && actionPrompt == null) actionPrompt = prompt;
        __result = Task.FromResult(systemPrompt?.Contains("NEW reply") == true ? "NONE" : probe ? "yes" : "no");
        return false;
    }

    private sealed class ProbeAction : NPCFunction
    {
        public override string Name => "Check probe action";
        public override string APIName => "probe_action";
        public override Task Invoke()
        {
            probeInvocations++;
            return Task.CompletedTask;
        }
    }
    private static bool PlayerLine(string text) { playerLine = text; return false; }
    private static bool Vendor(NeuralNPC __instance, ref bool __result)
    {
        __result = __instance == merchant;
        return false;
    }
    private static bool Exit(ref bool __result)
    {
        if (!denyExit) return true;
        __result = false;
        return false;
    }
    private static bool LanguageCheck(ref Task<bool> __result)
    {
        paymentsChecked++;
        __result = Task.FromResult(true);
        return false;
    }
    private static bool Translate(string speakerName, string input, Language language, ref Task<string> __result)
    {
        translationName = speakerName;
        __result = translated == null ? Task.FromException<string>(new Exception("offline translation failure"))
            : Task.FromResult(translated);
        return false;
    }
    private static bool Expression(NeuralNPC __instance, bool player, ref Task __result)
    {
        if (allowExpression) return true;
        if (!player) expressions++;
        __result = hold == null ? Task.CompletedTask : LateExpression(__instance, hold.Task);
        return false;
    }

    private static async Task LateExpression(NeuralNPC npc, Task response)
    {
        await response;
        npc.DoStartNPCMode(DialogBox.SpriteSwitchMode.Instant);
    }
    private static bool Actions(NeuralNPC __instance, List<Line> speakerDialogElements, ref Task __result)
    {
        actions++;
        copies = speakerDialogElements.Count;
        lastAction = __instance.GetFinalName() + "/" + speakerDialogElements[0].contents;
        tradeDrawn = Box.IsUpperButtonAvailable("trade");
        if (allowActions) return true;
        actionEffect?.Invoke();
        __result = failAction ? Task.FromException(new Exception("offline failure")) : Task.CompletedTask;
        return false;
    }
    private static bool Next(bool __runOriginal, ref Task<NeuralNPC> __result)
    {
        if (!__runOriginal) return false;
        requests++;
        __result = failNext ? Task.FromException<NeuralNPC>(new Exception("offline failure"))
            : choose?.Task ?? Task.FromResult(next);
        return false;
    }
    private static bool Generate(NeuralNPC speaker, Action failureCallback)
    {
        generated = speaker;
        if (allowReply) return true;
        failureCallback?.Invoke();
        return false;
    }
    private static bool OfflineReply(ref Task<string> __result)
    {
        __result = Task.FromResult("waves.* \"All right.\"");
        return false;
    }

    private static void StartChecks(Scene scene, LoadSceneMode mode)
    {
        SceneManager.sceneLoaded -= StartChecks;
        new GameObject("Impersonation checks").AddComponent<Runner>().StartCoroutine(Run());
    }

    private static void Check(bool condition, string label)
    {
        if (!condition) throw new InvalidOperationException(label);
        checks++;
        Progress(label);
    }

    private static IEnumerator Run()
    {
        var stack = new Stack<IEnumerator>();
        stack.Push(Exercise());
        string result;
        Progress("boot");
        while (true)
        {
            object step;
            try
            {
                if (stack.Count == 0) { result = "PASS " + checks + " checks. " + timingReport; break; }
                var top = stack.Peek();
                if (!top.MoveNext()) { stack.Pop(); continue; }
                step = top.Current;
                if (step is IEnumerator nested) { stack.Push(nested); continue; }
            }
            catch (Exception e) { result = e.ToString(); break; }
            yield return step;
        }
        File.WriteAllText(Path.Combine(Paths.GameRootPath, "result.txt"), result);
    }

    private static IEnumerator Ready()
    {
        float start = Time.realtimeSinceStartup;
        yield return null;
        while (Box.isAnimatingText || !Talk.gameObject.activeSelf || !Talk.interactable ||
               !Field<CanvasGroup>(Box, "globalCanvasGroup").blocksRaycasts)
        {
            if (Time.realtimeSinceStartup - start > 10) throw new TimeoutException("Dialogue never became ready");
            yield return null;
        }
        yield return null;
    }

    private static Button[] Menu() => Field<LayoutGroup>(Box, "buttonOptionsLayoutGroup")
        .GetComponentsInChildren<Button>(true).Where(b => b.gameObject.activeSelf).ToArray();
    private static string Label(Button b) => b.GetComponentInChildren<TextMeshProUGUI>(true).text;
    private static void OpenPicker() => AccessTools.Method(AccessTools.TypeByName(
        "SaltDialogueImpersonator.ImpersonationController"), "OpenNpcPicker").Invoke(null, new object[] { Box });
    private static Button Choice(string name) => Field<GameObject>(GenericListUI.Instance, "instanceRoot")
        .GetComponentsInChildren<Button>(true).Last(b => Label(b) == name);

    private static void MeasureIdleRedraw()
    {
        var group = Field<LayoutGroup>(Box, "buttonOptionsLayoutGroup");
        var current = (Action<LayoutGroup>)AccessTools.Method(AccessTools.TypeByName(
            "SaltDialogueImpersonator.ImpersonationController"), "ButtonsDrawn").CreateDelegate(typeof(Action<LayoutGroup>));
        // Reproduce the previous idle postfix on the same, already drawn UI.
        void Old()
        {
            var layout = Traverse.Create(Box).Field("buttonOptionsLayoutGroup").GetValue<LayoutGroup>();
            foreach (var row in layout.GetComponentsInChildren<Button>())
            {
                var text = row.GetComponentInChildren<TextMeshProUGUI>();
                if (text != null && text.text.StartsWith("Impersonate", StringComparison.OrdinalIgnoreCase))
                    row.GetComponentInChildren<TextMeshProUGUI>().text = "Impersonate";
            }
        }
        Old();
        current(group);
        var clock = new System.Diagnostics.Stopwatch();
        double Sample(Action action)
        {
            var times = new double[5];
            for (int i = 0; i < times.Length; i++)
            {
                clock.Restart();
                for (int j = 0; j < 1000; j++) action();
                clock.Stop();
                times[i] = clock.Elapsed.TotalMilliseconds;
            }
            Array.Sort(times);
            return times[2];
        }
        double baseline = Sample(Old);
        double now = Sample(() => current(group));
        timingReport = $"Idle redraw hook, median of five batches of 1000: {baseline:F3} -> {now:F3} ms.";
        Check(now < baseline, timingReport);
    }

    private static IEnumerator Select(NeuralNPC actor)
    {
        OpenPicker();
        Choice(actor == null ? "Speak as Player" : actor.GetFinalName()).onClick.Invoke();
        yield return Ready();
        Check(DialogueInputActors.CurrentNpc == actor, "Picker selected " + (actor == null ? "player" : actor.GetFinalName()));
    }

    private static void Send(string text)
    {
        InputField.text = text;
        Box.SendInput();
    }

    private static void Show(NeuralNPC speaker, NeuralNPC queued = null)
    {
        NeuralNPC.currentActiveDialogNeuralNPC = speaker;
        Box.DisplayLoading("Opening", true);
        if (NeuralNPC.multiDialogParticipants == null)
            AccessTools.Method(typeof(NeuralNPC), "DisplayDialogText").Invoke(speaker, new object[] { "Hi." });
        else
            AccessTools.Method(typeof(NeuralNPC), "DisplayMultiDialogText").Invoke(null,
                new object[] { speaker, queued, "Hi." });
    }

    private static IEnumerator Exercise()
    {
        while (!Player.Instance || !MainMenuUI.Instance || !WorldInfoManager.Instance || NeuralNPC.neuralNPCs.Count < 3)
            yield return null;
        var menu = MainMenuUI.Instance;
        while (!menu.GetComponent<CanvasGroup>().interactable || Field<List<string>>(menu, "customContentErrors") != null)
            yield return null;
        Field<Button>(menu, "newGameButton").onClick.Invoke();
        Field<TMP_InputField>(menu, "nameInputField").text = "Rowan";
        Field<Button>(menu, "finishButton").onClick.Invoke();
        while (menu.IsOpen() || BlackScreen.Instance.IsActive()) yield return null;
        for (int i = 0; i < 20; i++) yield return null;
        if (Box.isOpen) Box.CloseBox();
        var player = Player.Instance;
        var a = NeuralNPC.neuralNPCs[NPCName.Darian];
        var b = NeuralNPC.neuralNPCs[NPCName.Rosalyn];
        foreach (var npc in new[] { a, b })
        {
            npc.GetComponent<NPCRoutineExecutor>().currentRoutine = NPCRoutineLibrary.GetNPCRoutine(8, npc.npcName);
            Set(npc, "dialogSprite", Resources.Load<Sprite>(
                "Sprites/NPC/sprite_npc_" + npc.npcName.ToString().ToLowerInvariant() + "_big"));
            Set(npc, "expressionSprites", new List<Sprite>());
            npc.dialogElements.Clear();
        }
        Check(player.playerName == "Rowan", "Created disposable player");
        player.worldInventory.inventory.gold = 25;
        NeuralNPC.multiDialogParticipants = null;
        Show(a);
        yield return Ready();
        Check(Menu().Count(button => Label(button) == "Impersonate") == 1, "One Impersonate action");
        MeasureIdleRedraw();
        Menu().Single(button => Label(button) == "Impersonate").onClick.Invoke();
        float until = Time.realtimeSinceStartup + 5;
        while (!GenericListUI.Instance.gameObject.activeSelf && Time.realtimeSinceStartup < until) yield return null;
        Check(GenericListUI.Instance.gameObject.activeSelf, "Native menu opens picker");
        Send("*gives 4 gold*");
        Check(player.worldInventory.inventory.gold == 25 && paymentsChecked == 0,
            "Return cannot submit a player payment behind the picker");
        InputField.text = "";
        Choice("Darian").onClick.Invoke();
        yield return Ready();
        Check(Menu().Any(button => Label(button) == "Impersonate: Darian"), "Label refreshed");
        Box.AddUpperButtonOption(new UpperButtonOption("Impersonate helper", () => {}), false);
        yield return Ready();
        Check(Menu().Count(button => Label(button) == "Impersonate: Darian") == 1 &&
            Menu().Any(button => Label(button) == "Impersonate helper"),
            "Redraw preserves selection without renaming other mods' menu rows");
        Check(Field<Image>(Box, "playerImage").sprite == player.GetDialogSprite(), "No mirrored NPC portrait");
        denyExit = true;
        Box.EndDialog();
        denyExit = false;
        Check(Box.isOpen && DialogueInputActors.CurrentNpc == a, "Blocked exit preserves selection");
        Send("  ");
        Send("darian: ");
        Check(DialogueInputActors.CurrentNpc == a && actions == 0 && paymentsChecked == 0, "Empty submissions stay unconsumed");
        merchant = a;
        Send("  DARiAN: *gives 5 gold*  ");
        yield return Ready();
        Check(lastAction == "Darian/Darian: *gives 5 gold*" && copies == 1 && actions == 1 && expressions == 1,
            "NPC expression and action checks receive normalized speech once");
        Check(tradeDrawn, "Trade available before NPC action");
        Check(DialogueInputActors.CurrentNpc == null && !Field<bool>(Box, "playerInputAnything"), "One shot, no player flags");
        Check(player.worldInventory.inventory.gold == 25 && paymentsChecked == 0 && playerLine == null,
            "NPC payment bypasses player gold, language validation and callback");
        Check(a.dialogElements.Last().speakerType == SpeakerType.NPC, "Last line belongs to NPC");
        Send("*gives 5 gold*");
        yield return null;
        Check(player.worldInventory.inventory.gold == 20 && paymentsChecked == 1 && playerLine == "*gives 5 gold*",
            "Normal payment and player validation are untouched");
        merchant = null;
        yield return Select(a);
        var popout = Field<LayoutGroup>(Box, "buttonOptionsLayoutGroup").GetComponent<CanvasGroup>();
        Field<Button>(Box, "popOutButton").onClick.Invoke();
        yield return Ready();
        Check(popout.alpha == 1f, "Native menu expanded");
        int callsBeforeMenuSend = actions;
        Send("While expanded.");
        yield return Ready();
        Check(popout.alpha == 0f && actions == callsBeforeMenuSend + 1 && a.dialogElements.Last().contents == "Darian: While expanded.",
            "Return collapses the native menu and submits exactly once");
        Set(SettingsUI.Instance, "dialogLanguage", Language.French);
        yield return Select(a);
        int before = a.dialogElements.Count;
        Send("Bonjour.");
        yield return Ready();
        Check(a.dialogElements.Count == before && DialogueInputActors.CurrentNpc == a && InputField.text == "Bonjour.",
            "Translation failure preserves the draft and selected actor");
        translated = "Hello.";
        Send("Bonjour.");
        yield return Ready();
        Check(translationName == "Darian" && a.dialogElements.Last().contents == "Darian: Hello."
            && Field<string>(a, "lastTranslation") == "Darian: Bonjour.", "Translation uses NPC identity and caches original text");
        Set(SettingsUI.Instance, "dialogLanguage", Language.English);
        failAction = true;
        yield return Select(a);
        Send("Committed.");
        yield return Ready();
        Check(a.dialogElements.Last().contents == "Darian: Committed." && Field<string>(a, "lastTranslation") == "",
            "Action failure retains committed history and clears old translation");
        failAction = false;
        allowActions = allowExpression = true;
        Set(a, "noFunctionCalls", true);
        yield return Select(a);
        Send("Native.");
        yield return Ready();
        Check(!Field<bool>(a, "noFunctionCalls"), "Native NPC action and expression routines completed");
        var existing = a.npcFunctions;
        a.npcFunctions = new List<NPCFunction>();
        a.AddNPCFunction(new ProbeAction());
        a.dialogElements.AddToDialog(SpeakerType.Player, "What did you see?");
        yield return Select(a);
        Send("A fox.");
        yield return Ready();
        Check(actionPrompt != null && actionPrompt.Contains("Rowan: What did you see?\nDarian: A fox."),
            "Real first-pass NPC prompt keeps the preceding line and NPC speech");
        Check(probeInvocations == 1 && a.dialogElements.Last().usedNPCActions.Contains("probe_action")
            && a.dialogElements[a.dialogElements.Count - 2].speakerType == SpeakerType.System,
            "Native second-pass action invoked once and tagged on the authored line");
        Check(a.calledFunctions.Any(f => f is ProbeAction), "Once-per-dialogue state populated");
        a.EndOfDialogCleanup(false, false, new List<NeuralNPC> { a });
        Check(a.calledFunctions.Count == 0 && a.turnsSincePlayerBoughtSomethingCount == 10,
            "NPC-only cleanup resets action restrictions");
        a.npcFunctions = existing;
        allowActions = allowExpression = false;
        var group = new List<NeuralNPC> { a, b };
        NeuralNPC.multiDialogParticipants = group;
        NeuralNPC.initialMultiDialogParticipants = group.ToList();
        Show(a, b);
        yield return Ready();
        yield return Select(b);
        Check(InputField.gameObject.activeSelf && Field<Image>(Box, "playerImage").sprite == b.GetDialogSprite(),
            "Selecting during Continue enables typing and shows the opposite NPC");
        var portrait = Field<Image>(Box, "playerImage");
        var custom = new CustomContentDefinition_NPC
        {
            enabled = true, overrideExisting = true, customPlayerCharacterDefinitionName = "TestAppearance"
        };
        CustomContentDefinition_NPC.loaded["Rosalyn"] = custom;
        CustomContentDefinition_PlayerCharacter.loaded["TestAppearance"] = new CustomContentDefinition_PlayerCharacter
        {
            assets = new CharacterAssetPack { dialogSpriteOffsetX = 37f, dialogSpriteOffsetY = 42f, dialogSpriteScale = 1.2f }
        };
        a.DoStartNPCMode(DialogBox.SpriteSwitchMode.Instant);
        Check(portrait.rectTransform.localScale.x == 1.2f && portrait.rectTransform.localPosition.x == 37f
            && portrait.rectTransform.localPosition.y == 42f, "Enabled custom portrait placement");
        custom.enabled = false;
        a.DoStartNPCMode(DialogBox.SpriteSwitchMode.Instant);
        Check(portrait.rectTransform.localScale.x == b.dialogSpriteScale &&
            portrait.rectTransform.localPosition.x == 177f - b.dialogSpriteOffset.x, "Disabled override uses native placement");
        CustomContentDefinition_NPC.loaded.Remove("Rosalyn");
        CustomContentDefinition_PlayerCharacter.loaded.Remove("TestAppearance");
        var sprite = Field<Sprite>(b, "dialogSprite");
        Set(b, "dialogSprite", null);
        a.DoStartNPCMode(DialogBox.SpriteSwitchMode.Instant);
        yield return Ready();
        Check(portrait.sprite == player.GetDialogSprite(), "Missing NPC portrait falls back to player");
        Set(b, "dialogSprite", sprite);
        a.DoStartNPCMode(DialogBox.SpriteSwitchMode.Instant);
        yield return Ready();
        yield return Select(null);
        Check(Label(Talk) == "Continue" && !InputField.gameObject.activeSelf, "Deselect restores queued Continue");
        Send("");
        yield return null;
        a.DoStartNPCMode(DialogBox.SpriteSwitchMode.Instant);
        yield return Ready();
        Check(generated == b && Field<Image>(Box, "playerImage").sprite == b.GetDialogSprite(), "Continue retains portrait");
        Box.StopContinueOnlyMode();
        next = a;
        Send("I am back.");
        yield return null;
        Check(Field<Image>(Box, "playerImage").sprite == player.GetDialogSprite(),
            "Actual player input restores the player portrait");
        Show(a);
        yield return Ready();
        generated = null;
        yield return Select(b);
        failNext = true;
        int beforeChoice = requests;
        Send("Stay.");
        yield return Ready();
        Check(a.dialogElements.Last().contents == "Rosalyn: Stay." && b.dialogElements.Last().contents == "Rosalyn: Stay."
            && copies == 2 && requests == beforeChoice + 1 && Talk.interactable, "Next speaker failure retains both histories and restores input");
        failNext = false;
        next = b;
        var original = b.dialogElements;
        b.dialogElements = a.dialogElements;
        group.Add(a);
        before = a.dialogElements.Count;
        yield return Select(b);
        Send("Shared.");
        yield return Ready();
        Check(a.dialogElements.Count == before + 2 && copies == 1 && generated == a,
            "Shared history written once, self reply avoided and failed reply cannot erase turn");
        group.RemoveAt(2);
        b.dialogElements = original;
        generated = null;
        next = null;
        Set(SettingsUI.Instance, "dialogLanguage", Language.French);
        translated = "Until tomorrow.";
        yield return Select(a);
        Send("A demain.");
        yield return Ready();
        if (File.Exists(Path.Combine(Paths.GameRootPath, "dialogue-mods-test")))
        {
            var resume = AccessTools.TypeByName("MultiNPCConversationResume.ResumeController");
            var remembered = AccessTools.Field(resume, "displayed").GetValue(null);
            Check(remembered != null && Field<string>(remembered, "Text") == "Darian: A demain.",
                "Resume reads the localized group line during display");
        }
        Set(SettingsUI.Instance, "dialogLanguage", Language.English);
        next = b;
        actionEffect = () => Box.AddUpperButtonOption(new UpperButtonOption("Follow probe", () => {}), false);
        yield return Select(a);
        Send("Follow me.");
        yield return Ready();
        Check(generated == null && Menu().Any(button => Label(button) == "Follow probe"),
            "Native action choices survive instead of being replaced by an automatic response");
        actionEffect = null;
        yield return Select(a);
        before = b.dialogElements.Count;
        hold = new TaskCompletionSource<bool>();
        Send("Failure.");
        var unrelated = b.dialogElements.AddToDialog(SpeakerType.System, "Independent event");
        hold.SetException(new Exception("offline expression failure"));
        hold = null;
        yield return Ready();
        Check(InputField.text == "Failure." && DialogueInputActors.CurrentNpc == a &&
            b.dialogElements.Count == before + 1 && b.dialogElements.Last() == unrelated,
            "Early failure rolls back only the provisional lines and restores the draft");
        InputField.text = "";
        yield return Select(null);
        next = null;
        yield return Select(b);
        hold = new TaskCompletionSource<bool>();
        before = a.dialogElements.Count;
        int oldActions = actions;
        Send("Delayed.");
        Send("Duplicate.");
        Check(a.dialogElements.Count == before + 1, "Repeated send blocked while processing");
        Box.CloseBox();
        Show(a);
        yield return Ready();
        Check(Field<Image>(Box, "npcImage").sprite == a.GetDialogSprite(),
            "Same-frame reopen refreshes both sides before the old expression completes");
        hold.SetResult(true);
        hold = null;
        yield return Ready();
        Check(a.dialogElements.Count == before && actions == oldActions && NeuralNPC.currentActiveDialogNeuralNPC == a,
            "Reopening cancels a pending expression and removes only uncommitted speech");
        Check(Field<Image>(Box, "npcImage").sprite == a.GetDialogSprite(), "Late expression cannot repaint a reopened conversation");
        yield return Select(a);
        choose = new TaskCompletionSource<NeuralNPC>();
        Send("Kept.");
        until = Time.realtimeSinceStartup + 5;
        while (Talk.interactable && Time.realtimeSinceStartup < until) yield return null;
        Check(!Talk.interactable, "Pending next speaker locks input");
        Box.CloseBox();
        Show(b);
        choose.SetResult(b);
        choose = null;
        yield return Ready();
        Check(generated == null && a.dialogElements.Last().contents == "Darian: Kept.", "Stale choice cannot advance the new prompt");
        OpenPicker();
        var stale = Choice("Darian");
        group.Remove(a);
        stale.onClick.Invoke();
        Check(DialogueInputActors.CurrentNpc == null, "Departed picker entry refused");
        group.Add(a);
        OpenPicker();
        var expired = Choice("Darian");
        Box.CloseBox();
        Show(b);
        expired.onClick.Invoke();
        yield return Ready();
        Check(DialogueInputActors.CurrentNpc == null && !GenericListUI.Instance.gameObject.activeSelf,
            "A picker callback from an earlier conversation is inert");
        yield return Select(a);
        group.Remove(a);
        Send("*gives 3 gold*");
        Check(player.worldInventory.inventory.gold == 20 && InputField.text == "*gives 3 gold*",
            "Departed actor's draft cannot silently charge player");
        InputField.text = "";
        group.Add(a);
        yield return Select(a);
        string form = null;
        InputField.text = "*gives 5 gold*";
        Box.DisplayText("Form", value => form = value, new List<UpperButtonOption>());
        yield return Ready();
        Check(InputField.text == "", "An NPC draft cannot leak into the next form");
        Send("OK");
        yield return null;
        Check(form == "OK" && !Menu().Any(button => Label(button) == "Impersonate"), "Foreign input callback remains in control");

        Show(a, b);
        yield return Ready();
        yield return Select(b);
        Box.StopContinueOnlyMode();
        Check(DialogueInputActors.CurrentNpc == null && Label(Talk) == "Talk",
            "Interrupt cancels the selected Continue replacement");
        yield return Select(a);
        next = b;
        allowReply = true;
        int beforeReply = actions;
        Send("Your turn.");
        until = Time.realtimeSinceStartup + 10;
        while (actions < beforeReply + 2 && Time.realtimeSinceStartup < until) yield return null;
        yield return Ready();
        allowReply = false;
        Check(NeuralNPC.currentActiveDialogNeuralNPC == b && actions == beforeReply + 2
            && b.dialogElements.Last().contents.StartsWith("Rosalyn:") && a.dialogElements.Last().contents == b.dialogElements.Last().contents,
            "Automatic reply runs native group generation for another NPC and reaches both histories");
        Check(Field<Image>(Box, "playerImage").sprite == a.GetDialogSprite() && Field<Image>(Box, "npcImage").sprite == b.GetDialogSprite(),
            "Automatic reply places the authored and responding NPCs on opposite sides");

        if (File.Exists(Path.Combine(Paths.GameRootPath, "observer-test")))
        {
            Show(b, a);
            yield return Ready();
            var observer = AccessTools.TypeByName("ConversationObserver.ConversationObserverController");
            AccessTools.Method(observer, "StepAway").Invoke(null, null);
            Show(b, a);
            yield return Ready();
            yield return Select(a);
            generated = null;
            int calls = actions;
            Send("*gives 2 gold*");
            yield return Ready();
            until = Time.realtimeSinceStartup + 3;
            while (generated == null && Time.realtimeSinceStartup < until) yield return null;
            bool away = (bool)AccessTools.Property(observer, "IsPlayerAway").GetValue(null);
            Check(actions == calls + 1 && generated == b && player.worldInventory.inventory.gold == 20 &&
                away,
                $"Observer submits once, stays away and chooses another NPC (actions {actions - calls}, generated {generated?.GetFinalName()})");
            Show(b, a);
            yield return Ready();
            yield return Select(a);
            Set(SettingsUI.Instance, "dialogLanguage", Language.French);
            translated = null;
            Send("Encore.");
            yield return Ready();
            Check(InputField.text == "Encore." && DialogueInputActors.CurrentNpc == a,
                "Observer cannot clear the draft after a synchronous translation failure");
        }
        Box.CloseBox();
        Check(DialogueInputActors.CurrentNpc == null, "Close clears input identity");
    }
}

public sealed class Runner : MonoBehaviour { }
