; Inno Setup Script for Aegis-Windows Lite (Single-File Installer)
; Uses a distinct AppId and install path so Lite can run alongside the main Falconsai build.
; Requests Administrator elevation to install under Program Files, register AegisWindowsLiteWatchdog,
; and apply hardened NTFS ACLs (Standard Users Read & Execute only on install/policy dirs).
; Includes an active-window/cooldown fail-closed uninstall guard (friction only, not administrator-proof).

#define MyAppName "Aegis-Windows Lite"
#define MyAppVersion "0.1.0-lite-alpha"
#define MyAppExeName "Aegis.DesktopGui.exe"

[Setup]
AppId={{8F64D4A0-2A9B-4C71-9E5F-AE6150000002}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
DefaultDirName={autopf}\{#MyAppName}
DefaultGroupName={#MyAppName}
PrivilegesRequired=admin
ArchitecturesInstallIn64BitMode=x64
OutputDir=..\dist
OutputBaseFilename=Aegis-Windows-Lite-Setup
Compression=lzma
SolidCompression=yes
UninstallDisplayIcon={app}\{#MyAppExeName}
SetupIconFile=..\src\DesktopGui\Assets\aegis.ico

[Files]
Source: "..\artifacts\win-x64-lite\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "Install-AegisService.ps1"; DestDir: "{app}"; Flags: ignoreversion
Source: "Uninstall-Guard.ps1"; DestDir: "{app}\packaging"; Flags: ignoreversion

[Icons]
Name: "{group}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"

[Registry]
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "AegisWindows"; ValueData: """{app}\{#MyAppExeName}"" --autostart"; Flags: uninsdeletevalue

[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "Launch {#MyAppName}"; Flags: nowait postinstall skipifsilent

[UninstallRun]
Filename: "powershell.exe"; Parameters: "-NoProfile -ExecutionPolicy Bypass -File ""{app}\Install-AegisService.ps1"" -Uninstall"; RunOnceId: "UninstallAegisWatchdog"; Flags: runhidden waituntilterminated

[Code]
procedure CurStepChanged(CurStep: TSetupStep);
var
  ResultCode: Integer;
  ScriptPath: String;
  WatchdogExe: String;
  AgentExe: String;
  HeartbeatFile: String;
  Params: String;
begin
  if CurStep = ssPostInstall then
  begin
    ScriptPath := ExpandConstant('{app}\Install-AegisService.ps1');
    WatchdogExe := ExpandConstant('{app}\Aegis.WatchdogService.exe');
    AgentExe := ExpandConstant('{app}\Aegis.DesktopGui.exe');
    HeartbeatFile := ExpandConstant('{localappdata}\AegisWindowsLite\heartbeat.json');
    Params := '-NoProfile -ExecutionPolicy Bypass -File "' + ScriptPath +
              '" -BinaryPath "' + WatchdogExe +
              '" -AgentExecutablePath "' + AgentExe +
              '" -HeartbeatPath "' + HeartbeatFile +
              '" -ApplyHardenedAcls';

    if not Exec('powershell.exe', Params, '', SW_HIDE, ewWaitUntilTerminated, ResultCode) then
    begin
      MsgBox('Aegis-Windows Lite could not launch PowerShell to install the watchdog service.' + #13#10 +
             'Check C:\ProgramData\AegisWindowsLite\install.log and re-run Install-AegisService.ps1 from an elevated PowerShell prompt.',
             mbError, MB_OK);
    end
    else if ResultCode <> 0 then
    begin
      MsgBox('Watchdog service installation returned an error (exit code ' + IntToStr(ResultCode) + ').' + #13#10 +
             'See C:\ProgramData\AegisWindowsLite\install.log for details.',
             mbError, MB_OK);
    end;
  end;
end;

function InitializeUninstall(): Boolean;
var
  ResultCode: Integer;
  GuardScript: String;
begin
  // Fail closed by default: only allow uninstall if Uninstall-Guard.ps1 exists,
  // runs cleanly, and exits with code 0.
  Result := False;
  GuardScript := ExpandConstant('{app}\packaging\Uninstall-Guard.ps1');

  if not FileExists(GuardScript) then
  begin
    MsgBox('Aegis-Windows Lite uninstall is blocked because the uninstall guard script is missing:' + #13#10 +
           GuardScript + #13#10#13#10 +
           'Reinstall Aegis-Windows Lite or perform recovery from an elevated Administrator terminal.',
           mbError, MB_OK);
  end
  else if not Exec('powershell.exe', '-NoProfile -ExecutionPolicy Bypass -File "' + GuardScript + '" -CheckOnly', '', SW_HIDE, ewWaitUntilTerminated, ResultCode) then
  begin
    MsgBox('Aegis-Windows Lite uninstall is blocked because the uninstall guard could not be executed (fail-closed).',
           mbError, MB_OK);
  end
  else if ResultCode = 0 then
  begin
    Result := True;
  end
  else
  begin
    MsgBox('Aegis-Windows Lite cannot be uninstalled while protection, an active schedule window, or a cooldown lock is in effect (guard exit code ' + IntToStr(ResultCode) + ').' + #13#10#13#10 +
           'Wait until the window/cooldown ends, or run packaging\Uninstall-Guard.ps1 -ForceAdminOverride from an elevated Administrator terminal.',
           mbError, MB_OK);
  end;
end;
