# All2Play Audio

Stream the sound of your Windows PC to AirPlay speakers and receivers on your network — all of it, or only the
programs you choose (Spotify, Firefox, …) while the rest stays on the PC.

A small tray app, no driver. Works with AirPlay 1 (RAOP) and AirPlay 2 receivers, several at once and in sync.

[Русская версия](README.ru.md)

> AirPlay is a trademark of Apple Inc. All2Play Audio is an independent project, not affiliated with Apple.

## Features

- Finds AirPlay receivers on the local network (own mDNS implementation)
- AirPlay 1 (RSA/AES) and AirPlay 2 (transient pairing, ChaCha20-Poly1305), chosen automatically and remembered
- Several receivers at the same time, playing in sync
- **Sound source**: everything Windows plays, or only selected programs. Selected programs can be moved to an unused
  output (e.g. S/PDIF or the HDMI of a monitor) while streaming, so they are heard only on the speakers and system
  sounds stay on the PC
- AirPlay volume slider, optional muting of the PC while streaming
- Reconnects to the last receivers on start; reconnects a receiver that stops playing by itself
- Interface in English, German and Russian

## Requirements

- Windows 10 version 2004 or newer, Windows 11 (64 bit)
- Receivers with AirPlay 1, or AirPlay 2 receivers that accept "transient" pairing (most speakers and AV receivers;
  on an Apple TV set *AirPlay → Allow access: Everyone*). Receivers that need a HomeKit login are not supported.

## Install

Download `All2PlayAudio-Setup-<version>.exe` from [Releases](../../releases) and run it. The setup installs to
`C:\Program Files\All2Play Audio`, can start the app with Windows and adds a Windows Firewall rule (needed for the
sound and for finding devices).

The exe is not code-signed, so Windows SmartScreen may warn on the first start (*More info → Run anyway*).

Silent install: `All2PlayAudio-Setup-<version>.exe /VERYSILENT /TASKS="autostart,firewall"`

## Use

Click the tray icon (left or right button) and choose a receiver; click it again to stop. In the menu:

- **AirPlay volume** — the volume on the receivers. Leave the player in the program at 100 % and set the volume here.
- **Sound source** — all sound, or selected programs (programs that are playing are listed). *Output that can be
  sacrificed* is the unused output the selected programs are moved to while streaming (it is muted meanwhile).
- **Settings** — mute this PC while streaming, reconnect on start, reconnect a device that stops by itself, start
  with Windows, language, verbose log, open log, forget passwords.

Settings and log: `%APPDATA%\All2PlayAudio` (the log starts new on each start and is limited to 2 × 5 MB).

## Build

Needs the .NET 10 SDK and, for the setup, Inno Setup 6:

```powershell
winget install Microsoft.DotNet.SDK.10
winget install JRSoftware.InnoSetup
.\build-installer.ps1          # → dist\All2PlayAudio-Setup-<version>.exe
```

The icon is made by `tools\make-icon.ps1`.

## How it works

| Part | Files |
|---|---|
| Device discovery (mDNS `_raop._tcp`) | `Discovery/MdnsBrowser.cs`, `DnsMessage.cs` |
| Capture of all sound (WASAPI loopback, follows the default device), 44.1 kHz | `Audio/LoopbackSource.cs`, `JitterBuffer.cs` |
| Capture of single programs (process loopback) and moving them to another output | `Audio/AppsSource.cs`, `ProcessLoopback.cs`, `AppRouting.cs` |
| Pacing: one ALAC frame every 352 samples to all receivers with the same RTP time | `Streamer.cs` |
| AirPlay 1: RTSP, RTP, RSA/AES, sync, timing, resending lost packets | `Raop/RaopSession.cs`, `RaopCrypto.cs`, `RtspClient.cs` |
| AirPlay 2: SRP pairing, encrypted RTSP, binary plists, event channel, "now playing" | `Raop/Srp.cs`, `HapStream.cs`, `BinaryPlist.cs`, `Tlv8.cs` |

The AirPlay buffer gives about 2 seconds of delay: fine for music, but the sound of a video lags behind.

Moving single programs to another output uses an undocumented Windows interface (the same one the volume mixer of
Windows and EarTrumpet use); a Windows update may change it.

## Test and diagnostics

```powershell
All2PlayAudio.exe --list 5                          # devices found → log-test.txt
All2PlayAudio.exe --test "Device name" 8              # 8 s of a 441 Hz tone
All2PlayAudio.exe --test 192.168.1.20:7000 8 loopback # the sound of Windows to an address
```

`tools/test-receiver.js` runs the `RaopReceiver` of the ioBroker.airplay-receiver adapter as a test receiver and
checks that a test tone arrives without gaps (`node test-receiver.js <path of ioBroker.airplay-receiver>`).

## License

[MIT](LICENSE). Third-party software: [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).
