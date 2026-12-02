#Requires -Version 7.2
# Builds the Linux packages for x64 and arm64 (Raspberry Pi 4/5 with a desktop), all on Windows:
#   dist\All2PlayAudio-<version>-linux-<arch>.tar.gz   any distribution: tar -xzf …, sh all2play-audio-<version>/install.sh
#   dist\all2play-audio_<version>_<debarch>.deb         Debian, Ubuntu, Mint, Kali, Raspberry Pi OS: sudo apt install ./….deb
# Needs the .NET 10 SDK and PowerShell 7 (the archives are written with System.Formats.Tar, so the program and the
# scripts get their Unix permissions, which tar on Windows cannot set).
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$env:PATH = "C:\Program Files\dotnet;$env:PATH"

[xml]$props = Get-Content (Join-Path $root 'src\Directory.Build.props')
$version = $props.Project.PropertyGroup.Version
$dist = Join-Path $root 'dist'
New-Item -ItemType Directory -Force $dist | Out-Null
$now = [DateTimeOffset]::UtcNow

# ------------------------------------------------------------------ archive helpers

$modeDir = [IO.UnixFileMode]0x1ED   # 0755
$modeExe = [IO.UnixFileMode]0x1ED   # 0755
$modeFile = [IO.UnixFileMode]0x1A4  # 0644

function New-TarGz([string]$path) {
    $fs = [IO.File]::Create($path)
    $gz = [IO.Compression.GZipStream]::new($fs, [IO.Compression.CompressionLevel]::Optimal)
    [Formats.Tar.TarWriter]::new($gz, [Formats.Tar.TarEntryFormat]::Gnu, $false)
}

function Add-TarDir($tar, [string]$name) {
    $e = [Formats.Tar.GnuTarEntry]::new([Formats.Tar.TarEntryType]::Directory, $name.TrimEnd('/') + '/')
    $e.Mode = $modeDir; $e.ModificationTime = $now; $e.UserName = 'root'; $e.GroupName = 'root'
    $tar.WriteEntry($e)
}

function Add-TarFile($tar, [string]$name, [string]$source, [IO.UnixFileMode]$mode) {
    $e = [Formats.Tar.GnuTarEntry]::new([Formats.Tar.TarEntryType]::RegularFile, $name)
    $e.Mode = $mode; $e.ModificationTime = $now; $e.UserName = 'root'; $e.GroupName = 'root'
    $data = [IO.File]::OpenRead($source)
    try { $e.DataStream = $data; $tar.WriteEntry($e) } finally { $data.Dispose() }
}

function Add-TarText($tar, [string]$name, [string]$text, [IO.UnixFileMode]$mode) {
    $e = [Formats.Tar.GnuTarEntry]::new([Formats.Tar.TarEntryType]::RegularFile, $name)
    $e.Mode = $mode; $e.ModificationTime = $now; $e.UserName = 'root'; $e.GroupName = 'root'
    $e.DataStream = [IO.MemoryStream]::new([Text.UTF8Encoding]::new($false).GetBytes($text.Replace("`r`n", "`n")))
    $tar.WriteEntry($e)
}

function Add-TarLink($tar, [string]$name, [string]$target) {
    $e = [Formats.Tar.GnuTarEntry]::new([Formats.Tar.TarEntryType]::SymbolicLink, $name)
    $e.LinkName = $target; $e.Mode = [IO.UnixFileMode]0x1FF; $e.ModificationTime = $now
    $e.UserName = 'root'; $e.GroupName = 'root'
    $tar.WriteEntry($e)
}

