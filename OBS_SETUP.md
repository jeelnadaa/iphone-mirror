# Using iPhoneMirror with OBS Studio

This guide covers the capture methods that work in the current release. A
native OBS source plugin, which would deliver video and audio directly with no
preview window, is planned. See `IMPLEMENTATION.md`, task O1.

## Video: Window Capture

1. In iPhoneMirror, start mirroring, then open the device in an
   **independent window**. That window shows only the phone screen, with no
   buttons or device list.
2. In OBS, go to **Sources → + → Window Capture**.
3. Pick the window whose title contains `iPhoneMirror` and your device name.
   With several devices, add one source per device window.
4. Set **Capture Method** to **Windows 10 (1903 and up)**. This captures the
   window correctly, including its transparent rounded corners.
5. Right-click the source and choose **Transform → Fit to screen**.
6. On a laptop with two GPUs, run OBS and iPhoneMirror on the same GPU.

### Resolution and frame rate for streaming

Window Capture records what iPhoneMirror *draws*, so two local settings in
**Settings → Projection** affect OBS:

- **Render resolution limit:** use **Native** so OBS gets the full device
  resolution. Lower values only reduce how large the preview is drawn.
- **Local rendering frame-rate limit:** keep it at **60** for gameplay.

Neither setting changes what the iPhone sends or what the built-in recorder
captures.

## Audio

iPhoneMirror plays the iPhone's sound through Windows. To get it into OBS:

- **OBS 30.1 or later:** in the Window Capture source properties, turn on
  **Capture Audio (BETA)**.
- **Or** add **Application Audio Capture (BETA)** and select
  `iPhoneMirror.exe`.

Don't also capture the same speakers through **Desktop Audio**, or you'll hear
the sound twice (echo).

OBS captures what iPhoneMirror plays, so muting or lowering the volume in
iPhoneMirror also mutes or lowers it in OBS. The built-in recorder is
different: it keeps the source audio even when the preview is muted.

The **Phone only** sound option (eligible USB sources) plays audio on the
iPhone or its headphones instead. The PC then receives no audio at all, so OBS
gets none either.

### What the phone can and can't send

- Game sound and teammate voice chat (for example in BGMI) reach the PC only
  if iOS routes them to the capture stream.
- **Your own voice is never part of the phone's output.** Add your PC
  microphone in OBS as a separate source.
- If the phone's audio goes to Bluetooth headphones, iOS stops sending it to
  the capture stream.

## Other outputs

- **Virtual camera** (Windows 11): video only. Add audio with Application
  Audio Capture as above.
- **Built-in recording and streaming** (MP4, RTMP, SRT, WHIP): use
  **Output settings** in the app. This works without OBS.

See also: [Troubleshooting](TROUBLESHOOTING.md) and the
[user guide](docs/en/USER_GUIDE.md#recording-streaming-and-obs).
