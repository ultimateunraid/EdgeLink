; EdgeLink setup (Inno Setup 6). Build:  ISCC installer\EdgeLink.iss   (after companion\build.cmd)
; Per-user install: no administrator prompt. Output: dist\release\EdgeLink-Setup-<version>.exe

#define AppName "EdgeLink"
#define AppExe "EdgeLink.exe"
#define Src "..\dist\EdgeLink"
#define AppVer GetVersionNumbersString(Src + "\" + AppExe)
#define ShortVer Copy(AppVer, 1, RPos(".", AppVer) - 1)

[Setup]
AppId={{6C0B6A0E-7C1F-4E0B-9D4E-ED6E11A0C5F1}
AppName={#AppName}
AppVersion={#ShortVer}
AppVerName={#AppName} {#ShortVer}
AppPublisher=ultimateunraid
AppPublisherURL=https://github.com/ultimateunraid/EdgeLink
AppSupportURL=https://github.com/ultimateunraid/EdgeLink/issues
AppUpdatesURL=https://github.com/ultimateunraid/EdgeLink/releases
VersionInfoVersion={#AppVer}
DefaultDirName={localappdata}\Programs\EdgeLink
DisableProgramGroupPage=yes
DisableDirPage=auto
PrivilegesRequired=lowest
OutputDir=..\dist\release
OutputBaseFilename=EdgeLink-Setup-{#ShortVer}
SetupIconFile=..\companion\EdgeLink.ico
UninstallDisplayIcon={app}\{#AppExe}
LicenseFile=..\LICENSE
InfoBeforeFile=privacy.txt
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
CloseApplications=no

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "addon"; Description: "Install the WoW addon into my World of Warcraft folder"
Name: "icons"; Description: "Download item icons and map art from Wowhead (sends item IDs and zone names)"
Name: "startup"; Description: "Start EdgeLink when Windows starts"; Flags: unchecked

[Files]
; first in the list: the WoW folder page extracts and runs it before anything is installed
Source: "{#Src}\{#AppExe}"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#Src}\EdgeLink.exe.config"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\companion\EdgeLink.ini"; DestDir: "{app}"; Flags: onlyifdoesntexist
Source: "{#Src}\addon\*"; DestDir: "{app}\addon"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "{#Src}\widget\*"; DestDir: "{app}\widget"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "{#Src}\edgelink-wow.icuewidget"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\README.md"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\LICENSE"; DestDir: "{app}"; DestName: "LICENSE.txt"; Flags: ignoreversion
Source: "..\CODE_SIGNING_POLICY.md"; DestDir: "{app}"; Flags: ignoreversion

[InstallDelete]
; widget files are replaced as a set so nothing stale is served after an update
Type: filesandordirs; Name: "{app}\widget"

[Icons]
Name: "{userprograms}\EdgeLink"; Filename: "{app}\{#AppExe}"

[Registry]
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "EdgeLink"; ValueData: """{app}\{#AppExe}"""; Tasks: startup; Flags: uninsdeletevalue
; the tray app's own settings and its Start-with-Windows entry: removed on uninstall
Root: HKCU; Subkey: "Software\EdgeLink"; Flags: dontcreatekey uninsdeletekey
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: none; ValueName: "EdgeLink"; Flags: dontcreatekey uninsdeletevalue

[Run]
; the WoW addon is installed by InstallWowAddon below, which reports when it did not work
Filename: "{app}\{#AppExe}"; Description: "Start EdgeLink now"; Flags: nowait postinstall skipifsilent
; an update started from EdgeLink itself (silent, /EDGELINKUPDATE): start EdgeLink again when done
Filename: "{app}\{#AppExe}"; Flags: nowait runasoriginaluser; Check: IsEdgeLinkUpdate
Filename: "{app}\edgelink-wow.icuewidget"; Description: "Add the widget to iCUE (accept the import in iCUE, then place it on the Edge)"; Flags: shellexec nowait postinstall skipifsilent; Check: IcueKnowsWidgets

[UninstallRun]
Filename: "{app}\{#AppExe}"; Parameters: "--uninstall-addon"; RunOnceId: "RemoveAddon"; Flags: runhidden

[Code]
var
  WowPage: TWizardPage;
  WowInfo: TNewStaticText;
  WowBox: TNewComboBox;
  WowSkip: TNewCheckBox;
  WowSearched: Boolean;

// A folder as a quoted argument. A trailing backslash would swallow the quote, so D:\ is passed as D:\. (same folder).
function QuoteDir(Dir: String): String;
begin
  Dir := RemoveBackslash(Dir);
  if Copy(Dir, Length(Dir), 1) = ':' then Dir := Dir + '\.';
  Result := '"' + Dir + '"';
end;

// Runs EdgeLink.exe --find-wow (from the temp folder: nothing is installed yet). Folder '' = search this PC,
// otherwise check that folder. False when the helper could not run at all.
function FindWow(Folder: String; var Roots: TArrayOfString): Boolean;
var rc: Integer; outFile, args: String;
begin
  Result := False;
  SetArrayLength(Roots, 0);
  outFile := ExpandConstant('{tmp}\wow-folders.txt');
  DeleteFile(outFile);
  args := '--find-wow "' + outFile + '"';
  if Folder <> '' then args := args + ' ' + QuoteDir(Folder);
  try
    if not FileExists(ExpandConstant('{tmp}\{#AppExe}')) then ExtractTemporaryFile('{#AppExe}');
    if Exec(ExpandConstant('{tmp}\{#AppExe}'), args, '', SW_HIDE, ewWaitUntilTerminated, rc) then
      Result := ((rc = 0) or (rc = 2)) and LoadStringsFromFile(outFile, Roots);
  except
    Log('WoW folder search failed: ' + GetExceptionMessage);
  end;
end;

procedure WowBrowseClick(Sender: TObject);
var dir: String;
begin
  dir := WowBox.Text;
  if BrowseForFolder('Choose your World of Warcraft folder (the one with _forever_ or _retail_ inside).', dir, False) then
    WowBox.Text := dir;
end;

procedure WowSkipClick(Sender: TObject);
begin
  WowBox.Enabled := not WowSkip.Checked;
end;

procedure InitializeWizard;
var browse: TNewButton;
begin
  WowPage := CreateCustomPage(wpSelectTasks, 'World of Warcraft folder', 'Where should the EdgeLink addon be installed?');

  WowInfo := TNewStaticText.Create(WowPage);
  WowInfo.Parent := WowPage.Surface;
  WowInfo.AutoSize := False;
  WowInfo.WordWrap := True;
  WowInfo.SetBounds(0, 0, WowPage.SurfaceWidth, ScaleY(54));

  browse := TNewButton.Create(WowPage);
  browse.Parent := WowPage.Surface;
  browse.Caption := 'B&rowse...';
  browse.SetBounds(WowPage.SurfaceWidth - ScaleX(80), ScaleY(61), ScaleX(80), ScaleY(23));
  browse.OnClick := @WowBrowseClick;

  WowBox := TNewComboBox.Create(WowPage);
  WowBox.Parent := WowPage.Surface;
  WowBox.Style := csDropDown;
  WowBox.SetBounds(0, ScaleY(62), WowPage.SurfaceWidth - ScaleX(90), ScaleY(21));

  WowSkip := TNewCheckBox.Create(WowPage);
  WowSkip.Parent := WowPage.Surface;
  WowSkip.Caption := '&Don''t install the addon now (EdgeLink shows nothing without it)';
  WowSkip.SetBounds(0, ScaleY(98), WowPage.SurfaceWidth, ScaleY(20));
  WowSkip.OnClick := @WowSkipClick;
end;

function ShouldSkipPage(PageID: Integer): Boolean;
begin
  Result := (PageID = WowPage.ID) and not WizardIsTaskSelected('addon');
end;

procedure CurPageChanged(CurPageID: Integer);
var roots: TArrayOfString; i: Integer;
begin
  if (CurPageID <> WowPage.ID) or WowSearched or WizardSilent() then exit;
  WowSearched := True;
  FindWow('', roots);
  for i := 0 to GetArrayLength(roots) - 1 do WowBox.Items.Add(roots[i]);
  if GetArrayLength(roots) = 0 then
    WowInfo.Caption := 'Setup couldn''t find World of Warcraft on this PC. Click Browse and choose your World of Warcraft folder, on any drive.'
  else begin
    WowBox.ItemIndex := 0;
    if GetArrayLength(roots) = 1 then
      WowInfo.Caption := 'Setup found World of Warcraft here. If this isn''t the one you play, click Browse and choose the right folder.'
    else
      WowInfo.Caption := 'Setup found more than one World of Warcraft folder. Pick the one you play from the list, or click Browse.';
  end;
end;

function NextButtonClick(CurPageID: Integer): Boolean;
var roots: TArrayOfString; dir: String;
begin
  Result := True;
  if (CurPageID <> WowPage.ID) or WizardSilent() or WowSkip.Checked then exit;
  dir := Trim(WowBox.Text);
  if dir = '' then
  begin
    MsgBox('Choose your World of Warcraft folder, or tick "Don''t install the addon now".', mbError, MB_OK);
    Result := False;
  end
  else if FindWow(dir, roots) then
  begin
    if GetArrayLength(roots) > 0 then WowBox.Text := roots[0]
    else begin
      MsgBox('There is no World of Warcraft in this folder:' + #13#10 + dir + #13#10#13#10 +
             'Choose the folder that has _forever_ or _retail_ inside, or tick "Don''t install the addon now".', mbError, MB_OK);
      Result := False;
    end;
  end;
end;

// Copies the addon into WoW and says so when that did not work. A silent setup (updates) uses /WOWDIR="folder" when
// given, otherwise EdgeLink's remembered or detected folders; the tray app shows a notice if there are none.
procedure InstallWowAddon;
var rc: Integer; dir, args: String;
begin
  if not WizardIsTaskSelected('addon') or WowSkip.Checked then exit;
  if WizardSilent() then dir := ExpandConstant('{param:WOWDIR|}') else dir := Trim(WowBox.Text);
  args := '--install-addon';
  if dir <> '' then args := args + ' --wow ' + QuoteDir(dir);
  WizardForm.StatusLabel.Caption := 'Installing the WoW addon...';
  if not Exec(ExpandConstant('{app}\{#AppExe}'), args, '', SW_HIDE, ewWaitUntilTerminated, rc) then rc := -1;
  Log('WoW addon install returned ' + IntToStr(rc));
  if (rc <> 0) and not WizardSilent() then
  begin
    if rc = 3 then
      MsgBox('The WoW addon could not be copied into every game folder. Close World of Warcraft, then right-click the EdgeLink tray icon and choose "Install / update WoW addon".', mbError, MB_OK)
    else
      MsgBox('The WoW addon was NOT installed, so EdgeLink will have nothing to show yet.' + #13#10#13#10 +
             'Right-click the EdgeLink tray icon and choose "Choose WoW folder..." to try again.', mbError, MB_OK);
  end;
end;

procedure StopEdgeLink;
var rc: Integer;
begin
  Exec(ExpandConstant('{sys}\taskkill.exe'), '/IM {#AppExe} /F', '', SW_HIDE, ewWaitUntilTerminated, rc);
  Sleep(400);
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  StopEdgeLink;
  Result := '';
end;

function InitializeUninstall(): Boolean;
begin
  StopEdgeLink;
  Result := True;
end;

function IsEdgeLinkUpdate(): Boolean;
var i: Integer;
begin
  Result := False;
  for i := 1 to ParamCount do
    if CompareText(ParamStr(i), '/EDGELINKUPDATE') = 0 then Result := True;
end;

function IcueKnowsWidgets(): Boolean;
begin
  Result := RegKeyExists(HKCR, '.icuewidget') or RegKeyExists(HKCU, 'Software\Classes\.icuewidget');
end;

procedure DisableIcons;
var lines: TArrayOfString; i: Integer; ini: String;
begin
  ini := ExpandConstant('{app}\EdgeLink.ini');
  if LoadStringsFromFile(ini, lines) then
  begin
    for i := 0 to GetArrayLength(lines) - 1 do
      if Pos('icons=', Lowercase(Trim(lines[i]))) = 1 then lines[i] := 'Icons=false';
    SaveStringsToFile(ini, lines, False);
  end;
end;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  if (CurStep = ssPostInstall) and not WizardIsTaskSelected('icons') then DisableIcons;
  if CurStep = ssPostInstall then InstallWowAddon;
  if (CurStep = ssPostInstall) and not WizardSilent() and not IcueKnowsWidgets() then
    MsgBox('iCUE was not found, so the widget was not opened. After installing iCUE, right-click the EdgeLink tray icon and choose "Install widget in iCUE".', mbInformation, MB_OK);
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
begin
  if CurUninstallStep = usPostUninstall then
    if MsgBox('Also delete EdgeLink''s saved data (log, image cache, learned trails, saved inventories)?', mbConfirmation, MB_YESNO or MB_DEFBUTTON2) = IDYES then
      DelTree(ExpandConstant('{localappdata}\EdgeLink'), True, True, True);
end;
