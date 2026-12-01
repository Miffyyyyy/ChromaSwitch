# Changelog

## 1.2.3

- Enable color control now returns the desktop monitor to neutral when disabled and preserves its saved adjustments.

## 1.2.2

- Refined the Default monitor selector with named display cards, clear selection borders and a styled desktop-color toggle.

## 1.2.1

- Select a monitor by name on the Default profile to edit its own colors. The main display appears first. Manage each display directly from its tab.

## 1.2.0

- Set separate desktop colors for each controlled monitor under Default → Colors for.
- Back up and restore profiles, shortcuts, settings and reference screenshots together from Settings.
- Delete a game profile directly from its header. The interface now uses solid colors.

## 1.1.0

- Monitors per profile, at the top of each profile: Default uses the main monitor; game/apps follow their window by default (move it to another monitor and the colors move within about a second), or use Main, All or Pick. Monitors no profile uses are left alone for you to adjust yourself, and get their own colors back after a game/app used them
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
