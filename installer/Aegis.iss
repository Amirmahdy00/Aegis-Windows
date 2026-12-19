#ifndef AppVersion
  #define AppVersion "0.1.0-dev"
#endif

[Setup]
AppId={{8E74A2B1-9C3F-4D5A-A1E2-3F6C9B0D7A14}
AppName=Aegis Windows
AppVersion={#AppVersion}
AppPublisher=Aegis Windows
DefaultDirName={localappdata}\Programs\Aegis
DefaultGroupName=Aegis
DisableProgramGroupPage=yes
DisableDirPage=no
PrivilegesRequired=lowest
ArchitecturesAllowed=x64
ArchitecturesInstallIn64BitMode=x64
MinVersion=10.0.19041
OutputDir=..\artifacts\installer
OutputBaseFilename=Aegis-Windows-Setup
Compression=lzma2/normal
SolidCompression=yes
WizardStyle=modern
Uninstallable=yes
UninstallDisplayIcon={app}\UI\Aegis.UI.exe

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "autostart"; Description: "Start Aegis Activity Agent automatically when I sign in"; GroupDescription: "Startup options:"
Name: "desktopicon"; Description: "Create a desktop shortcut"; GroupDescription: "Shortcuts:"; Flags: unchecked

[Files]
Source: "..\artifacts\publish\Aegis.UI\*"; DestDir: "{app}\UI"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "..\artifacts\publish\Aegis.ActivityAgent\*"; DestDir: "{app}\ActivityAgent"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\Aegis"; Filename: "{app}\UI\Aegis.UI.exe"; WorkingDir: "{app}\UI"
Name: "{autodesktop}\Aegis"; Filename: "{app}\UI\Aegis.UI.exe"; WorkingDir: "{app}\UI"; Tasks: desktopicon

[Registry]
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "AegisActivityAgent"; ValueData: """{app}\ActivityAgent\Aegis.ActivityAgent.exe"""; Flags: uninsdeletevalue; Tasks: autostart

[Run]
Filename: "{app}\ActivityAgent\Aegis.ActivityAgent.exe"; Flags: nowait runasoriginaluser skipifsilent; Tasks: autostart
Filename: "{app}\UI\Aegis.UI.exe"; Description: "Launch Aegis"; Flags: nowait postinstall skipifsilent

[Code]
procedure StopAegisProcesses;
var
  ResultCode: Integer;
begin
  Exec('taskkill.exe', '/IM Aegis.ActivityAgent.exe /F', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
  Exec('taskkill.exe', '/IM Aegis.UI.exe /F', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  StopAegisProcesses;
  Result := '';
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  DataDir: String;
begin
  if CurUninstallStep = usUninstall then
  begin
    StopAegisProcesses;
  end
  else if (CurUninstallStep = usPostUninstall) and (not UninstallSilent) then
  begin
    DataDir := ExpandConstant('{localappdata}\Aegis');
    if DirExists(DataDir) then
    begin
      if MsgBox('Do you also want to remove your saved Aegis settings and action logs?', mbConfirmation, MB_YESNO or MB_DEFBUTTON2) = IDYES then
      begin
        DelTree(DataDir, True, True, True);
      end;
    end;
  end;
end;
