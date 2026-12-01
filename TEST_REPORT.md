# Test report: 1.9.0

Environment: Windows 11 Pro 10.0.26200 x64, VS Build Tools 2026 (MSVC 14.52),
.NET SDK 10.0.404, Python 3.13.17, MSYS2 UCRT64. **No iPhone or iPad was
connected.** Every device-dependent check below is therefore **pending**,
not passed.

## Automated: passed

| Suite | Result |
|---|---|
| Native CTest (protocol, WASAPI layout and format change, decoder fallback, USB policies, wireless host, virtual camera) | 25/25 passed |
| USB bridge (Python) | 870 tests OK, 2 skipped |
| App logic tests | Passed |
| App runtime UI tests (run on their own) | Passed |
| Window catalog review (38 window types × light/dark, corners, compositor, **font audit**) | 440 checks, 0 failures |
| Localization verification (5 languages, App and Driver) | Passed |
| Android sources (device factory, labels, status, Apple-flow predicates and routing contracts) | Passed (logic tests) |
| Release packaging (Setup, ZIP, SHA-256) | Produced; version 1.9.0 and update repository verified in the binaries |

### Flaky under load

When the runtime UI suite ran inside `build.ps1` while the machine was busy,
two different timing-sensitive tests failed on separate runs: a Hong Kong
localization switch (caused by an outdated font expectation, now fixed) and
an HTTP media-cast backend replacement check. The full suite passed when run
on its own. This is recorded rather than hidden. Hosted CI skips this
interactive suite by design.

## Pending: physical devices or environments not available

- USB mirroring on Lightning and USB-C iPhones and on iPads; iOS version matrix
- BGMI: microphone on/off during 4K USB mirroring (verifies the audio
  format-change fix), directional audio, teammate voice, headphone routing
- AirPlay mirroring, multiple simultaneous devices, reconnection,
  sleep/resume
- OBS 30+ Window Capture and Application Audio Capture
- Recording, streaming and virtual camera with a live source
- 8-hour soak; latency and A/V sync measurements
- NVIDIA / AMD / Intel GPU matrix; Windows 10
- Installer: clean-VM install, upgrade from 1.8.x, uninstall
- Auto-update end to end (needs two published releases)
- Android over USB: phone appears in Sources, "Allow USB debugging" prompt,
  Start shows the screen and plays audio (Android 11+), rotation, unplug
  stops the session, independent windows/recording/OBS with an Android
  source. ADB was not installed and no Android phone was connected on the
  test machine.
