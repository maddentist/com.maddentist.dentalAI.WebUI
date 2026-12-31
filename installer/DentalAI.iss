; =============================================================================
; DentalAI — Per-User Inno Setup 6 Installer & Seamless In-Place Updater Script
; =============================================================================
; Compiled automatically by `publish-winui.ps1 -Installer` via `ISCC.exe`:
;   ISCC.exe /DAppVersion=13.10.0135 /DRid=win-x64 /DSrcDir=... /DOutDir=... DentalAI.iss
;
; Key design choices:
;   - Per-user installation (`PrivilegesRequired=lowest` into `{localappdata}\DentalAI`)
;     so dental clinic workstations never require Administrator / UAC elevation to install
;     or apply in-app updates.
;   - Stable `AppId` + `CloseApplications=yes` + `RestartApplications=yes` so the WinUI
;     in-app updater can invoke `/SP- /SILENT /CLOSEAPPLICATIONS /RESTARTAPPLICATIONS`
;     to upgrade DentalAI cleanly in place while preserving user annotations & settings.
; =============================================================================

#ifndef AppVersion
  #define AppVersion "0.0.0"
#endif

#ifndef Rid
  #define Rid "win-x64"
#endif

#ifndef SrcDir
  #define SrcDir "..\publish\DentalAI-win-x64"
#endif

#ifndef OutDir
  #define OutDir "..\publish"
#endif

#define AppName "DentalAI"
#define AppPublisher "Mathieu A. Derbanne, DDS, MS, PhD"
#define AppURL "https://github.com/maddentist/com.maddentist.dentalAI.WebUI"
#define AppExeName "com.maddentist.dentalAI.WinUI.exe"

[Setup]
; Stable GUID identifying DentalAI across all per-user upgrades (do NOT change between versions).
AppId={{8C7B41E0-3A91-4C5E-9F21-7D4A1F9C8E22}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} v{#AppVersion}
AppPublisher={#AppPublisher}
AppPublisherURL={#AppURL}
AppSupportURL={#AppURL}/issues
AppUpdatesURL={#AppURL}/releases
DefaultDirName={localappdata}\{#AppName}
DefaultGroupName={#AppName}
DisableProgramGroupPage=yes
; Per-user installation: zero UAC / Administrator privileges required for installs or updates.
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog
LicenseFile=..\LICENSE
OutputDir={#OutDir}
OutputBaseFilename=DentalAI-Setup-v{#AppVersion}-{#Rid}
Compression=lzma2/normal
SolidCompression=yes
WizardStyle=modern
; Cleanly close running DentalAI instances during silent in-app updates and relaunch afterward.
CloseApplications=yes
CloseApplicationsFilter=*.exe
RestartApplications=yes
UninstallDisplayIcon={app}\{#AppExeName}
#if Rid == "win-arm64"
ArchitecturesAllowed=arm64
ArchitecturesInstallIn64BitMode=arm64
#else
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
#endif

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"
Name: "french"; MessagesFile: "compiler:Languages\French.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Files]
; Bundle the entire self-contained WinUI 3 publish directory (Windows App SDK, ONNX models, offline fonts, LICENSE, NOTICE).
Source: "{#SrcDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\{#AppName}"; Filename: "{app}\{#AppExeName}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExeName}"; Tasks: desktopicon

[Run]
; Interactive installs: offer a checked "Launch DentalAI" box on the final wizard page.
Filename: "{app}\{#AppExeName}"; Description: "{cm:LaunchProgram,{#StringChange(AppName, '&', '&&')}}"; Flags: nowait postinstall skipifsilent
; Silent in-app updates (`/SILENT`): automatically relaunch the newly installed DentalAI version.
Filename: "{app}\{#AppExeName}"; Flags: nowait skipifnotsilent
