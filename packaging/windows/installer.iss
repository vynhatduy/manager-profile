#ifndef AppVersion
  #define AppVersion "1.0.0"
#endif
#ifndef PublishDir
  #define PublishDir "..\..\dist\staging\win-x64\desktop"
#endif
#ifndef NodeDir
  #define NodeDir "..\..\dist\staging\win-x64\node"
#endif
#ifndef ReadmePath
  #define ReadmePath "..\..\README.vi.md"
#endif
#ifndef IconPath
  #define IconPath "..\..\src\ManagerProfile.Desktop\Assets\icon.ico"
#endif
#ifndef OutputDir
  #define OutputDir "..\..\dist\release"
#endif

[Setup]
AppId={{8F9E2D41-7C11-4A89-B2A3-41D8C5B09E11}
AppName=ManagerProfile
AppVersion={#AppVersion}
AppPublisher=ManagerProfile Contributors
VersionInfoProductName=ManagerProfile
VersionInfoDescription=ManagerProfile Desktop Installer
VersionInfoTextVersion={#AppVersion}
DefaultDirName={autopf}\ManagerProfile
DefaultGroupName=ManagerProfile
DisableProgramGroupPage=yes
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
OutputDir={#OutputDir}
OutputBaseFilename=ManagerProfile-v{#AppVersion}-win-x64-setup
SetupIconFile={#IconPath}
UninstallDisplayIcon={app}\ManagerProfile.Desktop.exe
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
PrivilegesRequired=lowest

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"

[Files]
Source: "{#PublishDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "{#NodeDir}\*"; DestDir: "{app}\node"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "{#ReadmePath}"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{autoprograms}\ManagerProfile"; Filename: "{app}\ManagerProfile.Desktop.exe"
Name: "{autodesktop}\ManagerProfile"; Filename: "{app}\ManagerProfile.Desktop.exe"; Tasks: desktopicon

[Run]
Filename: "{app}\ManagerProfile.Desktop.exe"; Description: "{cm:LaunchProgram,ManagerProfile}"; Flags: nowait postinstall skipifsilent
