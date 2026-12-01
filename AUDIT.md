# iPhoneMirror upgrade audit

Audit date: 2026-12-01. Baseline: upstream `RayrenSX/iPhoneMirror` `main` at
`6ad1317` (v1.8.5-pre7 local preview, GPL-3.0-only).

This audit was done by reading the source, upstream docs, issues and pull
requests. **No measurements were taken.** The audit machine has no Windows
build toolchain (Visual Studio C++, .NET 10 SDK, CMake, MSYS2) and no iPhone
attached. Performance numbers quoted below come from upstream documentation
and are labelled as such.

## 1. Summary

iPhoneMirror is already a mature, actively maintained project. Most items in
the upgrade brief already exist in some form: hardware decoding, a D3D11
flip-model renderer, event-driven WASAPI, bounded queues, multi-device
sessions, tray mode, recording/streaming, a virtual camera, an installer and
pinned CI. A rewrite would lose more than it gains. The upgrade should fix
specific defects, close real gaps (mainly native OBS delivery and
diagnostics) and polish the UI. It should not replace working subsystems.

## 2. Architecture (as found)

| Layer | Implementation | Location |
|---|---|---|
| USB discovery / usbmux | Apple Mobile Device Service `:27015`, lockdown | `src/Core/src/Device`, `Transport/UsbMuxClient.cpp` |
| USB QuickTime transport | Per-device libusb0 filter on interface 0x2A, bulk I/O | `Transport/LibUsb0Transport.cpp`, `QtUsbTransport.cpp` |
| Protocol | QuickTime packet framer, session state machine, CMSampleBuffer/plist parsing | `src/Core/src/Protocol`, `Media/CoreMedia.cpp` |
| Video decode | Media Foundation (Auto / hardware-preferred / software), bundled FFmpeg for AVC 4:4:4 | `Media/MediaFoundationDecoder.cpp`, `BundledH264Decoder.cpp` |
| Render | D3D11 NV12/P010 → shader → flip-model swapchain (main) / DirectComposition (detached windows) | `Renderer/D3D11PreviewRenderer.cpp` |
| Audio | Bounded PCM ring → MMCSS "Pro Audio" thread → `IAudioClient3` shared, event-driven | `Audio/WasapiRenderer.cpp` |
| Wireless | AirPlay/DLNA host process + optional UxPlay host, named-pipe IPC | `src/WirelessHost`, `src/UxPlayHost` |
| Outputs | FFmpeg 8.1.2 MP4/RTMP/SRT/WHIP; Windows 11 MF virtual camera; OBS via Window Capture + Application Audio Capture | `src/App/Services`, `src/VirtualCamera` |
| UI | WPF (.NET 10), WPF-UI, shared design tokens, 5 languages | `src/App`, `src/SharedUI` |
| Automation | Local HTTP API, Python SDK, stdio MCP | `src/App/Services/Automation`, `sdk/` |
| Packaging | Inno Setup installer, portable ZIP, SBOM, SHA-256 manifest, GitHub Actions with SHA-pinned actions | `installer/`, `build.ps1`, `.github/workflows` |

## 3. Existing optimisations (keep these)

- Decoder and renderer are separate stages, with a **2-frame decoded mailbox**
  that skips to the newest complete frame. Slow presentation cannot block USB.
- The compressed video queue has explicit overflow handling: it drops until the
  next keyframe and resets the decoder on recovery. Reference frames are never
  half-dropped.
- `MF_MT_VIDEO_NO_FRAME_ORDERING`, a non-blocking flip `Present`, and a
  separate render cap so local scaling does not change capture or decode size.
- Event-driven `IAudioClient3` with MMCSS, an adaptive jitter reserve sized
  from the observed packet and endpoint sizes, bounded catch-up, and
  click-free gain ramps. Upstream recorded 0 underruns across 4.7 M frames in
  a 98-second real-device session (upstream data, not re-measured).
- Native-resolution negotiation, with protocol modes documented in
  `docs/PROTOCOL.md`.
- Per-device sessions and renderers. Detached windows never share a renderer.

## 4. Defects and bottlenecks found