# a .deb is an "ar" archive: debian-binary, control.tar.gz, data.tar.gz
function Write-Ar([string]$path, [object[]]$members) {
    $out = [IO.File]::Create($path)
    try {
        $ascii = [Text.Encoding]::ASCII
        $magic = $ascii.GetBytes("!<arch>`n"); $out.Write($magic, 0, $magic.Length)
        $stamp = [string]$now.ToUnixTimeSeconds()
        foreach ($m in $members) {
            $bytes = $m.Bytes
            $header = $m.Name.PadRight(16) + $stamp.PadRight(12) + '0'.PadRight(6) + '0'.PadRight(6) +
                '100644'.PadRight(8) + ([string]$bytes.Length).PadRight(10) + "``" + "`n"
            $h = $ascii.GetBytes($header); $out.Write($h, 0, $h.Length)
            $out.Write($bytes, 0, $bytes.Length)
            if ($bytes.Length % 2 -eq 1) { $out.WriteByte(10) }
        }
    } finally { $out.Dispose() }
}

# ------------------------------------------------------------------ build per processor

$targets = @(
    @{ Rid = 'linux-x64'; Machine = 'x86_64'; Deb = 'amd64' },
    @{ Rid = 'linux-arm64'; Machine = 'aarch64'; Deb = 'arm64' }
)

# the menu icon: the 256 px picture of the Windows icon (tools\make-icon.ps1 stores PNGs in the .ico)
$ico = [IO.File]::ReadAllBytes((Join-Path $root 'src\All2PlayAudio\app.ico'))
$iconPng = Join-Path $root 'publish\all2play-audio.png'
New-Item -ItemType Directory -Force (Join-Path $root 'publish') | Out-Null
for ($i = 0; $i -lt [BitConverter]::ToUInt16($ico, 4); $i++) {
    $entry = 6 + 16 * $i
    if ($ico[$entry] -eq 0) { # width 0 = 256
        $size = [BitConverter]::ToInt32($ico, $entry + 8); $offset = [BitConverter]::ToInt32($ico, $entry + 12)
        [IO.File]::WriteAllBytes($iconPng, $ico[$offset..($offset + $size - 1)])
    }
}

$docs = 'README.md', 'README.ru.md', 'LICENSE', 'THIRD-PARTY-NOTICES.md'
$desktopEntry = @"
[Desktop Entry]
Type=Application
Name=All2Play Audio
Comment=Stream the sound of this computer to AirPlay speakers
Exec=/usr/bin/all2play-audio
Icon=all2play-audio
Terminal=false
Categories=AudioVideo;Audio;
"@

