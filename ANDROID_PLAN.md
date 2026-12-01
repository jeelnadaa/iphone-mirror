# Android mirroring: design and plan

Goal: Android phones and tablets get the same features as iPhone (preview,
independent windows, recording/streaming, OBS, virtual camera, audio,
multi-device), plus keyboard/mouse control, over **USB (ADB)** and **Wi-Fi
(wireless debugging)**. No root and no app to install on the phone.

## Approach

Use the proven **scrcpy server** protocol (Genymobile, Apache-2.0), pinned to
**v5.0.1**. Its framing differs from earlier versions: a 4-byte codec id, then
per-session size packets, and media headers with a leading "media" bit. It's a
small Java server that ADB pushes to the device and runs with `app_process`.
It encodes the screen with the phone's hardware encoder (H.264/H.265),
captures audio on Android 11+, and accepts input events. We only reuse the
*server* jar and its documented socket protocol. The Windows side is our own
code, built into the existing pipeline.

```text
Android device                          Windows (iPhoneMirror)
 scrcpy-server.jar (app_process)          App (C#)
  ├─ video socket  H.264/H.265 ──adb──►   AdbClient (TCP :5037, no adb.exe parsing)
  ├─ audio socket  raw PCM 48k ──adb──►     └─ AndroidCaptureFeed
  └─ control socket ◄── touch/keys/text        │  im_android_* exports
                                               ▼
                                          Core (C++)
                                           AndroidCaptureSession : ICaptureSession
                                            ├─ MediaFoundationVideoDecoder (hardware)
                                            └─ WirelessClientStream (existing)
                                                 ├─ D3D11 preview / independent windows
                                                 ├─ WASAPI audio
                                                 └─ recording, streaming, OBS, virtual camera
```

Why this shape:

- **Hardware decoding in-process.** Compressed frames go straight to the
  existing Media Foundation decoder. A helper process would decode to I420 and
  copy raw frames through a pipe, which is the CPU cost we want to avoid at
  high resolutions.
- **One output pipeline.** `WirelessClientStream` already feeds preview,
  audio, recording, OBS and the virtual camera, so Android inherits all of it.
- **Raw PCM audio** (`audio_codec=raw`) is 48 kHz s16 stereo, so there is no
  decode and no added latency. It uses the same WASAPI path, including the
  format-change handling.

## ADB and licensing

- **adb.exe** (Android SDK Platform-Tools) is distributed by Google under the
  Android SDK licence. Rather than bundling it, the app downloads the official
  Platform-Tools zip from `dl.google.com` on first Android use, verifies its
  SHA-256, and asks the user first. An adb already on `PATH` is reused.
- **scrcpy-server** v5.0.1 is Apache-2.0. It is bundled with its NOTICE, and
  pinned to its published SHA-256
  (`764eb6f79811d5211fe9df341120882ba9994c7a61b897d7bf3fb662e53bc536`).
- Pushing and running the server needs **USB debugging** enabled on the
  phone. The UI walks through it: Developer options → USB debugging → Allow
  this computer.

## Features: parity and Android extras

| Feature | iPhone today | Android plan |
|---|---|---|
| Native-resolution video, 60 FPS | ✓ | ✓ `max_size=0`, `max_fps=60`; H.265 when the device supports it |
| Device audio | ✓ | ✓ Android 11+ (raw PCM). Android 10 and older: video only, stated clearly |
| Preview, independent windows, OBS, recording, virtual camera | ✓ | ✓ via `WirelessClientStream` |
| Keyboard/mouse control | Needs Bluetooth/DDI setup | ✓ **built in** over the control socket: touch, scroll, keys, text, Back/Home/Recents |
| Clipboard sync | ✓ | ✓ both directions |
| Key mapping for games (BGMI) | ✓ | ✓ reuse existing mapping profiles; multi-touch through injected pointers |
| Wireless | AirPlay | ✓ Android 11+ wireless debugging (`adb pair` + `connect`), or `adb tcpip` after USB |
| Screen off while mirroring | — | ✓ extra: saves battery and heat during long streams |
| Stay awake while plugged in | — | ✓ extra |
| Multiple devices | ✓ | ✓ one session per serial |

## Status (2026-12-02)

