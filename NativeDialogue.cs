using System;
using System.Collections;
using System.Collections.Generic;
using System.Threading.Tasks;
using HarmonyLib;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
using Line = NeuralNPC.DialogElement;

namespace SaltDialogueImpersonator;

// Resolve the private Silverpine API once. Open delegates take the instance
// as their first argument and preserve Harmony patches from other plugins.
internal static class NativeDialogue
{
    internal static readonly AccessTools.FieldRef<DialogBox, TMP_InputField> Input =
        AccessTools.FieldRefAccess<DialogBox, TMP_InputField>("inputField");
    internal static readonly AccessTools.FieldRef<DialogBox, Button> Talk =
        AccessTools.FieldRefAccess<DialogBox, Button>("talkButton");
    internal static readonly AccessTools.FieldRef<DialogBox, CanvasGroup> Canvas =
        AccessTools.FieldRefAccess<DialogBox, CanvasGroup>("globalCanvasGroup");
    internal static readonly AccessTools.FieldRef<DialogBox, Action> CloseWindows =
        AccessTools.FieldRefAccess<DialogBox, Action>("OnWindowsShouldClose");
    internal static readonly AccessTools.FieldRef<NeuralNPC, string> LastTranslation =
        AccessTools.FieldRefAccess<NeuralNPC, string>("lastTranslation");
    internal static readonly AccessTools.FieldRef<NeuralNPC, Sprite> Portrait =
        AccessTools.FieldRefAccess<NeuralNPC, Sprite>("dialogSprite");

    internal static readonly Func<DialogBox, bool, IEnumerator> AnimateMenu =
        Bind<Func<DialogBox, bool, IEnumerator>>(typeof(DialogBox), "PopOutAnimationCoroutine");
    internal static readonly Action<NeuralNPC, string> Display =
        Bind<Action<NeuralNPC, string>>(typeof(NeuralNPC), "DisplayDialogText");
    internal static readonly Action<NeuralNPC, NeuralNPC, string> DisplayGroup =
        Bind<Action<NeuralNPC, NeuralNPC, string>>(typeof(NeuralNPC), "DisplayMultiDialogText");
    internal static readonly Action<NeuralNPC, Action, Action> GenerateGroup =
        Bind<Action<NeuralNPC, Action, Action>>(typeof(NeuralNPC), "GenerateMultiDialog");
    internal static readonly Func<NeuralNPC, NeuralNPC, Task<NeuralNPC>> NextSpeaker =
        Bind<Func<NeuralNPC, NeuralNPC, Task<NeuralNPC>>>(typeof(NeuralNPC), "GetNextMultiSpeaker");
    internal static readonly Func<NeuralNPC, bool, Task> Expression =
        Bind<Func<NeuralNPC, bool, Task>>(typeof(NeuralNPC), "QueryExpression");
    internal static readonly Func<NeuralNPC, List<NPCFunction>, List<Line>, Task> Actions =
        Bind<Func<NeuralNPC, List<NPCFunction>, List<Line>, Task>>(typeof(NeuralNPC), "QueryNPCFunctions");

    private static T Bind<T>(Type type, string name) where T : Delegate
    {
        var method = AccessTools.DeclaredMethod(type, name)
            ?? throw new MissingMethodException(type.FullName, name);
        return (T)method.CreateDelegate(typeof(T));
    }

    // Force initialization during startup, before registering any callbacks.
    static NativeDialogue() { }
    internal static void Validate() { }
}
