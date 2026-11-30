#ifndef AppVersion
  #define AppVersion "0.1.0"
#endif

#define AppName "evidence"

#ifnexist "..\dist\payload\evidence.exe"
  #error "Application payload not found. Run installer\build.ps1 first."
#endif

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"
Name: "russian"; MessagesFile: "compiler:Languages\Russian.isl"

[CustomMessages]
english.UninstallShortcut=Uninstall evidence
russian.UninstallShortcut=Удалить evidence

[Setup]
AppId={{C7EF16BC-1B9B-4A92-8C9E-6BF8A65F2B80}
AppName={#AppName}
AppVersion={#AppVersion}
AppPublisher=evidence
Uninstallable=yes
UninstallDisplayName={#AppName}
ShowLanguageDialog=yes
DefaultDirName={autopf}\evidence
DisableDirPage=no
DefaultGroupName=evidence
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
OutputDir=..\dist
OutputBaseFilename=evidence-install-core-{#AppVersion}-windows-x64
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
SetupIconFile=evidence.ico
UninstallDisplayIcon={app}\evidence.exe

[Tasks]
Name: "desktopicon"; Description: "Create a desktop shortcut"; GroupDescription: "Additional shortcuts:"; Flags: unchecked

[Dirs]
Name: "{app}\Notes"

[Files]
Source: "..\dist\payload\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\evidence"; Filename: "{app}\evidence.exe"
Name: "{autoprograms}\{cm:UninstallShortcut}"; Filename: "{uninstallexe}"
Name: "{autodesktop}\evidence"; Filename: "{app}\evidence.exe"; Tasks: desktopicon

[UninstallDelete]
Type: dirifempty; Name: "{app}\Notes"
Type: files; Name: "{app}\initial-language.ini"
Type: files; Name: "{userappdata}\evidence\settings.json"
Type: files; Name: "{userappdata}\evidence\vault-path.txt"
Type: dirifempty; Name: "{userappdata}\evidence"

[Run]
Filename: "{app}\evidence.exe"; Description: "Launch evidence"; Flags: postinstall nowait skipifsilent