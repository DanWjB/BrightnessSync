# BrightnessSync

Tiny Windows tray app that lets your keyboard's brightness keys change the brightness of **external monitors** (via DDC/CI), and mirrors the Windows brightness slider onto them when one exists (laptops).

## Use
Run `BrightnessSync.exe`. Press the brightness keys (10% per press).

Left-click the tray icon for a Windows 11 Quick Settings-style brightness slider (follows your theme and accent colour). Right-click for the menu: toggle sync, start with Windows, exit.

Requirements: Windows 10/11, monitors with DDC/CI enabled in their on-screen menu.

Diagnostics are written to `%TEMP%\BrightnessSync.log` (every media-key code seen, and per-monitor results).

## Build
No SDK needed, the compiler ships with Windows:

```powershell
powershell -ExecutionPolicy Bypass -File .\build.ps1
```

## Notes
- Desktops have no Windows brightness slider (it requires a built-in display), so the app reads HID Consumer Control keys (usages 0x6F / 0x70) directly.
- Keyboards whose software handles brightness keys before Windows sees them won't work.
