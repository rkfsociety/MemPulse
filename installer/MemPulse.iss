#ifndef AppVersion
  #define AppVersion "0.1.0"
#endif
#ifndef PublishDir
  #define PublishDir "..\publish"
#endif

#define AppName "MemPulse"
#define AppPublisher "Разработчики MemPulse"
#define AppExeName "MemPulse.exe"

[Setup]
AppId={{CA4E1937-68E0-4468-A822-209EE88C4C3F}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher={#AppPublisher}
AppPublisherURL=https://github.com/rkfsociety/MemPulse
AppSupportURL=https://github.com/rkfsociety/MemPulse/issues
AppUpdatesURL=https://github.com/rkfsociety/MemPulse/releases/latest
DefaultDirName={localappdata}\Programs\MemPulse
DefaultGroupName=MemPulse
UninstallDisplayIcon={app}\{#AppExeName}
SetupIconFile=..\src\MemPulse\Assets\MemPulse.ico
OutputDir=..\dist
OutputBaseFilename=MemPulse-Setup-x64
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
CloseApplications=yes
RestartApplications=no
UsePreviousAppDir=yes

[Languages]
Name: "russian"; MessagesFile: "compiler:Languages\Russian.isl"
Name: "english"; MessagesFile: "compiler:Default.isl"

[CustomMessages]
english.StartMemPulse=Start MemPulse
russian.StartMemPulse=Запустить MemPulse

[Files]
Source: "{#PublishDir}\MemPulse.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#PublishDir}\MemPulse.Helper.exe"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{autoprograms}\MemPulse"; Filename: "{app}\{#AppExeName}"
Name: "{autodesktop}\MemPulse"; Filename: "{app}\{#AppExeName}"; Tasks: desktopicon

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Run]
Filename: "{app}\{#AppExeName}"; Description: "{cm:StartMemPulse}"; Flags: nowait postinstall skipifsilent

[Code]

function PrepareToInstall(var NeedsRestart: Boolean): string;
var
  RegisteredDir: string;
  SameInstallation: Boolean;
begin
  Result := '';
  if not FileExists(ExpandConstant('{app}\MemPulse.exe')) then
    Exit;
  SameInstallation := RegQueryStringValue(HKCU,
    'Software\Microsoft\Windows\CurrentVersion\Uninstall\{CA4E1937-68E0-4468-A822-209EE88C4C3F}_is1',
    'Inno Setup: App Path', RegisteredDir);
  if SameInstallation then
    SameInstallation := CompareText(RemoveBackslashUnlessRoot(RegisteredDir),
      RemoveBackslashUnlessRoot(ExpandConstant('{app}'))) = 0;
  if SameInstallation or (ExpandConstant('{param:allowportable|0}') = '1') then
    Exit;
  if WizardSilent then
    Result := 'Для перехода с Portable требуется явное согласие.'
  else if MsgBox('В каталоге найдена автономная копия. Установить приложение в этот каталог?',
    mbConfirmation, MB_YESNO or MB_DEFBUTTON2) <> IDYES then
    Result := 'Установка отменена.';
end;
