# Changelog

## 1.1.0

- Monitors per profile: each profile picks its monitors (Main by default, its own monitor, All, or Pick). Monitors no profile uses are left alone for you to adjust yourself; a game/app that borrows one gives it back with its own colors (existing setups switch to Main once)
- In-game reference shots: Alt + P captures a full-resolution screenshot of the focused game or app into its profile; fullscreen preview with live sliders and hold-Space compare
- Shorter default shortcuts: Ctrl + F9 panic reset, Ctrl + F10 game filter on/off, Ctrl + F11 cycle profiles (old defaults are upgraded automatically)
- Wording now says "game/app" throughout
- NVIDIA mode on every monitor: brightness/contrast/gamma use the NVIDIA Control Panel's own setting on multi-monitor and multi-GPU setups too, matched per monitor (identical models included); unconfirmed or HDR monitors fall back to the Windows curve

## 1.0.0

First release.

- Per-game color profiles: per-channel brightness, contrast and gamma; digital vibrance; hue
- Automatic switching on focus or while running; per-monitor targeting
- NVIDIA (NVAPI), AMD (ADL) and universal gamma-ramp support; software saturation for Intel/other GPUs
- Game discovery: Steam, Epic, GOG, Ubisoft, Xbox, publisher launchers, running apps, recently played
- Live preview, tone curve, test pattern, presets
- Global shortcuts: per profile, cycle, pause, panic reset
- Share codes and JSON import/export
- Tray app, start with Windows, smooth transitions, on-screen notifications
- Self-healing after sleep, display changes and gamma resets; restores colors on exit and on crash
- Health check with driver/tool install suggestions, HDR and gamma-range detection
