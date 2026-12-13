; Inno Setup script for Roy Controller Finger Smoother
; Built by scripts\build_release.ps1, which passes /DAppVersion and /DStageDir.
;
; Design (per-user install, no administrator rights):
;   - Installs to %LOCALAPPDATA%\Programs\RoyFingerSmoother ({autopf} with PrivilegesRequired=lowest).
;     SteamVR's driver registry (openvrpaths.vrpath), %APPDATA%\RoyFingerSmoother and HKCU\...\Run
;     are all per-user, so installing as the same (non-elevated) user keeps everything consistent.
;   - Registers {app}\driver with "vrpathreg adddriver"; the uninstaller removes it again.
;   - Settings and presets in %APPDATA%\RoyFingerSmoother are never touched by install/update.

#ifndef AppVersion
  #define AppVersion "0.0.0"
#endif
#ifndef StageDir
  #define StageDir "..\dist\stage\RoyFingerSmoother"
#endif

#define AppName "Roy Controller Finger Smoother"
#define AppExe "RoyFingerSmoother.exe"
#define AppUrl "https://github.com/ShigemoriYuuya/roy-controller-finger-smoother"

[Setup]
AppId={{99F549BD-B3A5-4E66-B66D-C767A5C1DABD}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher=ShigetaMorio
AppPublisherURL={#AppUrl}
AppSupportURL={#AppUrl}/issues
AppUpdatesURL={#AppUrl}/releases
VersionInfoVersion={#AppVersion}
VersionInfoProductName={#AppName}
DefaultDirName={autopf}\RoyFingerSmoother
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
OutputBaseFilename=RoyFingerSmoother-Setup-v{#AppVersion}-win-x64
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
UninstallDisplayName={#AppName}
UninstallDisplayIcon={app}\gui\{#AppExe}
; Running instances are closed with "RoyFingerSmoother.exe --quit" instead of the Restart Manager
CloseApplications=no
RestartApplications=no
ShowLanguageDialog=auto
LanguageDetectionMethod=uilanguage

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"; InfoBeforeFile: "notice.en.txt"
Name: "japanese"; MessagesFile: "compiler:Languages\Japanese.isl"; InfoBeforeFile: "notice.ja.txt"

[CustomMessages]
english.LaunchApp=Launch {#AppName}
japanese.LaunchApp={#AppName} を起動する
english.SteamVRRunning=SteamVR is running.%n%nPlease close SteamVR completely, then click Retry.
japanese.SteamVRRunning=SteamVR が起動しています。%n%nSteamVR を完全に終了してから［再試行］を押してください。
english.SteamVRRunningAbort=Setup was cancelled because SteamVR is still running.
japanese.SteamVRRunningAbort=SteamVR が起動したままのため、セットアップを中止しました。
english.DotNetMissing=.NET 8 Desktop Runtime (x64) was not found. The settings app needs it to start.%n%nOpen the Microsoft download page now?%n(Setup continues either way.)
japanese.DotNetMissing=.NET 8 デスクトップ ランタイム (x64) が見つかりません。設定アプリの起動に必要です。%n%nMicrosoft のダウンロードページを開きますか？%n（どちらを選んでもセットアップは続行します）
english.VrPathRegMissing=SteamVR was not found, so the driver could not be registered.%n%nInstall SteamVR, then run this setup again.%nDriver folder: %1
japanese.VrPathRegMissing=SteamVR が見つからないため、ドライバーを登録できませんでした。%n%nSteamVR をインストールしてから、このセットアップをもう一度実行してください。%nドライバーのフォルダ: %1
english.VrPathRegFailed=Registering the driver with SteamVR failed (vrpathreg exit code %1).%n%nRun this setup again after restarting your PC.
japanese.VrPathRegFailed=SteamVR へのドライバー登録に失敗しました（vrpathreg 終了コード %1）。%n%nPC を再起動してから、このセットアップをもう一度実行してください。
english.DeleteSettings=Also delete your saved settings and presets?%n%n%1%n%nThese settings are shared by every copy of the app on this PC (for example a portable copy). Choose "No" to keep them for a future reinstall or for another copy.
japanese.DeleteSettings=保存済みの設定とプリセットも削除しますか？%n%n%1%n%nこの設定は、この PC にあるすべてのコピー（ポータブル版など）で共通です。再インストール時やほかのコピーで使う場合は「いいえ」を選んでください。

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Files]
Source: "{#StageDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\{#AppName}"; Filename: "{app}\gui\{#AppExe}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\gui\{#AppExe}"; Tasks: desktopicon

[Run]
Filename: "{app}\gui\{#AppExe}"; Description: "{cm:LaunchApp}"; Flags: nowait postinstall skipifsilent

; The SteamVR app manifest is removed by "RoyFingerSmoother.exe --unregister-startup" (see [Code]),
; only when it belongs to this installation; a developer build that shares the same AppKey keeps its registration.

[Code]
const
  DotNetDownloadUrl = 'https://dotnet.microsoft.com/download/dotnet/8.0';

function IsProcessRunning(const ExeName: String): Boolean;
var
  Locator, Service, Procs: Variant;
begin
  Result := False;
  try
    Locator := CreateOleObject('WbemScripting.SWbemLocator');
    Service := Locator.ConnectServer('.', 'root\CIMV2');
    Procs := Service.ExecQuery('SELECT ProcessId FROM Win32_Process WHERE Name = ''' + ExeName + '''');
    Result := (Procs.Count > 0);
  except
    Result := False;
  end;
end;

function IsSteamVRRunning: Boolean;
begin
  Result := IsProcessRunning('vrserver.exe') or IsProcessRunning('vrmonitor.exe');
end;

{ Returns False when the user gives up (or in silent mode, where the default answer is Cancel). }
function WaitForSteamVRClosed: Boolean;
begin
  Result := True;
  while IsSteamVRRunning do
  begin
    if SuppressibleMsgBox(CustomMessage('SteamVRRunning'), mbError, MB_RETRYCANCEL, IDCANCEL) = IDCANCEL then
    begin
      Result := False;
      Exit;
    end;
  end;
end;

procedure WaitForProcessExit(const ExeName: String; TimeoutMs: Integer);
var
  Waited: Integer;
begin
  Waited := 0;
  while IsProcessRunning(ExeName) and (Waited < TimeoutMs) do
  begin
    Sleep(250);
    Waited := Waited + 250;
  end;
end;

function GuiExePath: String;
begin
  Result := ExpandConstant('{app}\gui\{#AppExe}');
end;

{ Runs the installed GUI with an installer switch (--quit / --unregister-startup) and waits for it. }
procedure RunGuiSwitch(const Args: String);
var
  Code: Integer;
begin
  if FileExists(GuiExePath) then
    Exec(GuiExePath, Args, '', SW_HIDE, ewWaitUntilTerminated, Code);
end;

function IsDotNet8DesktopInstalled: Boolean;
var
  FindRec: TFindRec;
begin
  Result := False;
  if FindFirst(ExpandConstant('{commonpf64}\dotnet\shared\Microsoft.WindowsDesktop.App\8.*'), FindRec) then
  begin
    try
      repeat
        if (FindRec.Attributes and FILE_ATTRIBUTE_DIRECTORY) <> 0 then
          Result := True;
      until Result or not FindNext(FindRec);
    finally
      FindClose(FindRec);
    end;
  end;
end;

{ True if Key appears in Txt starting at character index I }
function MatchAt(const Txt, Key: String; I: Integer): Boolean;
var
  K: Integer;
begin
  Result := False;
  if I + Length(Key) - 1 > Length(Txt) then Exit;
  for K := 1 to Length(Key) do
    if Txt[I + K - 1] <> Key[K] then Exit;
  Result := True;
end;

{ First entry of "runtime" in %LOCALAPPDATA%\openvr\openvrpaths.vrpath (minimal JSON reading).
  Uses character indexing only: in Pascal Script, Pos() positions do not match string indexes
  when the text contains non-ASCII characters (e.g. Japanese folder names). }
function ReadOpenVrRuntimePath: String;
var
  Raw: AnsiString;
  Txt: String;
  I, N: Integer;
begin
  Result := '';
  if not LoadStringFromFile(ExpandConstant('{localappdata}\openvr\openvrpaths.vrpath'), Raw) then
    Exit;
  { SteamVR writes openvrpaths.vrpath as UTF-8 without BOM (paths may contain non-ASCII characters) }
  Txt := UTF8Decode(Raw);
  if Txt = '' then
    Txt := String(Raw);
  N := Length(Txt);

  { find "runtime" }
  I := 1;
  while (I <= N) and not MatchAt(Txt, '"runtime"', I) do
    I := I + 1;
  if I > N then Exit;
  I := I + Length('"runtime"');
  { skip to '[' and then to the opening quote of the first entry }
  while (I <= N) and (Txt[I] <> '[') do
    I := I + 1;
  while (I <= N) and (Txt[I] <> '"') do
    I := I + 1;
  if I > N then Exit;
  I := I + 1;
  { read the string value, decoding JSON escapes (\\, \/, \") }
  while (I <= N) and (Txt[I] <> '"') do
  begin
    if (Txt[I] = '\') and (I < N) then
      I := I + 1;
    Result := Result + Txt[I];
    I := I + 1;
  end;
  if I > N then
    Result := '';
end;

{ Same search order as scripts\find_vrpathreg.ps1 }
function FindVrPathReg: String;
var
  Candidate, SteamPath: String;
begin
  Result := '';
  Candidate := ReadOpenVrRuntimePath;
  if Candidate <> '' then
  begin
    Candidate := AddBackslash(Candidate) + 'bin\win64\vrpathreg.exe';
    if FileExists(Candidate) then
    begin
      Result := Candidate;
      Exit;
    end;
  end;
  if RegQueryStringValue(HKCU, 'Software\Valve\Steam', 'SteamPath', SteamPath) then
  begin
    StringChangeEx(SteamPath, '/', '\', True);
    Candidate := AddBackslash(SteamPath) + 'steamapps\common\SteamVR\bin\win64\vrpathreg.exe';
    if FileExists(Candidate) then
    begin
      Result := Candidate;
      Exit;
    end;
  end;
  Candidate := ExpandConstant('{commonpf32}\Steam\steamapps\common\SteamVR\bin\win64\vrpathreg.exe');
  if FileExists(Candidate) then
    Result := Candidate;
end;

function RunVrPathReg(const Verb: String; var Code: Integer): Boolean;
var
  Exe: String;
begin
  Result := False;
  Code := -1;
  Exe := FindVrPathReg;
  if Exe = '' then Exit;
  if Exec(Exe, Verb + ' "' + ExpandConstant('{app}\driver') + '"', '', SW_HIDE, ewWaitUntilTerminated, Code) then
    Result := (Code = 0);
end;

{ ---------------------------------------------------------------- install }

function InitializeSetup: Boolean;
var
  Code: Integer;
begin
  Result := True;
  if not IsDotNet8DesktopInstalled then
  begin
    if SuppressibleMsgBox(CustomMessage('DotNetMissing'), mbConfirmation, MB_YESNO, IDNO) = IDYES then
      ShellExec('open', DotNetDownloadUrl, '', '', SW_SHOWNORMAL, ewNoWait, Code);
  end;
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  Result := '';
  { SteamVR keeps the driver DLL loaded, so it must be closed before files are replaced }
  if not WaitForSteamVRClosed then
  begin
    Result := CustomMessage('SteamVRRunningAbort');
    Exit;
  end;
  { Update: make a running GUI exit so its files can be replaced (waits until the process is gone) }
  RunGuiSwitch('--quit');
end;

procedure CurStepChanged(CurStep: TSetupStep);
var
  Code: Integer;
begin
  if CurStep = ssPostInstall then
  begin
    if FindVrPathReg = '' then
      SuppressibleMsgBox(FmtMessage(CustomMessage('VrPathRegMissing'), [ExpandConstant('{app}\driver')]),
        mbInformation, MB_OK, IDOK)
    else if not RunVrPathReg('adddriver', Code) then
      SuppressibleMsgBox(FmtMessage(CustomMessage('VrPathRegFailed'), [IntToStr(Code)]),
        mbError, MB_OK, IDOK);
  end;
end;

{ ---------------------------------------------------------------- uninstall }

function InitializeUninstall: Boolean;
begin
  Result := WaitForSteamVRClosed;
end;

{ Deletes only the files the settings app writes (settings, backups, logs), then the folder if it is
  empty. Not DelTree: the folder also holds the SteamVR app manifest of whichever copy registered the
  auto start (possibly another copy), which only "--unregister-startup" of its owner may remove. }
procedure DeleteSettingsFiles(const Dir: String);
var
  FindRec: TFindRec;
begin
  DeleteFile(Dir + '\config.json');
  DeleteFile(Dir + '\config.bak.json');
  DeleteFile(Dir + '\config.json.tmp');
  DeleteFile(Dir + '\gui.log');
  DeleteFile(Dir + '\gui.log.old');
  { Left over if the settings app stopped while writing the manifest (the manifest itself is not ours to delete) }
  DeleteFile(Dir + '\roy_finger_smoother.vrmanifest.tmp');
  if FindFirst(Dir + '\config.corrupt_*.json', FindRec) then
  begin
    try
      repeat
        if (FindRec.Attributes and FILE_ATTRIBUTE_DIRECTORY) = 0 then
          DeleteFile(Dir + '\' + FindRec.Name);
      until not FindNext(FindRec);
    finally
      FindClose(FindRec);
    end;
  end;
  RemoveDir(Dir);
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  Code: Integer;
  SettingsDir: String;
begin
  if CurUninstallStep = usUninstall then
  begin
    { 1. Make a running GUI exit }
    RunGuiSwitch('--quit');
    { 2. Unregister the driver first, so a vrserver started by step 3 does not load our DLL }
    RunVrPathReg('removedriver', Code);
    { 3. Remove SteamVR / Windows auto start entries (may briefly start vrserver in utility mode) }
    RunGuiSwitch('--unregister-startup');
    WaitForProcessExit('vrserver.exe', 15000);
  end
  else if CurUninstallStep = usPostUninstall then
  begin
    SettingsDir := ExpandConstant('{userappdata}\RoyFingerSmoother');
    if DirExists(SettingsDir) and not UninstallSilent then
    begin
      if MsgBox(FmtMessage(CustomMessage('DeleteSettings'), [SettingsDir]),
          mbConfirmation, MB_YESNO or MB_DEFBUTTON2) = IDYES then
        DeleteSettingsFiles(SettingsDir);
    end;
  end;
end;
