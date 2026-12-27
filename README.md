# OrbitalBar

> **DISCLAIMER:** This entire project—including the code and the logo—was **vibe coded** with AI. I couldn't find an existing Windows taskbar replacement that matched what I wanted, so I built this as my own personal tool. The ideas, UX/UI direction, and engineering decisions were mine, but the execution itself is 100% vibe coded and does **not** represent my own manual coding ability.

A lightweight custom Windows 11 taskbar replacement, GTA V-style radial app wheel, Bento app launcher, and ModernFlyouts-style Volume/Media OSD built in **C# (.NET 8) + WPF**.

## Features

- **Minimal Floating Glass Pill (Bottom Edge):**
  - Auto-hides by default and glides in smoothly on bottom-edge hover.
  - Hides the native Windows taskbar (`Shell_TrayWnd` / `Shell_SecondaryTrayWnd`) with an external **crash watchdog** process that restores the Windows taskbar within ~1.5s if OrbitalBar ever exits unexpectedly.
  - **Left:** Active Media Play/Pause pill (WASAPI `AudioSessionStateActive` detection—works with browsers and custom players) + Volume `−` / `Mute` / `+`.
  - **Center:** Date & Time.
  - **Right:** Wi-Fi SSID (opens network flyout), Bluetooth status + direct On/Off toggle, Battery %, **Camera / Mic / Location privacy badges** (shows which app is actively using them), **CPU & GPU %** (hover for CPU/GPU/RAM/Disk breakdown, click for Task Manager), and a **one-button `Restore & Exit` kill switch**.

![OrbitalBar Idle](Assets/bar-idle.png)
![OrbitalBar Media Playing](Assets/bar-media.png)
![OrbitalBar Media Card](Assets/bar-media-card.jpg)
![OrbitalBar System Stats](Assets/bar-system-stats.png)
![OrbitalBar Battery & Power](Assets/battery-power.png)

- **GTA V Radial App Wheel (Hold `` ` `` / `~`):**
  - Quick `` ` `` tap passes through normally; `Alt+~` / `Ctrl+~` / `Shift+~` untouched.
  - Top-center **Desktop** slice (`Win + D`).
  - **Right-click** any open window slice to pin/unpin (preserves full CLI args like Brave `--profile-directory=...` and extracts UWP `Assets\` logos).
  - **Left-click & drag** pinned slices to reorder them.
  - **Middle-click** any open window slice to close it.
  - Green dot indicator on slices with running windows.

![OrbitalBar Radial Wheel (Idle)](Assets/wheel-idle.jpg)
![OrbitalBar Radial Wheel (Selected)](Assets/wheel-selected.jpg)
![OrbitalBar Radial Wheel (Group & Live Preview)](Assets/wheel-group-preview.jpg)

- **Bento Glass App Launcher (`Win` key or `Ctrl + Space`):**
  - 2-column layout with **Pinned Apps**, **All Apps** (Start Menu + Store/UWP), **Recent Files**, **Settings** quick links, and **Sleep / Restart / Shut Down** buttons.

![OrbitalBar App Launcher](Assets/launcher.jpg)

- **Volume & Media OSD HUD:**
  - Suppresses the native Windows Volume OSD and shows a compact glass HUD with active player icon, track title, and `⏮` / `⏯` / `⏭` controls.

![OrbitalBar Volume & Media OSD](Assets/osd-volume.png)
![OrbitalBar Brightness OSD](Assets/osd-brightness.png)

- **Built-in Utility Tools (Extras):**
  - **Focus Timer:** Floating countdown timer pill with start/stop controls.
  - **Screen OCR:** Snip any region of the screen to extract text.
  - **Color Picker:** Eyedropper tool to sample colors anywhere on screen.
  - **Scratchpad:** Quick floating notes window.

![OrbitalBar Extras Menu](Assets/extras-menu.png)
![OrbitalBar Focus Timer](Assets/focus-timer.png)
![OrbitalBar Scratchpad](Assets/scratchpad.jpg)

- **System Flyout, Settings & Onboarding:**
  - **System Flyout:** Quick-access flyout for system controls.
  - **Settings Window:** Configure OrbitalBar preferences.
  - **Onboarding:** First-run setup walkthrough.

![OrbitalBar Settings](Assets/settings.jpg)

## Quick Start

1. Download `OrbitalBar-Setup.exe` (recommended) or `OrbitalBar-v1.3.0-win-x64.zip` from Releases.
2. Run the installer (or extract the zip and run `OrbitalBar.exe`) — it automatically hides the default Windows taskbar and registers itself to **auto-start on Windows login**.
   - *Optional:* Enable **Run as Administrator** in the installer (or launch with `--enable-admin`) so global hotkeys and the Volume OSD work over elevated games and Task Manager.
3. **Controls:**
   - **Bottom edge hover:** Reveal the floating glass bar.
   - **Hold `` ` `` / `~` (above `Tab`):** Open the radial app wheel; release on a slice to switch/launch.
   - **`Win` or `Ctrl + Space`:** Open the Bento app launcher.
   - **Power button on the bar:** Restore the default Windows taskbar and exit.

## Build & Run

```powershell
dotnet build Taskbar.csproj
dotnet publish Taskbar.csproj -c Release -r win-x64 --self-contained false -o publish
# Or self-contained (used by installer.iss):
dotnet publish Taskbar.csproj -c Release -r win-x64 --self-contained true -o publish-selfcontained
```

Run `publish\OrbitalBar.exe`. Click the **Power** button on the pill anytime to restore the default Windows taskbar and exit.
