# Implementation plan and status

See `AUDIT.md` for the findings this plan addresses. A status is only marked
**Verified** after it has been built and tested. **Implemented** means the
code is written but not yet compiled or tested in this environment.

## Status legend

| Status | Meaning |
|---|---|
| Implemented | Code written; not yet built or tested here |
| Verified | Built, unit-tested, and (where relevant) checked on a device |
| Planned | Not started |
| Blocked | Needs hardware, a toolchain, or a decision |

## P0 — Correctness and build

| ID | Task | Depends on | Acceptance criteria | Status |
|---|---|---|---|---|
| T0 | Windows build environment: local toolchain and CI | — | `build.ps1 -Configuration Release` succeeds; native and .NET tests pass | **Verified** (local toolchain; continuous-release CI) |
| A1 | Reopen the WASAPI renderer when the iOS capture PCM format changes; retry initialization for a new format | T0 | Unit test `same_pcm_layout` passes; on a device, toggling the BGMI mic keeps correct-speed audio, and the log shows `source_format_changed ... action=reopen` | Unit-verified; device test pending |
| A2 | Rate-limit malformed-packet logging on the USB thread | T0 | At most 3 lines + 1 per 500 during a mismatch | Built; device test pending |

## P1 — Gaming and streaming value

| ID | Task | Depends on | Acceptance criteria | Status |
|---|---|---|---|---|
| U1 | Auto-tooltips for every interactive control (localized, follows language switch, shown on disabled controls) | T0 | Every interactive control has a localized tooltip (help text → hidden description → name → content) | Verified (build + runtime suites); a dedicated tooltip-coverage test is still to do |
| U2 | Satoshi interface font, embedded at build time with fallback | T0 | The app renders Latin text in Satoshi; CJK falls back; an offline build still succeeds | **Verified**: the font audit in the window catalog review passes |
| U3 | Minimalist visual pass: calmer radii and shadows, consistent spacing, fewer borders, clearer hierarchy. Keep the three settings categories with no collapsing (upstream rule) | T0 + screenshots | Before/after screenshots of the main window, settings and dialogs in light and dark themes | **Done**: radius scale, flat cards, subtle motion; catalog review 440/440 |
| U4 | Hand-written descriptive tooltips for the top toolbar, audio and video settings, output and recording controls, in all 5 languages | U1 | Every such control explains *what it does*, not just its name | Partial: existing descriptions now surface as tooltips; render limits documented |
| D1 | Diagnostics panel: source resolution and FPS, decode FPS, render FPS, output FPS, queue depth, audio buffer ms, underruns, decoder type, transport, each labelled measured or estimated | T0 | Values match log counters during a recorded fixture replay | Planned |
| O1 | Native OBS source plugin: per-device source, D3D11 shared NT-handle texture with a CPU fallback, shared-memory PCM ring with source timestamps, reconnect, works headless | T0, D1 | OBS 30+ shows each device as a source at native resolution with audio; with the preview closed, CPU/GPU use drops versus Window Capture | Planned |
| H1 | Headless streaming mode: no preview rendering while OBS consumes the stream; tray control | O1 | The preview swapchain is not created; capture and output continue while minimised | Planned |

## P2 — Performance

| ID | Task | Depends on | Acceptance criteria | Status |
|---|---|---|---|---|
| V1 | Same-adapter zero-copy hardware decode → render, with automatic fallback to the current readback path on rotation or device loss | T0, D1 | At 2160p60, CPU drops measurably with 0 new freezes over a 1-hour rotation soak | Planned |
| P1 | Performance profiles (Competitive / Streaming / Maximum Quality / Lightweight) mapped onto existing decoder, buffer and render-cap settings | D1 | Each profile only changes documented settings; the UI shows which settings affect the device stream and which affect only local processing | Planned |

## P3 — Hygiene

| ID | Task | Status |
|---|---|---|
| AU1 | Auto-update from this repository: startup and 6-hourly checks, automatic verified download | **Done** (end-to-end check pending a second release) |
| L1 | Replace Chinese-literal internal status keys in native code with ASCII keys, keeping the mapping | Planned |
| S1 | Fuzz the QuickTime/plist/CoreMedia parsers with libFuzzer, using the existing fixtures as seeds | Planned |
| R1 | Automated releases on every push (versioned Setup, ZIP, SHA-256) | **Done**: continuous-release.yml; versioned names are kept because the updater relies on them |

## Physical-device tests (pending, cannot run here)

USB mirroring, AirPlay, multiple devices, BGMI with the microphone on and off,
Bluetooth and wired headphones, rotation, sleep/resume, an 8-hour soak, and
installer testing on a clean Windows 10/11 VM.
