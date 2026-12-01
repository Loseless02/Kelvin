# ADR-001: WPF on .NET Framework 4.8

**Status:** Accepted
**Date:** 2026-12-01

## Context

Kelvin replaces Armoury Crate and the NVIDIA App for one job: show sensors, switch fan/power modes, apply per-game settings, count FPS, keep an instant replay, update the NVIDIA driver. The main complaint about the originals is weight: many services, constant updates, slow UI. Kelvin must start instantly, sit in the tray at ~0 % CPU and look good. It talks to Windows through P/Invoke and COM (ATKACPI, NVML, ETW, NvAPI, DXGI, WASAPI, PDH).

## Options considered

| | WPF / .NET Framework 4.8 | WinForms / net48 | Tauri (Rust + WebView2) | Rust + egui |
|---|---|---|---|---|
| Runtime on the PC | built into Windows | built in | WebView2 (4+ processes) | none |
| Exe size | ~400 KB | ~200 KB | ~5 MB | ~5 MB |
| Idle cost | no rendering when nothing changes | lowest | browser processes, ~150 MB | repaints on demand, GPU surface |
| Design quality | vector, styles, good text | hard to make look modern | best | "tool" look |
| Win32/COM interop | P/Invoke + COM interop, easy | same | Rust FFI, more code | Rust FFI |
| Familiarity | Zilch, Lockdown are net48 | yes | Nocturne, Nyxwave | none |

## Decision

WPF on .NET Framework 4.8, SDK-style project, x64, no NuGet packages. Everything native is called directly.

## Consequences

- No runtime to ship; the exe is tiny and NGEN'd framework code starts fast.
- WPF's baseline memory (~85 MB in the tray) is higher than a WinForms app; accepted for the UI quality.
- Heavy work stays out of the process: video encoding runs in ffmpeg on the GPU's encoder.
- When Kelvin runs elevated (for the ETW FPS counter), helper processes are started with a restricted, medium-integrity token so a user-writable ffmpeg.exe can't be used to skip UAC.
