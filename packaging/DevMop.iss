#ifndef PackageRoot
  #error Supply PackageRoot with the self-contained Desktop and Cli directories
#endif
#ifndef ReleaseVersion
  #error Supply ReleaseVersion
#endif

[Setup]
AppId={{4D80A44E-2165-40D8-8CBB-79D97BC4C0D2}
AppName=DevMop
AppVersion={#ReleaseVersion}
DefaultDirName={localappdata}\Programs\DevMop
DefaultGroupName=DevMop
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
DisableProgramGroupPage=yes
UsePreviousAppDir=no
AllowUNCPath=no
UninstallDisplayIcon={app}\Desktop\DevMop.Desktop.exe
OutputBaseFilename=DevMop-{#ReleaseVersion}-win-x64-setup
Compression=lzma2
SolidCompression=yes
CloseApplications=no
RestartApplications=no

[Files]
Source: "{#PackageRoot}\Desktop\*"; DestDir: "{app}\Desktop"; Flags: recursesubdirs createallsubdirs onlyifdoesntexist
Source: "{#PackageRoot}\Cli\*"; DestDir: "{app}\Cli"; Flags: recursesubdirs createallsubdirs onlyifdoesntexist

[Tasks]
Name: startmenu; Description: "Create a Start menu shortcut"; Flags: unchecked

[Icons]
Name: "{userprograms}\DevMop"; Filename: "{app}\Desktop\DevMop.Desktop.exe"; Tasks: startmenu

[Code]
const
  DirectoryAttribute = $10;
  ReparsePointAttribute = $400;
  InvalidAttributes = $FFFFFFFF;
  FileNotFound = 2;
  PathNotFound = 3;
  FixedDrive = 3;

function GetFileAttributes(Name: String): Cardinal;
  external 'GetFileAttributesW@kernel32.dll stdcall';

function GetDriveType(Root: String): Cardinal;
  external 'GetDriveTypeW@kernel32.dll stdcall';

function MissingPath(): Boolean;
var
  Code: Integer;
begin
  Code := DLLGetLastError();
  Result := (Code = FileNotFound) or (Code = PathNotFound);
end;

function SafeParents(Path: String; const AllowMissing: Boolean): Boolean;
var
  Attributes: Cardinal;
  Parent: String;
begin
  Result := False;
  if (Length(Path) < 3) or (Copy(Path, 2, 2) <> ':\') then
    Exit;
  if GetDriveType(Copy(Path, 1, 3)) <> FixedDrive then
    Exit;
  while True do
  begin
    Attributes := GetFileAttributes(Path);
    if Attributes = InvalidAttributes then
    begin
      if not AllowMissing or not MissingPath() then
        Exit;
    end
    else if ((Attributes and DirectoryAttribute) = 0) or ((Attributes and ReparsePointAttribute) <> 0) then
      Exit;
    if Length(Path) = 3 then
    begin
      Result := Attributes <> InvalidAttributes;
      Exit;
    end;
    Parent := ExtractFileDir(Path);
    if (Parent = '') or (Parent = Path) then
      Exit;
    Path := Parent;
  end;
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  Path: String;
  AppData: String;
begin
  Path := RemoveBackslashUnlessRoot(ExpandConstant('{app}'));
  AppData := Lowercase(ExpandConstant('{localappdata}\DevMop'));
  Result := 'Choose a new local installation directory outside the DevMop data folder.';
  if (Length(Path) <= 3) or not SafeParents(Path, True) or
    (Pos(AppData + '\', Lowercase(Path) + '\') = 1) then
    Exit;
  if (GetFileAttributes(Path) = InvalidAttributes) and MissingPath() then
    Result := '';
end;

function LinkFreeTree(const Path: String; const Depth: Integer; var Remaining: Integer): Boolean;
var
  Child: TFindRec;
  Name: String;
begin
  Result := False;
  if (Depth > 32) or (Remaining < 1) then
    Exit;
  if not FindFirst(AddBackslash(Path) + '*', Child) then
    Exit;
  try
    repeat
      if (Child.Name <> '.') and (Child.Name <> '..') then
      begin
        Remaining := Remaining - 1;
        if (Remaining < 1) or ((Child.Attributes and ReparsePointAttribute) <> 0) then
          Exit;
        if (Child.Attributes and DirectoryAttribute) <> 0 then
        begin
          Name := AddBackslash(Path) + Child.Name;
          if not LinkFreeTree(Name, Depth + 1, Remaining) then
            Exit;
        end;
      end;
    until not FindNext(Child);
    Result := True;
  finally
    FindClose(Child);
  end;
end;

function InitializeUninstall(): Boolean;
var
  Path: String;
  Remaining: Integer;
begin
  Path := RemoveBackslashUnlessRoot(ExpandConstant('{app}'));
  Remaining := 20000;
  Result := SafeParents(Path, False) and LinkFreeTree(Path, 0, Remaining);
  if not Result then
    Log('DevMop uninstall stopped because the installed paths could not be verified.');
end;
