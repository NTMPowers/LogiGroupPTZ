# LogiGroup PTZ Control

Compact, portable Windows 11 app to control the Logitech GROUP (and compatible Logitech UVC cameras).

## Screenshots

<a href="screenshots/presets.png"><img src="screenshots/presets.png" height="230" alt="Presets"></a>
<a href="screenshots/controls.png"><img src="screenshots/controls.png" height="230" alt="Controls"></a>
<a href="screenshots/image.png"><img src="screenshots/image.png" height="230" alt="Image settings"></a>
<a href="screenshots/settings.png"><img src="screenshots/settings.png" height="230" alt="Settings"></a>
<a href="screenshots/edit-preset.png"><img src="screenshots/edit-preset.png" height="230" alt="Edit preset"></a>

## Features
- Preset tiles: click to load, drag to reorder, star for default, pen to edit
- Hardware slots 1-8 for the first 8 presets, software presets beyond that
- Pan/tilt D-pad, 1.0x-10.0x zoom, autofocus and manual focus
- Default image profile
- Portable config.json next to the .exe, tray menu, global preset hotkeys, and CLI

## Download

Release v0.1 provides two Windows x64 builds:

- `LogiGroupPTZ-v0.1-win-x64-standalone.exe` — self-contained; no .NET install required.
- `LogiGroupPTZ-v0.1-win-x64-net10.exe` — small build; requires the .NET 10 Desktop Runtime installed.

## Build

Requirements: Windows 11 x64 and the .NET 10 SDK.

Run `.\build.ps1` to generate `app.ico` and build both release files in `.\release\`.

## CLI Options
- `--list` : List cameras and presets
- `--camera <index|name>` : Select camera
- `--preset "<name>"` / `--preset-index <n>` / `--slot <1..8>` / `--default` / `--home`
- `--zoom <1.0..10.0|raw>` / `--autofocus <on|off>` / `--focus <0..255>`
- `--pan-step <delta>` / `--tilt-step <delta>`
- `--minimized` / `--headless`

## Credits

- [PTZControl](https://github.com/xMRi/PTZControl) by xMRi — earlier open-source Logitech PTZ camera control for Windows.
