# AudioGuard

![Platform](https://img.shields.io/badge/platform-Windows%2010%20%2F%2011-0078D6?style=flat-square)
![Size](https://img.shields.io/badge/size-~44%20KB-2ecc71?style=flat-square)
![Dependencies](https://img.shields.io/badge/dependencies-zero-2ecc71?style=flat-square)
![License](https://img.shields.io/badge/license-MIT-blue?style=flat-square)

**Lightweight (~44 KB), zero-dependency open-source Windows audio stabilizer that fixes persistent audio crackling, popping, and static under heavy gaming loads** — especially on **Intel 12th/13th/14th/Core Ultra hybrid CPUs (P-Core + E-Core)** running **SteelSeries Sonar, Voicemeeter, Elgato Wave Link, NVIDIA Broadcast, or 96 kHz Hi-Res USB headsets/DACs**.

> [Türkçe Dokümantasyon için tıklayın (README.tr.md)](README.tr.md)

---

## Why Does Windows Audio Suddenly Crackle?

On Windows 10/11 — especially on modern hybrid CPUs with Performance (P) and Efficiency (E) cores — heavy games (such as Unreal Engine titles) can starve or migrate Windows Audio Device Graph Isolation (`audiodg.exe`) and virtual audio DSP apps:

1. Windows migrates `audiodg.exe` onto slower **E-cores** or **Core 0** (where hardware DPC/interrupt storms land).
2. Real-time audio buffers underrun, causing global crackling/static across all apps.
3. Even after closing the game or replugging a USB headset, `audiodg.exe` / virtual audio drivers often remain desynchronized until `Audiosrv` is restarted.
4. Windows resets `audiodg.exe` priority and CPU affinity back to defaults on every reboot or audio restart.

**AudioGuard** replaces heavy/paid process managers (like Process Lasso) or manual Task Manager tweaks with a **~40 KB native single-file C# tool** you can read and compile yourself in 1 second.

---

## Features

- **Dynamic P-Core / E-Core Detection:** Uses the Win32 `GetLogicalProcessorInformationEx` API to detect your exact CPU topology at runtime (never hardcoded core numbers). Automatically skips Core 0 (DPC interrupts) and all E-cores, pinning:
  - `audiodg.exe` → **High Priority** + dedicated **P-Core #2**
  - Detected virtual audio engines (`SteelSeriesSonar`, `Voicemeeter`, `WaveLink`, `NVIDIA Broadcast`, or custom apps in `config.json`) → **AboveNormal Priority** + dedicated **P-Core #3**
  - Works on both Intel Hybrid CPUs and standard multi-core / AMD Ryzen CPUs.
- **Persistent Without Bloat:** Runs a silent background `SYSTEM` task (`AudioGuardService`, ~0.0% CPU) that automatically re-applies protection after reboots, sleep/wake, or audio restarts.
- **Instant Zero-UAC Audio Reset (`Ctrl + Alt + Shift + A`):** Even from inside a fullscreen game, press the hotkey (or right-click the tray icon) to cleanly restart `Audiosrv`, respawn active virtual audio engines in your user session, and immediately re-pin P-cores — in ~2–3 seconds with no UAC popup.
- **1-Click Output Device Switcher:** Dynamically lists all active Windows playback devices with their sample rates (`48 kHz`, `96 kHz`, etc.) right inside the system tray menu.
- **Safe MMCSS Tuning + Automatic Backup:** Elevates `MMCSS\Tasks\Audio` scheduling priority so games cannot starve audio threads, while saving a pristine backup (`backup\mmcss_audio_backup.reg`) for 1-click rollback.
- **Bilingual UI:** Automatically adapts to English or Turkish based on your Windows display language (or set `"language": "en"` / `"tr"` in `config.json`).
- **Build From Source in 1 Second:** Zero external NuGet packages or third-party DLLs — compiles directly with Windows' built-in `.NET Framework 4.8` compiler (`csc.exe`).

---

## Quick Start

### Option 1: Download Ready-to-Install ZIP (Fastest)

1. Download **`AudioGuard-v1.0.0-win64.zip`** from the [Latest Release](https://github.com/maximina16/AudioGuard/releases/latest).
2. Extract the folder and double-click **`Install.bat`**.
3. Approve the single Windows UAC prompt.

### Option 2: Build & Install Locally From Source (Zero SmartScreen Warnings)

1. Clone or download this repository:
   ```powershell
   git clone https://github.com/maximina16/AudioGuard.git
   cd AudioGuard
   ```
2. Run **`Install.bat`** (automatically compiles `src/AudioGuard.cs` on your PC via Windows' built-in `csc.exe`, backs up original Windows MMCSS audio settings, installs to `%LOCALAPPDATA%\AudioGuard`, and starts protection immediately).
3. Approve the single Windows UAC prompt.

To build the executable without installing, run **`Build.bat`** and inspect with:

```powershell
.\AudioGuard.exe --check
```

### Uninstall & Complete Rollback

Run **`Uninstall.bat`** (either from this repo or from `%LOCALAPPDATA%\AudioGuard\Uninstall.bat`). It:
- Stops and removes both scheduled tasks (`AudioGuardService` and `AudioGuardTray`)
- Restores your original Windows MMCSS registry settings from `backup\mmcss_audio_backup.reg`
- Cleanly restarts `Audiosrv` so Windows returns 100% to stock defaults

---

## Optional Configuration (`config.json`)

AudioGuard works out of the box with zero configuration. If you want to customize tracked processes, polling interval, hotkey, language, or manual CPU affinity masks, copy `config.example.json` to `%LOCALAPPDATA%\AudioGuard\config.json`:

```json
{
  "language": "auto",
  "pollIntervalSeconds": 5,
  "highCpuAlertThresholdPct": 25,
  "enableGlobalHotkey": true,
  "audiodgAffinityMask": "",
  "companionAffinityMask": "",
  "companionProcesses": [
    "SteelSeriesSonar",
    "voicemeeter",
    "voicemeeterpro",
    "voicemeeter8",
    "voicemeeter8x64",
    "WaveLink",
    "NVIDIA Broadcast"
  ]
}
```

---

## Security & Architecture Transparency

Because `audiodg.exe` runs under `NT AUTHORITY\LOCAL SERVICE`, changing its priority/affinity or restarting `Audiosrv` requires elevated privileges. AudioGuard splits privileges strictly:

| Component | Privilege | Responsibility |
|---|---|---|
| `AudioGuard.exe --guard` | `NT AUTHORITY\SYSTEM` | Dynamic P-Core affinity & priority enforcement; restarting `Audiosrv` |
| `AudioGuard.exe --tray` | Standard User (Session 1) | Tray icon, live status UI, output switching, restarting user-session DSP apps |

- **Hardened Local IPC:** The Tray UI communicates with the Guard over a local Named Pipe (`AudioGuardPipe_v1`) restricted strictly to `SYSTEM`, `Administrators`, and locally logged-in `INTERACTIVE` users, accepting only **3 fixed parameterless commands**: `STATUS`, `APPLY`, and `RESTART_AUDIO`.
- **100% Offline & Auditable:** Zero network calls, zero telemetry, single readable C# file (`src/AudioGuard.cs`).

---

## Extra Tips If Crackling Still Persists

If you still experience rare crackling even with AudioGuard active:
- **Sample Rate Mismatch:** Try setting your virtual audio channels (e.g. SteelSeries Sonar Gaming/Media) and physical headset to **48,000 Hz / 24-bit** (instead of 96 kHz) via right-click tray → *Open Windows Sound Settings (Hz)*.
- **Background GPU/CPU Apps:** Set Wallpaper Engine or browser hardware acceleration to pause during fullscreen/focused games.
- **PCIe / USB Interrupts:** Check Windows Event Viewer (`System`) for recurring `WHEA-Logger Event ID 17` PCIe errors or move USB audio dongles away from high-polling (4K/8K Hz) gaming mice on the same USB controller.

---

## License

MIT License — see [LICENSE](LICENSE).
