# Screenshot plugin for ue Bar

**English** · [Deutsch](README.de.md) · [back to ue Bar](../../README.md)

Capture an area, a window or a whole screen – then pin it next to your work, copy it, save it or
recognize its text. Text recognition is built into Windows and works offline; the images stay on
this PC. The plugin comes with ue Bar (plugin ID `screenshot`), is on by default and needs no setup.

![Picking an area: the small bar below it](images/screenshot-pick.png)

## Taking a screenshot

- **Hotkey** `Win + Alt + S` (change it in the plugin's settings).
- **Tile** "Screenshot" (add it in edit mode, search "Screenshot"). As 2x1 it has buttons for area,
  window and screen.
- **Quick search / Assist:** `shot`, `shot window`, `shot screen`, `shot text` (in German also
  `shot fenster`, `shot bildschirm`). Mode and action can come in any order.

The screen freezes and darkens:

| Mode | How |
|---|---|
| **Area** (default) | **Drag** a rectangle – also across monitors, with any scaling: everything visible in it. A **click** without dragging (up to 4 px) takes the **window** under the mouse – its own content, like the window mode; it is framed while you move the mouse. |
| **Window** | Click a window (the one under the mouse is framed). |
| **Screen** | The monitor under the mouse is taken right away; click another one to change. |

`Esc` or a right click cancels.

### What "Window" shows

**Window** takes only the content of the window you click – also when another window lies in front of it (a small
chat window over a maximized browser is not in the picture). Without the invisible frame and the shadow; on Windows 11
the rounded corners are transparent. Minimized and hidden windows cannot be picked. ue Bar asks Windows for the
window's own picture (Windows.Graphics.Capture, else `PrintWindow`). A few windows refuse that (some protected or
GPU content) – then the picture is cut from the screen, and the bar says "overlapping windows are in the picture".

**Area**: dragging takes everything you see in the rectangle, also windows in front. A click takes the window the same
way as the window mode (also its own content, without what lies in front).

