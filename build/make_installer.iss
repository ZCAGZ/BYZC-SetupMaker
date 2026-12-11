; BYZCSetupMaker 自身的安装程序（可选）
; 由作者手动调用 ISCC 生成：把 BYZCSetupMaker.exe、docs 文档、语言文件与编译器一起封装
; build.ps1 不会自动调用本脚本，发布时手动执行：
;   Compiler\InnoSetup\ISCC.exe build\make_installer.iss
#define MyAppName "BYZCSetupMaker"
#define MyAppVersion "1.0.1"
#define MyAppPublisher "zcagz"
#define MyAppUrl "https://byzc.rf.gd"
#define MyAppExeName "BYZCSetupMaker.exe"
#define RootDir SourcePath + "..\\"
; 运行时文档目录：程序从 BYZCSetupMaker.exe 同级的 docs\ 读取（本仓库不提交，见 build.ps1）
#define HasDocs FileExists(SourcePath + "..\\docs\\CHANGELOG.txt")

[Setup]
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppVerName={#MyAppName} {#MyAppVersion}
AppPublisher={#MyAppPublisher}
AppPublisherURL={#MyAppUrl}
AppSupportURL={#MyAppUrl}
AppUpdatesURL={#MyAppUrl}
VersionInfoDescription={#MyAppName} 安装程序
DefaultDirName={autopf}\BYZCSetupMaker
DefaultGroupName={#MyAppName}
DisableProgramGroupPage=yes
OutputDir={#RootDir}\build\out
OutputBaseFilename=BYZCSetupMaker_v{#MyAppVersion}_安装程序
SetupIconFile={#RootDir}\src\app.ico
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
PrivilegesRequired=admin
ArchitecturesAllowed=x86compatible
ArchitecturesInstallIn64BitMode=x64compatible
AllowNoIcons=yes
UninstallDisplayIcon={app}\{#MyAppExeName}
UninstallDisplayName={#MyAppName}
VersionInfoProductName={#MyAppName}
VersionInfoProductVersion={#MyAppVersion}
VersionInfoVersion={#MyAppVersion}
VersionInfoCompany={#MyAppPublisher}
VersionInfoCopyright=Copyright (C) 2026 {#MyAppPublisher}

[Languages]
Name: "chs"; MessagesFile: "{#RootDir}\Compiler\Languages\ChineseSimplified.isl"
Name: "cht"; MessagesFile: "{#RootDir}\Compiler\Languages\ChineseTraditional.isl"

[Tasks]
Name: "desktopicon"; Description: "创建桌面快捷方式"; GroupDescription: "附加图标："

[Files]
Source: "{#RootDir}\{#MyAppExeName}"; DestDir: "{app}"; Flags: ignoreversion
#if HasDocs
Source: "{#RootDir}\docs\CHANGELOG.txt"; DestDir: "{app}\docs"; Flags: ignoreversion
Source: "{#RootDir}\docs\COPYRIGHT.txt"; DestDir: "{app}\docs"; Flags: ignoreversion
Source: "{#RootDir}\docs\LICENSE.txt"; DestDir: "{app}\docs"; Flags: ignoreversion
#endif
Source: "{#RootDir}\Compiler\Languages\*"; DestDir: "{app}\Compiler\Languages"; Flags: ignoreversion
Source: "{#RootDir}\Compiler\ISCC.exe"; DestDir: "{app}\Compiler"; Flags: ignoreversion skipifsourcedoesntexist
Source: "{#RootDir}\Compiler\InnoSetup\*"; DestDir: "{app}\Compiler\InnoSetup"; Flags: ignoreversion recursesubdirs createallsubdirs skipifsourcedoesntexist
Source: "{#RootDir}\Compiler\WiX\*"; DestDir: "{app}\Compiler\WiX"; Flags: ignoreversion recursesubdirs createallsubdirs skipifsourcedoesntexist

[Icons]
Name: "{group}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"
Name: "{group}\卸载 {#MyAppName}"; Filename: "{uninstallexe}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "立即运行 {#MyAppName}"; Flags: nowait postinstall skipifsilent
