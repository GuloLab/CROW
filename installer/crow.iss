; Installeur de CROW. À compiler par build.ps1, qui prépare out\app et donne Version.
#ifndef Version
  #error Lancer build.ps1
#endif
#define Task "CROW relais"

[Setup]
AppId={{6B0F3C52-9E1D-4C7A-8F55-2D6C1E9A7B40}
AppName=CROW
AppVersion={#Version}
AppVerName=CROW {#Version}
AppPublisher=CROW
VersionInfoVersion={#Version}
DefaultDirName={autopf}\CROW
; Dossier imposé : ailleurs, un programme ordinaire pourrait remplacer le relais, qui a les droits administrateur.
DisableDirPage=yes
UsePreviousAppDir=no
DisableProgramGroupPage=yes
PrivilegesRequired=admin
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.26100
ChangesAssociations=yes
; Seule la session de l'utilisateur qui installe est visée : démarrage automatique et données.
UsedUserAreasWarning=no
SetupIconFile=..\branding\crow.ico
UninstallDisplayIcon={app}\Crow.exe
UninstallDisplayName=CROW
WizardStyle=modern
Compression=lzma2/max
SolidCompression=yes
OutputDir=out
OutputBaseFilename=CROW-{#Version}

[Languages]
Name: fr; MessagesFile: compiler:Languages\French.isl

[CustomMessages]
fr.StillRunning=CROW est encore ouvert. Fermez-le depuis son icône, près de l'horloge, puis réessayez.
fr.DeleteData=Supprimer aussi vos captures enregistrées et vos réglages ?%n%nNon : ils restent dans votre profil et seront repris si vous réinstallez CROW.
fr.Project=Projet CROW

[Files]
Source: out\app\*; DestDir: {app}; Flags: ignoreversion recursesubdirs
Source: ..\THIRD-PARTY-NOTICES.txt; DestDir: {app}; Flags: ignoreversion
Source: ..\branding\ico\crow-file.ico; DestDir: {app}\Assets; Flags: ignoreversion

[Icons]
Name: {autoprograms}\CROW; Filename: {app}\Crow.exe

[Registry]
Root: HKLM; Subkey: Software\Classes\.crow; ValueType: string; ValueData: CROW.Project; Flags: uninsdeletekey
Root: HKLM; Subkey: Software\Classes\CROW.Project; ValueType: string; ValueData: {cm:Project}; Flags: uninsdeletekey
Root: HKLM; Subkey: Software\Classes\CROW.Project\DefaultIcon; ValueType: string; ValueData: {app}\Assets\crow-file.ico
Root: HKLM; Subkey: Software\Classes\CROW.Project\shell\open\command; ValueType: string; ValueData: """{app}\Crow.exe"" ""%1"""
; Le démarrage automatique se choisit dans CROW : ici, seulement le bon chemin s'il est déjà activé, et son retrait.
Root: HKCU; Subkey: Software\Microsoft\Windows\CurrentVersion\Run; ValueName: CROW; ValueType: string; ValueData: """{app}\Crow.exe"" --startup"; Check: StartsWithWindows
Root: HKCU; Subkey: Software\Microsoft\Windows\CurrentVersion\Run; ValueName: CROW; ValueType: none; Flags: dontcreatekey uninsdeletevalue
Root: HKCU; Subkey: Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run; ValueName: CROW; ValueType: none; Flags: dontcreatekey uninsdeletevalue

; Le dossier lui-même, s'il existait avant la première installation.
[UninstallDelete]
Type: dirifempty; Name: {app}

[Run]
; Par l'Explorateur : runasoriginaluser laisserait à CROW les droits administrateur d'un installeur lancé « en tant qu'administrateur ».
Filename: {win}\explorer.exe; Parameters: """{app}\Crow.exe"""; Description: {cm:LaunchProgram,CROW}; Flags: postinstall nowait skipifsilent

[Code]
const
  EVENT_MODIFY_STATE = 2;
  SYNCHRONIZE = $100000;

function OpenEvent(Access: Cardinal; Inherit: Boolean; Name: String): THandle; external 'OpenEventW@kernel32.dll stdcall';
function SetEvent(Event: THandle): Boolean; external 'SetEvent@kernel32.dll stdcall';
function CloseHandle(Handle: THandle): Boolean; external 'CloseHandle@kernel32.dll stdcall';

function StartsWithWindows: Boolean;
begin
  Result := RegValueExists(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Run', 'CROW');
end;

// Comme « Quitter » : CROW enregistre les éditeurs ouverts. Faux s'il tourne encore après dix secondes.
function CloseCrow: Boolean;
var
  Event: THandle;
  I: Integer;
begin
  Event := OpenEvent(EVENT_MODIFY_STATE, False, 'Local\CROW.Quit');
  if Event <> 0 then begin
    SetEvent(Event);
    CloseHandle(Event);
  end;
  for I := 1 to 100 do begin
    Event := OpenEvent(SYNCHRONIZE, False, 'Local\CROW.ShowSettings');
    Result := Event = 0;
    if Result then exit;
    CloseHandle(Event);
    Sleep(100);
  end;
end;

function Tasks: Variant;
var
  Service: Variant;
begin
  Service := CreateOleObject('Schedule.Service');
  Service.Connect;
  Result := Service.GetFolder('\');
end;

procedure StopRelay(Remove: Boolean);
var
  Folder: Variant;
  I: Integer;
begin
  try
    Folder := Tasks;
    Folder.GetTask('{#Task}').Stop(0);
    if Remove then Folder.DeleteTask('{#Task}', 0);
  except
    Log('Relais : ' + GetExceptionMessage); // pas encore installé
  end;
  for I := 1 to 50 do begin
    if not CheckForMutexes('Local\CROW.Relay') then exit;
    Sleep(100);
  end;
end;

// À l'ouverture de session, avec les droits administrateur de cet utilisateur, sans limite de durée et à priorité normale.
// ponytail: un seul utilisateur par poste, celui qui installe ; une tâche par compte le jour où il en faudra plusieurs.
procedure StartRelay;
var
  User, Xml: String;
begin
  User := GetEnv('USERDOMAIN') + '\' + GetUserNameString;
  StringChangeEx(User, '&', '&amp;', True);
  Xml := '<Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">' +
    '<Triggers><LogonTrigger><UserId>' + User + '</UserId></LogonTrigger></Triggers>' +
    '<Principals><Principal id="Author"><UserId>' + User + '</UserId><LogonType>InteractiveToken</LogonType><RunLevel>HighestAvailable</RunLevel></Principal></Principals>' +
    '<Settings><MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy><DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries><StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>' +
    '<ExecutionTimeLimit>PT0S</ExecutionTimeLimit><Priority>4</Priority></Settings>' +
    '<Actions Context="Author"><Exec><Command>"' + ExpandConstant('{app}') + '\Crow.Relay.exe"</Command></Exec></Actions></Task>';
  // 6 : créer ou remplacer ; 3 : session ouverte de l'utilisateur, sans mot de passe.
  Tasks.RegisterTask('{#Task}', Xml, 6, '', '', 3).Run('');
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  if CloseCrow then StopRelay(False) else Result := CustomMessage('StillRunning');
end;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  if CurStep = ssPostInstall then StartRelay;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  Data: String;
begin
  Data := ExpandConstant('{localappdata}\CROW');
  if CurUninstallStep = usUninstall then begin
    while not CloseCrow do
      if SuppressibleMsgBox(CustomMessage('StillRunning'), mbError, MB_RETRYCANCEL, IDCANCEL) = IDCANCEL then Abort;
    StopRelay(True);
  end
  else if (CurUninstallStep = usPostUninstall) and DirExists(Data) then begin
    if SuppressibleMsgBox(CustomMessage('DeleteData'), mbConfirmation, MB_YESNO or MB_DEFBUTTON2, IDNO) = IDYES then
      DelTree(Data, True, True, True)
    else begin
      DelTree(Data + '\logs', True, True, True);
      DelTree(Data + '\temp', True, True, True);
    end;
  end;
end;
