# Troubleshooting

## Installing

**Windows shows "Windows protected your PC" (SmartScreen).** Releases aren't
commercially code-signed. Click **More info → Run anyway** only if you
downloaded the file from this repository's Releases page and its SHA-256
matches `SHA256SUMS.txt`:

```powershell
Get-FileHash .\iPhoneMirror-Setup-v1.9.0-x64.exe -Algorithm SHA256
```

**The portable ZIP doesn't detect the phone.** The ZIP doesn't install
drivers. Open **Drivers** in the app (or run the installer once) to install
the USB support. Never replace the Apple parent driver with Zadig.

## USB mirroring

| Symptom | What to try |
|---|---|
| Phone not listed | Use a data cable (not a charge-only cable), unlock the phone and tap **Trust This Computer**. Then open **Drivers** and repair. |
| "Trust" prompt keeps appearing | Unlock the phone before connecting, and tap **Trust** once. Then reconnect the cable. |
| Black screen | Unlock the phone. Some apps block capture of protected video. |
| Low resolution | Check that **Settings → Projection → Render resolution limit** is **Native**. This setting only affects local drawing. |

## Audio

| Symptom | What to try |
|---|---|
| Game audio stops or sounds wrong after you turn on the in-game mic | Update to 1.9.0 or later, which reopens audio when iOS changes the format. If it persists, export diagnostics from **About**. |
| No audio in OBS | Enable **Capture Audio** on the Window Capture source, or add **Application Audio Capture** for `iPhoneMirror.exe`. Check that the **Phone only** sound option is off. |
| Echo in OBS | Remove **Desktop Audio** for the same speakers, or the app audio source. Capture it only once. |
| No sound with Bluetooth headphones on the phone | iOS sends audio to the headphones instead of the capture stream. This is an iOS limitation. |

## Updates

The app checks this repository's Releases at startup and every 6 hours.
Verified updates download automatically; installing asks for administrator
approval. Turn this off in **About → Updates**.

## Wireless (AirPlay)

Keep the PC and phone on the same network and allow iPhoneMirror through the
Windows firewall. Then choose the receiver in **Screen Mirroring**. More detail:
[user guide](docs/en/USER_GUIDE.md#wireless-airplay).

## Reporting a problem

Open **About → Diagnostics** and export the log. Look through it before you
share it publicly. Attach it to a GitHub issue, together with your phone model,
iOS version and connection type.
