; Windows installer (Inno Setup 6.6 or later). Built by tools/package-installer.ps1, which passes the defines:
;   Version         full version, e.g. 0.3.0 or 0.3.0-1
;   NumericVersion  the same without a pre-release part, for the file properties
;   PublishDir      win-x64 publish folder
;   OutputDir       where the setup goes

[Setup]
; Identifies the app for upgrades and uninstall: never change it.
AppId={{6B0E2C5D-9F43-4C1B-8A57-3D1E7F62A9C4}
AppName=Par2 Manager
AppVersion={#Version}
AppVerName=Par2 Manager {#Version}
AppPublisher=Jeroen Lodder
AppPublisherURL=https://par2manager.nl
AppSupportURL=https://github.com/Jeroen6/par2manager/issues
AppUpdatesURL=https://github.com/Jeroen6/par2manager/releases
VersionInfoVersion={#NumericVersion}

; For the current user by default, without admin rights; Setup asks, and can install for all users instead.
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog
DefaultDirName={autopf}\Par2 Manager
DisableProgramGroupPage=yes
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0

; The app holds this mutex while it runs (Program.cs). Setup and uninstall ask to close it and never close it
; themselves: a create or repair may be running.
AppMutex=Par2Manager.Running
CloseApplications=no

WizardStyle=modern dynamic
SetupIconFile=..\src\Par2Manager.App\Assets\icon.ico
UninstallDisplayIcon={app}\Par2Manager.exe
UninstallDisplayName=Par2 Manager
Compression=lzma2/max
SolidCompression=yes
OutputDir={#OutputDir}
OutputBaseFilename=Par2Manager-{#Version}-win-x64-setup

[Tasks]
Name: desktopicon; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Files]
Source: "{#PublishDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\Par2 Manager"; Filename: "{app}\Par2Manager.exe"
Name: "{autodesktop}\Par2 Manager"; Filename: "{app}\Par2Manager.exe"; Tasks: desktopicon

[Run]
Filename: "{app}\Par2Manager.exe"; Description: "{cm:LaunchProgram,Par2 Manager}"; Flags: nowait postinstall skipifsilent

; Uninstall removes only what Setup installed. Settings and the catalogs of read-only roots (verify history) in
; %LOCALAPPDATA%\Par2Manager stay, like the .par2manager folders on the roots.