| Piece | Where | State |
|---|---|---|
| scrcpy v5 protocol parsing, H.264 SPS sizes | `src/Core/src/Android/ScrcpyProtocol.*` | Done, unit-tested |
| In-process hardware decode into the shared pipeline (external kinds 9/10), decoder rebuild after failures | `WirelessCaptureSession`, `WirelessClientStream::publish_decoded` | Done; end-to-end test decodes a 1080×2340 stream |
| ADB host-protocol client | `src/App/Services/Android/AdbClient.cs` | Done, tested against a fake ADB server |
| Video/audio socket reader (sessions, rotation, raw PCM, audio-unavailable) | `ScrcpyStreamReader.cs` | Done, tested |
| Server launcher, pinned and hash-verified jar | `ScrcpyServer.cs`, `scripts/fetch_scrcpy_server.ps1` | Done; command line pinned by test |
| Feed, native sink, ADB discovery | `AndroidCaptureFeed.cs`, `NativeExternalSink.cs`, `AdbLocator.cs` | Done; wired into the UI below |
| Android devices in Sources, Start/Stop, status text (5 languages) | `DeviceViewModel` (`android://<serial>`, `IsAndroid`, `IsExternalSource`, `IsAppleUsb`), `MainViewModel.Android.cs` | Done, logic-tested; **not yet run with a real phone** |
| Control (touch, keys, text, clipboard), Wi-Fi pairing | | **Next** (phases C, D) |

### How Android sources fit the app

- **Discovery.** `RefreshDevicesAsync` starts `RunAndroidDiscoveryAsync` once,
  on a background task (never in UI preview mode, or with
  `IPHONE_MIRROR_DISABLE_ANDROID=1`). It starts the ADB server if adb is
  installed, follows `host:track-devices-l`, reads
  `ro.build.version.release` once per serial, and publishes a snapshot that
  each refresh merges into `Devices`. Without adb it logs the winget command
  once and checks again every minute.
- **Kinds.** `DeviceViewModel.IsAndroid` (UDID `android://<serial>`).
  `IsExternalSource` (CoreDevice network or Android) is what the driver
  status and Start routing test. `IsAppleUsb` replaces the old
  `!IsWireless && !IsMediaCast && !IsPairedNetwork` checks for USB control.
- **Start/Stop.** `StartAsync` and `StartBackgroundSessionAsync` send
  external sources through `StartPairedNetworkSessionAsync`, which picks
  `StartAndroidMirrorAsync` for Android: external native session
  (`CreateExternalSession`, audio per the user's setting), scrcpy server via
  `AndroidCaptureFeed`, feed stored in `ExternalCapture`, 10 s first-frame
  wait, `Completion` stops the session on unplug. Stop disposes the feed
  through `DeviceSessionManager.StopAndDestroyAsync`.
- **Kept away from Apple flows.** Filter-driver inspection, USB projection
  mode and advanced USB size, identity resolution (always `Invalid`), USB /
  wireless / Bluetooth / automatic reverse control, DeviceHub (files, apps,
  metadata), Explorer mapping, key mapping, power actions, binding window,
  profile guidance and setup scans.

## Phases

1. **A: Core session.** `AndroidCaptureSession` (Annex-B to length-prefixed
   samples, SPS/PPS to a `FormatDescription`, resize and rotation on new
   config packets), `im_android_*` exports, and unit tests with recorded
   scrcpy streams as fixtures.
2. **B: ADB and feed (C#).** `AdbClient` (host protocol over TCP :5037:
   `host:track-devices`, `sync:` push, `shell:`, `forward`), Platform-Tools
   provisioning, server start/stop, `AndroidCaptureFeed`, and Android devices
   in **Sources**.
3. **C: Control.** Map the existing input routing to scrcpy control messages:
   touch, scroll, keys, text, clipboard, system buttons, and key-mapping
   profiles.
4. **D: Wi-Fi.** Pairing UI (code and QR), connect, auto-reconnect.
5. **E: Polish.** Diagnostics (encoder, codec, bitrate), recovery on
   disconnect or rotation, docs, and tests in CI.

Each phase ships through the normal pipeline: push to `main` → release → auto-update.

## Testing

Unit tests use recorded scrcpy stream fixtures (video config + frames, raw
PCM) and a fake ADB server, so CI covers parsing, decoding and session
lifecycle without a phone. Real-device checks (USB/Wi-Fi, audio, rotation,
BGMI controls) are tracked as pending in `TEST_REPORT.md` until they are run.
