# All2Play Audio

Stream the sound of your computer to AirPlay speakers and receivers on your network — all of it, or only the
programs you choose (Spotify, Firefox, …) while the rest stays on the computer. For **Windows** and **Linux**.

A small tray app, no driver. Works with AirPlay 1 (RAOP) and AirPlay 2 receivers, several at once and in sync.

[Русская версия](README.ru.md)

> AirPlay is a trademark of Apple Inc. All2Play Audio is an independent project, not affiliated with Apple.

## Features

- Finds AirPlay receivers on the local network (own mDNS implementation)
- AirPlay 1 (RSA/AES) and AirPlay 2 (transient pairing, ChaCha20-Poly1305), chosen automatically and remembered
- Several receivers at the same time, playing in sync
- **Sound source**: everything the computer plays, or only selected programs, which are then heard on the AirPlay
  speakers only while system sounds stay on the computer
  - Windows: the selected programs are moved to an unused output (e.g. S/PDIF or the HDMI of a monitor) while
    streaming
  - Linux: a virtual output **All2Play** appears in the sound settings; whatever is sent there goes to AirPlay
- AirPlay volume, optional muting of the computer while streaming
- Reconnects to the last receivers on start; reconnects a receiver that stops playing by itself
- Interface in English, German and Russian

## Requirements

- **Windows** 10 version 2004 or newer, Windows 11 (64 bit)
- **Linux** x64 or arm64 (e.g. Raspberry Pi 4/5 with a desktop) with PulseAudio or PipeWire and a tray that shows
  StatusNotifier icons (Linux Mint, Ubuntu, Debian, KDE, XFCE; on GNOME the *AppIndicator* extension), plus
  `pactl` / `parec` — the installers check and install these
- Receivers with AirPlay 1, or AirPlay 2 receivers that accept "transient" pairing (most speakers and AV receivers;
  on an Apple TV set *AirPlay → Allow access: Everyone*). Receivers that need a HomeKit login are not supported.

## Install

### Windows

Download `All2PlayAudio-Setup-<version>.exe` from [Releases](../../releases) and run it. The setup installs to
`C:\Program Files\All2Play Audio`, can start the app with Windows and adds a Windows Firewall rule (needed for the
sound and for finding devices).

The exe is not code-signed, so Windows SmartScreen may warn on the first start (*More info → Run anyway*).

Silent install: `All2PlayAudio-Setup-<version>.exe /VERYSILENT /TASKS="autostart,firewall"`

### Linux: Debian, Ubuntu, Mint, Kali, Raspberry Pi OS

Download `all2play-audio_<version>_amd64.deb` (or `_arm64.deb` for ARM) from [Releases](../../releases), then:

```sh
sudo apt install ./all2play-audio_*_amd64.deb
```

`apt` installs `pulseaudio-utils` with it. The program is then in the menu (*All2Play Audio*) and in `/usr/bin`.
Removal: `sudo apt remove all2play-audio`.

### Linux: any other distribution

Download `All2PlayAudio-<version>-linux-x64.tar.gz` (or `-linux-arm64`) from [Releases](../../releases), then:

```sh
tar -xzf All2PlayAudio-*-linux-*.tar.gz
sh all2play-audio-*/install.sh
```

The script recognises the distribution (Debian/Ubuntu, Fedora, Arch, openSUSE families), offers to install what is
missing (`pactl` / `parec`, `notify-send`, on GNOME the AppIndicator extension for the tray icon) and installs the
program for the current user to `~/.local/opt/all2play-audio` with a menu entry, then starts it.
Removal: `sh ~/.local/opt/all2play-audio/uninstall.sh` (`--purge` also removes the settings).

If the firewall `ufw` is switched on, allow the local network, e.g. `sudo ufw allow from 192.168.0.0/16`.

## Use

Click the tray icon and choose a receiver; click it again to stop. In the menu:

- **AirPlay volume** — the volume on the receivers. Leave the player in the program at 100 % and set the volume here.
- **Sound source**
  - Windows: all sound, or selected programs (programs that are playing are listed). *Output that can be
    sacrificed* is the unused output the selected programs are moved to while streaming (it is muted meanwhile).
  - Linux: all sound, or selected programs: tick them in the menu and while streaming they play on the output
    **All2Play** (AirPlay only). A program can also be sent there by hand in `pavucontrol`.
- **Settings** — mute this computer while streaming, reconnect on start, reconnect a device that stops by itself,
  start with the system, language, verbose log, open log, forget passwords.

Settings and log: `%APPDATA%\All2PlayAudio` on Windows, `~/.config/All2PlayAudio` on Linux (the log starts new on
each start and is limited to 2 × 5 MB).

## Build

Needs the .NET 10 SDK; the Windows setup also Inno Setup 6. Both packages are built on Windows:

```powershell
winget install Microsoft.DotNet.SDK.10
winget install JRSoftware.InnoSetup
.\build-installer.ps1          # → dist\All2PlayAudio-Setup-<version>.exe
.\build-linux.ps1              # → dist\*.tar.gz and dist\*.deb for x64 and arm64 (needs PowerShell 7)
```

The icon is made by `tools\make-icon.ps1`. The version for both is in `src\Directory.Build.props`.

## How it works

| Part | Files |
|---|---|
| Shared by both: devices, connecting, reconnecting | `src/All2Play.Core/StreamController.cs` |
| Device discovery (mDNS `_raop._tcp`) | `src/All2Play.Core/Discovery/` |
| Pacing: one ALAC frame every 352 samples to all receivers with the same RTP time | `src/All2Play.Core/Streamer.cs` |
| AirPlay 1: RTSP, RTP, RSA/AES, sync, timing, resending lost packets | `src/All2Play.Core/Raop/RaopSession.cs`, `RaopCrypto.cs`, `RtspClient.cs` |
| AirPlay 2: SRP pairing, encrypted RTSP, binary plists, event channel, "now playing" | `src/All2Play.Core/Raop/Srp.cs`, `HapStream.cs`, `BinaryPlist.cs`, `Tlv8.cs` |
| Windows: tray (WinForms), WASAPI loopback, process loopback, moving programs to another output | `src/All2PlayAudio/` |
| Linux: tray (Avalonia), capture with `parec`, the virtual output via `pactl` | `src/All2PlayAudio.Linux/` |

The AirPlay buffer gives about 2 seconds of delay: fine for music, but the sound of a video lags behind.

On Windows, moving single programs to another output uses an undocumented Windows interface (the same one the volume
mixer of Windows and EarTrumpet use); a Windows update may change it.

## Test and diagnostics (Windows)

```powershell
All2PlayAudio.exe --list 5                          # devices found → log-test.txt
All2PlayAudio.exe --test "Device name" 8              # 8 s of a 441 Hz tone
All2PlayAudio.exe --test 192.168.1.20:7000 8 loopback # the sound of Windows to an address
```

`tools/test-receiver.js` runs the `RaopReceiver` of the ioBroker.airplay-receiver adapter as a test receiver and
checks that a test tone arrives without gaps (`node test-receiver.js <path of ioBroker.airplay-receiver>`).

## License

[MIT](LICENSE). Third-party software: [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).
