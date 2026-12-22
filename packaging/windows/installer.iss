#ifndef AppVersion
  #define AppVersion "0.1.0"
#endif
#ifndef PublishDir
  #define PublishDir "..\..\artifacts\windows\desktop"
#endif
#ifndef NodeDir
  #define NodeDir "..\..\artifacts\windows\node"
#endif
#ifndef OutputDir
  #define OutputDir "..\..\artifacts\windows"
#endif

[Setup]
AppId={{8F9E2D41-7C11-4A89-B2A3-41D8C5B09E11}
AppName=ManagerProfile
AppVersion={#AppVersion}
AppPublisher=ManagerProfile Contributors
DefaultDirName={autopf}\ManagerProfile
DefaultGroupName=ManagerProfile
DisableProgramGroupPage=yes
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
OutputDir={#OutputDir}
OutputBaseFilename=ManagerProfile-{#AppVersion}-win-x64-setup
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

[Icons]
Name: "{autoprograms}\ManagerProfile"; Filename: "{app}\ManagerProfile.Desktop.exe"
Name: "{autodesktop}\ManagerProfile"; Filename: "{app}\ManagerProfile.Desktop.exe"; Tasks: desktopicon

[Run]
Filename: "{app}\ManagerProfile.Desktop.exe"; Description: "{cm:LaunchProgram,ManagerProfile}"; Flags: nowait postinstall skipifsilent
