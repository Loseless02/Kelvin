# Kelvin

A small, fast control center for ASUS gaming laptops — the parts of Armoury Crate, the NVIDIA App and NVIDIA Control Panel that people actually use, in one ~400 KB exe that sits in the tray using next to nothing.

No services, no background updater, no account, no ads, no 2 GB of plugins.

> English and Turkish interface (follows Windows, or pick one in Settings).

## What it does

| | |
|---|---|
| **Sensors** | CPU / GPU temperature, load, clocks, GPU power and VRAM, RAM, both fan speeds, battery draw. Min/max since start and a two-minute graph for each. |
| **Fan & power modes** | Silent / Balanced / Turbo (the same firmware modes Armoury Crate uses), optionally moving the Windows power slider with them. Switch automatically when the charger is plugged in or pulled. Classic power plan picker. |
| **Battery charge limit** | 60 / 80 / 100 % — keeps a laptop that lives on the charger healthy. |
| **Task manager** | Processes with their icons, grouped by name, live CPU and memory, end task, priority, open file location, jump to Windows Task Manager. Reads the whole process table in one system call, so it also sees anti-cheat-protected games. |
| **Game profiles** | When a game starts: switch mode, Windows power mode, CPU priority — and put it all back when it closes. Per game NVIDIA settings (FPS cap, low latency mode, prefer maximum performance, V-Sync, texture filtering quality, anisotropic filtering, FXAA, shader cache) and "use the NVIDIA GPU", written straight into the driver like NVIDIA Control Panel does. |
| **Find my games** | One click scans Steam, Epic, GOG, EA, Ubisoft, Rockstar, Riot, Battle.net and the Xbox app, and picks the exe each game really runs as (e.g. `VALORANT-Win64-Shipping.exe`, not the launcher). A wrong guess goes with one click and stays gone on the next scan; uninstalled games drop off the list by themselves. Game icons included. |
| **In-game overlay** | FPS, 1 % low, frame time, temperatures, loads, clocks, VRAM, RAM, fan. Click-through, never takes focus, `Ctrl+Shift+O` to toggle. Shows only while a game is fullscreen, or always; on the game's screen, a chosen screen, or all of them. |
| **Recording** | Start/stop a normal recording with one key (default Alt+F9, or Ctrl+Alt+F9 when the NVIDIA overlay holds it). Same GPU encoding, resolution and sound settings as instant replay. Written as fragmented MP4, so the file stays playable even if the PC dies mid-recording. |
| **Webcam** | Your camera in a corner of recordings and/or instant replay: corner, small/medium/large, mirrored or not. Nothing more; it's not OBS. |
| **Notifications** | A small note in the top-right of the main screen, over games too: recording started/stopped, replay saved. Gone in about two seconds. |
| **Instant replay** | Keeps the last 30 s – 10 min of the screen with game sound and microphone; a hotkey saves it as an MP4 instantly. Native, 1440p, 1080p, 720p or 480p at 30/60/120 FPS. Encodes on the GPU that drives the screen (NVENC, Quick Sync or AMF). Picks the speaker and microphone you choose (with live level meters to test them) and never touches the Windows default devices. Reconnects by itself when the screen or driver resets. |
| **NVIDIA driver** | Checks NVIDIA's own download service for the newest Game Ready / Studio driver. Download only, install later, or both in one go; an interrupted download resumes, and closing the window never stops it. Refuses anything not signed by NVIDIA, installs silently (optionally clean). Kelvin won't close or restart itself mid-install. Shortcuts to the NVIDIA app and Control Panel. |
| **Armoury Crate off switch** | Lists the ASUS background services with what each one does, stops them (and can restore them) so they stop updating and stop overriding your mode. The Fn-keys service can stay on. The ASUS driver Kelvin talks to is left alone. |
| **Hotkeys** | Every action can have any key combination: overlay, save/toggle replay, next mode, each mode, open Kelvin. Kelvin tells you when another program already owns a key. |
| **Looks** | Night, Pitch black, Graphite and Ocean themes, any accent color or a two-color gradient. Text colors are fixed per theme, and accents are adjusted until they still read at 4.5:1. Short, quiet animations (off with Windows' animation setting). Kelvin, a small pixel-art ice cube character, walks over from its corner to whatever the mouse rests on and explains it; tips can be switched off. |

## How it works

- **Fans, modes, battery limit** — the ASUS System Control Interface driver (`\\.\ATKACPI`), the same channel Armoury Crate uses. No admin rights needed.
- **GPU** — NVML (`nvml.dll`, ships with every NVIDIA driver). Only asked while a window or the overlay is visible, so a sleeping laptop GPU stays asleep.
- **CPU temperature** — the ACPI thermal zone the firmware reports. No kernel driver is installed (WinRing0-style drivers are now blocked by Windows Defender for good reasons).
- **FPS** — counts DXGI / D3D9 `Present` events through Event Tracing for Windows, like PresentMon and Game Bar. **Nothing is injected into the game**, so it is safe with BattlEye, EAC, Vanguard and friends. Needs admin rights to start the trace; DirectX 9–12 games are covered, Vulkan/OpenGL are not.
- **NVIDIA game settings** — the public NvAPI DRS interface.
- **Instant replay** — ffmpeg (Desktop Duplication + hardware encoder) writes rotating 2-second pieces; Kelvin feeds it audio it captures with WASAPI, paced by the wall clock so sound never drifts. Saving joins the newest pieces without re-encoding. ffmpeg is found on the PC, or downloaded once (BtbN build, SHA-256 checked).

## Measured on the dev laptop (TUF F15 FX506LH, i5-10300H, GTX 1650)

- In the tray, overlay off: **~0.16 % of one CPU core**, ~85 MB.
- Instant replay at 1080p60, NVENC: ffmpeg uses ~12 % of one core.
- One sensor tick (fans, temperatures, battery): ~2 ms of CPU.

## Requirements

- Windows 10 or 11, x64. Uses .NET Framework 4.8, which Windows already has.
- ASUS laptop for fan modes and the battery limit (everything else works on any PC).
- NVIDIA GPU for GPU sensors, NVIDIA settings and driver updates.

## Build

```powershell
.\build.ps1
```

Builds `dist\Kelvin.exe` and runs the self-test. `Kelvin.exe --selftest out.txt` reads every sensor without opening a window; add `--net` (driver lookup), `--drs` (NVIDIA profile round-trip on a dummy exe), `--replay` (10 s recording), `--bench` (cost of each sensor read). `Kelvin.exe --shots <folder>` renders every page to PNG off-screen.

## Limits

- Custom fan curves exist only on newer (2021+) ASUS models; the dev laptop doesn't have them, so Kelvin doesn't offer an editor yet.
- The ACPI CPU temperature updates more slowly and more coarsely than tools that read the CPU's own sensor through a kernel driver.
- The overlay draws as a topmost window: it shows over borderless and "fullscreen optimized" games (most modern games), not over legacy exclusive fullscreen.

## License

MIT © Loseless02
