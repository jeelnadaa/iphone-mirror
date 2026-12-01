# Performance

## Status

**No new performance measurements have been taken.** Measuring needs a
physical iPhone, which was not available when 1.9.0 was built. This page does
not claim latency, frame-rate or CPU/GPU improvements that haven't been
measured.

## Upstream baseline (recorded by upstream, not re-measured)

- USB audio: `IAudioClient3` with a 480-frame engine period and a 1056-frame
  endpoint buffer. A 98-second real-device session submitted 4,704,096 audio
  frames with 0 sustained underruns (`docs/WASAPI_AUDIO.md`).
- Video: hardware-preferred Media Foundation decoding, a 2-frame decoded
  mailbox, and non-blocking flip-model presentation (`docs/D3D11_RENDERING.md`).

## Changes in 1.9.0 that affect resource use

| Change | Expected effect | Measured? |
|---|---|---|
| Flat cards with no `DropShadowEffect` (each one forces an offscreen render pass in WPF) | Less WPF composition work in the main window and dialogs | No |
| Malformed-audio logging rate-limited on the USB thread | No disk I/O bursts during an audio format mismatch | No (logic covered by unit test) |
| Audio reopened on format change | Correct playback after an in-game microphone toggle; no effect on steady-state cost | Device test pending |

## How to measure (planned)

1. Record a `--live-record` fixture session (see `src/App.Runtime.Tests`) at
   native resolution.
2. Capture source FPS, decode FPS, render FPS and audio underruns from the
   diagnostics log over 10 minutes, then over an 8-hour soak.
3. Compare CPU/GPU use with Window Capture against the planned native OBS
   source, with the preview open and closed.
