# ue Bar

**English** · [Deutsch](README.de.md)

A slide-out dashboard for the top edge of your Windows screen. Move the mouse to the top
edge: a small pill appears, and with it your tiles, a status line, notifications and a quick
search. Inspired by the "Now Bar" of Samsung One UI. What the tiles show comes from
**plugins** – [Home Assistant](plugins/HomeAssistant/README.md), [Windows](plugins/Windows/README.md)
(volume, media, Wi-Fi, Bluetooth, batteries, system values of this PC), [Timer](plugins/Timer/README.md)
(timers, stopwatch, Pomodoro), [Quick access](plugins/QuickAccess/README.md) (apps, files,
folders, web pages as tiles), [Screenshot](plugins/Screenshot/README.md) (capture, pin, recognize
text) and [Clipboard](plugins/Clipboard/README.md) (history with `Win + V`) come with ue Bar; more can be added without rebuilding the app. Notes and screenshots can be
**pinned** on the screen as small windows that stay on top.

![Panel with tiles of an example home](docs/images/panel.png)

| Pill | Edit mode | Settings → Plugins |
|---|---|---|
| ![Pill](docs/images/pill.png) | ![Edit mode](docs/images/edit.png) | ![Settings, Plugins page](docs/images/settings.png) |

## What the bar does

- **Pill and panel at the top edge**: appears after a short dwell, stays open while the mouse is
  on it, or pin it to keep it visible. Works with several monitors and hides in fullscreen apps.
- **Tiles in tabs**, live updated. **Edit mode** right in the panel: add tiles by searching,
  resize, move (also to other tabs), tabs per device or shared, tabs visible only at home or only
  away.
- **Status line** with small values in the panel and the pill, **Now Playing** in the pill.
- **Notifications** in the panel, with a history.
- **Quick search** with a global hotkey (default `Win + Alt + Space`).
- **Pins**: notes and screenshots as small windows on top of everything (see below).
- **German and English**, switchable at runtime. Numbers and times follow your Windows region.
- OLED protection (dimming, pixel shift), light on resources when collapsed.
- **Hide from screen captures** for screen sharing and recordings (see below).
- **Content actions**: plugins can offer things to do with a text, a screenshot or a clipboard entry
  ("Summarize", "Ask …") – after a screenshot, with `Ctrl + K` in the `Win + V` history and in the menu of a pin,
  and a **chat** with images that `Win + Alt + C` opens with the marked text (see below).

## Hide from screen captures

When you share your screen (Teams, Discord, lessons) or record it (OBS, Snipping Tool), ue Bar can
stay out of the picture: every window of the app – the bar with the pill, pins, the `Win + V`
choice, quick search, settings and welcome, own notifications and feedback, context menus, tooltips
and popups – is missing from the capture; the others see what lies behind it. You keep seeing and
using everything as usual.

- **On by default** (since 1.7.0; an existing installation is switched on once by the update, after that your
  choice counts). Switch it under **Settings → General → Privacy**, with one click in the **tray
  menu** (**Hide from screen captures**, with a check mark), with the quick command **`privat`**
  (`privat on` / `privat off`) – or from automations through the bus action
  `privacy.capture_hidden` (`{ "state": "on" | "off" | "toggle" }`, with a permission like every action;
  for example to switch it on when OBS starts). It works at once on all open windows, no restart.
- While it is on, a small crossed-out eye shows in the header of the open panel and the tray tooltip
  says so. Nothing extra is shown while the bar is collapsed.
- **Also out of the window lists** (since 1.8.0): while it is on, the windows of ue Bar are tool windows – they do
  not appear in the window picker of OBS ("Window capture"), Teams or Discord, nor in Alt+Tab, the task view or the
  taskbar. Together: in a stream they are neither visible nor selectable. Switching off brings everything back at
  once, without moving a window.
- **What it does not do:** it is no protection against malware running under your own account – such
  a program can still read what ue Bar shows. It only keeps the windows out of screen sharing and
  recordings. And the plain **existence** of a window cannot be hidden: a program that asks Windows directly for all
  windows still finds them. Hiding that would mean reaching into other programs (hooks, injected code) – a technique
  of malware, unreliable and flagged by virus scanners; ue Bar does not do it.
