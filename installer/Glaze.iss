; Inno Setup script for Glaze. Build it through build.ps1, which publishes the app first and passes the
; version in. Modelled on File Labs' installer (vault: File Labs/Release si update.md).

#define AppName "Glaze"
#define AppExe "Glaze.exe"
#define AppPublisher "Protagonist Labs"

#ifndef AppVersion
  #define AppVersion "2.0.0"
#endif

[Setup]
; Never change AppId: it is what ties an update to the installation it replaces.
AppId={{93E393FD-2A35-4E0F-9CEE-B98EC1665065}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher={#AppPublisher}
AppPublisherURL=https://protagonistlabs.app/glaze/
VersionInfoVersion={#AppVersion}

; Per machine since 2.2, like every studio app (vault: Proiecte/Ecosistem-v3-foldere.md): installing and
; updating ask for admin. Setup.exe itself runs as the user and asks Windows on its own, so the updater's
; script starts it as before. An older per-user copy is removed in PrepareToInstall, after its data moved.
PrivilegesRequired=admin
DefaultDirName={autopf}\ProtagonistLabs\{#AppName}
DefaultGroupName={#AppName}
DisableProgramGroupPage=yes
DisableDirPage=yes
; Always here: an old per-user record must never steer a per-machine install into AppData.
UsePreviousAppDir=no
UninstallDisplayIcon={app}\{#AppExe}
UninstallDisplayName={#AppName}

ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible

CloseApplications=force
RestartApplications=no

OutputDir=..\dist
; Same name as the Electron build's: the site's download links are built from it.
OutputBaseFilename=Glaze-Setup-{#AppVersion}
SetupIconFile=..\build\icon.ico
Compression=lzma2/ultra64
SolidCompression=yes
WizardStyle=modern
; the build passes the "certum" sign tool when the certificate is there; Inno signs the installer and the uninstaller
#ifdef Signed
SignTool=certum
SignedUninstaller=yes
#endif

[Languages]
Name: "en"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "Create a desktop shortcut"; GroupDescription: "Shortcuts:"; Flags: unchecked

[Files]
Source: "..\dist\app\{#AppExe}"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
; Straight in the Start menu, where Glaze 1.x put it, so it takes that shortcut's place.
Name: "{autoprograms}\{#AppName}"; Filename: "{app}\{#AppExe}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExe}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#AppExe}"; Description: "Launch {#AppName}"; Flags: nowait postinstall skipifsilent runasoriginaluser
; An update (the updater or Launchpad runs this silently) starts Glaze again when it is done, as the user, not as admin. Through
; explorer.exe, because runasoriginaluser alone only works when Setup asked for UAC itself, and Launchpad's elevated copy doesn't.
Filename: "{win}\explorer.exe"; Parameters: """{app}\{#AppExe}"""; Flags: nowait runasoriginaluser; Check: ComesBack

[UninstallDelete]
; The unpacked page files and WebView2's data (sign-in included), where 2.2 keeps them and where they were
; before (a move that has not happened yet). Settings in %APPDATA%\ProtagonistLabs\Glaze stay.
Type: filesandordirs; Name: "{userappdata}\ProtagonistLabs\Glaze\Browser"
Type: filesandordirs; Name: "{localappdata}\Glaze"

[Code]
{ How the app was before Setup closed it, so that a silent install (the app's own update, or Launchpad's) leaves it the same
  way: an open app opens again, a closed one stays closed. }
function FindWindowExW(Parent, After: HWND; ClassName, Title: Cardinal): HWND; external 'FindWindowExW@user32.dll stdcall';
function IsWindowVisible(Wnd: HWND): BOOL; external 'IsWindowVisible@user32.dll stdcall';
function GetWindowTextLengthW(Wnd: HWND): Integer; external 'GetWindowTextLengthW@user32.dll stdcall';
function GetWindowLongW(Wnd: HWND; Index: Integer): Longint; external 'GetWindowLongW@user32.dll stdcall';
function GetWindowThreadProcessId(Wnd: HWND; var ProcessId: Cardinal): Cardinal; external 'GetWindowThreadProcessId@user32.dll stdcall';
function OpenProcess(Access: Cardinal; Inherit: BOOL; ProcessId: Cardinal): THandle; external 'OpenProcess@kernel32.dll stdcall';
function QueryFullProcessImageNameW(Process: THandle; Flags: Cardinal; Name: String; var Size: Cardinal): BOOL; external 'QueryFullProcessImageNameW@kernel32.dll stdcall';
function CloseHandle(Handle: THandle): BOOL; external 'CloseHandle@kernel32.dll stdcall';

var
  WasOpen: Boolean;

procedure NoteWindows(Exe: String);
var
  Wnd: HWND;
  ProcessId, Size: Cardinal;
  Process: THandle;
  Name: String;
begin
  Wnd := FindWindowExW(0, 0, 0, 0);
  while Wnd <> 0 do
  begin
    ProcessId := 0;
    GetWindowThreadProcessId(Wnd, ProcessId);
    Process := OpenProcess($1000, False, ProcessId);  { PROCESS_QUERY_LIMITED_INFORMATION }
    if Process <> 0 then
    begin
      Size := 1024;
      Name := StringOfChar(' ', Size);
      if QueryFullProcessImageNameW(Process, 0, Name, Size) then if CompareText(ExtractFileName(Copy(Name, 1, Size)), Exe) = 0 then
        { on the screen or minimized, with a title, and not a tool window; a Glaze already closing has none }
        if IsWindowVisible(Wnd) then if (GetWindowTextLengthW(Wnd) > 0) and ((GetWindowLongW(Wnd, -20) and $80) = 0) then WasOpen := True;
      CloseHandle(Process);
    end;
    Wnd := FindWindowExW(0, Wnd, 0, 0);
  end;
end;

function ComesBack(): Boolean;
begin
  Result := WizardSilent and WasOpen;
end;

const
  { electron-builder's key for Glaze 1.x: a UUID derived from the old appId, the same on every machine. }
  ElectronKey = 'Software\Microsoft\Windows\CurrentVersion\Uninstall\7acadde0-7765-52d7-add8-46fd458819c4';
  { Glaze 2.0-2.1, per user: the same AppId, in HKCU. }
  UserKey = 'Software\Microsoft\Windows\CurrentVersion\Uninstall\{93E393FD-2A35-4E0F-9CEE-B98EC1665065}_is1';

{ Setup cannot replace a file the running app holds open, so stop it first. Asked to close first, as the X
  button does: Glaze then waits for WebView2 to save the sign-in cookies (MainForm.OnFormClosing). Whatever
  is still running after ~6 s is ended. }
procedure StopGlaze();
var
  ResultCode, I: Integer;
begin
  Exec(ExpandConstant('{sys}\taskkill.exe'), '/IM {#AppExe}', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
  for I := 1 to 12 do
  begin
    Exec(ExpandConstant('{cmd}'), '/c tasklist /FI "IMAGENAME eq {#AppExe}" /NH | find /I "{#AppExe}"', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
    if ResultCode <> 0 then break;
    Sleep(500);
  end;
  Exec(ExpandConstant('{sys}\taskkill.exe'), '/F /IM {#AppExe}', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
  Sleep(300);
end;

{ data-move-begin: test\installer-move.ps1 compiles what is between these markers }
{ The rule every studio app follows (Ecosistem-v3-foldere.md §2, and app\Data.cs, which does the same at
  start): one rename when To is missing or empty; nothing when To already holds data; never a copy. False
  only when the rename failed - a file held open - which Glaze then retries at every start. }
function MoveFolder(From, ToDir: String): Boolean;
begin
  Result := True;
  if not DirExists(From) then exit;
  if DirExists(ToDir) then RemoveDir(ToDir); { only removes it when empty }
  if DirExists(ToDir) then
  begin
    Log(ToDir + ' already holds data; ' + From + ' stays where it is');
    exit;
  end;
  ForceDirectories(ExtractFileDir(ToDir));
  Result := RenameFile(From, ToDir);
  if not Result then Log('Could not move ' + From + ' to ' + ToDir + '; Glaze moves it when it starts');
end;

{ %APPDATA%\Glaze (settings, background) becomes %APPDATA%\ProtagonistLabs\Glaze, and %LOCALAPPDATA%\Glaze
  (WebView2's profile, the unpacked page files) its Browser folder - the second only after the first, or
  the new folder would hold data and keep the settings from following. }
procedure MoveData(Roaming, Local: String);
begin
  if MoveFolder(Roaming + '\Glaze', Roaming + '\ProtagonistLabs\Glaze') then
    MoveFolder(Local + '\Glaze', Roaming + '\ProtagonistLabs\Glaze\Browser');
end;
{ data-move-end }

{ A background.* put next to Glaze.exe (how one was chosen before Settings could), kept when Settings
  has none of its own. }
procedure KeepBackground(Dir, Data, Ext: String);
begin
  if FileExists(Dir + '\background.' + Ext) and not FileExists(Data + '\background.jpg')
    and not FileExists(Data + '\background.png') and not FileExists(Data + '\background.webp') then
  begin
    ForceDirectories(Data);
    FileCopy(Dir + '\background.' + Ext, Data + '\background.' + Ext, True);
  end;
end;

{ Glaze 2.0-2.1 installed per user. Its data has moved by now; its uninstaller is not run, because it
  deletes %LOCALAPPDATA%\Glaze ([UninstallDelete]). Its folder, Start menu and desktop shortcuts and
  record go. }
procedure RemoveUserGlaze();
var
  Dir, Data: String;
begin
  if not RegQueryStringValue(HKEY_CURRENT_USER, UserKey, 'InstallLocation', Dir) then exit;
  Dir := RemoveBackslash(Dir);
  Data := ExpandConstant('{userappdata}\ProtagonistLabs\Glaze');
  if (Dir <> '') and FileExists(Dir + '\{#AppExe}') and FileExists(Dir + '\unins000.exe')
    and (CompareText(Dir, ExpandConstant('{app}')) <> 0) then
  begin
    KeepBackground(Dir, Data, 'jpg');
    KeepBackground(Dir, Data, 'png');
    KeepBackground(Dir, Data, 'webp');
    DelTree(Dir, True, True, True);
  end;
  DeleteFile(ExpandConstant('{userprograms}\{#AppName}.lnk'));
  DeleteFile(ExpandConstant('{userdesktop}\{#AppName}.lnk'));
  RegDeleteKeyIncludingSubkeys(HKEY_CURRENT_USER, UserKey);
end;

{ Glaze 1.x (Electron) installed itself into the same folder under its own uninstaller. It is removed
  quietly first, so the Start menu is left with one Glaze. Its settings.json is kept and read by 2.x.
  An NSIS uninstaller normally copies itself to %TEMP%, starts that copy and returns at once - which let
  it delete this installer's new files after they were copied. "_?=<folder>" (last, unquoted) makes it
  run in place and return when done; what it then cannot delete (itself, the folder) is deleted here. }
procedure RemoveElectronGlaze();
var
  Command, Uninstaller, Dir: String;
  ResultCode: Integer;
begin
  if not RegQueryStringValue(HKEY_CURRENT_USER, ElectronKey, 'UninstallString', Command) then exit;
  { "C:\...\glaze\Uninstall Glaze.exe" /currentuser }
  Uninstaller := Copy(Command, 2, Pos('"', Copy(Command, 2, Length(Command))) - 1);
  Dir := ExtractFileDir(Uninstaller);
  if not FileExists(Uninstaller) then exit;
  Exec(Uninstaller, '/currentuser /S _?=' + Dir, Dir, SW_HIDE, ewWaitUntilTerminated, ResultCode);
  DelTree(Dir, True, True, True);
  RegDeleteKeyIncludingSubkeys(HKEY_CURRENT_USER, ElectronKey);
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  NoteWindows('{#AppExe}');
  StopGlaze();
  { The data first, then the old copies. }
  MoveData(ExpandConstant('{userappdata}'), ExpandConstant('{localappdata}'));
  RemoveElectronGlaze();
  RemoveUserGlaze();
  Result := '';
end;

function InitializeUninstall(): Boolean;
begin
  StopGlaze();
  Result := True;
end;

{ A silent Setup (the app's own update) that ends without installing, a file it could not replace say, has already closed
  the app: start the copy that is there again, and it offers the update as before. }
var
  UpdateBegun, UpdateIsIn: Boolean;

<event('InitializeWizard')>
procedure NoteBegun();
begin
  UpdateBegun := WizardSilent;
end;

<event('CurStepChanged')>
procedure NoteInstalled(CurStep: TSetupStep);
begin
  if CurStep = ssPostInstall then UpdateIsIn := True;
end;

<event('DeinitializeSetup')>
procedure StartAgain();
var
  ResultCode: Integer;
begin
  if UpdateBegun and WasOpen and not UpdateIsIn and FileExists(ExpandConstant('{app}\{#AppExe}')) then
  begin
    ExecAsOriginalUser(ExpandConstant('{win}\explorer.exe'), '"' + ExpandConstant('{app}\{#AppExe}') + '"', '', SW_SHOWNORMAL, ewNoWait, ResultCode);
  end;
end;
