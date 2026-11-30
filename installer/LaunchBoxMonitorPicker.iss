; Inno Setup script for LaunchBox Monitor Picker.
; Built by build/package.ps1:  ISCC /DAppVersion=x.y.z /DPublishDir=... /DOutputDir=... LaunchBoxMonitorPicker.iss
; Per-user install (no admin rights), into %LOCALAPPDATA%\Programs.

#ifndef AppVersion
  #define AppVersion "0.0.0"
#endif
#ifndef PublishDir
  #define PublishDir "..\artifacts\publish"
#endif
#ifndef OutputDir
  #define OutputDir "..\artifacts"
#endif

#define AppName "LaunchBox Monitor Picker"
#define AppExe "LaunchBoxMonitorPicker.exe"

[Setup]
AppId={{7C2B6E1A-5D3F-4F7B-9A61-2E8C4B9D0F13}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher=LaunchBox Monitor Picker contributors
AppPublisherURL=https://github.com/Drakey83/launchbox-monitor-picker
DefaultDirName={localappdata}\Programs\LaunchBoxMonitorPicker
DefaultGroupName={#AppName}
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
OutputDir={#OutputDir}
OutputBaseFilename=LaunchBoxMonitorPicker-{#AppVersion}-setup
SetupIconFile=..\src\LaunchBoxMonitorPicker.App\Assets\app.ico
UninstallDisplayIcon={app}\{#AppExe}
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
LicenseFile=..\LICENSE
; Never close other programs. The app exits before an update, and the window hook runs from a
; private copy (%LOCALAPPDATA%\LaunchBoxMonitorPicker\hook-cache), so nothing else locks these files.
CloseApplications=no

[Files]
Source: "{#PublishDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\{#AppName}"; Filename: "{app}\{#AppExe}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExe}"; Tasks: desktopicon

[Tasks]
Name: "desktopicon"; Description: "Create a desktop shortcut"; GroupDescription: "Shortcuts:"; Flags: unchecked

[Run]
Filename: "{app}\{#AppExe}"; Description: "Start {#AppName} now"; Flags: nowait postinstall skipifsilent
; After a silent install (an in-app update), start the new version in the tray.
Filename: "{app}\{#AppExe}"; Parameters: "--background"; Flags: nowait; Check: WizardSilent

[UninstallRun]
; Stop the tray app so its files can be removed. Its exit restores any display change it made.
Filename: "{cmd}"; Parameters: "/C taskkill /IM {#AppExe} /F"; Flags: runhidden; RunOnceId: "StopApp"

[Registry]
; Lets the LaunchBox plugin find and start the app (the app also writes this every time it starts).
Root: HKCU; Subkey: "Software\LaunchBoxMonitorPicker"; ValueType: string; ValueName: "ExePath"; ValueData: "{app}\{#AppExe}"; Flags: uninsdeletekey
; Remove the optional start-with-Windows entry on uninstall (the app creates it only if the user asks).
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: none; ValueName: "LaunchBoxMonitorPicker"; Flags: uninsdeletevalue

[UninstallDelete]
; Private copies of the window hook (see WindowCreationGuard). Copies still loaded somewhere are
; skipped and removed by Windows' temp cleanup or a later install.
Type: filesandordirs; Name: "{localappdata}\LaunchBoxMonitorPicker\hook-cache"
