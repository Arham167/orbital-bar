[Setup]
AppName=OrbitalBar
AppVersion=1.1.0
AppPublisher=OrbitalBar
DefaultDirName={localappdata}\OrbitalBar
DefaultGroupName=OrbitalBar
UninstallDisplayIcon={app}\OrbitalBar.exe
PrivilegesRequired=lowest
OutputDir=dist
OutputBaseFilename=OrbitalBar-Setup
SetupIconFile=Assets\logo.ico
Compression=lzma2
SolidCompression=yes
WizardStyle=modern

[Files]
Source: "publish-selfcontained\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{group}\OrbitalBar"; Filename: "{app}\OrbitalBar.exe"
Name: "{autodesktop}\OrbitalBar"; Filename: "{app}\OrbitalBar.exe"; Tasks: desktopicon

[Tasks]
Name: "desktopicon"; Description: "Create a &desktop shortcut"; GroupDescription: "Additional icons:"; Flags: unchecked

[Run]
Filename: "{app}\OrbitalBar.exe"; Description: "Launch OrbitalBar"; Flags: nowait postinstall skipifsilent

