# Builds dist\All2PlayAudio-Setup-<version>.exe: publishes the single exe, then compiles installer\All2PlayAudio.iss.
# Needs the .NET 10 SDK and Inno Setup 6 (winget install JRSoftware.InnoSetup).
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$env:PATH = "C:\Program Files\dotnet;$env:PATH"

[xml]$proj = Get-Content (Join-Path $root 'src\All2PlayAudio\All2PlayAudio.csproj')
$version = ($proj.Project.PropertyGroup | Where-Object { $_.Version } | Select-Object -First 1).Version

Write-Host "Publish $version…"
dotnet publish (Join-Path $root 'src\All2PlayAudio') -c Release -r win-x64 --self-contained true `
    -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
    -o (Join-Path $root 'publish') | Out-Host
if ($LASTEXITCODE -ne 0) { throw 'dotnet publish failed' }

$iscc = @("$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe", "$env:ProgramFiles\Inno Setup 6\ISCC.exe",
    "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe") | Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $iscc) { throw 'Inno Setup 6 not found (winget install JRSoftware.InnoSetup)' }

& $iscc "/DAppVersion=$version" (Join-Path $root 'installer\All2PlayAudio.iss') | Out-Host
if ($LASTEXITCODE -ne 0) { throw 'ISCC failed' }
Write-Host "Setup: $(Join-Path $root "dist\All2PlayAudio-Setup-$version.exe")"