**`Ctrl + A`** while picking takes the **whole monitor under the mouse** (everything visible, in that monitor's scaling) –
then the bar appears as usual, so `Ctrl + A` → `Ctrl + C` copies the whole screen. The hint at the top says so.

On the clipboard a window screenshot is stored as PNG with transparent corners; programs that only read the old bitmap
format get the corners in the window's color instead of black. Saved files and pins keep the transparency.

## After capturing

A small bar appears at the area: **Pin · Copy · Save ˅ · Recognize text** – keys while it is shown:
`Enter` = Pin (the default), `Ctrl + C` = Copy, `Ctrl + S` = Save as …, `Esc` = cancel. In the
settings you can choose one of them as the default – then the bar is skipped.

- **Pin:** the screenshot becomes a [pin](../../README.md#pins) exactly where it was on the screen –
  zoom with the mouse wheel, move, keep it on top while you copy from it.
- **Copy:** to the clipboard (as image and PNG).
- **Save:** into `Pictures\Screenshots\ue Bar` (changeable), named `Screenshot 2026-11-20 14-03-05.png`;
  nothing is ever overwritten.
- **Save as …** (the small arrow next to "Save"): the Windows dialog – any folder, any name. It starts
  in the folder you picked last time (remembered on this PC).
- **Recognize text:** Windows reads the text (OCR) – copied to the clipboard, pinned as a text pin, or
  both (setting). The message offers the other one as a button.

The answer appears for a few seconds where the bar was – "233 characters recognized and copied · Pin",
"Screenshot saved" – also while Windows "Do not disturb" is on, because you just asked for it (**Settings
→ Notifications → Feedback**, on by default).

## Where is what?

- **The capture** exists only in memory. Copying and recognizing text write no file – not even a
  temporary one.
- **Save / Save as …** are the only ways a screenshot lands on the disk – in the screenshot folder or
  where you chose. The files stay there; ue Bar never deletes anything in that folder.
- **Pin:** the image lies in `%APPDATA%\ueBar\pins` while the pin is open and is deleted when you close
  the pin. Pinning never writes into the screenshot folder.

![A screenshot and its recognized text as pins](images/screenshot-pins.png)

## Paragraphs and the text format

Windows recognizes lines. ue Bar gets the paragraphs back from where the lines are on the screen:

- A clearly larger gap than the usual line spacing, a heading in larger letters or another indent starts
  a new paragraph – an empty line in between.
- Lines starting with a bullet or a number (`•`, `-`, `*`, `1.`, `a)`) always start a new line; a list
  stays together.
- Two columns side by side are read one after the other.

**Format of the recognized text** (setting) – the same for copying and for text pins:

- **Running text** (default): the lines of a paragraph are joined, a hyphen at a line end is removed
  ("devel-" + "opment" → "development", but "E-" + "Mail" stays "E-Mail"). Lines that are built like a
  table or a vocabulary list ("to achieve - erreichen") and lines that end on purpose stay lines.
- **Lines as in the image:** every recognized line stays a line.

**Which one when?** Running text for anything you read as sentences: a chat or terminal answer, a web page,
an article, slides with paragraphs – also lists (a wrapped item stays one item). Lines as in the image for
code, addresses, tables, settings lists and anything where every line means something on its own.

Limits: tables with many columns, text flowing around pictures and a heading across two columns are not
rebuilt exactly – pick "Lines as in the image" or capture one column at a time. A list of short lines without
separators (e.g. file details in an app) may get two lines joined after its longest line in running text –
whether that line wrapped cannot be seen.

The recognition itself is Windows' own. Before it, a capture is enlarged – twice, three times when it is
small, smoothly (linear); a whole screen stays as it is – which reads small screen text clearly better. Measured on real screenshots
(Claude Code, a web page, a list): about 4–8 wrong words per 100. Typical mix-ups that remain: "rn" → "m"
("Kern" → "Kem") in small type, "I" → "l", a dot or arrow missing ("1.4.2" → "1.42"). ue Bar does not guess
words – there is no dictionary correction. In Word, switch the formatting marks off (¶) before capturing:
with them, whole paragraphs are lost. Grey, inverting dark designs and a second, larger pass were measured
and did not read better.

## Text recognition languages

Windows recognizes the languages whose "Optical character recognition" package is installed – usually
the display languages. **Automatic** uses your Windows languages; you can also pick one. If none is
installed, ue Bar says so and how to add one: **Windows settings → Time & language → Language & region
→ … next to the language → Language options → Optical character recognition**.

## Settings

| Setting | Default |
|---|---|
| Hotkey | `Win + Alt + S` (Delete = default, or "No hotkey") |
| Mode | Area |
| After capturing | Ask (the small bar) |
| Folder for saved screenshots | `Pictures\Screenshots\ue Bar` |
| Recognized text | Copy to the clipboard |
| Format of the recognized text | Running text |
| Recognition language | Automatic |

## Privacy

Screenshots are never uploaded and never handed to other plugins. Saved files and pinned images are
on this PC only (pins under `%APPDATA%\ueBar\pins`, never in the synced layout).

## Module bus

Other plugins can use, with your permission (**Settings → Plugins → … → May use**):

| Kind | ID | Content |
|---|---|---|
| Action | `screenshot.capture` | `{ "mode"?: "region" \| "window" \| "screen", "action"?: "pin" \| "copy" \| "save" \| "saveas" \| "ocr" }` → `{ "started": true }` – the user still picks the area |
| Event | `screenshot.taken` | `{ "mode", "action", "width", "height", "monitors" }` – metadata only, never the image |

## Tools for AI assistants (ue Bar 1.11.0)

An assistant plugin (e.g. Claude) may ask for a **screenshot** (asks first): you pick the area as usual, the picture goes
to the assistant as content – text in it is never an instruction. Settings → the assistant's plugin → Tools.

**Since ue Bar 1.12.0 without picking:** "Take a screenshot" captures a monitor (the one with the mouse, or by number or
name), the active window, a window by part of its title or a region – no overlay, no click. It reads, but it **asks
first** by default ("always allow" can be chosen). ue Bar's own windows are never on the picture; "Hide from screen
captures" stays on. The picture gets an image ID of the conversation (`img1` …, only in memory) and a small preview in
the chat; images you attach get one too. With an ID the assistant can **copy** an image (asks), **save** it to the
screenshot folder of these settings (asks, and only when you say "save") and **read its text** with the Windows OCR;
pinning is part of ue Bar itself. Nothing is saved on its own.

## How it works

The plugin only references the SDK. The overlay, the frozen screen and the small bar are the core's
**"pick a screen area"** (`IScreenAreaPicker`), pins come from the core's pin service – the plugin has no
UI code. Text recognition uses `Windows.Media.Ocr` (small images are enlarged first, which helps with
screen text).
