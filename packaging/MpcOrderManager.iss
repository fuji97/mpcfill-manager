#ifndef SourceDir
  #error SourceDir must point to a published MPC Order Manager directory.
#endif
#ifndef OutputDir
  #error OutputDir must point to the release artifact directory.
#endif
#ifndef AppVersion
  #error AppVersion is required.
#endif
#ifndef NumericVersion
  #error NumericVersion is required.
#endif
#ifndef ReleaseTag
  #error ReleaseTag is required.
#endif
#ifndef RuntimeIdentifier
  #error RuntimeIdentifier is required.
#endif
#ifndef AllowedArchitecture
  #error AllowedArchitecture is required.
#endif

[Setup]
AppId={{8D193AC1-DBB3-4ED5-A26A-FA00E3A129B4}
AppName=MPC Order Manager
AppVersion={#AppVersion}
AppVerName=MPC Order Manager {#AppVersion}
AppPublisher=MPC Order Manager
AppPublisherURL=https://github.com/repository-owner/mpcfill-manager
AppSupportURL=https://github.com/repository-owner/mpcfill-manager/issues
AppUpdatesURL=https://github.com/repository-owner/mpcfill-manager/releases
VersionInfoVersion={#NumericVersion}
VersionInfoProductName=MPC Order Manager
VersionInfoDescription=MPC Order Manager installer
DefaultDirName={localappdata}\Programs\MPC Order Manager
DefaultGroupName=MPC Order Manager
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
ArchitecturesAllowed={#AllowedArchitecture}
ArchitecturesInstallIn64BitMode={#AllowedArchitecture}
MinVersion=10.0.17763
OutputDir={#OutputDir}
OutputBaseFilename=MpcOrderManager-{#ReleaseTag}-{#RuntimeIdentifier}-setup
SetupIconFile={#SourceDir}\Assets\AppIcon.ico
LicenseFile={#SourceDir}\LICENSE.txt
UninstallDisplayIcon={app}\MpcOrderManager.exe
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
CloseApplications=yes
RestartApplications=no
ChangesAssociations=yes
UsePreviousAppDir=yes
#ifdef SignToolName
SignTool={#SignToolName}
SignedUninstaller=yes
#else
SignedUninstaller=no
#endif

[Tasks]
Name: "desktopicon"; Description: "Create a &desktop shortcut"; GroupDescription: "Additional shortcuts:"; Flags: unchecked

[Files]
Source: "{#SourceDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{group}\MPC Order Manager"; Filename: "{app}\MpcOrderManager.exe"
Name: "{autodesktop}\MPC Order Manager"; Filename: "{app}\MpcOrderManager.exe"; Tasks: desktopicon

[Registry]
Root: HKCU; Subkey: "Software\Classes\.mpcproj"; ValueType: string; ValueName: ""; ValueData: "MpcOrderManager.Project"; Flags: uninsdeletevalue
Root: HKCU; Subkey: "Software\Classes\MpcOrderManager.Project"; ValueType: string; ValueName: ""; ValueData: "MPC Order Manager project"; Flags: uninsdeletekey
Root: HKCU; Subkey: "Software\Classes\MpcOrderManager.Project\DefaultIcon"; ValueType: string; ValueName: ""; ValueData: """{app}\MpcOrderManager.exe"",0"
Root: HKCU; Subkey: "Software\Classes\MpcOrderManager.Project\shell\open\command"; ValueType: string; ValueName: ""; ValueData: """{app}\MpcOrderManager.exe"" ""%1"""

[Run]
Filename: "{app}\MpcOrderManager.exe"; Description: "Launch MPC Order Manager"; Flags: nowait postinstall skipifsilent
