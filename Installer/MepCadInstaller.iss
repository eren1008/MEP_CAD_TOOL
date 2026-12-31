#define MyAppName "MEP, Fire Fighting, Fire Alarm & Life Safety Tool (AutoCAD 2020-2027)"
#define MyAppVersion "14.19.0"
#define MyAppPublisher "Eng. Ahmed Reda"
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
; Remove any stale/duplicate bundle from Program Files or AppData to prevent AutoCAD Autoloader ProductCode conflicts
Type: filesandordirs; Name: "{commonpf}\Autodesk\ApplicationPlugins\{#BundleFolder}"
Type: filesandordirs; Name: "{userappdata}\Autodesk\ApplicationPlugins\{#BundleFolder}"
Type: filesandordirs; Name: "{app}"

[Files]
Source: "{#BundleFolder}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[UninstallDelete]
Type: filesandordirs; Name: "{app}"
Type: filesandordirs; Name: "{commonpf}\Autodesk\ApplicationPlugins\{#BundleFolder}"
