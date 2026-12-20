; GeminiDesk Inno Setup 6 Installer Script
; Builds per-architecture self-contained Windows installers (win-arm64 and win-x64).

#ifndef MyAppVersion
  #define MyAppVersion "1.0.0"
#endif

#ifndef MyAppArch
  #define MyAppArch "arm64"
#endif

#ifndef MyPublishDir
  #define MyPublishDir "..\dist\publish\win-" + MyAppArch
#endif

#ifndef MyOutputDir
  #define MyOutputDir "..\dist"
#endif

#define MyAppName "GeminiDesk"
#define MyAppPublisher "Ali Alzayer"
#define MyAppURL "https://github.com/Alzayer-ali/GeminiDesk"
#define MyAppExeName "GeminiDesk.exe"

[Setup]
AppId={{8C9E5B4D-2F6A-4E1B-9A3C-7D4F6E2B1A89}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppVerName={#MyAppName} {#MyAppVersion} ({#MyAppArch})
AppPublisher={#MyAppPublisher}
AppPublisherURL={#MyAppURL}
AppSupportURL={#MyAppURL}/issues
AppUpdatesURL={#MyAppURL}/releases
DefaultDirName={autopf}\{#MyAppName}
DefaultGroupName={#MyAppName}
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog
OutputDir={#MyOutputDir}
OutputBaseFilename=GeminiDesk-Setup-{#MyAppVersion}-win-{#MyAppArch}
SetupIconFile=..\Assets\app.ico
UninstallDisplayIcon={app}\{#MyAppExeName}
UninstallDisplayName={#MyAppName}
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
CloseApplications=force
CloseApplicationsFilter=*.exe
MinVersion=10.0.17763

#if MyAppArch == "arm64"
ArchitecturesAllowed=arm64
ArchitecturesInstallIn64BitMode=arm64
#else
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
#endif

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "Create a &desktop shortcut"; GroupDescription: "Additional shortcuts:"
Name: "autostart"; Description: "Start GeminiDesk automatically with &Windows (in system tray)"; GroupDescription: "Startup options:"
Name: "installagy"; Description: "Install &Antigravity CLI (required for Agent Mode)"; GroupDescription: "Agent Mode & Skills:"; Check: not IsAgyInstalled
Name: "installcomputeruse"; Description: "Install &Computer Use skill (Desktop Automation + Dynamic Island HUD)"; GroupDescription: "Agent Mode & Skills:"
Name: "installgeminichrome"; Description: "Install &Gemini-in-Chrome skill & extension (Chrome Automation)"; GroupDescription: "Agent Mode & Skills:"

[Files]
Source: "{#MyPublishDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Tasks: desktopicon

[Registry]
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "GeminiDesk"; ValueData: """{app}\{#MyAppExeName}"" --tray"; Flags: uninsdeletevalue; Tasks: autostart

[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "Launch {#MyAppName}"; Flags: nowait postinstall skipifsilent
Filename: "powershell.exe"; Parameters: "-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File ""{app}\Extras\gemini-in-chrome\open-extension-setup.ps1"""; Description: "Finish setting up Gemini-in-Chrome extension (opens Chrome + 3-step guide)"; Flags: nowait postinstall skipifsilent; Tasks: installgeminichrome

[Code]
const
  WebView2RegKey = 'SOFTWARE\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}';
  WebView2WowRegKey = 'SOFTWARE\WOW6432Node\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}';

function IsWebView2Installed(): Boolean;
var
  Version: String;
begin
  Result := False;
  if RegQueryStringValue(HKLM, WebView2RegKey, 'pv', Version) and (Version <> '') and (Version <> '0.0.0.0') then
  begin
    Result := True;
    Exit;
  end;
  if RegQueryStringValue(HKLM, WebView2WowRegKey, 'pv', Version) and (Version <> '') and (Version <> '0.0.0.0') then
  begin
    Result := True;
    Exit;
  end;
  if RegQueryStringValue(HKCU, WebView2RegKey, 'pv', Version) and (Version <> '') and (Version <> '0.0.0.0') then
  begin
    Result := True;
    Exit;
  end;
end;

function IsAgyInstalled(): Boolean;
var
  LocalAppData: String;
  PathEnv: String;
  Dir: String;
  SemiPos: Integer;
begin
  Result := False;
  LocalAppData := ExpandConstant('{localappdata}');

  if FileExists(LocalAppData + '\agy\bin\agy.exe') or
     FileExists(LocalAppData + '\Programs\agy\bin\agy.exe') then
  begin
    Result := True;
    Exit;
  end;

  PathEnv := GetEnv('PATH');
  while PathEnv <> '' do
  begin
    SemiPos := Pos(';', PathEnv);
    if SemiPos > 0 then
    begin
      Dir := Trim(Copy(PathEnv, 1, SemiPos - 1));
      Delete(PathEnv, 1, SemiPos);
    end
    else
    begin
      Dir := Trim(PathEnv);
      PathEnv := '';
    end;

    if (Dir <> '') and FileExists(AddBackslash(Dir) + 'agy.exe') then
    begin
      Result := True;
      Exit;
    end;
  end;
end;

procedure EnsureWebView2Installed();
var
  BootstrapperPath: String;
  PsArgs: String;
  ResultCode: Integer;
begin
  if IsWebView2Installed() then
    Exit;

  WizardForm.StatusLabel.Caption := 'Downloading Microsoft Edge WebView2 Runtime...';
  BootstrapperPath := ExpandConstant('{tmp}\MicrosoftEdgeWebview2Setup.exe');
  PsArgs := '-NoProfile -ExecutionPolicy Bypass -Command "try { Invoke-WebRequest -UseBasicParsing -Uri ''https://go.microsoft.com/fwlink/p/?LinkId=2124703'' -OutFile ''' + BootstrapperPath + ''' } catch { exit 1 }"';

  if Exec('powershell.exe', PsArgs, '', SW_HIDE, ewWaitUntilTerminated, ResultCode) and (ResultCode = 0) and FileExists(BootstrapperPath) then
  begin
    WizardForm.StatusLabel.Caption := 'Installing Microsoft Edge WebView2 Runtime...';
    Exec(BootstrapperPath, '/silent /install', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
  end
  else if not WizardSilent() then
  begin
    MsgBox('Microsoft Edge WebView2 Runtime could not be downloaded automatically (no internet connection or blocked).' + #13#10#13#10 +
           'GeminiDesk installation will continue. If the app asks for WebView2 on first launch, please install it from Microsoft.',
           mbInformation, MB_OK);
  end;
end;

procedure InstallAgyCliIfSelected();
var
  PsArgs: String;
  ResultCode: Integer;
begin
  if not WizardIsTaskSelected('installagy') then
    Exit;

  if IsAgyInstalled() then
    Exit;

  WizardForm.StatusLabel.Caption := 'Installing Antigravity CLI (for Agent Mode)...';
  PsArgs := '-NoProfile -ExecutionPolicy Bypass -Command "try { irm https://antigravity.google/cli/install.ps1 | iex } catch { exit 1 }"';

  if not Exec('powershell.exe', PsArgs, '', SW_HIDE, ewWaitUntilTerminated, ResultCode) or (ResultCode <> 0) then
  begin
    if not WizardSilent() then
    begin
      MsgBox('Antigravity CLI could not be installed right now (for example, if you are offline).' + #13#10#13#10 +
             'GeminiDesk is installed and ready for Gemini Web & Quick Ask Pill. You can install Antigravity CLI anytime later from inside Agent Mode.',
             mbInformation, MB_OK);
    end;
  end;
end;

procedure CloseRunningGeminiDesk();
var
  ResultCode: Integer;
begin
  // GeminiDesk stays resident in the system tray, so terminate it cleanly before installing/updating/uninstalling.
  if Exec(ExpandConstant('{sys}\taskkill.exe'), '/F /IM GeminiDesk.exe', '', SW_HIDE, ewWaitUntilTerminated, ResultCode) then
  begin
    if ResultCode = 0 then
      Sleep(600);
  end;
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  CloseRunningGeminiDesk();
  Result := '';
end;

function InitializeUninstall(): Boolean;
begin
  CloseRunningGeminiDesk();
  Result := True;
end;

procedure RunExtrasSetupIfSelected();
var
  ScriptPath: String;
  PsArgs: String;
  ResultCode: Integer;
  DoCu: Boolean;
  DoGc: Boolean;
begin
  DoCu := WizardIsTaskSelected('installcomputeruse');
  DoGc := WizardIsTaskSelected('installgeminichrome');
  if (not DoCu) and (not DoGc) then
    Exit;

  ScriptPath := ExpandConstant('{app}\Extras\setup-extras.ps1');
  if not FileExists(ScriptPath) then
    Exit;

  WizardForm.StatusLabel.Caption := 'Configuring Agent skills (Computer Use / Gemini-in-Chrome)...';
  PsArgs := '-NoProfile -ExecutionPolicy Bypass -File "' + ScriptPath + '" -InstallDir "' + ExpandConstant('{app}') + '"';
  if DoCu then
    PsArgs := PsArgs + ' -InstallComputerUse';
  if DoGc then
    PsArgs := PsArgs + ' -InstallGeminiInChrome';

  Exec('powershell.exe', PsArgs, '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
end;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  if CurStep = ssPostInstall then
  begin
    EnsureWebView2Installed();
    InstallAgyCliIfSelected();
    RunExtrasSetupIfSelected();
  end;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  UserDataDir: String;
begin
  if CurUninstallStep = usPostUninstall then
  begin
    // Ensure autostart entry is removed even if it was toggled from inside the app
    RegDeleteValue(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Run', 'GeminiDesk');

    UserDataDir := ExpandConstant('{localappdata}\GeminiDesk');
    if DirExists(UserDataDir) and not UninstallSilent() then
    begin
      if MsgBox('Do you also want to remove your GeminiDesk user data (settings, sign-in session, custom.css, and logs) from:' + #13#10 +
                UserDataDir + '?', mbConfirmation, MB_YESNO or MB_DEFBUTTON2) = IDYES then
      begin
        DelTree(UserDataDir, True, True, True);
      end;
    end;
  end;
end;
