# TavernCheats Quest — install & use

Unofficial, fan-made mod for **A Township Tale on Meta Quest** (Att_Quest, IL2CPP). Not affiliated with Alta.

## What this is

- Your existing **TavernCheats / TaleVr VR menu** (from TheeFizzjay's repo), compiled for Quest **completely unchanged** — same look, same widgets, same pointer.
- A **"Tavern Cheats" bubble on the game's radial quick-access wheel** (via TabletUILib-Quest) with:
  - **Open Menu** — opens/closes the TaleVr world-space menu in front of you.
  - **Fly** — toggles the **game's own built-in debug flight** (`SmoothLocomotion.ToggleDebug()`), the exact same switch the game's dev Quick Access action runs. The wheel bubble highlights while fly is on, and the menu's Fly switch stays in sync both ways.
- The menu itself has one tab for now: **Cheats → Fly**. Everything else comes later, as planned.

## Files

| File | What it is |
|---|---|
| `TabletUILib.dll` | Smoothie's TabletUILib, built for Quest (radial wheel injection). Required. |
| `TavernCheatsQuest.dll` | The mod itself (contains the TaleVr menu). |

## Install (with LemonLoader/MelonLoader already on your headset)

1. Connect the Quest to your PC (USB, file transfer / SideQuest / adb).
2. Copy **both** DLLs into the headset's Mods folder:

   ```
   /sdcard/Android/data/com.Alta.ATownshipTale/files/MelonLoader/com.Alta.ATownshipTale/Mods/
   ```

   (Same folder as your other Quest mods. If a TabletUILib.dll from another mod is already there, keep the newer one.)
3. Launch the game, join a world.

## Use

1. Hold the button that opens your **quick-access radial wheel** (the same one with mic/settings bubbles).
2. Find the **Tavern Cheats** bubble (text icon "TC").
3. Tilt to **Open Menu** and release — the TaleVr menu appears in front of you.
4. Toggle **Fly** — either from the wheel or inside the menu (Cheats tab).
   - Fly uses the game's built-in debug movement: move with your normal locomotion input; up/down flying follows the game's own debug-flight controls.
   - Toggle it off the same way. The toast confirms on/off.

## If something doesn't work

- Check the LemonLoader log for `TavernCheats loaded - look for the Tavern Cheats bubble on your radial wheel`.
- The wheel bubble only appears **in a joined world** (the library hides it in menus — that's TabletUILib's own rule).
- If **Fly** says "needs you to be in a world", you're in a menu/customization scene — join the world first.

