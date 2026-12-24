#ifndef PublishDir
  #error Specify PublishDir from Build-Package.ps1
#endif
#define AppExe "GenshinValhalla.exe"
#define AppName "原神英灵殿"
#define AppVersion GetVersionNumbersString(PublishDir + "\GenshinValhalla.dll")
#if AppVersion == ""
  #error Build GenshinValhalla first
#endif
#ifndef ReleaseLabel
  #define ReleaseLabel AppVersion
#endif

[Setup]
AppId={{CB66A485-9009-45B3-A88C-C3478266582E}
AppName={#AppName}
AppVersion={#ReleaseLabel}
VersionInfoVersion={#AppVersion}
VersionInfoDescription={#AppName}安装程序
DefaultDirName={localappdata}\Programs\GenshinValhalla
DefaultGroupName={#AppName}
DisableDirPage=no
DisableProgramGroupPage=yes
DisableReadyPage=no
DisableWelcomePage=yes
PrivilegesRequired=admin
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.19041
WizardStyle=modern dynamic includetitlebar
WizardSizePercent=110
SetupIconFile={#PublishDir}\Assets\AppIcon.ico
UninstallDisplayIcon={app}\{#AppExe}
OutputDir=..\artifacts
OutputBaseFilename=GenshinValhalla_Setup_v{#ReleaseLabel}
Compression=lzma2/normal
SolidCompression=yes
CloseApplications=yes
RestartApplications=no
UsePreviousAppDir=yes
ShowLanguageDialog=no

[Languages]
Name: "chs"; MessagesFile: "ChineseSimplified.isl"

[Tasks]
Name: "desktopicon"; Description: "创建桌面快捷方式"; Flags: checkedonce
Name: "startmenu"; Description: "创建开始菜单快捷方式"

[Files]
Source: "{#PublishDir}\Plugins\Main\config.ini"; Flags: dontcopy
Source: "{#PublishDir}\*"; DestDir: "{app}"; Excludes: "\Plugins\Main\config.ini"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "{tmp}\config.ini"; DestDir: "{app}\Plugins\Main"; DestName: "{code:MainConfigName}"; ExternalSize: 0; Flags: external ignoreversion uninsneveruninstall

[Icons]
Name: "{group}\{#AppName}"; Filename: "{app}\{#AppExe}"; WorkingDir: "{app}"; Tasks: startmenu
Name: "{group}\卸载{#AppName}"; Filename: "{uninstallexe}"; Tasks: startmenu
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExe}"; WorkingDir: "{app}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#AppExe}"; Description: "启动{#AppName}"; Flags: nowait postinstall skipifsilent runascurrentuser

[Code]
var
  DesktopIconTaskInitialized: Boolean;

procedure CurPageChanged(CurPageID: Integer);
begin
  if (CurPageID = wpSelectTasks) and not DesktopIconTaskInitialized then
  begin
    DesktopIconTaskInitialized := True;
    if FileExists(ExpandConstant('{autodesktop}\{#AppName}.lnk')) then
      WizardSelectTasks('desktopicon');
  end;
end;

function MainConfigName(Param: String): String;
begin
  Result := 'config.ini';
  if FileExists(ExpandConstant('{app}\Plugins\Main\config.ini.disabled')) then
    Result := 'config.ini.disabled';
end;

{ Inno's Trim can lose Unicode characters when it strips whitespace. }
function TrimIni(const S: String): String;
var
  First, Last: Integer;
begin
  First := 1;
  Last := Length(S);
  while (First <= Last) and (S[First] <= ' ') do Inc(First);
  while (Last >= First) and (S[Last] <= ' ') do Dec(Last);
  Result := Copy(S, First, Last - First + 1);
end;

function IsValueLine(Line: String; var Section: String): Boolean;
var
  Sep: Integer;
begin
  Line := TrimIni(Line);
  if (Length(Line) >= 2) and (Line[1] = '[') and (Line[Length(Line)] = ']') then
    Section := TrimIni(Copy(Line, 2, Length(Line) - 2));
  Sep := Pos('=', Line);
  Result := (Section <> '') and (CompareText(Section, 'General') <> 0) and
    (Sep > 0) and (CompareText(TrimIni(Copy(Line, 1, Sep - 1)), 'Value') = 0);
end;

procedure InheritMainValues(var Template: TArrayOfString; const Previous: TArrayOfString);
var
  ValueSections: TStringList;
  Section: String;
  I, Target: Integer;
begin
  { Index only the template's Value lines. Section names match case-insensitively. }
  ValueSections := TStringList.Create;
  try
    Section := '';
    for I := 0 to GetArrayLength(Template) - 1 do
      if IsValueLine(Template[I], Section) then
        ValueSections.Add(Section)
      else
        ValueSections.Add('');

    Section := '';
    for I := 0 to GetArrayLength(Previous) - 1 do
      if IsValueLine(Previous[I], Section) then
      begin
        Target := ValueSections.IndexOf(Section);
        if Target >= 0 then
          Template[Target] := 'Value = ' + TrimIni(Copy(Previous[I], Pos('=', Previous[I]) + 1, Length(Previous[I])));
      end;
  finally
    ValueSections.Free;
  end;
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  ConfigDir, Existing, Staged: String;
  Template, Previous: TArrayOfString;
begin
  Result := '';
  ConfigDir := ExpandConstant('{app}\Plugins\Main\');
  if FileExists(ConfigDir + 'config.ini') and FileExists(ConfigDir + 'config.ini.disabled') then
  begin
    Result := '主插件同时存在启用和禁用配置。请在以下目录中只保留需要的一份，然后重试：' + #13#10 + ConfigDir;
    Exit;
  end;

  { Merge in Setup's temporary directory. Only the normal [Files] step replaces the installed INI. }
  ExtractTemporaryFile('config.ini');
  Existing := ConfigDir + MainConfigName('');
  if not FileExists(Existing) then Exit;
  Staged := ExpandConstant('{tmp}\config.ini');
  if not LoadStringsFromFile(Existing, Previous) then
  begin
    Result := '无法读取主插件配置，请检查文件权限或占用情况：' + #13#10 + Existing;
    Exit;
  end;
  if not LoadStringsFromFile(Staged, Template) then
  begin
    Result := '无法读取主插件配置模板。';
    Exit;
  end;
  InheritMainValues(Template, Previous);
  if not SaveStringsToUTF8File(Staged, Template, False) then
    Result := '无法保存合并后的主插件配置，请检查临时目录的可用空间和写入权限。';
end;