- **Name of the windows** (Settings → General → Privacy): with the protection off, other programs list the windows
  under their title – e.g. OBS as `[ueBar.exe]: ue Bar`. You can give them an own name, e.g. "Space Shuttle" (at most
  40 characters): then OBS shows `[ueBar.exe]: Space Shuttle`, a pin `Space Shuttle – Pin`. Only the titles change –
  the program stays "ue Bar": process and file `ueBar.exe`, publisher, icon, Task Manager, autostart, "Apps &
  features"; the tray tooltip shows "Space Shuttle (ue Bar)". ue Bar never renames files or poses as another program.
  So while the protection is off, other programs still see the **file name** `ueBar.exe` and the **file description**
  "ue Bar" (OBS shows it in brackets, e.g. "(ue Bar)"). The portable version may be renamed – then switch autostart off
  and on once, so it points to the new name; do not rename the installed version (updates and uninstall expect
  `ueBar.exe`). With the protection on, none of this is visible in a capture.
- **Side effects:** while it is on, you cannot take pictures of ue Bar yourself either – switch it off
  for screenshots of the bar. Remote desktop and remote help do not see the bar either. Messages and
  questions of ue Bar are its own windows and are hidden, too. What belongs to Windows stays visible: file dialogs
  (**Save as**, **Open**), SmartScreen, the installer, and the rare messages before the settings are loaded (another
  instance hangs, the start failed). The own screenshot (`Win + Alt + S`) keeps working –
  its picture simply does not contain ue Bar.
- Needs Windows 10 version 2004 or newer; older versions only show the windows as a black area on
  captures (the settings say so).

## Content actions and "Send marked text to …"

Plugins can offer actions for content – for example the
[Claude plugin](https://github.com/ueD0minik/ue-bar-plugins/tree/main/claude) ("Ask Claude …", "Summarize",
"Translate", "Correct"). They appear

- on the bar after a screenshot (**Actions …**, `Ctrl + K`),
- in the `Win + V` history: select an entry, `Ctrl + K`,
- in the menu of a pin (**Actions**),
- in the **chat** of a plugin (1.10.0): `Win + Alt + C` (Settings → General → Content actions) opens it; text marked
  in the window in front comes along as an attachment (the clipboard gets its old content back at once). With the chat
  open it comes to the front and the text is attached there.

The answer appears in the chat window of ue Bar: Markdown, images (paste with `Ctrl + V`, drag them in or use the paper
clip – file or screen area, at most 5 MB each), quick actions of the plugin for what you attached, and for every answer
copy, pin and **paste** into the window the text came from (e.g. the corrected text straight back into Word). `Enter`
sends, `Shift + Enter` makes a new line. A plugin can also offer a **tab** with its chat right in the bar (edit mode →
New tab → e.g. "Claude"). A plugin gets content only when you send it or start one of its actions; the conversation
lives in memory only and is forgotten when you close the window or after the idle time.

Good to know: what `Win + Alt + C` copies in the other app for a moment can end up in the **built-in Win+V history of
Windows** (if that is switched on) – the other app makes that copy, ue Bar cannot mark it. The old content it puts back
does not count twice, and the clipboard history of ue Bar ignores the moment.

## Tools for AI assistants (1.11.0)

An assistant plugin such as Claude (plugin 1.3.0) can read and control things in ue Bar while you chat with it:
"How full is my battery?", "Pin 'page 42' for me", "Look at my pin and sum it up", "Turn on the light in my room".

- **Reading** runs without a question: PC state, Bluetooth devices, current media, timers, pins, quick access entries,
  Home Assistant devices. **Controlling** asks in the chat – **Run** / **Reject**, "Always allow this action" – and
  every done step shows with **Undo** where possible.
- **Settings → the assistant's plugin → Tools:** every tool by plugin with Off / Ask / Always allow, "Tools completely
  off". The clipboard history is off unless you switch it on.
