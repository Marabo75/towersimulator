; TowerSim installer (Inno Setup 6)
; Build: ISCC.exe /DAppVer=0.5.2 /DSrcDir=<self-contained publish folder> /O<output folder> installer\TowerSim.iss
; Installs per user (no admin rights) to %LOCALAPPDATA%\Programs\TowerSim, so the in-game updater can replace the files.
; Saves and downloaded airport data in %LOCALAPPDATA%\TowerSim are left alone on uninstall.

#ifndef AppVer
  #define AppVer "0.0.0"
#endif
#ifndef SrcDir
  #error SrcDir (self-contained publish folder) is required
#endif

[Setup]
AppId={{6F3C2A8E-4B1D-4E57-9C2A-7D1E5B9F0A31}
AppName=TowerSim
AppVersion={#AppVer}
AppVerName=TowerSim {#AppVer}
AppPublisher=Marabo75
AppPublisherURL=https://github.com/Marabo75/towersimulator
AppSupportURL=https://github.com/Marabo75/towersimulator/issues
AppUpdatesURL=https://github.com/Marabo75/towersimulator/releases
VersionInfoVersion={#AppVer}
VersionInfoDescription=TowerSim Setup
DefaultDirName={autopf}\TowerSim
DefaultGroupName=TowerSim
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
OutputBaseFilename=TowerSim-Setup
SetupIconFile=..\TowerSim.ico
UninstallDisplayIcon={app}\TowerSim.exe
UninstallDisplayName=TowerSim
WizardStyle=modern
WizardImageFile=WizardImage.bmp
WizardSmallImageFile=WizardSmall.bmp
Compression=lzma2/ultra64
SolidCompression=yes
CloseApplications=yes
RestartApplications=no

[Languages]
Name: "de"; MessagesFile: "compiler:Languages\German.isl"
Name: "en"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"

[Files]
Source: "{#SrcDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

