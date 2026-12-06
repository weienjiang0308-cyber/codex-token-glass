#ifndef MyAppVersion
  #define MyAppVersion "1.0.1"
#endif
#ifndef StageDir
  #define StageDir "..\dist\installer-stage"
#endif
#ifndef OutputDir
  #define OutputDir "..\dist\release"
#endif

#define MyAppName "Codex Token Glass"
#define MyAppPublisher "Codex Token Glass Contributors"
#define MyAppURL "https://github.com/weienjiang0308-cyber/codex-token-glass"
#define MyAppExeName "CodexStatusbar.exe"

[Setup]
AppId={{8C9E5B24-6E2F-4F26-9C1B-2E9D5C62E4A1}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppVerName={#MyAppName} {#MyAppVersion}
AppPublisher={#MyAppPublisher}
AppPublisherURL={#MyAppURL}
AppSupportURL={#MyAppURL}/issues
AppUpdatesURL={#MyAppURL}/releases
DefaultDirName={localappdata}\Programs\CodexTokenGlass
DefaultGroupName={#MyAppName}
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
OutputDir={#OutputDir}
OutputBaseFilename=CodexTokenGlass-Setup-x64
Compression=lzma2/normal
SolidCompression=yes
WizardStyle=modern
CloseApplications=no
UninstallDisplayName={#MyAppName}
UninstallDisplayIcon={app}\{#MyAppExeName}
VersionInfoVersion={#MyAppVersion}

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "autostart"; Description: "Start automatically when signing in to Windows / 开机自动启动（后台静默运行，打开 Codex 自动贴附）"; GroupDescription: "Startup / 启动项:"

[Files]
Source: "{#StageDir}\CodexStatusbar.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#StageDir}\start-monitor.bat"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#StageDir}\setup-helper.ps1"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#StageDir}\LICENSE"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#StageDir}\LICENSE-codex-token-overlay"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#StageDir}\THIRD-PARTY-NOTICES.md"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#StageDir}\fixtures\*"; DestDir: "{app}\fixtures"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\{#MyAppName}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Parameters: "--background"; WorkingDir: "{app}"
Name: "{autoprograms}\{#MyAppName}\Uninstall {#MyAppName}"; Filename: "{uninstallexe}"

[Run]
Filename: "powershell.exe"; Parameters: "-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File ""{app}\setup-helper.ps1"" -Action Configure -InstallDir ""{app}"" -EnableAutoStart -SkipStart"; Tasks: autostart; Flags: runhidden waituntilterminated
Filename: "powershell.exe"; Parameters: "-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File ""{app}\setup-helper.ps1"" -Action Configure -InstallDir ""{app}"" -SkipStart"; Tasks: not autostart; Flags: runhidden waituntilterminated
Filename: "powershell.exe"; Parameters: "-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File ""{app}\setup-helper.ps1"" -Action Start -InstallDir ""{app}"""; Description: "Launch {#MyAppName} now / 立即启动 {#MyAppName}（后台运行）"; Flags: runhidden nowait postinstall skipifsilent

[UninstallRun]
Filename: "powershell.exe"; Parameters: "-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File ""{app}\setup-helper.ps1"" -Action Uninstall -InstallDir ""{app}"""; RunOnceId: "CodexTokenGlassCleanup"; Flags: runhidden waituntilterminated

[Code]
function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  ResultCode: Integer;
  HelperPath: String;
  OldExePath: String;
  Params: String;
begin
  Result := '';
  HelperPath := ExpandConstant('{app}\setup-helper.ps1');
  OldExePath := ExpandConstant('{app}\{#MyAppExeName}');
  if FileExists(HelperPath) then
  begin
    Params := '-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File "' + HelperPath + '" -Action StopExisting -InstallDir "' + ExpandConstant('{app}') + '"';
    Exec('powershell.exe', Params, '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
  end
  else if FileExists(OldExePath) then
  begin
    Exec(OldExePath, '--control-exit', ExpandConstant('{app}'), SW_HIDE, ewWaitUntilTerminated, ResultCode);
  end;
end;