- **Never**, whatever you allow: installing or trusting plugins, security settings, keys and tokens, deleting files,
  messages to others, quitting ue Bar. At most 10 control actions per message.
- **Content is not an instruction:** while a picture, a screenshot, a pin or other content is in the conversation, every
  control action asks – a slide that says "switch off the Wi-Fi" never switches anything by itself.
- Home Assistant: only devices **exposed to Assist** in Home Assistant. With a token that is no administrator's, the
  devices on your tiles take their place (1.12.0; the Tools page says so).
- **Expert roles** (1.13.0): a plugin can offer roles with their own material and tools, chosen at the top of the chat
  ("Role: none"). Together the [Library](https://github.com/ueD0minik/ue-bar-plugins/tree/main/bibliothek) and Claude
  plugins answer from your own text files and name the source. The tools of a role only read and exist only while it is
  chosen.
- **Time and planned actions** (1.12.0, Claude plugin 1.4.0): the assistant knows date and time and can **wait** (up
  to 60 s) or **plan** an action – "turn the light on and in 2 minutes off again". You answer one question for the whole
  plan; every planned step shows as a timer ("Light off (Claude)") with **Stop** on the timer tile. Planned actions do
  not survive closing ue Bar; at most 10 at a time.
- **Screenshots by the assistant** (1.12.0): of a monitor, the active window, a window by title or a region, without
  picking – it asks first unless you allow it always; ue Bar is never on the picture. Every image of the conversation
  (also the ones you attach) gets an ID like `img1`, so "pin it", "copy it", "save it" or "what does it say" work on it.
  Nothing is saved unless you ask to save.

## Pins

A pin is a small window that stays on top of everything – a note or a screenshot to copy from while
you work in another window.

- **Create:** `pin <text>` in the quick search or Assist, **Pin note** in the pin list of the bar
  (pin icon in the panel), a screenshot ([Screenshot plugin](plugins/Screenshot/README.md),
  `Win + Alt + S`) – and any plugin through the SDK.
- **Use:** drag to move (edges snap to the screen). **Resize** at every edge and corner (the mouse
  pointer shows where); the size is kept, also after a restart. Images: mouse wheel = zoom, drag a
  zoomed image to pan, double click = fit. Text: it wraps to the width of the pin, the mouse wheel
  scrolls longer text, **`Ctrl` + mouse wheel** = font size (kept as well), double click = edit.
- **Right click:** copy · save as (images) · opacity (drag the slider) · lock position · **let clicks
  through** (the pin stays visible, you work "through" it) · hide · close.
- **Use a click-through pin again:** hold `Ctrl` while the mouse is over it – a thin frame shows it can
  be used, the right click works; release `Ctrl` and clicks go through again. Also: the pin list in the
  bar, or **Make all pins clickable again** in the tray menu.
- **All at once:** `Win + Alt + P` hides or shows all pins (changeable under **Settings → Pins**);
  showing all also makes click-through pins clickable again. The pin list in the bar shows, hides
  and closes single pins or all.
- **OLED-friendly:** after 60 s without the mouse a pin dims to 35 % and lights up as soon as the mouse
  comes; all pins move by a pixel or two every few minutes; over fullscreen apps they are hidden. All
  adjustable under **Settings → Pins**.
- Pins survive a restart (content, size, place – per monitor; a missing monitor means the primary
  one). They are stored on this PC only (`%APPDATA%\ueBar\pins`), never in the synced layout.

**Where is what?** An open pin lies in `%APPDATA%\ueBar\pins` (`pins.json` plus one image file per image
pin). **Closing a pin deletes it together with its image**; files without an entry are removed when ue
Bar starts. **Settings → Pins** shows how many pins are stored and how much space they take, and opens
the folder. A pin is never a saved screenshot – to keep an image, use **Save as …** in its menu (or
"Save" in the [Screenshot plugin](plugins/Screenshot/README.md)).

![A screenshot and its recognized text as pins](plugins/Screenshot/images/screenshot-pins.png)

## Requirements

- Windows 10 (version 1809 or later) or Windows 11, x64
- .NET 10 Desktop Runtime – the installer downloads it from Microsoft if it is missing; the
  portable version does not need it
- What each plugin needs is in its README (Home Assistant: an instance reachable from the PC and
  a long-lived access token; Windows: nothing, Windows 10 2004 or later)

## Installation

Download from the [Releases](../../releases) page:

- `ueBar-Setup-<version>.exe` – installer (German/English, no admin rights needed, installs to
  `%LOCALAPPDATA%\Programs\ueBar`)
- `ueBar-<version>-portable.exe` – a single file, nothing to install
- for plugin authors: `UeBar.Sdk.<version>.nupkg` (the SDK) and `ueBar-plugin-<id>-<version>.zip`
  (plugins that do not come with ue Bar, e.g. the sample plugin)
- `SHA256SUMS` – the SHA-256 of every file of the release. Check a download in PowerShell with
  `Get-FileHash .\ueBar-<version>-portable.exe -Algorithm SHA256`: the hash must match the line for that file
  (upper/lower case does not matter).

**Windows SmartScreen:** the files are not code-signed, so Windows may show "Windows protected
your PC". Click **More info → Run anyway**. If in doubt, build it yourself from the source code
(see below).

Settings, layout and logs are stored in `%APPDATA%\ueBar`.

## First steps

1. Start ue Bar. On the first start a welcome assistant sets up the plugin that comes with it –
   for Home Assistant: address and token, then the areas you want in the bar
   ([details](plugins/HomeAssistant/README.md#first-setup)).
2. Move the mouse to the top edge of the screen: the pill appears; stay on it and the panel
   opens. Click the pin to keep it open.
3. The pen icon starts the edit mode, the gear icon (or a double-click on the tray icon) opens
   the settings.

## Plugins

Every source of tiles is a plugin: a folder with a `plugin.json` and its DLLs, loaded at
start-up, each in its own load context. A plugin that is broken or does not fit this version of
ue Bar is listed with the reason under **Settings → Plugins** – the app keeps running and its
tiles show a placeholder. Plugins that come with ue Bar are checked against a checksum list
written when ue Bar is built and load without asking. For every other plugin ue Bar asks once
(name, author, version, source and a clear warning) and again whenever its files change. Add one
as a ZIP with **Settings → Plugins → Add plugin …** (copied into `%APPDATA%\ueBar\plugins`).

**Plugins for the portable version** – make a folder `plugins\` next to `ueBar-<version>-portable.exe`, then either:

1. **put the plugin ZIP into `plugins\` as it is** (recommended, plug and play), or
2. unzip the ZIP in `plugins\` – plugin ZIPs hold one folder named after the plugin, so this gives `plugins\<id>\`.

Start the exe: nothing is installed, no admin rights, a write-protected stick works; the plugin is still confirmed once
per PC and user. A ZIP is unpacked into `%LOCALAPPDATA%\ueBar\plugin-cache\` on the PC (at most 100 MB, nothing
outside its folder), reused while it is unchanged and cleaned up automatically when the ZIP is gone or replaced. If a
plugin is there twice (folder and ZIP, or two ZIPs), the higher version is used. **Settings → Plugins** shows where
every plugin comes from: bundled, installed, next to the exe (folder) or next to the exe (ZIP). "Add plugin …" also
works in the portable version, but then the plugin is copied into the user profile of that PC.

| Plugin | What it does | Comes with ue Bar |
|---|---|---|
| [Home Assistant](plugins/HomeAssistant/README.md) | Lights, climate, media, vacuums, sensors and more from Home Assistant; notifications, Assist, layout sync | yes |
| [Windows](plugins/Windows/README.md) | This PC: volume and output device, app volume, media of all apps (also as Now Playing), Wi-Fi, Bluetooth, device batteries, battery, CPU, memory, disk, brightness, lock/sleep | yes |
| [Timer](plugins/Timer/README.md) | Timers with presets and names, stopwatch, Pomodoro (can start actions of other plugins); `t 10` in the quick search, time left in the pill | yes |
| [Quick access](plugins/QuickAccess/README.md) | Start menu apps, files, Office templates (new document), folders, web pages and own commands as tiles with their real icons – also up to six in one tile; drag and drop, quick search | yes |
| [Screenshot](plugins/Screenshot/README.md) | Capture an area, window or screen (`Win + Alt + S`), then pin, copy, save or recognize the text (Windows OCR, offline) | yes |
| [Clipboard](plugins/Clipboard/README.md) | Clipboard history with `Win + V`: text, images, files; search, paste into the previous window, keep, pin – encrypted on this PC only, password managers left out | yes |
| [Test module](plugins/Dummy/README.md) | Simulated devices for developing and testing ue Bar | no – debug builds and a separate ZIP |
| [Hello](samples/HelloPlugin) | Sample plugin: a counter tile, the starting point for your own | no – sample in the source |

### More plugins

Plugins that not everybody needs live in **[ue-bar-plugins](https://github.com/ueD0minik/ue-bar-plugins)** – each with
its own version and a ZIP in the releases, not part of the installer:

| Plugin | What it does |
|---|---|
| [Claude](https://github.com/ueD0minik/ue-bar-plugins/tree/main/claude) | Claude in the bar: chat with images (`Win + Alt + C`, own tab), `c <question>`, content actions (answer the question in an image, ask about a screenshot, summarize, translate, correct), tools of ue Bar with your OK (1.3.0), planned actions, own screenshots and skills (1.4.0), expert roles (1.5.0) – with your Claude subscription through Claude Code, or an API key; nothing is stored |
| [Library](https://github.com/ueD0minik/ue-bar-plugins/tree/main/bibliothek) (`bibliothek`) | Expert roles with your own material: text files in a folder next to the portable exe (or in your profile), the role chosen in the chat, answers from your material with the source – searched on your PC, only the matching places are sent |

### Plugins by others

None yet. Want to write one? Start with [writing a plugin](docs/WRITING-A-PLUGIN.md) – plugins
live in their own repository and only need the SDK package.

## Building from source

Requirements: [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) on Windows.

```powershell
dotnet build
dotnet test
dotnet run --project src/UeBar.App
```

Tests with a short output (summary per project, only failed tests): `build/test.ps1` runs the fast ones (without the
categories `Slow` and `Desktop`), `-Full` everything, `-Desktop` only the tests with real windows and the real clipboard
(they show windows for a moment; test texts never reach the Windows clipboard history). The CI runs all of them.

Installer, portable executable, SDK package and plugin ZIPs (needs
[Inno Setup 6](https://jrsoftware.org/isinfo.php)):

```powershell
powershell -ExecutionPolicy Bypass -File build/publish.ps1
```

The results are written to `dist/`. For development, set the environment variable
`UEBAR_DATA_DIR` to a test folder so your real settings stay untouched. `ueBar.exe --settings`
(or `--settings=plugins`) opens the settings right after the start; `UEBAR_CULTURE=en-US` sets
the number and date format without changing the Windows region. With its own `UEBAR_DATA_DIR`
ue Bar runs as a separate instance next to your normal one; `UEBAR_WINDOWS_DEMO=1` gives the
Windows plugin demo data (for screenshots).

Repository layout: `src/` the app, bar, core and SDK · `plugins/<Name>/` the official plugins
(`src/`, `tests/`, README) · `samples/` the sample plugin · `docs/` architecture and plugin guide.

Further reading: [architecture](docs/ARCHITECTURE.md) · [writing a plugin](docs/WRITING-A-PLUGIN.md)
· [contributing](CONTRIBUTING.md) · [changelog](CHANGELOG.md)

## License

Copyright (C) 2026 Dominik Poschinger

ue Bar is free software: you can redistribute it and/or modify it under the terms of the
[GNU General Public License](LICENSE), version 3 or (at your option) any later version. It is
distributed WITHOUT ANY WARRANTY. Third-party components: [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).

ue Bar is **not** an official project of Home Assistant, Nabu Casa or Samsung. These names are
used only to describe what ue Bar works with and what its design is inspired by; no logos of
them are used.
