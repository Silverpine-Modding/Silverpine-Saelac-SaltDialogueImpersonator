# Salt Dialogue Impersonator

Speak as an NPC for one turn in a Silverpine conversation. Version 1.4.1
requires BepInEx and Modding Tools 1.9.1 or later. Install
`SaltDialogueImpersonator.dll` in `BepInEx/plugins`. SaltExtraDebug and
Conversation Observer are optional.

## Use

1. Start a dialogue and open its upper-button menu.
2. Select `Impersonate`.
3. Choose one of the NPCs currently participating in the conversation.
4. Type the NPC's line and send it. You can omit the name. Blank lines and
   a name without any speech leave the selection active.
5. The selection ends after one line. Open `Impersonate` again to choose
   another speaker or select `Speak as Player` to cancel before sending.

While a group is waiting on `Continue`, selecting an NPC opens the text
field. Cancelling restores the queued continuation. Choose `Interrupt` to
take the next turn yourself.

## How turns work

The plugin records the line under the NPC's name in each distinct conversation
history. Silverpine checks the expression, displays the line and runs the
dialogue mechanics and NPC action checks. The previous line stays visible to
the two-line action checks. A short system attribution then precedes the new
line in history. A group can return to the player or continue automatically
with a different NPC. Trade, follow choices and other prompts take priority.

NPC input skips the player's English-language check, gold parser and player
input counters. Normal NPC actions are still available. With translation
enabled, Silverpine translates the line under the NPC's name and displays the
original wording. If translation fails, you can edit and resend the draft.
Once the line is displayed, a failed action or reply keeps it in history.

The selected NPC temporarily occupies the player-side portrait slot while
impersonation is active. For custom or overridden NPCs, its scale and
player-side portrait offsets come directly from the loaded SILC character
definition. Vanilla NPC offsets are converted from Silverpine's NPC-side
coordinates as a fallback. After choosing `Speak as Player`, that portrait
remains until the player submits their next line, then Silverpine's normal
player portrait is restored.

If the impersonated NPC is also the current right-side speaker, the left side
keeps the real player portrait so the same NPC is never shown on both sides.
The impersonated portrait returns to the left when a different NPC speaks.

The selection clears when the dialogue closes. Modding Tools replaces the
game's debug-only Impersonate action. Custom input forms such as guard law
entry keep their own input handling.

The selected NPC is exposed through Modding Tools' optional
`DialogueInputActors` hook. Conversation Observer can therefore accept a typed
NPC turn while the player is away without treating that turn as the player's
return.

## Development checks

Build with `dotnet build SaltDialogueImpersonator.csproj -c Release` from
the project folder in the Silverpine plugin development workspace. The
project references the adjacent ModdingTools project and local game assemblies.

Run `python Tests/run_smoke.py` to exercise a fresh character in a temporary
game copy with a separate profile and offline model responses. The test plugin
and isolation patcher stay in that copy. Use `--with-observer` to repeat with
Conversation Observer and Instant Dialogue. Adding `--dialogue-mods` also loads
the installed Acacia Unlocked, Companion Party, Dialogue Box Controls,
Dialogue Consequences, Dialogue Reply Retry and Multi-NPC Conversation Resume.
The reported timing compares only the plugin's idle menu redraw callback.

## Credits

Created by **Saelac and ChatGPT**.
