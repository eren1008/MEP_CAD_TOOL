#define MyAppName "MEP, Fire Fighting, Fire Alarm & Life Safety Tool (AutoCAD 2020-2027)"
#define MyAppVersion "14.19.2"
#define MyAppPublisher "Eng. Ahmed Reda"
#define MyManifestUrl ""
#define BundleFolder "HvacDuctTool.bundle"

[Setup]
AppId={{A1B2C3D4-E5F6-4789-A012-3456789ABCDE}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppPublisher={#MyAppPublisher}
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
DefaultDirName={commonappdata}\Autodesk\ApplicationPlugins\{#BundleFolder}
PrivilegesRequired=admin
DisableDirPage=yes
DisableProgramGroupPage=yes
DisableReadyPage=no
CloseApplications=yes
CloseApplicationsFilter=*.dll
OutputDir=.\Output
OutputBaseFilename=MepCadTool_Setup_AutoCAD_2020_2027_v{#MyAppVersion}
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[InstallDelete]
; Remove stale/duplicate bundles so AutoCAD Autoloader never sees conflicting ProductCodes
Type: filesandordirs; Name: "{commonpf}\Autodesk\ApplicationPlugins\{#BundleFolder}"
Type: filesandordirs; Name: "{userappdata}\Autodesk\ApplicationPlugins\{#BundleFolder}"
Type: filesandordirs; Name: "{app}"

[Dirs]
; Grant write permission ONCE on first install so background silent updates overwrite DLLs with ZERO UAC prompts!
Name: "{app}"; Permissions: users-modify
Name: "{app}\Contents"; Permissions: users-modify
Name: "{app}\Contents\2020_2024"; Permissions: users-modify
Name: "{app}\Contents\2025_2026"; Permissions: users-modify
Name: "{app}\Contents\2027"; Permissions: users-modify
Name: "{app}\Updater"; Permissions: users-modify

[Files]
Source: "{#BundleFolder}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs; Permissions: users-modify
Source: "MepCadAutoUpdateAgent.ps1"; DestDir: "{app}\Updater"; Flags: ignoreversion; Permissions: users-modify

[UninstallDelete]
Type: filesandordirs; Name: "{app}"
Type: filesandordirs; Name: "{commonpf}\Autodesk\ApplicationPlugins\{#BundleFolder}"

[Code]
function ResolveDllForAcadSeries(SeriesKey: string): string;
var
  UpperKey: string;
begin
  UpperKey := Uppercase(SeriesKey);
  Result := '';

  // AutoCAD 2020 (R23.1) - 2024 (R24.3) -> .NET Framework 4.7
  if (Pos('R23.1', UpperKey) = 1) or
     (Pos('R24.', UpperKey) = 1) then
  begin
    Result := ExpandConstant('{app}\Contents\2020_2024\HvacDuctPlugin.dll');
  end
  // AutoCAD 2025 (R25.0) - 2026 (R25.1) -> .NET 8.0
  else if (Pos('R25.0', UpperKey) = 1) or
          (Pos('R25.1', UpperKey) = 1) then
  begin
    Result := ExpandConstant('{app}\Contents\2025_2026\HvacDuctPlugin.dll');
  end
  // AutoCAD 2027+ (R25.2 / R26.x+) -> .NET 10.0 (fallback to 2025_2026 if 2027 DLL absent)
  else if (Pos('R25.', UpperKey) = 1) or
          (Pos('R26.', UpperKey) = 1) or
          (Pos('R27.', UpperKey) = 1) then
  begin
    Result := ExpandConstant('{app}\Contents\2027\HvacDuctPlugin.dll');
    if not FileExists(Result) then
      Result := ExpandConstant('{app}\Contents\2025_2026\HvacDuctPlugin.dll');
  end;
end;

procedure RegisterDemandLoadInRoot(RootKey: Integer; IsInstall: Boolean);
var
  BasePath, SeriesPath, ProdPath, AppKeyPath, DllPath: string;
  SeriesNames, ProdNames: TArrayOfString;
  i, j: Integer;
begin
  BasePath := 'SOFTWARE\Autodesk\AutoCAD';
  if not RegGetSubkeyNames(RootKey, BasePath, SeriesNames) then
    Exit;

  for i := 0 to GetArrayLength(SeriesNames) - 1 do
  begin
    DllPath := ResolveDllForAcadSeries(SeriesNames[i]);
    if DllPath = '' then
      Continue;

    SeriesPath := BasePath + '\' + SeriesNames[i];
    if not RegGetSubkeyNames(RootKey, SeriesPath, ProdNames) then
      Continue;

    for j := 0 to GetArrayLength(ProdNames) - 1 do
    begin
      if Pos('ACAD-', Uppercase(ProdNames[j])) <> 1 then
        Continue;

      ProdPath := SeriesPath + '\' + ProdNames[j];
      AppKeyPath := ProdPath + '\Applications\HvacDuctPlugin';

      if IsInstall then
      begin
        if FileExists(DllPath) then
        begin
          RegWriteStringValue(RootKey, AppKeyPath, 'DESCRIPTION', 'MEP CAD Tool (Eng. Ahmed Reda)');
          RegWriteStringValue(RootKey, AppKeyPath, 'LOADER', DllPath);
          RegWriteDWordValue(RootKey, AppKeyPath, 'LOADCTRLS', 2);
          RegWriteDWordValue(RootKey, AppKeyPath, 'MANAGED', 1);
        end;
      end
      else
      begin
        RegDeleteKeyIncludingSubkeys(RootKey, AppKeyPath);
      end;
    end;
  end;
end;


procedure SetupAlwaysOnUpdaterTask(IsInstall: Boolean);
var
  UpdDir, CfgPath, AgentPs1, VbsPath, RegPs1, CfgJson, VbsBody, RegBody: string;
  EscManifest, EscContents, Q: string;
  ResultCode: Integer;
begin
  UpdDir := ExpandConstant('{app}\Updater');
  if not IsInstall then
  begin
    Exec('schtasks.exe', '/Delete /TN "MepCadTool_AlwaysOnUpdater" /F', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
    Exit;
  end;

  ForceDirectories(UpdDir);
  Q := Chr(34);
  CfgPath  := UpdDir + '\updater_config.json';
  AgentPs1 := UpdDir + '\MepCadAutoUpdateAgent.ps1';
  VbsPath  := UpdDir + '\RunAgentHidden.vbs';
  RegPs1   := UpdDir + '\RegisterAgentTask.ps1';

  EscManifest := ExpandConstant('{#MyManifestUrl}');
  StringChangeEx(EscManifest, '\', '\\', True);
  EscContents := ExpandConstant('{app}\Contents');
  StringChangeEx(EscContents, '\', '\\', True);

  CfgJson := '{' + #13#10 +
    '  ' + Q + 'manifestUrl' + Q + ': ' + Q + EscManifest + Q + ',' + #13#10 +
    '  ' + Q + 'installedVersion' + Q + ': ' + Q + '{#MyAppVersion}' + Q + ',' + #13#10 +
    '  ' + Q + 'contentsDir' + Q + ': ' + Q + EscContents + Q + #13#10 +
    '}' + #13#10;
  SaveStringToFile(CfgPath, CfgJson, False);

  VbsBody := 'Set sh = CreateObject(' + Q + 'WScript.Shell' + Q + ')' + #13#10 +
    'sh.Run ' + Q + 'powershell.exe -NoProfile -NonInteractive -ExecutionPolicy Bypass -WindowStyle Hidden -File ' + Q + Q + AgentPs1 + Q + Q + Q + ', 0, False' + #13#10;
  SaveStringToFile(VbsPath, VbsBody, False);

  RegBody := '$ErrorActionPreference = ''SilentlyContinue''' + #13#10 +
    '$tn = ''MepCadTool_AlwaysOnUpdater''' + #13#10 +
    '$vbs = ''' + VbsPath + '''' + #13#10 +
    'try {' + #13#10 +
    '  $act = New-ScheduledTaskAction -Execute ''wscript.exe'' -Argument ' + Q + '//B //Nologo `' + Q + '$vbs`' + Q + Q + #13#10 +
    '  $t1 = New-ScheduledTaskTrigger -AtLogOn' + #13#10 +
    '  $t2 = New-ScheduledTaskTrigger -Once -At (Get-Date).AddMinutes(1) -RepetitionInterval (New-TimeSpan -Minutes 5) -RepetitionDuration (New-TimeSpan -Days 3650)' + #13#10 +
    '  $set = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -StartWhenAvailable -MultipleInstances IgnoreNew -ExecutionTimeLimit (New-TimeSpan -Minutes 4)' + #13#10 +
    '  $pr = New-ScheduledTaskPrincipal -GroupId ''BUILTIN\Users'' -RunLevel Limited' + #13#10 +
    '  Register-ScheduledTask -TaskName $tn -Action $act -Trigger @($t1,$t2) -Settings $set -Principal $pr -Force | Out-Null' + #13#10 +
    '} catch {' + #13#10 +
    '  & schtasks.exe /Create /F /SC MINUTE /MO 5 /TN $tn /TR ' + Q + 'wscript.exe //B //Nologo `' + Q + '$vbs`' + Q + Q + ' | Out-Null' + #13#10 +
    '}' + #13#10;
  SaveStringToFile(RegPs1, RegBody, False);

  Exec('powershell.exe', '-NoProfile -NonInteractive -ExecutionPolicy Bypass -WindowStyle Hidden -File ' + Q + RegPs1 + Q, '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
end;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  if CurStep = ssPostInstall then
  begin
    // Register startup Demand-Loading for EVERY installed AutoCAD 2020-2027+ (HKLM64 & HKCU64)
    RegisterDemandLoadInRoot(HKLM64, True);
    RegisterDemandLoadInRoot(HKCU64, True);
    SetupAlwaysOnUpdaterTask(True);
  end;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
begin
  if CurUninstallStep = usPostUninstall then
  begin
    RegisterDemandLoadInRoot(HKLM64, False);
    RegisterDemandLoadInRoot(HKCU64, False);
    SetupAlwaysOnUpdaterTask(False);
  end;
end;
