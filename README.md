# OrbitalBar

> **DISCLAIMER:** This entire project—including the code and the logo—was **vibe coded** with AI. I couldn't find an existing Windows taskbar replacement that matched what I wanted, so I built this as my own personal tool. The ideas, UX/UI direction, and engineering decisions were mine, but the execution itself is 100% vibe coded and does **not** represent my own manual coding ability.

A lightweight (~15–30 MB RAM) custom Windows 11 taskbar replacement, GTA V-style radial app wheel, Bento app launcher, and ModernFlyouts-style Volume/Media OSD built in **C# (.NET 8) + WPF**.

## Features

- **Minimal Floating Glass Pill (Bottom Edge):**
  - Auto-hides by default and glides in smoothly on bottom-edge hover.
  - Hides the native Windows taskbar (`Shell_TrayWnd` / `Shell_SecondaryTrayWnd`) with a background watchdog and **always restores it** on exit/crash.
  - **Left:** Active Media Play/Pause pill (WASAPI `AudioSessionStateActive` detection—works with browsers and custom players) + Volume `−` / `Mute` / `+`.
  - **Center:** Date & Time.
  - **Right:** Wi-Fi SSID (opens network flyout), Bluetooth status + direct On/Off toggle, Battery %, CPU % (hover for CPU/RAM/Disk breakdown, click for Task Manager), and a **one-button `Restore & Exit` kill switch**.

![OrbitalBar Idle](Assets/bar-idle.png)
![OrbitalBar Media Playing](Assets/bar-media.png)

- **GTA V Radial App Wheel (Hold `` ` `` / `~`):**
  - Quick `` ` `` tap passes through normally; `Alt+~` / `Ctrl+~` / `Shift+~` untouched.
  - Top-center **Desktop** slice (`Win + D`).
  - **Right-click** any open window slice to pin/unpin (preserves full CLI args like Brave `--profile-directory=...` and extracts UWP `Assets\` logos).
  - **Left-click & drag** pinned slices to reorder them.
  - **Middle-click** any open window slice to close it.
  - Green dot indicator on slices with running windows.

![OrbitalBar Radial Wheel (Idle)](Assets/wheel-idle.jpg)
![OrbitalBar Radial Wheel (Selected)](Assets/wheel.jpg)

- **Bento Glass App Launcher (`Win` key or `Ctrl + Space`):**
  - 2-column layout with **Pinned Apps**, **All Apps** (Start Menu + Store/UWP), **Recent Files**, **Settings** quick links, and **Sleep / Restart / Shut Down** buttons.

![OrbitalBar App Launcher](Assets/launcher.jpg)

- **Volume & Media OSD HUD:**
  - Suppresses the native Windows Volume OSD and shows a compact glass HUD with active player icon, track title, and `⏮` / `⏯` / `⏭` controls.

![OrbitalBar OSD Flyout (Media)](Assets/osd-media.jpg)
![OrbitalBar OSD Flyout (Idle)](Assets/osd-idle.png)

## Quick Start

1. Download `OrbitalBar-v1.0.0.zip` from Releases and extract it anywhere (e.g. `C:\Apps\OrbitalBar`).
2. Run `OrbitalBar.exe` — it automatically hides the default Windows taskbar and registers itself to **auto-start on Windows login**.
3. **Controls:**
   - **Bottom edge hover:** Reveal the floating glass bar.
   - **Hold `` ` `` / `~` (above `Tab`):** Open the radial app wheel; release on a slice to switch/launch.
   - **`Win` or `Ctrl + Space`:** Open the Bento app launcher.
   - **Power button on the bar:** Restore the default Windows taskbar and exit.

## Build & Run

```powershell
dotnet build Taskbar.csproj
dotnet publish Taskbar.csproj -c Release -r win-x64 --self-contained false -o publish
```

Run `publish\OrbitalBar.exe`. Click the **Power** button on the pill anytime to restore the default Windows taskbar and exit.
