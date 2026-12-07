# BrightnessSync

Tiny Windows tray app that lets your keyboard's brightness keys change the brightness of **external monitors** (via DDC/CI), and mirrors the Windows brightness slider onto them when one exists (laptops).

## Use
Run `BrightnessSync.exe`. Press the brightness keys (10% per press). Tray menu: toggle sync, start with Windows, exit.

Requirements: Windows 10/11, monitors with DDC/CI enabled in their on-screen menu.

Diagnostics are written to `%TEMP%\BrightnessSync.log` (every media-key code seen, and per-monitor results).

## Build
No SDK needed, the compiler ships with Windows:

```powershell
& "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /target:winexe /platform:x64 /out:BrightnessSync.exe /r:System.Management.dll /r:System.Windows.Forms.dll /r:System.Drawing.dll BrightnessSync.cs
```

## Notes
- Desktops have no Windows brightness slider (it requires a built-in display), so the app reads HID Consumer Control keys (usages 0x6F / 0x70) directly.
- Keyboards whose software handles brightness keys before Windows sees them won't work.
