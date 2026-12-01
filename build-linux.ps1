# Builds dist\All2PlayAudio-<version>-linux-x64.tar.gz: one self-contained program file plus install.sh / uninstall.sh.
# Runs on Windows (needs the .NET 10 SDK; tar is part of Windows 10/11).
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$env:PATH = "C:\Program Files\dotnet;$env:PATH"

[xml]$props = Get-Content (Join-Path $root 'src\Directory.Build.props')
$version = $props.Project.PropertyGroup.Version
$name = "all2play-audio-$version"
$stage = Join-Path $root "publish\linux\$name"
Remove-Item (Join-Path $root 'publish\linux') -Recurse -Force -ErrorAction SilentlyContinue
New-Item -ItemType Directory -Force $stage | Out-Null

Write-Host "Publish $version (linux-x64)…"
dotnet publish (Join-Path $root 'src\All2PlayAudio.Linux') -c Release -r linux-x64 --self-contained true `
    -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:DebugType=none -o $stage | Out-Host
if ($LASTEXITCODE -ne 0) { throw 'dotnet publish failed' }

# the menu icon: the 256 px picture of the Windows icon (tools\make-icon.ps1 stores PNGs in the .ico)
$ico = [IO.File]::ReadAllBytes((Join-Path $root 'src\All2PlayAudio\app.ico'))
$count = [BitConverter]::ToUInt16($ico, 4)
for ($i = 0; $i -lt $count; $i++) {
    $entry = 6 + 16 * $i
    if ($ico[$entry] -eq 0) { # width 0 = 256
        $size = [BitConverter]::ToInt32($ico, $entry + 8)
        $offset = [BitConverter]::ToInt32($ico, $entry + 12)
        [IO.File]::WriteAllBytes((Join-Path $stage 'all2play-audio.png'), $ico[$offset..($offset + $size - 1)])
    }
}

foreach ($f in 'packaging\linux\install.sh', 'packaging\linux\uninstall.sh', 'README.md', 'README.ru.md', 'LICENSE', 'THIRD-PARTY-NOTICES.md') {
    Copy-Item (Join-Path $root $f) $stage
}

New-Item -ItemType Directory -Force (Join-Path $root 'dist') | Out-Null
$archive = Join-Path $root "dist\All2PlayAudio-$version-linux-x64.tar.gz"
Remove-Item $archive -ErrorAction SilentlyContinue
tar -czf $archive -C (Join-Path $root 'publish\linux') $name
if ($LASTEXITCODE -ne 0) { throw 'tar failed' }
Write-Host "Linux: $archive"
