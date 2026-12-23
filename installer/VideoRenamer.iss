#define MyAppName "Video Renamer"
#ifndef MyAppVersion
  #define MyAppVersion "1.4.0"
#endif
#define MyAppExeName "VideoRenamer.exe"
; Version is passed in by build-installer.ps1 (read from the .csproj).
; Requires Inno Setup 6.3+ for PNG wizard images.
; publish\ includes ffmpeg\ffmpeg.exe and ffmpeg\ffprobe.exe, so both are installed with the app.

[Setup]
; Same AppId as 1.x, so an all-users install of 1.x is upgraded in place when "all users" is chosen.
AppId={{3F9A1C27-5D4E-4B6A-9C81-2E7F0B4D6A93}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppVerName={#MyAppName} {#MyAppVersion}
VersionInfoVersion={#MyAppVersion}
DefaultDirName={autopf}\Video Renamer
DefaultGroupName={#MyAppName}
DisableProgramGroupPage=yes
OutputDir=output
OutputBaseFilename=VideoRenamer-Setup-{#MyAppVersion}
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
SetupIconFile=..\assets\AppIcon.ico
UninstallDisplayIcon={app}\{#MyAppExeName}
WizardSmallImageFile=..\assets\WizardSmall.png
WizardImageFile=..\assets\WizardImage.png
; Installs for the current user without an administrator prompt; "all users" is still offered.
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog commandline
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.17763
CloseApplications=yes

[Tasks]
Name: "desktopicon"; Description: "Create a desktop shortcut"; Flags: unchecked
Name: "sendto"; Description: "Add Video Renamer to the ""Send to"" menu (right-click a folder or video)"

[Files]
Source: "..\publish\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Tasks: desktopicon
Name: "{usersendto}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Tasks: sendto

[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "Launch {#MyAppName}"; Flags: nowait postinstall skipifsilent

[Code]
// 1.0/1.1 always installed for all users. When 1.2 is installed just for this user, offer to remove that copy
// so the Start menu doesn't show two Video Renamers. Settings and logs are shared and kept.
const
  UninstallKey = 'Software\Microsoft\Windows\CurrentVersion\Uninstall\{3F9A1C27-5D4E-4B6A-9C81-2E7F0B4D6A93}_is1';

procedure CurStepChanged(CurStep: TSetupStep);
var
  Cmd: String;
  Code: Integer;
begin
  if (CurStep = ssPostInstall) and (not IsAdminInstallMode) and
     (RegQueryStringValue(HKLM64, UninstallKey, 'UninstallString', Cmd) or RegQueryStringValue(HKLM32, UninstallKey, 'UninstallString', Cmd)) then
  begin
    if SuppressibleMsgBox('An earlier version of Video Renamer is installed for all users.' + #13#10 + #13#10 +
         'Remove it now? The new version is already installed, and your settings are kept.',
         mbConfirmation, MB_YESNO, IDYES) = IDYES then
    begin
      // That copy was installed for all users, so Windows may ask for permission.
      if not ShellExec('', RemoveQuotes(Cmd), '/SILENT /NORESTART', '', SW_SHOW, ewWaitUntilTerminated, Code) then
        SuppressibleMsgBox('The earlier version couldn''t be removed automatically. You can remove it from Settings > Apps.', mbInformation, MB_OK, IDOK);
    end;
  end;
end;
