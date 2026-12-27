[Setup]
AppName=OrbitalBar
AppVersion=1.3.0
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
Name: "runasadmin"; Description: "Run OrbitalBar as &Administrator (enables hotkeys &amp; Volume OSD over elevated games/Task Manager)"; GroupDescription: "Permissions:"; Flags: unchecked

[Run]
Filename: "{app}\OrbitalBar.exe"; Parameters: "--enable-admin"; Description: "Launch OrbitalBar"; Flags: nowait postinstall skipifsilent; Tasks: runasadmin
Filename: "{app}\OrbitalBar.exe"; Description: "Launch OrbitalBar"; Flags: nowait postinstall skipifsilent; Tasks: not runasadmin

[UninstallDelete]
Type: files; Name: "{userstartup}\OrbitalBar.lnk"

