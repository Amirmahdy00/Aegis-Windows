; Inno Setup Script Template for Aegis-Windows Lite (Stage A User-Session Desktop App)
; Uses a distinct AppId and install path so Lite can run alongside the main Falconsai build.
; Includes an active-window uninstall guard (friction only, not administrator-proof).
; Does NOT silently install any Windows service and does NOT request admin elevation.

#define MyAppName "Aegis-Windows Lite"
#define MyAppVersion "0.1.0-lite-alpha"
#define MyAppExeName "Aegis.DesktopGui.exe"

[Setup]
AppId={{8F64D4A0-2A9B-4C71-9E5F-AE6150000002}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
DefaultDirName={localappdata}\Programs\{#MyAppName}
DefaultGroupName={#MyAppName}
PrivilegesRequired=lowest
OutputDir=dist
OutputBaseFilename=Aegis-Windows-Lite-Setup
Compression=lzma
SolidCompression=yes
UninstallDisplayIcon={app}\{#MyAppExeName}

[Files]
Source: "artifacts\win-x64-lite\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "packaging\Uninstall-Guard.ps1"; DestDir: "{app}\packaging"; Flags: ignoreversion

[Icons]
Name: "{group}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"

[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "Launch {#MyAppName}"; Flags: nowait postinstall skipifsilent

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
