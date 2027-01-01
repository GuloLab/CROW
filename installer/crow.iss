; Installeur de CROW. À compiler par build.ps1, qui prépare out\app et donne Version.
#ifndef Version
  #error Lancer build.ps1
#endif
#define Task "CROW relais"
#define Opener "CROW ouverture"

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
; Un seul clic : l'accueil porte le bouton « Installer ».
DisableWelcomePage=no
DisableReadyPage=yes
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
; Couleurs de branding/charte.html. En contraste élevé, Windows garde les siennes.
WizardStyle=modern dark includetitlebar hidebevels
WizardBackColor=#15181E
WizardImageFile=cote.png
WizardSmallImageFile=coin.png
WizardSmallImageBackColor=#15181E
Compression=lzma2/max
SolidCompression=yes
; Journal dans %TEMP%, « Setup Log… » : il dit notamment si CROW a été lancé à la fin.
SetupLogging=yes
OutputDir=out
OutputBaseFilename=CROW-{#Version}

[Languages]
Name: fr; MessagesFile: compiler:Languages\French.isl

[Messages]
fr.WelcomeLabel1=CROW {#Version}
fr.WelcomeLabel2=Capturez une zone, une fenêtre ou un écran, annotez l'image et collez-la où vous voulez.%n%nSi CROW est ouvert, il sera fermé et vos captures en cours seront enregistrées.
fr.ClickNext=
fr.FinishedHeadingLabel=CROW est installé
fr.FinishedLabel=CROW se place près de l'horloge, dans la barre des tâches.%n%nAu premier lancement, il vous propose de capturer avec la touche Impr. écran.
fr.FinishedLabelNoIcons=CROW se place près de l'horloge, dans la barre des tâches.%n%nAu premier lancement, il vous propose de capturer avec la touche Impr. écran.
fr.ClickFinish=

[CustomMessages]
fr.Open=Ouvrir CROW maintenant
fr.StillRunning=CROW est encore ouvert. Fermez-le depuis son icône, près de l'horloge, puis réessayez.
fr.DeleteData=Supprimer aussi vos captures enregistrées et vos réglages ?%n%nNon : ils restent dans votre profil et seront repris si vous réinstallez CROW.
fr.Project=Projet CROW

#ifdef Rust
; Ce que la version C# laisserait à côté de celle-ci (PLAN-RUST, L10).
[InstallDelete]
Type: files; Name: {app}\*.dll
Type: files; Name: {app}\*.json
Type: files; Name: {app}\Crow.pdb
Type: files; Name: {app}\createdump.exe
Type: files; Name: {app}\DOTNET-THIRD-PARTY-NOTICES.txt
Type: files; Name: {app}\SKIA-THIRD-PARTY-NOTICES.txt
Type: filesandordirs; Name: {app}\fr
Type: files; Name: {app}\Assets\crow-tray-*.ico
#endif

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

// Dans la session de cet utilisateur, sans limite de durée et à priorité normale.
// ponytail: un seul utilisateur par poste, celui qui installe ; une tâche par compte le jour où il en faudra plusieurs.
function AddTask(Name, Exe, Level: String; AtLogon: Boolean): Variant;
var
  User, Triggers, Xml: String;
begin
  User := GetEnv('USERDOMAIN') + '\' + GetUserNameString;
  StringChangeEx(User, '&', '&amp;', True);
  StringChangeEx(User, '<', '&lt;', True); // une variable d'environnement ne doit pas pouvoir ajouter une action à la tâche
  StringChangeEx(User, '>', '&gt;', True);
  if AtLogon then Triggers := '<Triggers><LogonTrigger><UserId>' + User + '</UserId></LogonTrigger></Triggers>';
  Xml := '<Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">' +
    Triggers +
    '<Principals><Principal id="Author"><UserId>' + User + '</UserId><LogonType>InteractiveToken</LogonType><RunLevel>' + Level + '</RunLevel></Principal></Principals>' +
    '<Settings><MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy><DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries><StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>' +
    '<ExecutionTimeLimit>PT0S</ExecutionTimeLimit><Priority>4</Priority></Settings>' +
    '<Actions Context="Author"><Exec><Command>"' + ExpandConstant('{app}') + '\' + Exe + '"</Command></Exec></Actions></Task>';
  // 6 : créer ou remplacer ; 3 : session ouverte de l'utilisateur, sans mot de passe.
  Result := Tasks.RegisterTask(Name, Xml, 6, '', '', 3);
end;

// À chaque ouverture de session, avec les droits administrateur.
procedure StartRelay;
begin
  AddTask('{#Task}', 'Crow.Relay.exe', 'HighestAvailable', True).Run('');
end;

// Par une tâche, retirée aussitôt : lancé d'ici, CROW aurait les droits administrateur. La retirer ne le ferme pas.
procedure OpenCrow;
var
  Event: THandle;
  I: Integer;
begin
  try
    AddTask('{#Opener}', 'Crow.exe', 'LeastPrivilege', False).Run('');
    for I := 1 to 50 do begin
      Event := OpenEvent(SYNCHRONIZE, False, 'Local\CROW.ShowSettings');
      if Event <> 0 then break;
      Sleep(100);
    end;
    if Event <> 0 then begin
      CloseHandle(Event);
      Log('CROW est ouvert');
    end
    else Log('CROW ne s''est pas ouvert');
    Tasks.DeleteTask('{#Opener}', 0);
  except
    Log('Ouverture de CROW : ' + GetExceptionMessage);
  end;
end;

var
  Bar, Back: TBitmapImage;
  OpenBox: TNewCheckBox;
  Closed, Installed: Boolean;

// Mise à jour lancée depuis CROW, qui l'a fermé : il se rouvre, sans les droits administrateur.
function Reopens: Boolean;
var
  I: Integer;
begin
  Result := False;
  for I := 1 to ParamCount do
    if CompareText(ParamStr(I), '/reopen') = 0 then Result := True;
end;

function Band(Gauge: TNewProgressBar; Width: Integer; Color: TColor): TBitmapImage;
var
  Pixel: TRect;
begin
  Result := TBitmapImage.Create(Gauge.Owner);
  Result.Parent := Gauge.Parent;
  Result.SetBounds(Gauge.Left, Gauge.Top, Width, ScaleY(8));
  Result.Stretch := True;
  Pixel.Right := 1;
  Pixel.Bottom := 1;
  Result.Bitmap.Width := 1;
  Result.Bitmap.Height := 1;
  Result.Bitmap.Canvas.Brush.Color := Color;
  Result.Bitmap.Canvas.FillRect(Pixel);
end;

// La barre de Windows n'accepte pas de couleur : deux bandes la remplacent.
procedure Amber(Gauge: TNewProgressBar);
begin
  if HighContrastActive then exit;
  Back := Band(Gauge, Gauge.Width, $3C322E);
  Bar := Band(Gauge, 0, $00B0FF); // bleu, vert, rouge
  Gauge.Visible := False;
end;

procedure Fill(Done, Total: Integer);
begin
  if (Bar <> nil) and (Total > 0) then Bar.Width := Round(1.0 * Back.Width * Done / Total);
end;

procedure InitializeWizard;
begin
  Amber(WizardForm.ProgressGauge);
  WizardForm.FilenameLabel.Visible := False;
  // Pas par [Run] : sa case se bascule d'un clic n'importe où sur sa ligne.
  OpenBox := TNewCheckBox.Create(WizardForm);
  OpenBox.Parent := WizardForm.FinishedPage;
  OpenBox.Caption := CustomMessage('Open');
  OpenBox.Checked := True;
end;

procedure InitializeUninstallProgressForm;
begin
  Amber(UninstallProgressForm.ProgressBar);
end;

procedure CurPageChanged(CurPageID: Integer);
begin
  if CurPageID = wpWelcome then WizardForm.NextButton.Caption := SetupMessage(msgButtonInstall);
  if CurPageID = wpFinished then
    OpenBox.SetBounds(WizardForm.FinishedLabel.Left, WizardForm.FinishedLabel.Top + WizardForm.FinishedLabel.Height + ScaleY(16), ScaleX(190), ScaleY(20));
end;

procedure CurInstallProgressChanged(CurProgress, MaxProgress: Integer);
begin
  if Bar <> nil then Back.Width := WizardForm.ProgressGauge.Width;
  Fill(CurProgress, MaxProgress);
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  Closed := CloseCrow;
  if Closed then StopRelay(False) else Result := CustomMessage('StillRunning');
end;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  if CurStep = ssPostInstall then StartRelay;
  if CurStep <> ssDone then exit;
  Installed := True;
  if WizardSilent then begin
    if Reopens then OpenCrow;
  end
  else if OpenBox.Checked then OpenCrow else Log('CROW reste fermé : case décochée');
end;

// Mise à jour lancée par CROW puis interrompue : il revient, avec son relais.
procedure DeinitializeSetup;
begin
  if Closed and Reopens and not Installed then
    try
      StartRelay;
      OpenCrow;
    except
      Log('Retour de CROW : ' + GetExceptionMessage);
    end;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  Data: String;
begin
  Data := ExpandConstant('{localappdata}\CROW');
  if CurUninstallStep = usUninstall then begin
    Fill(1, 3);
    UninstallProgressForm.Update;
    while not CloseCrow do
      if SuppressibleMsgBox(CustomMessage('StillRunning'), mbError, MB_RETRYCANCEL, IDCANCEL) = IDCANCEL then Abort;
    StopRelay(True);
    Fill(2, 3);
    UninstallProgressForm.Update;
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