foreach ($t in $targets) {
    $rid = $t.Rid
    $out = Join-Path $root "publish\$rid"
    Remove-Item $out -Recurse -Force -ErrorAction SilentlyContinue
    Write-Host "Publish $version ($rid)…"
    dotnet publish (Join-Path $root 'src\All2PlayAudio.Linux') -c Release -r $rid --self-contained true `
        -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
        -p:DebugType=none -o $out | Out-Host
    if ($LASTEXITCODE -ne 0) { throw "dotnet publish $rid failed" }
    $exe = Join-Path $out 'all2play-audio'

    # --- tar.gz with install.sh (any distribution, per user)
    $name = "all2play-audio-$version"
    $archive = Join-Path $dist "All2PlayAudio-$version-$rid.tar.gz"
    $tar = New-TarGz $archive
    Add-TarDir $tar $name
    Add-TarFile $tar "$name/all2play-audio" $exe $modeExe
    Add-TarFile $tar "$name/all2play-audio.png" $iconPng $modeFile
    Add-TarText $tar "$name/ARCH" "$($t.Machine)`n" $modeFile
    Add-TarText $tar "$name/install.sh" (Get-Content (Join-Path $root 'packaging\linux\install.sh') -Raw) $modeExe
    Add-TarText $tar "$name/uninstall.sh" (Get-Content (Join-Path $root 'packaging\linux\uninstall.sh') -Raw) $modeExe
    foreach ($d in $docs) { Add-TarFile $tar "$name/$d" (Join-Path $root $d) $modeFile }
    $tar.Dispose()
    Write-Host "Linux: $archive"

    # --- .deb (Debian family, system wide)
    $dataPath = Join-Path $out 'data.tar.gz'
    $tar = New-TarGz $dataPath
    foreach ($dir in './', './usr/', './usr/bin/', './usr/lib/', './usr/lib/all2play-audio/', './usr/share/',
        './usr/share/applications/', './usr/share/icons/', './usr/share/icons/hicolor/',
        './usr/share/icons/hicolor/256x256/', './usr/share/icons/hicolor/256x256/apps/', './usr/share/doc/',
        './usr/share/doc/all2play-audio/') { Add-TarDir $tar $dir }
    Add-TarFile $tar './usr/lib/all2play-audio/all2play-audio' $exe $modeExe
    Add-TarLink $tar './usr/bin/all2play-audio' '../lib/all2play-audio/all2play-audio'
    Add-TarText $tar './usr/share/applications/all2play-audio.desktop' $desktopEntry $modeFile
    Add-TarFile $tar './usr/share/icons/hicolor/256x256/apps/all2play-audio.png' $iconPng $modeFile
    # machine-readable copyright file: the licence text indented, empty lines as " ."
    $licence = ((Get-Content (Join-Path $root 'LICENSE')) | ForEach-Object { if ($_.Trim()) { " $($_.TrimEnd())" } else { ' .' } }) -join "`n"
    $copyright = "Format: https://www.debian.org/doc/packaging-manuals/copyright-format/1.0/`n" +
        "Upstream-Name: All2Play Audio`nSource: https://github.com/sadam6752-tech/All2Play-Audio`n`n" +
        "Files: *`nCopyright: 2026 sadam6752-tech`nLicense: MIT`n$licence`n`n" +
        (Get-Content (Join-Path $root 'THIRD-PARTY-NOTICES.md') -Raw)
    Add-TarText $tar './usr/share/doc/all2play-audio/copyright' $copyright $modeFile
    Add-TarFile $tar './usr/share/doc/all2play-audio/README.md' (Join-Path $root 'README.md') $modeFile
    $tar.Dispose()

    $installedKb = [math]::Ceiling(((Get-Item $exe).Length + (Get-Item $iconPng).Length + 20000) / 1024)
    $control = @"
Package: all2play-audio
Version: $version
Architecture: $($t.Deb)
Maintainer: sadam6752-tech <263074434+sadam6752-tech@users.noreply.github.com>
Installed-Size: $installedKb
Depends: pulseaudio-utils, libc6
Recommends: libnotify-bin, pavucontrol
Suggests: gnome-shell-extension-appindicator
Section: sound
Priority: optional
Homepage: https://github.com/sadam6752-tech/All2Play-Audio
Description: stream the sound of this computer to AirPlay speakers
 Tray app that sends all sound, or only selected programs, to AirPlay 1 and
 AirPlay 2 receivers on the local network, several at once and in sync.
 Works with PulseAudio and PipeWire; adds a virtual output "All2Play".
 .
 AirPlay is a trademark of Apple Inc.; this project is not affiliated with Apple.

"@
    # the running copy of each user ends on removal (it removes its virtual output itself)
    $prerm = "#!/bin/sh`nset -e`nif [ `"`$1`" = remove ]; then pkill -x all2play-audio 2>/dev/null || true; fi`nexit 0`n"
    $controlPath = Join-Path $out 'control.tar.gz'
    $tar = New-TarGz $controlPath
    Add-TarDir $tar './'
    Add-TarText $tar './control' $control $modeFile
    Add-TarText $tar './prerm' $prerm $modeExe
    $tar.Dispose()

    $deb = Join-Path $dist "all2play-audio_${version}_$($t.Deb).deb"
    Write-Ar $deb @(
        @{ Name = 'debian-binary'; Bytes = [Text.Encoding]::ASCII.GetBytes("2.0`n") },
        @{ Name = 'control.tar.gz'; Bytes = [IO.File]::ReadAllBytes($controlPath) },
        @{ Name = 'data.tar.gz'; Bytes = [IO.File]::ReadAllBytes($dataPath) }
    )
    Write-Host "Debian: $deb"
}
