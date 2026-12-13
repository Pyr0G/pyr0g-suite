; Build.ps1 provides the branding, an isolated publish directory and the output filename.
#ifndef PublishDir
  #error Run packaging\Build.ps1 to prepare the application files
#endif

[Setup]
#ifdef SignBinaries
SignTool=HubPublisherSign
SignedUninstaller=yes
#endif
AppId={{E62433C7-370F-4555-B7E6-44DC305469B7}
AppName={#HubName}
AppVersion={#HubVersion}
AppPublisher={#HubPublisher}
AppPublisherURL={#HubRepository}
AppUpdatesURL={#HubRepository}/releases/latest
VersionInfoVersion={#HubVersion}
SetupIconFile=..\config\Hub.ico
SetupArchitecture=x64
ArchitecturesAllowed=x64os
MinVersion=10.0.19045
PrivilegesRequired=lowest
DefaultDirName={localappdata}\Programs\{#HubName}
DisableDirPage=yes
DisableProgramGroupPage=yes
UninstallDisplayIcon={app}\Hub.Desktop.exe
WizardStyle=modern dark
Compression=lzma2/fast
SolidCompression=yes
RestartApplications=no

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[InstallDelete]
; Only the bundled definitions live here. User settings and managed programs live elsewhere.
Type: files; Name: "{app}\catalog\*.json"; Check: FileExists(ExpandConstant('{app}\Hub.Desktop.exe'))

[Files]
Source: "{#PublishDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs

[Icons]
Name: "{userprograms}\{#HubName}"; Filename: "{app}\Hub.Desktop.exe"; WorkingDir: "{app}"
Name: "{userdesktop}\{#HubName}"; Filename: "{app}\Hub.Desktop.exe"; WorkingDir: "{app}"; Tasks: desktopicon

[Run]
Filename: "{app}\Hub.Desktop.exe"; Description: "{cm:LaunchProgram,{#HubName}}"; WorkingDir: "{app}"; Flags: nowait postinstall skipifsilent
