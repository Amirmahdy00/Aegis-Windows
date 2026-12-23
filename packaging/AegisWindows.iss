; Inno Setup Script Template for Aegis-Windows (Stage A User-Session Desktop App)
; Does NOT silently install any Windows service and does NOT request admin elevation.

#define MyAppName "Aegis-Windows"
#define MyAppVersion "0.1.0-alpha"
#define MyAppExeName "Aegis.DesktopGui.exe"

[Setup]
AppId={{8F64D4A0-2A9B-4C71-9E5F-AE6150000001}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
DefaultDirName={localappdata}\Programs\{#MyAppName}
DefaultGroupName={#MyAppName}
PrivilegesRequired=lowest
OutputDir=dist
OutputBaseFilename=Aegis-Windows-Setup
Compression=lzma
SolidCompression=yes
UninstallDisplayIcon={app}\{#MyAppExeName}

[Files]
Source: "artifacts\win-x64\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{group}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"

[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "Launch {#MyAppName}"; Flags: nowait postinstall skipifsilent
