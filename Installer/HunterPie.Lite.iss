; HunterPie.Lite Windows Installer Script (Inno Setup 6)
; Builds a single self-contained Setup .exe with Spanish LATAM default, per-user install (no admin required),
; official Windows Start Menu + Desktop shortcuts, Windows Apps & Features uninstaller, and config-preserving upgrades.

#ifndef MyAppVersion
  #define MyAppVersion "2.1.2"
#endif

#ifndef SourceDir
  #define SourceDir "..\dist\HunterPie.Lite-v1.0.0-win-x64-self-contained"
#endif

#ifndef OutputDir
  #define OutputDir "..\dist"
#endif

#define MyAppName "HunterPie.Lite"
#define MyAppPublisher "HunterPie.Lite"
#define MyAppExeName "HunterPie.Lite.exe"

[Setup]
AppId={{E8B4A73D-4F19-4C8B-9D21-7A6E2C51F0B8}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppVerName={#MyAppName} v{#MyAppVersion}
AppPublisher={#MyAppPublisher}
DefaultDirName={autopf}\{#MyAppName}
DefaultGroupName={#MyAppName}
AllowNoIcons=yes
LicenseFile=..\LICENSE
OutputDir={#OutputDir}
OutputBaseFilename=HunterPie.Lite-Setup-v{#MyAppVersion}
SetupIconFile=..\HunterPie\Resources\Icon.ico
UninstallDisplayIcon={app}\{#MyAppExeName}
UninstallDisplayName={#MyAppName} (Monster Hunter Wilds Overlay)
Compression=lzma2/ultra64
SolidCompression=yes
WizardStyle=modern
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
AppMutex=Local\HunterPie.Lite.SingleInstance.v1
CloseApplications=yes
CloseApplicationsFilter=HunterPie.Lite.exe
RestartApplications=no
DisableProgramGroupPage=yes

[Languages]
Name: "spanish"; MessagesFile: "compiler:Languages\Spanish.isl"
Name: "english"; MessagesFile: "compiler:Default.isl"

[CustomMessages]
spanish.TaskDesktop=Crear acceso directo en el Escritorio
english.TaskDesktop=Create a Desktop shortcut
spanish.TaskStartup=Iniciar HunterPie.Lite automáticamente con Windows
english.TaskStartup=Start HunterPie.Lite automatically with Windows
spanish.LaunchApp=Ejecutar HunterPie.Lite ahora
english.LaunchApp=Launch HunterPie.Lite now
spanish.RunDemo=Probar en Modo Demo (sin abrir el juego)
english.RunDemo=Test in Demo Mode (without opening the game)

[Tasks]
Name: "desktopicon"; Description: "{cm:TaskDesktop}"; GroupDescription: "{cm:AdditionalIcons}"
Name: "startup"; Description: "{cm:TaskStartup}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Files]
Source: "{#SourceDir}\*"; DestDir: "{app}"; Excludes: "lite-config.json,*.log"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\{#MyAppName}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; WorkingDir: "{app}"
Name: "{autoprograms}\{#MyAppName}\{#MyAppName} ({cm:RunDemo})"; Filename: "{app}\{#MyAppExeName}"; Parameters: "--demo --design"; WorkingDir: "{app}"
Name: "{autoprograms}\{#MyAppName}\{cm:UninstallProgram,{#MyAppName}}"; Filename: "{uninstallexe}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; WorkingDir: "{app}"; Tasks: desktopicon

[Registry]
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "HunterPie.Lite"; ValueData: """{app}\{#MyAppExeName}"""; Flags: uninsdeletevalue; Tasks: startup

[UninstallDelete]
Type: files; Name: "{app}\HunterPie.Lite.log"
Type: files; Name: "{app}\lite-config.json.tmp"

[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "{cm:LaunchApp}"; WorkingDir: "{app}"; Flags: nowait postinstall skipifsilent
Filename: "{app}\{#MyAppExeName}"; WorkingDir: "{app}"; Flags: nowait; Check: IsAutoUpdate

[Code]
function IsAutoUpdate: Boolean;
var
  i: Integer;
begin
  Result := ExpandConstant('{param:autoupdate|0}') = '1';
  if Result then
    Exit;

  for i := 1 to ParamCount do
  begin
    if CompareText(ParamStr(i), '/AUTOUPDATE') = 0 then
    begin
      Result := True;
      Exit;
    end;
  end;
end;