| # | Finding | Impact | Status |
|---|---|---|---|
| A1 | `CaptureSession` creates the WASAPI renderer once, from the **first** audio format, and never recreates it. iOS can change the capture PCM format mid-session, for example when a game such as BGMI opens the microphone and switches to a voice-processing audio session. Later packets are then played at the wrong rate, or dropped as "malformed" when the frame size changes. If the first initialization failed, audio stayed disabled for the rest of the session. | Wrong-speed, silent or broken game audio after the mic is enabled. This plausibly contributes to upstream issue #83 (BGMI + mic). | **Fixed**: the renderer is reopened on any PCM layout change, and initialization is retried for a new format. |
| A2 | `WasapiRenderer::enqueue` logged **every** malformed packet on the USB producer thread (~47/s). The logger flushes to disk every 64 lines on the caller's thread. | Disk I/O on the capture thread and log flooding during format mismatch. | **Fixed**: logs the first 3, then every 500th. |
| V1 | Hardware-decoded frames are read back to the CPU and re-uploaded to the preview device. This was a deliberate choice to avoid cross-device keyed-mutex stalls on rotation. At 2160p60 that is roughly 0.75 GB/s each way. | CPU/PCIe cost at 4K. Main candidate for a same-device zero-copy path. | Planned (P2), behind a setting with automatic fallback. |
| V2 | Each audio packet is copied into `audio_output_queue_` even when no recording or stream consumes it. | About 190 KB/s. Negligible. | Not worth changing (documented). |
| O1 | OBS integration is limited to Window Capture and Application Audio Capture. There is no native source plugin, no shared texture, and no headless delivery. The preview window must exist and be composited. | Extra composition, a dependency on window visibility, and no per-device audio source in OBS. | Planned (P1): native OBS source plugin. |
| O2 | The virtual camera publishes video only. | Users need a separate audio source. | Documented. Covered by O1. |
| D1 | Diagnostics expose source FPS, frame counts, audio rate/channels and WASAPI stats, but there is no single panel separating source, decode, render and output rates. | Hard to tell source degradation from local rendering limits. | Planned (P1). |
| U1 | 111 of about 480 interactive controls had a tooltip. Icon-only and settings controls were often unexplained. | Accessibility and discoverability. | **Fixed (infrastructure)**: an auto-tooltip service covers every control from its localized accessible name and help text. Descriptive tooltips for key controls are planned. |
| U2 | The interface font was Segoe UI. The user asked for Satoshi. | Design. | **Done (pending build)**: Satoshi is embedded at build time, with per-glyph fallback for CJK. |
| L1 | `App.xaml` loads `Strings.zh-CN.xaml` as the design-time base dictionary. At runtime the language follows the OS and falls back to English. Some native status strings are Chinese literals used as internal keys (e.g. `L"投屏中"`). | No user-visible issue was found, but these keys look like untranslated text. | Planned (P3): replace with ASCII keys while keeping mapping compatibility. |

## 5. Gaming audio (BGMI) — limits imposed by iOS

- USB capture exposes only what iOS sends in QuickTime `EAT!` packets.
  Normally that is 48 kHz, 16-bit, stereo PCM.
- When an app opens the microphone, iOS may change the output format or route
  (see A1). Teammate voice chat is carried in the game's own audio output and
  is captured only if iOS routes it to the capture stream.
- **Your own microphone voice is not part of the device output** and cannot
  be captured from the phone. Use a PC microphone in OBS.
- With the "Phone only" audio route (v1.8.5-pre7), audio plays on the device
  or AirPods and is not available to the PC. That is an iOS routing
  limitation, not a bug.
- Bluetooth headphones on the phone take the audio route away from capture.
  Wired headphones behave the same on most devices. This needs verification
  per model.

## 6. Security and licensing notes

- The upstream code already has hardening: elevation path locks, signed-update
  hash checks, SBOM generation, SHA-pinned Actions and a `SECURITY.md`.
  Protocol parsers (`Plist.cpp`, `QuickTimePacket.cpp`, `CoreMedia.cpp`)
  were spot-read and use bounds-checked spans. A full fuzzing pass has **not**
  been done and is planned.
- The licence is GPL-3.0-only. FFmpeg, libusb-win32, UxPlay and the other
  dependencies are listed in `THIRD_PARTY_NOTICES.md`.
- **Satoshi font**: ITF Free Font License v2.0 (Fontshare, closed source). It
  permits embedding in desktop applications. It forbids redistributing the
  font files through a public repository, modifying or subsetting them, and
  converting their format. The font is therefore **not committed**:
  `scripts/fetch_satoshi_font.ps1` downloads it at build time into
  git-ignored `dist/fonts/Satoshi`, and it is compiled unchanged into the
  application assembly. Builds without it fall back to Segoe UI.
- Apple components (Apple Mobile Device Support) are not redistributed. The
  existing installer flow stays as it is.

## 7. Baseline measurements

None were taken in this environment. Measuring needs a Windows build and a
physical iPhone. See `IMPLEMENTATION.md`, task T0.
