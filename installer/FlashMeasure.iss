; FlashMeasure Commercial V1.0 Installer Script (Inno Setup 6)
; Build via: powershell -ExecutionPolicy Bypass -File scripts\build-installer.ps1
; Or directly: iscc installer\FlashMeasure.iss

#define MyAppName "闪测工作台"
#define MyAppEnName "FlashMeasure"
#ifndef MyAppVersion
  #define MyAppVersion "1.1.0"
#endif
#define MyAppPublisher "FlashMeasure Metrology"
#define MyAppExeName "FlashMeasure.exe"
#ifndef SourceDir
  #define SourceDir "..\artifacts\Release"
#endif
#ifndef OutputSuffix
  #define OutputSuffix ""
#endif

[Setup]
AppId={{8D6E4A2C-9F3B-4B91-8A74-5C21E0A93F10}
AppMutex=Global\FlashMeasure.Workbench.SingleInstance.V1
AppName={#MyAppName} ({#MyAppEnName})
AppVersion={#MyAppVersion}
AppVerName={#MyAppName} V{#MyAppVersion}
AppPublisher={#MyAppPublisher}
DefaultDirName={autopf}\{#MyAppEnName}
DefaultGroupName={#MyAppName}
DisableProgramGroupPage=yes
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
ChangesAssociations=yes
Compression=lzma2/ultra64
SolidCompression=yes
WizardStyle=modern
WizardImageFile=assets\wizard_side.bmp
WizardSmallImageFile=assets\wizard_small.bmp
SetupIconFile=..\src\FlashMeasure.App\Assets\app.ico
LicenseFile=EULA.txt
UninstallDisplayIcon={app}\{#MyAppExeName}
UninstallDisplayName={#MyAppName} V{#MyAppVersion}
OutputDir=..\artifacts\Installer
OutputBaseFilename=FlashMeasure-Setup-v{#MyAppVersion}-win-x64{#OutputSuffix}
PrivilegesRequired=admin
PrivilegesRequiredOverridesAllowed=dialog

[Languages]
Name: "chinesesimplified"; MessagesFile: "compiler:Default.isl"

[Messages]
SetupWindowTitle=安装 - %1
WelcomeLabel1=欢迎使用 [name] 安装向导
WelcomeLabel2=本向导将在您的计算机上安装 [name/ver]。%n%n建议在继续之前关闭所有正在运行的测量程序。
ButtonBack=< 上一步(&B)
ButtonNext=下一步(&N) >
ButtonInstall=立即安装(&I)
ButtonCancel=取消
ButtonFinish=完成(&F)
ButtonBrowse=浏览(&R)...
WizardLicense=软件许可协议
LicenseLabel=在继续之前，请阅读以下重要信息。
LicenseLabel3=请仔细阅读下列许可协议。您在继续安装之前必须接受这些协议条款。
LicenseAccepted=我同意此协议(&A)
LicenseNotAccepted=我不同意此协议(&D)
WizardSelectDir=选择目标位置
SelectDirDesc=您想将 [name] 安装到什么位置？
SelectDirLabel3=安装程序将把 [name] 安装到以下文件夹中。
SelectDirBrowseLabel=如要继续，请单击“下一步”。如要选择其他文件夹，请单击“浏览”。
WizardSelectTasks=选择附加任务
SelectTasksDesc=您想要执行哪些附加任务？
SelectTasksLabel2=选择安装 [name] 时希望执行的附加任务，然后单击“下一步”。
WizardReady=准备安装
ReadyLabel1=安装程序现已准备好在您的计算机上安装 [name]。
ReadyLabel2a=单击“立即安装”开始安装，或单击“上一步”检查或更改设置。
WizardInstalling=正在安装
InstallingLabel=正在安装 [name]，请稍候...
FinishedHeadingLabel=正在完成 [name] 安装向导
FinishedLabelNoIcons=安装程序已在您的计算机上成功安装 [name]。
FinishedLabel=安装程序已在您的计算机上成功安装 [name]。您可以通过桌面或开始菜单快捷方式启动软件。
ClickFinish=单击“完成”退出安装程序。
ExitSetupTitle=退出安装
ExitSetupMessage=安装尚未完成。如果现在退出，程序将不会被安装。%n%n确定要退出安装吗？
SetupAppRunningError=检测到 %1 正在运行。%n%n请先关闭所有实例，然后单击“确定”继续，或单击“取消”退出安装。
ConfirmUninstall=您确实要完全移除 %1 及其所有组件吗？
UninstalledAll=%1 已成功从您的计算机移除。

[Dirs]
; Grant standard non-admin factory operators read/write access to shared instrument data folder
Name: "{commonappdata}\{#MyAppEnName}"; Permissions: users-modify
Name: "{commonappdata}\{#MyAppEnName}\data"; Permissions: users-modify

[Tasks]
Name: "desktopicon"; Description: "创建桌面快捷方式"; GroupDescription: "附加任务:"
Name: "fileassoc"; Description: "关联测量程序与标定文件 (.fmprog / .fmint / .fmrec / .fmcal)"; GroupDescription: "文件关联:"

[Files]
; Exclude acceptance/runtime data, debug symbols, local regression fixtures, IntelliSense XML docs, and internal dev docs
Source: "{#SourceDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs; Excludes: "acceptance\*,data\*,docs\*,samples\local-fixtures\*,portable.mode,*.pdb,*.log,QiVision.Native.xml,ALGORITHM_GAPS.md,当前范围与缺口.md,delivery.json"
#ifdef BundleVcRedist
Source: "redist\vc_redist.x64.exe"; DestDir: "{tmp}"; Flags: deleteafterinstall
#endif

[Icons]
Name: "{group}\{#MyAppName} ({#MyAppEnName})"; Filename: "{app}\{#MyAppExeName}"; IconFilename: "{app}\{#MyAppExeName}"
Name: "{group}\卸载 {#MyAppName}"; Filename: "{uninstallexe}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; IconFilename: "{app}\{#MyAppExeName}"; Tasks: desktopicon

[Registry]
; Register .fmprog / .fmint / .fmrec / .fmcal file associations for double-click launch
Root: HKA; Subkey: "Software\Classes\.fmprog"; ValueType: string; ValueName: ""; ValueData: "FlashMeasure.Program"; Flags: uninsdeletevalue; Tasks: fileassoc
Root: HKA; Subkey: "Software\Classes\FlashMeasure.Program"; ValueType: string; ValueName: ""; ValueData: "FlashMeasure 测量程序"; Flags: uninsdeletekey; Tasks: fileassoc
Root: HKA; Subkey: "Software\Classes\FlashMeasure.Program\DefaultIcon"; ValueType: string; ValueName: ""; ValueData: "{app}\{#MyAppExeName},0"; Tasks: fileassoc
Root: HKA; Subkey: "Software\Classes\FlashMeasure.Program\shell\open\command"; ValueType: string; ValueName: ""; ValueData: """{app}\{#MyAppExeName}"" ""%1"""; Tasks: fileassoc

Root: HKA; Subkey: "Software\Classes\.fmint"; ValueType: string; ValueName: ""; ValueData: "FlashMeasure.Integration"; Flags: uninsdeletevalue; Tasks: fileassoc
Root: HKA; Subkey: "Software\Classes\FlashMeasure.Integration"; ValueType: string; ValueName: ""; ValueData: "FlashMeasure 整合测量方案"; Flags: uninsdeletekey; Tasks: fileassoc
Root: HKA; Subkey: "Software\Classes\FlashMeasure.Integration\DefaultIcon"; ValueType: string; ValueName: ""; ValueData: "{app}\{#MyAppExeName},0"; Tasks: fileassoc
Root: HKA; Subkey: "Software\Classes\FlashMeasure.Integration\shell\open\command"; ValueType: string; ValueName: ""; ValueData: """{app}\{#MyAppExeName}"" ""%1"""; Tasks: fileassoc

Root: HKA; Subkey: "Software\Classes\.fmrec"; ValueType: string; ValueName: ""; ValueData: "FlashMeasure.Recognition"; Flags: uninsdeletevalue; Tasks: fileassoc
Root: HKA; Subkey: "Software\Classes\FlashMeasure.Recognition"; ValueType: string; ValueName: ""; ValueData: "FlashMeasure 自动型号识别方案"; Flags: uninsdeletekey; Tasks: fileassoc
Root: HKA; Subkey: "Software\Classes\FlashMeasure.Recognition\DefaultIcon"; ValueType: string; ValueName: ""; ValueData: "{app}\{#MyAppExeName},0"; Tasks: fileassoc
Root: HKA; Subkey: "Software\Classes\FlashMeasure.Recognition\shell\open\command"; ValueType: string; ValueName: ""; ValueData: """{app}\{#MyAppExeName}"" ""%1"""; Tasks: fileassoc

Root: HKA; Subkey: "Software\Classes\.fmcal"; ValueType: string; ValueName: ""; ValueData: "FlashMeasure.Calibration"; Flags: uninsdeletevalue; Tasks: fileassoc
Root: HKA; Subkey: "Software\Classes\FlashMeasure.Calibration"; ValueType: string; ValueName: ""; ValueData: "FlashMeasure 光学标定文件"; Flags: uninsdeletekey; Tasks: fileassoc
Root: HKA; Subkey: "Software\Classes\FlashMeasure.Calibration\DefaultIcon"; ValueType: string; ValueName: ""; ValueData: "{app}\{#MyAppExeName},0"; Tasks: fileassoc

[Run]
#ifdef BundleVcRedist
Filename: "{tmp}\vc_redist.x64.exe"; Parameters: "/install /quiet /norestart"; StatusMsg: "正在安装 Microsoft Visual C++ 2015-2022 运行库 (x64)..."; Check: not IsVcRedist2015To2022X64Installed
#endif
Filename: "{app}\{#MyAppExeName}"; Description: "启动 {#MyAppName} / Launch {#MyAppEnName}"; Flags: nowait postinstall skipifsilent

[UninstallDelete]
Type: filesandordirs; Name: "{app}\acceptance"
Type: filesandordirs; Name: "{localappdata}\Temp\FlashMeasure\models"

[Code]
function IsVcRedist2015To2022X64Installed: Boolean;
begin
  Result := FileExists(ExpandConstant('{sys}\msvcp140_2.dll')) and FileExists(ExpandConstant('{sys}\vcruntime140_1.dll'));
end;

function IsDotNet8DesktopInstalled: Boolean;
var
  FindRec: TFindRec;
  BasePath: String;
begin
  Result := False;
  BasePath := ExpandConstant('{commonpf64}\dotnet\shared\Microsoft.WindowsDesktop.App');
  if FindFirst(BasePath + '\8.*', FindRec) then
  begin
    try
      Result := True;
    finally
      FindClose(FindRec);
    end;
  end;
end;

function InitializeSetup: Boolean;
begin
  Result := True;
#ifndef BundleVcRedist
  if not IsVcRedist2015To2022X64Installed then
  begin
    if MsgBox(
      '未检测到 Microsoft Visual C++ 2015-2022 Redistributable (x64)（缺少 msvcp140_2.dll / vcruntime140_1.dll）。' + #13#10 +
      '底层视觉引擎 QiVision.dll 强依赖该运行库；若未安装，启动后将无法执行测量。' + #13#10#13#10 +
      '建议先安装 VC++ x64 运行库后再运行本软件。是否仍继续安装？',
      mbConfirmation, MB_YESNO) = IDNO then
    begin
      Result := False;
      Exit;
    end;
  end;
#endif
#ifndef SelfContained
  if not IsDotNet8DesktopInstalled then
  begin
    if MsgBox(
      '未检测到 .NET 8.0 Windows Desktop Runtime (x64)。' + #13#10 +
      '若使用非自包含安装包，运行前请先安装 .NET 8 Desktop Runtime x64。' + #13#10#13#10 +
      '是否仍继续安装？',
      mbConfirmation, MB_YESNO) = IDNO then
      Result := False;
  end;
#endif
end;
