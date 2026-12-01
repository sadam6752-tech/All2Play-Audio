; Inno Setup 6 script for All2Play Audio. Built by build-installer.ps1 (which publishes the exe first and passes the
; version): ISCC /DAppVersion=x.y.z All2PlayAudio.iss

#ifndef AppVersion
  #define AppVersion "0.0.0"
#endif
#define AppName "All2Play Audio"
#define AppExe "All2PlayAudio.exe"
#define FirewallRule "All2Play Audio"
#define AppUrl "https://github.com/sadam6752-tech/All2Play-Audio"

[Setup]
; the same id as the earlier "AirPlayWin" / "WinCast Audio", so the new version replaces them
AppId={{B0337859-43A5-4B2E-B51E-63A8AF1524CF}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher=sadam6752-tech
AppPublisherURL={#AppUrl}
AppSupportURL={#AppUrl}/issues
AppUpdatesURL={#AppUrl}/releases
DefaultDirName={autopf}\All2Play Audio
UsePreviousAppDir=no
DefaultGroupName={#AppName}
UsePreviousGroup=no
DisableProgramGroupPage=yes
UninstallDisplayIcon={app}\{#AppExe}
UninstallDisplayName={#AppName}
SetupIconFile=..\src\All2PlayAudio\app.ico
LicenseFile=..\LICENSE
OutputDir=..\dist
OutputBaseFilename=All2PlayAudio-Setup-{#AppVersion}
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
; Program Files and the firewall rule need administrator rights
PrivilegesRequired=admin
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.17763
ShowLanguageDialog=auto
; HKCU/localappdata entries are meant for the user who runs the setup
UsedUserAreasWarning=no

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"
Name: "german"; MessagesFile: "compiler:Languages\German.isl"
Name: "russian"; MessagesFile: "compiler:Languages\Russian.isl"

[CustomMessages]
russian.AutostartTask=Запускать вместе с Windows
german.AutostartTask=Mit Windows starten
english.AutostartTask=Start with Windows
russian.FirewallTask=Разрешить в брандмауэре Windows (нужно для звука и поиска устройств)
german.FirewallTask=In der Windows-Firewall zulassen (nötig für Ton und Gerätesuche)
english.FirewallTask=Allow in Windows Firewall (needed for sound and device search)
russian.Other=Дополнительно:
german.Other=Zusätzlich:
english.Other=Additional:

[Tasks]
Name: "autostart"; Description: "{cm:AutostartTask}"; GroupDescription: "{cm:Other}"
Name: "firewall"; Description: "{cm:FirewallTask}"; GroupDescription: "{cm:Other}"
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[InstallDelete]
; the program under its earlier names "AirPlayWin" / "AirPlay для Windows" / "WinCast Audio"
Type: filesandordirs; Name: "{autopf}\WinCast Audio"
Type: filesandordirs; Name: "{autoprograms}\WinCast Audio"
Type: files; Name: "{autodesktop}\WinCast Audio.lnk"
Type: filesandordirs; Name: "{autopf}\AirPlayWin"
Type: filesandordirs; Name: "{localappdata}\Programs\AirPlayWin"
Type: filesandordirs; Name: "{autoprograms}\AirPlay для Windows"
Type: files; Name: "{userprograms}\AirPlay для Windows.lnk"
Type: files; Name: "{autodesktop}\AirPlay для Windows.lnk"

[Files]
Source: "..\publish\{#AppExe}"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\README.md"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\LICENSE"; DestDir: "{app}"; DestName: "LICENSE.txt"; Flags: ignoreversion
Source: "..\THIRD-PARTY-NOTICES.md"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{group}\{#AppName}"; Filename: "{app}\{#AppExe}"
Name: "{group}\{cm:UninstallProgram,{#AppName}}"; Filename: "{uninstallexe}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExe}"; Tasks: desktopicon

[Registry]
; the same value the app itself switches in its menu; the entries of earlier names go
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: none; ValueName: "AirPlayWin"; Flags: deletevalue
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: none; ValueName: "WinCastAudio"; Flags: deletevalue
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "All2PlayAudio"; ValueData: """{app}\{#AppExe}"""; Tasks: autostart; Flags: uninsdeletevalue

[Run]
Filename: "{sys}\netsh.exe"; Parameters: "advfirewall firewall delete rule name=""{#FirewallRule}"""; Flags: runhidden; Tasks: firewall
Filename: "{sys}\netsh.exe"; Parameters: "advfirewall firewall delete rule name=""AirPlayWin (AirPlay for Windows)"""; Flags: runhidden
Filename: "{sys}\netsh.exe"; Parameters: "advfirewall firewall delete rule name=""AirPlay для Windows"""; Flags: runhidden
Filename: "{sys}\netsh.exe"; Parameters: "advfirewall firewall delete rule name=""WinCast Audio"""; Flags: runhidden
Filename: "{sys}\netsh.exe"; Parameters: "advfirewall firewall add rule name=""{#FirewallRule}"" dir=in action=allow program=""{app}\{#AppExe}"" enable=yes profile=any"; Flags: runhidden; Tasks: firewall
Filename: "{app}\{#AppExe}"; Description: "{cm:LaunchProgram,{#AppName}}"; Flags: nowait postinstall skipifsilent runasoriginaluser

[UninstallRun]
Filename: "{sys}\taskkill.exe"; Parameters: "/f /im {#AppExe}"; Flags: runhidden; RunOnceId: "StopApp"
Filename: "{sys}\netsh.exe"; Parameters: "advfirewall firewall delete rule name=""{#FirewallRule}"""; Flags: runhidden; RunOnceId: "DelFirewall"

[Code]
// stop a running copy (also of the earlier name) before files are replaced
function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  ResultCode: Integer;
begin
  Exec(ExpandConstant('{sys}\taskkill.exe'), '/f /im {#AppExe}', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
  Exec(ExpandConstant('{sys}\taskkill.exe'), '/f /im AirPlayWin.exe', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
  Exec(ExpandConstant('{sys}\taskkill.exe'), '/f /im WinCastAudio.exe', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
  Sleep(500);
  Result := '';
end;
