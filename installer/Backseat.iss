; Backseat Windows Installer (Inno Setup 6)
; Strictly per-user installation (no admin UAC required) into %LOCALAPPDATA%\Backseat
; so mutable runtime data (config.toml, SOUL.md, MEMORY.md, RESOURCES.md, profiles\)
; remains writable next to Backseat.App.exe without elevation.
;
; Expected command-line preprocessor defines (passed by release CI):
;   /DMyAppVersion=0.1.0-alpha.3
;   /DMyAppFileVersion=0.1.0.0        (optional numeric A.B.C.D version for EXE metadata)
;   /DSourceDir=C:\path\to\staged-dir
;   /DOutputDir=C:\path\to\dist
;   /DOutputBaseFilename=Backseat-v0.1.0-alpha.3-Setup

#ifndef MyAppVersion
  #define MyAppVersion "0.0.0-dev"
#endif
#ifndef SourceDir
  #define SourceDir "..\dist\Backseat-win-x64"
#endif
#ifndef OutputDir
  #define OutputDir "..\dist"
#endif
#ifndef OutputBaseFilename
  #define OutputBaseFilename "Backseat-Setup"
#endif

[Setup]
; Stable deterministic GUID so future upgrades update the same installation in place.
; Note: double opening brace escapes a literal '{' in Inno Setup constants.
AppId={{7B6E8C4A-9D1F-4E2B-8A53-2C1D9F4E6B80}
AppName=Backseat
AppVersion={#MyAppVersion}
AppVerName=Backseat {#MyAppVersion}
#ifdef MyAppFileVersion
VersionInfoVersion={#MyAppFileVersion}
#endif
AppPublisher=Backseat Contributors
AppPublisherURL=https://github.com/cem-dgny/backseat
AppSupportURL=https://github.com/cem-dgny/backseat/issues
AppUpdatesURL=https://github.com/cem-dgny/backseat/releases

; Strictly per-user install (no UAC prompt): Backseat stores mutable user data
; (config.toml, SOUL.md, MEMORY.md, RESOURCES.md, profiles\) next to the app,
; so installing into Program Files would fail for non-admin users.
PrivilegesRequired=lowest
DefaultDirName={localappdata}\Backseat
DefaultGroupName=Backseat
AllowNoIcons=yes
UsePreviousAppDir=yes
DirExistsWarning=no

; Windows x64 only (self-contained .NET 10 win-x64 package).
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible

; Output paths and branding.
OutputDir={#OutputDir}
OutputBaseFilename={#OutputBaseFilename}
SetupIconFile={#SourceDir}\Assets\Backseat.ico
UninstallDisplayIcon={app}\Backseat.App.exe
UninstallDisplayName=Backseat

; Compression and modern wizard UI.
Compression=lzma2
SolidCompression=yes
WizardStyle=modern

; Gracefully close running Backseat processes during upgrades without
; auto-restarting short-lived helper processes like backseat-mem.exe.
; Users can relaunch Backseat.App.exe via the [Run] post-install checkbox.
CloseApplications=yes
CloseApplicationsFilter=Backseat.App.exe,backseat-mem.exe
RestartApplications=no

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Files]
; Install and upgrade app binaries, runtime DLLs, and read-only docs/templates.
; Exclude starter game profiles (handled below with onlyifdoesntexist) and
; defensively exclude any runtime user-data files so upgrades never overwrite them.
Source: "{#SourceDir}\*"; DestDir: "{app}"; Excludes: "\profiles\poe2.md,\profiles\general.md,\config.toml,\SOUL.md,\MEMORY.md,\RESOURCES.md"; Flags: ignoreversion recursesubdirs createallsubdirs

; Starter game profiles: install on fresh setup only, and preserve across
; upgrades and uninstalls so customized player profiles are never lost.
Source: "{#SourceDir}\profiles\poe2.md"; DestDir: "{app}\profiles"; Flags: onlyifdoesntexist uninsneveruninstall
Source: "{#SourceDir}\profiles\general.md"; DestDir: "{app}\profiles"; Flags: onlyifdoesntexist uninsneveruninstall

[Icons]
Name: "{group}\Backseat"; Filename: "{app}\Backseat.App.exe"; WorkingDir: "{app}"
Name: "{group}\{cm:UninstallProgram,Backseat}"; Filename: "{uninstallexe}"
Name: "{autodesktop}\Backseat"; Filename: "{app}\Backseat.App.exe"; WorkingDir: "{app}"; Tasks: desktopicon

[Run]
Filename: "{app}\Backseat.App.exe"; Description: "{cm:LaunchProgram,Backseat}"; WorkingDir: "{app}"; Flags: nowait postinstall skipifsilent
Filename: "{app}\Backseat.App.exe"; Description: "{cm:LaunchProgram,Backseat}"; WorkingDir: "{app}"; Flags: nowait postinstall skipifnotsilent; Check: ShouldRelaunchAfterSilent

[Code]
function ShouldRelaunchAfterSilent(): Boolean;
begin
  Result := ExpandConstant('{param:RELAUNCH|0}') = '1';
end;
