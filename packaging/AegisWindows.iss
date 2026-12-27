; Inno Setup Script for Aegis-Windows Lite (Single-File Installer)
; Uses a distinct AppId and install path so Lite can run alongside the main Falconsai build.
; Requests Administrator elevation to install under Program Files, register AegisWindowsLiteWatchdog,
; and apply hardened NTFS ACLs (Standard Users Read & Execute only on install/policy dirs).
; Includes an active-window uninstall guard (friction only, not administrator-proof).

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

[Files]
Source: "..\artifacts\win-x64-lite\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "Install-AegisService.ps1"; DestDir: "{app}"; Flags: ignoreversion
Source: "Uninstall-Guard.ps1"; DestDir: "{app}\packaging"; Flags: ignoreversion

[Icons]
Name: "{group}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"

[Run]
; Caveat: {localappdata} resolves to the elevated installer account's profile.
; If installing via a separate Administrator account for a daily Standard User,
; re-run Install-AegisService.ps1 with -HeartbeatPath "C:\Users\<DailyUser>\AppData\Local\AegisWindowsLite\heartbeat.json".
Filename: "powershell.exe"; Parameters: "-NoProfile -ExecutionPolicy Bypass -File ""{app}\Install-AegisService.ps1"" -BinaryPath ""{app}\Aegis.WatchdogService.exe"" -AgentExecutablePath ""{app}\Aegis.DesktopGui.exe"" -HeartbeatPath ""{localappdata}\AegisWindowsLite\heartbeat.json"" -ApplyHardenedAcls"; StatusMsg: "Installing and securing {#MyAppName} watchdog service..."; Flags: runhidden waituntilterminated
Filename: "{app}\{#MyAppExeName}"; Description: "Launch {#MyAppName}"; Flags: nowait postinstall skipifsilent

[UninstallRun]
Filename: "powershell.exe"; Parameters: "-NoProfile -ExecutionPolicy Bypass -File ""{app}\Install-AegisService.ps1"" -Uninstall"; RunOnceId: "UninstallAegisWatchdog"; Flags: runhidden waituntilterminated

[Code]
function InitializeUninstall(): Boolean;
var
  ResultCode: Integer;
  GuardScript: String;
begin
  Result := True;
  GuardScript := ExpandConstant('{app}\packaging\Uninstall-Guard.ps1');
  if FileExists(GuardScript) then
  begin
    if Exec('powershell.exe', '-NoProfile -ExecutionPolicy Bypass -File "' + GuardScript + '" -CheckOnly', '', SW_HIDE, ewWaitUntilTerminated, ResultCode) then
    begin
      if ResultCode <> 0 then
      begin
        MsgBox('Aegis-Windows Lite cannot be uninstalled while an enforcement window is active.' + #13#10 +
               'Wait until the window ends, or run packaging\Uninstall-Guard.ps1 -ForceAdminOverride from an elevated Administrator terminal.',
               mbError, MB_OK);
        Result := False;
      end;
    end;
  end;
end;
