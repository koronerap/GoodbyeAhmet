; Builds the Windows installer. publish.ps1 compiles this and passes:
;   Version      the version in GoodbyeAhmetWPF.csproj
;   InstallerId  the id in GoodbyeAhmetWPF.csproj, which must never change
;   Files        the folder dotnet publish wrote
; With TestBuild defined it installs next to a real copy without touching it.

#define AppName "Goodbye Ahmet"
#define AppExe "GoodbyeAhmetWPF.exe"
#ifdef TestBuild
  #define AppName "Goodbye Ahmet Test"
#endif

[Setup]
AppId={#InstallerId}
AppName={#AppName}
AppVersion={#Version}
AppVerName={#AppName} {#Version}
AppPublisher=Goodbye Ahmet
AppPublisherURL=https://goodbyeahmet.com
AppSupportURL=https://github.com/koronerap/GoodbyeAhmet/issues
VersionInfoVersion={#Version}
DefaultDirName={autopf}\{#AppName}
DisableProgramGroupPage=yes
DisableReadyPage=yes
PrivilegesRequired=admin
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0
; The app is closed in PrepareToInstall, because closing its window only hides it.
CloseApplications=no
SetupIconFile=..\favicon.ico
UninstallDisplayIcon={app}\{#AppExe}
UninstallDisplayName={#AppName}
WizardStyle=modern dynamic
Compression=lzma2/max
SolidCompression=yes
OutputDir=..\publish
OutputBaseFilename=GoodbyeAhmet-Setup-v{#Version}

[Languages]
Name: "en"; MessagesFile: "compiler:Default.isl"
Name: "tr"; MessagesFile: "compiler:Languages\Turkish.isl"
Name: "de"; MessagesFile: "compiler:Languages\German.isl"
Name: "es"; MessagesFile: "compiler:Languages\Spanish.isl"
Name: "fr"; MessagesFile: "compiler:Languages\French.isl"
Name: "pt"; MessagesFile: "compiler:Languages\Portuguese.isl"
Name: "ru"; MessagesFile: "compiler:Languages\Russian.isl"
Name: "el"; MessagesFile: "languages\Greek.isl"
Name: "zhcn"; MessagesFile: "languages\ChineseSimplified.isl"
Name: "zhtw"; MessagesFile: "languages\ChineseTraditional.isl"

[CustomMessages]
en.RemoveSettings=Delete your settings and logs as well?
tr.RemoveSettings=Ayarların ve günlük kayıtların da silinsin mi?
de.RemoveSettings=Auch deine Einstellungen und Protokolle löschen?
es.RemoveSettings=¿Eliminar también tus ajustes y registros?
fr.RemoveSettings=Supprimer aussi vos réglages et journaux ?
pt.RemoveSettings=Eliminar também as suas definições e registos?
ru.RemoveSettings=Удалить также ваши настройки и журналы?
el.RemoveSettings=Να διαγραφούν και οι ρυθμίσεις και τα αρχεία καταγραφής;
zhcn.RemoveSettings=是否同时删除您的设置和日志？
zhtw.RemoveSettings=是否同時刪除您的設定和記錄？

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; Flags: unchecked

[Files]
Source: "{#Files}\*"; DestDir: "{app}"; Flags: recursesubdirs ignoreversion

[Icons]
Name: "{autoprograms}\{#AppName}"; Filename: "{app}\{#AppExe}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExe}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#AppExe}"; Description: "{cm:LaunchProgram,{#AppName}}"; Flags: nowait postinstall skipifsilent runascurrentuser

[UninstallDelete]
; What the in-app updater may have added since the installation.
Type: filesandordirs; Name: "{app}\essentials"
Type: filesandordirs; Name: "{app}\local"
Type: files; Name: "{app}\*.gaold"
Type: dirifempty; Name: "{app}"

[Code]
// Ends running copies of the app. An empty folder means every copy, so that someone
// moving from the zip package does not end up with the old one still in the tray.
// The app's helper programs end together with it.
procedure StopApp(Folder: String);
var
  Locator, Service, Processes, Process: Variant;
  I: Integer;
  Path: String;
  Found: Boolean;
begin
  Found := False;
  try
    Locator := CreateOleObject('WbemScripting.SWbemLocator');
    Service := Locator.ConnectServer('.', 'root\cimv2');
    Processes := Service.ExecQuery('SELECT * FROM Win32_Process WHERE Name = ''{#AppExe}''');
    for I := 0 to Processes.Count - 1 do
    begin
      Process := Processes.ItemIndex(I);
      Path := '';
      if not VarIsNull(Process.ExecutablePath) then
        Path := Process.ExecutablePath;
      if (Folder = '') or (Pos(Lowercase(AddBackslash(Folder)), Lowercase(Path)) = 1) then
      begin
        Log('Ending ' + Path);
        Process.Terminate();
        Found := True;
      end;
    end;
  except
    Log('Could not end the app: ' + GetExceptionMessage);
  end;
  if Found then
    Sleep(1500);
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
#ifdef TestBuild
  StopApp(ExpandConstant('{app}'));
#else
  StopApp('');
#endif
  Result := '';
end;

procedure CurUninstallStepChanged(Step: TUninstallStep);
var
  Arguments: String;
  Code: Integer;
begin
  if Step <> usUninstall then
    Exit;
  StopApp(ExpandConstant('{app}'));
  // The app knows best what it left outside its folder.
  Arguments := '--remove';
  if SuppressibleMsgBox(CustomMessage('RemoveSettings'), mbConfirmation, MB_YESNO or MB_DEFBUTTON2, IDNO) = IDYES then
    Arguments := Arguments + ' --remove-settings';
  if not Exec(ExpandConstant('{app}\{#AppExe}'), Arguments, '', SW_HIDE, ewWaitUntilTerminated, Code) then
    Log('Could not run the clean-up: ' + SysErrorMessage(Code))
  else
    Log('Clean-up finished with ' + IntToStr(Code));
end;
