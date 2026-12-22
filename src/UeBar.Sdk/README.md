# UeBar.Sdk

Contracts for writing plugins for [ue Bar](https://github.com/ueD0minik/ue-bar), the slide-out
dashboard at the top edge of the Windows screen.

A plugin is a class library that references **only this package**, implements `IModule` and ships
with a `plugin.json`. It describes its tiles as data (`TileModel` with building blocks such as
`TapAction`, `SliderElement`, `ValueDisplayElement`); ue Bar renders them. No WPF needed – also not
for pins on the screen, picking a screen area or global hotkeys (interface 1.5), keys for the buttons of the picker bar (1.6),
a choice popup with search, pasting into the previous window, watching the clipboard and taking over a hotkey like Win+V (1.7),
content actions ("Summarize", "Ask …") for texts, screenshots and clipboard entries with the answer window of ue Bar (1.8),
a chat with several images per message, quick actions, a chat inside a tile (`ChatElement`) and tab templates (1.9),
bus actions described as tools for AI assistants – read or control, parameters, undo (1.10),
image parameters, "asks by default", screenshots without picking and a note on the Tools page (1.11),
expert roles with their own material and tools for AI assistants (1.12).

```xml
<PackageReference Include="UeBar.Sdk" Version="1.12.0" />
```

```
dotnet build -c Release -t:PackPlugin   →   bin/Release/plugin/<id>-<version>.zip
```

Add the ZIP in ue Bar under *Settings → Plugins → Add plugin …*.

- Guide: [docs/WRITING-A-PLUGIN.md](https://github.com/ueD0minik/ue-bar/blob/main/docs/WRITING-A-PLUGIN.md)
- Sample: [samples/HelloPlugin](https://github.com/ueD0minik/ue-bar/tree/main/samples/HelloPlugin)

The package version is the version of the plugin interface (`CoreApiVersion`): `1.x` plugins load in
every ue Bar that offers interface `1.y` with `y ≥ x`.

License: GPL-3.0-or-later. Plugins link against ue Bar and must be licensed compatibly with the GPL.
