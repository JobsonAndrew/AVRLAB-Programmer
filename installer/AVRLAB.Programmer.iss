#ifndef AppVersion
  #define AppVersion "1.0.0"
#endif

#ifndef PublishDir
  #define PublishDir "..\artifacts\installer-stage\win-x64"
#endif

[Setup]
AppId=0FB1915B-B44A-4D06-AB72-0F7D217D1C18
AppName=AVRLAB Programmer
AppVersion={#AppVersion}
AppVerName=AVRLAB Programmer {#AppVersion}
AppPublisher=Andrew Korneychuk
AppPublisherURL=https://github.com/JobsonAndrew/AVRLAB-Programmer
AppSupportURL=https://github.com/JobsonAndrew/AVRLAB-Programmer
AppUpdatesURL=https://github.com/JobsonAndrew/AVRLAB-Programmer
AppCopyright=Copyright (C) 2026 Andrew Korneychuk
DefaultDirName={autopf}\AVRLAB Programmer
DefaultGroupName=AVRLAB Programmer
DisableProgramGroupPage=yes
LicenseFile=..\LICENSE
OutputDir=..\publish\installer
OutputBaseFilename=AVRLAB.Programmer-{#AppVersion}-win-x64-setup
SetupIconFile=..\src\AvrProgrammer.App\Assets\app.ico
WizardImageFile=wizard-large.bmp
WizardSmallImageFile=wizard-small.bmp
UninstallDisplayIcon={app}\AVRLAB.Programmer.exe
UninstallDisplayName=AVRLAB Programmer
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=commandline
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0
CloseApplications=yes
RestartApplications=no
UsePreviousAppDir=yes
VersionInfoVersion={#AppVersion}.0
VersionInfoCompany=Andrew Korneychuk
VersionInfoDescription=AVRLAB Programmer Setup
VersionInfoProductName=AVRLAB Programmer
VersionInfoProductVersion={#AppVersion}
VersionInfoCopyright=Copyright (C) 2026 Andrew Korneychuk

[Languages]
Name: "russian"; MessagesFile: "compiler:Languages\Russian.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Files]
Source: "{#PublishDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs; Excludes: "*.pdb"
Source: "..\README.md"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\LICENSE"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{autoprograms}\AVRLAB Programmer"; Filename: "{app}\AVRLAB.Programmer.exe"; Comment: "AVR programmer with AVRDUDE 8.3"
Name: "{autodesktop}\AVRLAB Programmer"; Filename: "{app}\AVRLAB.Programmer.exe"; Tasks: desktopicon; Comment: "AVR programmer with AVRDUDE 8.3"

[Run]
Filename: "{app}\AVRLAB.Programmer.exe"; Description: "{cm:LaunchProgram,AVRLAB Programmer}"; Flags: nowait postinstall skipifsilent
