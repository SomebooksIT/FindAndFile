; Costruito da tools/setup.ps1, che prepara prima dist\app.
#define App "FindAndFile"
#define Exe App + ".exe"
#define Everything "Everything-1.4.1.1032.x64-Setup.exe"

[Setup]
AppId={{6E0B4A55-3C1B-4C53-9B5B-0C6C4B0E7F1A}
AppName={#App}
AppVersion={#GetStringFileInfo("..\dist\app\" + Exe, "ProductVersion")}
AppVerName={#App}
VersionInfoVersion={#GetVersionNumbersString("..\dist\app\" + Exe)}
; solo per l'utente: nessuna richiesta di permessi
PrivilegesRequired=lowest
DefaultDirName={autopf}\{#App}
DisableDirPage=yes
DisableProgramGroupPage=yes
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.19041
; l'app si chiude con l'evento qui sotto: il metodo di Windows interromperebbe le operazioni sui file
CloseApplications=no
SetupMutex={#App}Setup
ShowLanguageDialog=no
WizardStyle=modern
SetupIconFile=..\src\Scatto\Scatto.ico
UninstallDisplayIcon={app}\{#Exe}
SolidCompression=yes
OutputDir=..\dist
OutputBaseFilename={#App}-Setup

[Languages]
Name: en; MessagesFile: "compiler:Default.isl"
Name: it; MessagesFile: "compiler:Languages\Italian.isl"

[Messages]
en.WizardSelectTasks=Everything
it.WizardSelectTasks=Everything
en.SelectTasksDesc=The program FindAndFile uses to find files instantly.
it.SelectTasksDesc=Il programma con cui FindAndFile trova i file all'istante.
en.SelectTasksLabel2=It is free and made by voidtools. If you already use it, clear the box.
it.SelectTasksLabel2=È gratuito ed è fatto da voidtools. Se lo usi già, togli la spunta.

[CustomMessages]
en.Everything=Also install Everything (needed to search the whole PC). Windows will ask for permission.
it.Everything=Installa anche Everything (serve per cercare in tutto il PC). Windows chiederà il permesso.
en.InstallingEverything=Installing Everything...
it.InstallingEverything=Installazione di Everything...
en.EverythingFailed=FindAndFile is installed, but Everything is not. Without it, search only covers the open folder.%n%nTo add it, open this installer again or download it from voidtools.com.
it.EverythingFailed=FindAndFile è installata, ma Everything no. Senza, la ricerca copre solo la cartella aperta.%n%nPer aggiungerlo riapri questa installazione oppure scaricalo da voidtools.com.
en.StillOpen=FindAndFile is still open: it may be working on your files.%n%nIt will close by itself when it is done: then choose Retry. If you choose Cancel, nothing is changed, but FindAndFile will still close when it is done.
it.StillOpen=FindAndFile è ancora aperta: forse sta lavorando sui tuoi file.%n%nSi chiuderà da sola appena ha finito: a quel punto scegli Riprova. Se scegli Annulla non cambia nulla, ma FindAndFile si chiuderà comunque appena ha finito.
en.NotClosed=FindAndFile is still open. Nothing has been changed.
it.NotClosed=FindAndFile è ancora aperta. Non è stato cambiato nulla.
en.RemoveSettings=Also delete FindAndFile's settings: tabs and favorites?%n%nYour files will not be touched.
it.RemoveSettings=Cancellare anche le impostazioni di FindAndFile: schede e preferiti?%n%nI tuoi file non verranno toccati.

[Tasks]
Name: everything; Description: "{cm:Everything}"; Check: EverythingMissing

[Files]
Source: "..\dist\app\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs
Source: "..\third_party\everything\License.txt"; DestDir: "{app}\licenze\everything"; Flags: ignoreversion
Source: "..\third_party\everything\{#Everything}"; DestDir: "{tmp}"; Flags: deleteafterinstall; Tasks: everything

[Icons]
Name: "{autoprograms}\{#App}"; Filename: "{app}\{#Exe}"

[Run]
Filename: "{app}\{#Exe}"; Description: "{cm:LaunchProgram,{#App}}"; Flags: nowait postinstall skipifsilent
; aggiornamento chiesto dall'app (src/Scatto/MainWindow.Updates.cs): la riapre
Filename: "{app}\{#Exe}"; Flags: nowait; Check: IsUpdate

[Code]
const
  EventModifyState = 2;
  UninstallKey = 'Software\Microsoft\Windows\CurrentVersion\Uninstall';
  RunKey = 'Software\Microsoft\Windows\CurrentVersion\Run';

function OpenEvent(Access: DWORD; Inherit: BOOL; Name: String): THandle; external 'OpenEventW@kernel32.dll stdcall';
function SetEvent(Event: THandle): BOOL; external 'SetEvent@kernel32.dll stdcall';
function CloseHandle(Handle: THandle): BOOL; external 'CloseHandle@kernel32.dll stdcall';

function IsInstalled(Root: Integer): Boolean;
var
  Keys: TArrayOfString;
  Name: String;
  I: Integer;
begin
  Result := False;
  if RegGetSubkeyNames(Root, UninstallKey, Keys) then
    for I := 0 to GetArrayLength(Keys) - 1 do
      if RegQueryStringValue(Root, UninstallKey + '\' + Keys[I], 'DisplayName', Name) and (Pos('everything ', Lowercase(Name) + ' ') = 1) then
        Result := True;
end;

function IsUpdate: Boolean;
begin
  Result := ExpandConstant('{param:AGGIORNA|0}') = '1';
end;

// Acceso (anche in versione portatile) o tra i programmi installati, in qualunque cartella e versione.
function EverythingMissing: Boolean;
begin
  Result := (FindWindowByClassName('EVERYTHING_TASKBAR_NOTIFICATION') = 0)
    and not IsInstalled(HKLM64) and not IsInstalled(HKLM32) and not IsInstalled(HKCU);
end;

// Chiede all'app di chiudersi (Residency.cs) e aspetta fino a 10 secondi. Falso se l'utente rinuncia.
function CloseApp: Boolean;
var
  Event: THandle;
  Tries: Integer;
begin
  Result := True;
  while CheckForMutexes('{#App},{#App}.Job') do
  begin
    Event := OpenEvent(EventModifyState, False, 'Local\{#App}.Exit');
    if Event <> 0 then
    begin
      SetEvent(Event);
      CloseHandle(Event);
    end;
    for Tries := 1 to 50 do
      if CheckForMutexes('{#App},{#App}.Job') then Sleep(200);
    if CheckForMutexes('{#App},{#App}.Job') then
      if SuppressibleMsgBox(CustomMessage('StillOpen'), mbInformation, MB_RETRYCANCEL, IDCANCEL) <> IDRETRY then
      begin
        Result := False;
        Exit;
      end;
  end;
  Sleep(500); // Windows libera i file un attimo dopo
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  if not CloseApp then Result := CustomMessage('NotClosed');
end;

procedure CurStepChanged(CurStep: TSetupStep);
var
  Code: Integer;
begin
  if (CurStep <> ssPostInstall) or not WizardIsTaskSelected('everything') then Exit;
  WizardForm.StatusLabel.Caption := CustomMessage('InstallingEverything');
  if not ShellExec('runas', ExpandConstant('{tmp}\{#Everything}'), '/S', '', SW_SHOWNORMAL, ewWaitUntilTerminated, Code) or (Code <> 0) then
    SuppressibleMsgBox(CustomMessage('EverythingFailed'), mbInformation, MB_OK, IDOK)
  else // l'installazione silenziosa di Everything avvia solo il servizio
    ExecAsOriginalUser(ExpandConstant('{commonpf64}\Everything\Everything.exe'), '-startup', '', SW_SHOWNORMAL, ewNoWait, Code);
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  Command: String;
begin
  if CurUninstallStep = usUninstall then
  begin
    if not CloseApp then Abort;
    // l'avvio con Windows si toglie solo se riguarda questa copia
    if RegQueryStringValue(HKCU, RunKey, '{#App}', Command) and (Pos(Lowercase(ExpandConstant('{app}\{#Exe}')), Lowercase(Command)) > 0) then
      RegDeleteValue(HKCU, RunKey, '{#App}');
  end;
  if (CurUninstallStep = usPostUninstall) and not UninstallSilent and DirExists(ExpandConstant('{localappdata}\{#App}')) then
    if SuppressibleMsgBox(CustomMessage('RemoveSettings'), mbConfirmation, MB_YESNO or MB_DEFBUTTON2, IDNO) = IDYES then
      DelTree(ExpandConstant('{localappdata}\{#App}'), True, True, True);
end;
