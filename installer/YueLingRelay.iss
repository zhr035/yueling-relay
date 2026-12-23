#ifndef MyAppVersion
  #define MyAppVersion "2.2.1"
#endif
#ifndef SourceDir
  #define SourceDir "..\artifacts\release\staging\YueLingRelay-v2.2.1-win-x64"
#endif
#ifndef OutputDir
  #define OutputDir "..\artifacts\release"
#endif

[Setup]
AppId={{9B7C5E4A-2D18-4F6B-A83C-6E41F9D2A105}
AppName=月玲灵枢 · YueLing Relay
AppVerName=月玲灵枢 · YueLing Relay {#MyAppVersion}
AppVersion={#MyAppVersion}
VersionInfoVersion={#MyAppVersion}.0
VersionInfoProductName=YueLing Relay
VersionInfoProductVersion={#MyAppVersion}
AppPublisher=YueLing Relay Contributors
AppPublisherURL=https://github.com/zhr035/yueling-relay
AppSupportURL=https://github.com/zhr035/yueling-relay/issues
AppUpdatesURL=https://github.com/zhr035/yueling-relay/releases
DefaultDirName={localappdata}\Programs\YueLingRelay
DefaultGroupName=月玲灵枢 · YueLing Relay
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
OutputDir={#OutputDir}
OutputBaseFilename=YueLingRelay-v{#MyAppVersion}-win-x64-Setup
SetupIconFile=..\src\YueLingRelay.Desktop\Assets\yueling.ico
UninstallDisplayIcon={app}\YueLingRelay.Desktop.exe
UninstallDisplayName=月玲灵枢 · YueLing Relay
LicenseFile=..\LICENSE
Compression=lzma2/normal
SolidCompression=yes
WizardStyle=modern
CloseApplications=yes
CloseApplicationsFilter=*.exe,*.dll
RestartApplications=yes
ChangesEnvironment=no
ChangesAssociations=no

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"

[Files]
Source: "{#SourceDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\月玲灵枢 · YueLing Relay"; Filename: "{app}\YueLingRelay.Desktop.exe"
Name: "{autodesktop}\月玲灵枢 · YueLing Relay"; Filename: "{app}\YueLingRelay.Desktop.exe"; Tasks: desktopicon

[Run]
Filename: "{app}\YueLingRelay.Desktop.exe"; Description: "{cm:LaunchProgram,YueLing Relay}"; Flags: nowait postinstall
