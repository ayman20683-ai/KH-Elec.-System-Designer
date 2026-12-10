; KH Elec. System Designer - one Setup.exe for the current Windows user (no administrator rights).
;   * Revit add-in (KH.Revit) for every Revit 2024-2027 found on the PC.
;   * KH Clash Manager AI connector, only where KH Clash Manager is installed (KH Clash Manager itself is never touched).
;   * The MCP server as a self-contained program (no Python needed).
;   * Connects it to the AI apps found on the PC (installer\register-clients.ps1).
; Built by .github/workflows/release.yml.  By hand, after staging the files into ..\stage:
;   ISCC.exe /DAppVersion=0.1.0 installer\KHElec.iss
; Expected layout of {#Stage}:
;   addin\Revit<year>\    KH.Revit build output (bin\Release R24 ... R27)
;   clash\Revit<year>\    KH.ClashManager.AiConnector build output (optional, per year)
;   mcp\kh-elec-mcp\      PyInstaller output (kh-elec-mcp.exe + _internal)

#ifndef AppVersion
  #define AppVersion "0.1.0"
#endif
#ifndef Stage
  #define Stage "..\stage"
#endif

[Setup]
AppId={{B7D3E1A4-6C2F-4F8B-9E5A-1D4C7B2A9F60}
AppName=KH Elec. System Designer
AppVersion={#AppVersion}
AppVerName=KH Elec. System Designer {#AppVersion}
AppPublisher=KH Elec.
VersionInfoVersion={#AppVersion}
PrivilegesRequired=lowest
DefaultDirName={localappdata}\KH-Elec\app
DisableDirPage=yes
DisableProgramGroupPage=yes
DisableReadyPage=no
UninstallDisplayName=KH Elec. System Designer {#AppVersion}
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0
WizardStyle=modern
OutputDir=..\out
OutputBaseFilename=KHElec_{#AppVersion}_Setup
Compression=lzma2/max
SolidCompression=yes
; Revit keeps KH.Revit.dll open: Setup offers to close it (and the MCP server) and does not restart it.
CloseApplications=yes
RestartApplications=no
SetupLogging=yes

[InstallDelete]
; Start clean: no DLLs left from an older version, and the old Python venv of install.cmd is no longer used.
Type: filesandordirs; Name: "{app}\Revit2024"
Type: filesandordirs; Name: "{app}\Revit2025"
Type: filesandordirs; Name: "{app}\Revit2026"
Type: filesandordirs; Name: "{app}\Revit2027"
Type: filesandordirs; Name: "{app}\mcp"

[Files]
Source: "{#Stage}\addin\Revit2024\*"; DestDir: "{app}\Revit2024"; Check: RevitInstalled('2024'); Flags: recursesubdirs ignoreversion skipifsourcedoesntexist
Source: "{#Stage}\addin\Revit2025\*"; DestDir: "{app}\Revit2025"; Check: RevitInstalled('2025'); Flags: recursesubdirs ignoreversion skipifsourcedoesntexist
Source: "{#Stage}\addin\Revit2026\*"; DestDir: "{app}\Revit2026"; Check: RevitInstalled('2026'); Flags: recursesubdirs ignoreversion skipifsourcedoesntexist
Source: "{#Stage}\addin\Revit2027\*"; DestDir: "{app}\Revit2027"; Check: RevitInstalled('2027'); Flags: recursesubdirs ignoreversion skipifsourcedoesntexist
Source: "{#Stage}\clash\Revit2024\*"; DestDir: "{app}\Revit2024\clash"; Check: ClashInstalled('2024'); Flags: recursesubdirs ignoreversion skipifsourcedoesntexist
Source: "{#Stage}\clash\Revit2025\*"; DestDir: "{app}\Revit2025\clash"; Check: ClashInstalled('2025'); Flags: recursesubdirs ignoreversion skipifsourcedoesntexist
Source: "{#Stage}\clash\Revit2026\*"; DestDir: "{app}\Revit2026\clash"; Check: ClashInstalled('2026'); Flags: recursesubdirs ignoreversion skipifsourcedoesntexist
Source: "{#Stage}\clash\Revit2027\*"; DestDir: "{app}\Revit2027\clash"; Check: ClashInstalled('2027'); Flags: recursesubdirs ignoreversion skipifsourcedoesntexist
Source: "{#Stage}\mcp\kh-elec-mcp\*"; DestDir: "{app}\mcp\kh-elec-mcp"; Flags: recursesubdirs ignoreversion
Source: "register-clients.ps1"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\revit-addin\KH.Revit\KH.Revit.addin"; DestDir: "{app}\templates"; Flags: ignoreversion
Source: "..\clash-connector\KH.ClashManager.AiConnector\KH.ClashManager.AiConnector.addin"; DestDir: "{app}\templates"; Flags: ignoreversion
Source: "..\mcp-server\README.md"; DestDir: "{app}"; DestName: "MCP-README.md"; Flags: ignoreversion
Source: "..\docs\USER_GUIDE.md"; DestDir: "{app}\docs"; Flags: ignoreversion
Source: "..\docs\PRIVACY.md"; DestDir: "{app}\docs"; Flags: ignoreversion

[Run]
Filename: "powershell.exe"; Parameters: "-NoProfile -ExecutionPolicy Bypass -File ""{app}\register-clients.ps1"" -Server ""{app}\mcp\kh-elec-mcp\kh-elec-mcp.exe"""; StatusMsg: "Connecting the AI apps (Claude, Cursor, VS Code, ...)"; Flags: runhidden waituntilterminated

[UninstallRun]
Filename: "taskkill.exe"; Parameters: "/F /IM kh-elec-mcp.exe"; RunOnceId: "StopServer"; Flags: runhidden
Filename: "powershell.exe"; Parameters: "-NoProfile -ExecutionPolicy Bypass -File ""{app}\register-clients.ps1"" -Remove"; RunOnceId: "Unregister"; Flags: runhidden waituntilterminated

[UninstallDelete]
Type: filesandordirs; Name: "{app}"

[Messages]
FinishedLabel=KH Elec. is installed.%n%nOpen Revit: the KH Elec. panels are on the "KH Elec." tab (or on "KH BIM Tools").%nQuit and reopen Claude Desktop / Claude Code (and any other AI app) so they load the KH Elec. tools.

[Code]
const
  FirstYear = 2024;
  LastYear = 2027;

function RevitInstalled(Year: String): Boolean;
begin
  Result := FileExists(ExpandConstant('{commonpf64}\Autodesk\Revit ' + Year + '\RevitAPI.dll'))
         or DirExists(ExpandConstant('{commonappdata}\Autodesk\Revit\Addins\' + Year));
end;

function AddinDir(Year: String): String;
begin
  Result := ExpandConstant('{userappdata}\Autodesk\Revit\Addins\' + Year);
end;

function ClashInstalled(Year: String): Boolean;
begin
  Result := RevitInstalled(Year) and FileExists(AddinDir(Year) + '\KH.ClashManager\KH.ClashManager.Core.dll');
end;

function InitializeSetup(): Boolean;
var Y: Integer; Any: Boolean;
begin
  Any := False;
  for Y := FirstYear to LastYear do
    if RevitInstalled(IntToStr(Y)) then Any := True;
  Result := True;
  if not Any then
    Result := MsgBox('No Revit 2024-2027 was found on this PC.' + #13#10 +
      'Install only the AI tools (sizing, cable search, Excel reports) without the Revit add-in?',
      mbConfirmation, MB_YESNO) = IDYES;
end;

{ The MCP server is kept running by the AI apps and Windows cannot replace a running .exe. }
function PrepareToInstall(var NeedsRestart: Boolean): String;
var Code: Integer;
begin
  Exec(ExpandConstant('{sys}\taskkill.exe'), '/F /IM kh-elec-mcp.exe', '', SW_HIDE, ewWaitUntilTerminated, Code);
  Result := '';
end;

{ Writes a Revit manifest from its template with the absolute path of the assembly. }
procedure WriteManifest(Template, Target, AssemblyPath: String);
var Raw: AnsiString; Text: String; Lines: TArrayOfString;
begin
  if not LoadStringFromFile(ExpandConstant('{app}\templates\') + Template, Raw) then
  begin
    Log('Template not found: ' + Template);
    Exit;
  end;
  Text := Raw;
  StringChangeEx(Text, '__ASSEMBLY_PATH__', AssemblyPath, True);
  SetArrayLength(Lines, 1);
  Lines[0] := Text;
  ForceDirectories(ExtractFileDir(Target));
  if not SaveStringsToUTF8File(Target, Lines, False) then
    Log('Could not write ' + Target);
end;

procedure CurStepChanged(CurStep: TSetupStep);
var Y: Integer; Year, Dll, Conn: String;
begin
  if CurStep <> ssPostInstall then Exit;
  for Y := FirstYear to LastYear do
  begin
    Year := IntToStr(Y);
    Dll := ExpandConstant('{app}\Revit') + Year + '\KH.Revit.dll';
    if FileExists(Dll) then
      WriteManifest('KH.Revit.addin', AddinDir(Year) + '\KH.Revit.addin', Dll)
    else
      DeleteFile(AddinDir(Year) + '\KH.Revit.addin');

    Conn := ExpandConstant('{app}\Revit') + Year + '\clash\KH.ClashManager.AiConnector.dll';
    if FileExists(Dll) and FileExists(Conn) then
      WriteManifest('KH.ClashManager.AiConnector.addin', AddinDir(Year) + '\KH.ClashManager.AiConnector.addin', Conn)
    else
      DeleteFile(AddinDir(Year) + '\KH.ClashManager.AiConnector.addin');
  end;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var Y: Integer;
begin
  if CurUninstallStep <> usUninstall then Exit;
  for Y := FirstYear to LastYear do
  begin
    DeleteFile(AddinDir(IntToStr(Y)) + '\KH.Revit.addin');
    DeleteFile(AddinDir(IntToStr(Y)) + '\KH.ClashManager.AiConnector.addin');
  end;
end;
