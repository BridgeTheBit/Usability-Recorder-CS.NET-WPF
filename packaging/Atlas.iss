#define AppVersion "1.2.7"
[Setup]
AppId={{37E3D869-EAE5-4DFC-8C8C-F510B99548B9}
AppName=Atlas Usability Recorder WPF
AppVersion={#AppVersion}
AppPublisher=BridgeTheBit
DefaultDirName={localappdata}\Programs\Atlas-WPF
DefaultGroupName=Atlas WPF
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
OutputDir=..\dist\installer
OutputBaseFilename=AtlasSetup-{#AppVersion}-windows-x64
SetupIconFile=..\src\Atlas\atlas.ico
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
UninstallDisplayIcon={app}\Atlas.exe
[Files]
Source: "..\dist\app\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs
[Icons]
Name: "{group}\Atlas WPF"; Filename: "{app}\Atlas.exe"
Name: "{autodesktop}\Atlas WPF"; Filename: "{app}\Atlas.exe"; Tasks: desktopicon
Name: "{group}\Browser extension"; Filename: "{app}\browser_extension"
[Tasks]
Name: "desktopicon"; Description: "Create a desktop shortcut"; Flags: unchecked
[Run]
Filename: "{app}\Atlas.exe"; Description: "Launch Atlas"; Flags: nowait postinstall skipifsilent
