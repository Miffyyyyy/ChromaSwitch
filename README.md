<p align="center">
  <img src="src/ChromaSwitch/Assets/logo.png" width="96" alt="ChromaSwitch logo" />
</p>

<h1 align="center">ChromaSwitch</h1>
<p align="center"><b>Every game, its own colors.</b><br/>Per-game brightness, contrast, gamma, digital vibrance and hue for NVIDIA, AMD and Intel GPUs.</p>

<p align="center">
  <a href="https://github.com/Miffyyyyy/ChromaSwitch/releases/latest"><img src="https://img.shields.io/github/v/release/Miffyyyyy/ChromaSwitch?label=download&color=7c5cff" alt="Download" /></a>
  <a href="https://github.com/Miffyyyyy/ChromaSwitch/stargazers"><img src="https://img.shields.io/github/stars/Miffyyyyy/ChromaSwitch?color=22d3ee" alt="Stars" /></a>
  <img src="https://img.shields.io/badge/Windows-10%20%7C%2011-0a0c11" alt="Windows 10 | 11" />
  <a href="LICENSE"><img src="https://img.shields.io/badge/license-MIT-34d399" alt="MIT" /></a>
</p>

---

Set your colors once per game and forget about it. When the game is in focus, ChromaSwitch fades in its profile; alt-tab away and your desktop colors come back. No more digging through the NVIDIA Control Panel every time you switch games.

<p align="center">
  <img src="docs/screenshots/profile-editor.png" width="820" alt="ChromaSwitch ChromaSwitch profile editor with independent desktop colors" />
</p>

<table>
  <tr>
    <td width="50%"><img src="docs/screenshots/light-mode.png" alt="ChromaSwitch light theme" /></td>
    <td width="50%"><img src="docs/screenshots/settings.png" alt="ChromaSwitch settings" /></td>
  </tr>
  <tr>
    <td align="center"><sub>Switch between dark and light themes from the app header</sub></td>
    <td align="center"><sub>Short global shortcuts, tray app, start with Windows</sub></td>
  </tr>
</table>

## Features

- **Per-game profiles**: brightness, contrast and gamma (per channel, like NVCP), plus digital vibrance and hue
- **Automatic switching** when a game is focused, or for as long as it runs
- **Monitors per profile**: game/app profiles follow their window, or target the main monitor, all displays, or a selection. Each desktop monitor has its own saved colors and an Enable color control toggle.
- **Independent desktop colors**: under Default, select a monitor by name, turn on Enable color control, and adjust its sliders. The primary display is labeled Main. The optional software saturation filter still applies across the desktop.
- **Full backup and restore**: Settings → Back up everything saves profiles, preferences, hotkeys and reference screenshots in one file. Restore backup takes effect when you reopen ChromaSwitch.
- **Finds your games** in Steam, Epic, GOG, Ubisoft, Xbox, Battle.net, Riot and more, or from running apps
- **Live preview** with a tone curve and test pattern. Turning preview off keeps the pre-edit colors while you adjust the saved profile; leaving the editor applies your saved desktop settings.
- **In-game reference shots**: press **Alt + P** in any game or app to save a full-resolution screenshot to its profile, then tune against it fullscreen with the real colors applied (hold Space to compare)
- **Presets**: Competitive vivid, Shadow lift, Night ops, Cinematic, Warm, Cool…
- **Global shortcuts** of up to 4 keys: per profile, game filter on/off (Ctrl + F10), cycle profiles (Ctrl + F11), panic reset (Ctrl + F9)
- **Share codes**: copy a profile as `CS1:…` text and send it to friends
- **Self-healing**: re-applies after sleep, resolution changes or games that reset gamma
- **Dark and light themes** with a solid-color logo and a theme switch in the header.
- **Tray app**: tiny footprint, starts with Windows, smooth fades, on-screen badge
- **Safe**: no injection, no admin, restores your colors on exit, crash-safe

## GPU support

| | Brightness / Contrast / Gamma | Vibrance / Saturation | Hue |
|---|---|---|---|
| **NVIDIA** | ✅ NVIDIA Control Panel's own setting (no layer)¹ | ✅ NVAPI (same as NVCP) | ✅ NVAPI |
| **AMD** | ✅ gamma ramp | ✅ ADL (Adrenalin) | ✅ ADL |
| **Intel / other** | ✅ gamma ramp | ✅ software saturation (opt-in) | ✅ software |

¹ On NVIDIA, all five controls go through the same driver settings as the NVIDIA Control Panel, so supported displays use the same values without stacking a separate gamma layer. Displays are mapped individually, including multi-monitor and multi-GPU setups; each one is matched to its NVCP entry (even two identical models), and a monitor that can't be confirmed safely, or is in HDR, falls back to the Windows color curve. In mixed setups, the NVIDIA monitors stay native and the others use their own row below.

ChromaSwitch checks your drivers on first launch. If something's missing (for example the NVIDIA Control Panel or AMD Software), it tells you what to install.

## Download

Grab the latest from **[Releases](https://github.com/Miffyyyyy/ChromaSwitch/releases/latest)**:

- `ChromaSwitch-x.y.z-win-x64-portable.zip`: unzip anywhere and run `ChromaSwitch.exe`; settings stay next to the exe

No install and no .NET required.

## FAQ

**Is it safe with anti-cheat (Vanguard, EAC, BattlEye)?**
ChromaSwitch never touches game processes. It only checks which window is in focus and talks to Windows and your GPU driver, the same way NVCP or f.lux do.

**My game resets the colors.**
Exclusive-fullscreen games with their own brightness/gamma slider can override gamma. Use borderless fullscreen, or leave the in-game slider at default. ChromaSwitch re-applies automatically and backs off if a game keeps fighting it.

**Strong contrast looks softer than expected.**
Windows limits extreme gamma ramps by default. Open *System & GPU* → *Unlock full range* (one admin prompt).

**HDR?**
Windows ignores gamma ramps while HDR is on. Vibrance and hue still work.

**The screen looks wrong!**
Press **Ctrl + F9** to reset ChromaSwitch's monitors to neutral instantly.

## Build from source

```powershell
# .NET 10 SDK required
./build.ps1                 # tests + self-contained exe, portable zip, installer (if Inno Setup 6 is installed)
dotnet run --project src/ChromaSwitch
```

The Build & Release workflow runs manually from GitHub Actions. Running it against a version tag builds x64 + ARM64 packages and drafts a release.

## Credits

<a href="https://github.com/Miffyyyyy"><img src="https://github.com/Miffyyyyy.png?size=80" width="40" height="40" align="left" style="border-radius:50%" alt="Aizy" /></a>

Made by **Aizy** ([@aizy_lazy](https://github.com/Miffyyyyy)). If ChromaSwitch helps you, please ⭐ **[star the repo](https://github.com/Miffyyyyy/ChromaSwitch)**.

MIT License.
