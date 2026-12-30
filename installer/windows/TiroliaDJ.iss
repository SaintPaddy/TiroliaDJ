; Inno Setup script for the TiroliaDJ Windows installer.
; Built by .github/workflows/release.yml:
;   ISCC.exe /DAppVersion=0.1.0 /DSourceDir=<publish folder> installer\windows\TiroliaDJ.iss
; The installer is not code signed, so Windows SmartScreen shows a warning the first time it runs.

#ifndef AppVersion
  #define AppVersion "0.0.0"
#endif
#ifndef SourceDir
  #error SourceDir is not set: pass /DSourceDir=<folder with the published app>
#endif

[Setup]
AppId={{6F0B3C52-8A41-4D7E-9B63-2C5E1D7A94F8}
AppName=TiroliaDJ
AppVersion={#AppVersion}
AppPublisherURL=https://github.com/SaintPaddy/TiroliaDJ
AppSupportURL=https://github.com/SaintPaddy/TiroliaDJ/issues
DefaultDirName={autopf}\TiroliaDJ
DefaultGroupName=TiroliaDJ
DisableProgramGroupPage=yes
; Installs for the current user by default (no administrator needed); the dialog offers "all users".
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
OutputDir=..\..\out
OutputBaseFilename=TiroliaDJ-{#AppVersion}-win-x64-setup
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
SetupIconFile=..\..\src\TiroliaDJ.App\Assets\dj.ico
UninstallDisplayIcon={app}\TiroliaDJ.App.exe
LicenseFile=..\..\LICENSE

[Tasks]
Name: "desktopicon"; Description: "Create a desktop shortcut"; Flags: unchecked

[Files]
Source: "{#SourceDir}\*"; DestDir: "{app}"; Flags: recursesubdirs ignoreversion

[Icons]
Name: "{autoprograms}\TiroliaDJ"; Filename: "{app}\TiroliaDJ.App.exe"
Name: "{autodesktop}\TiroliaDJ"; Filename: "{app}\TiroliaDJ.App.exe"; Tasks: desktopicon

[Run]
Filename: "{app}\TiroliaDJ.App.exe"; Description: "Start TiroliaDJ"; Flags: nowait postinstall skipifsilent
