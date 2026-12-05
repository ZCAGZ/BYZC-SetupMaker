; BYZCSetupMaker 自身的安装程序（可选）
; 由 build.ps1 调用 ISCC 生成：把 BYZCSetupMaker.exe、语言文件和 Inno Setup 编译器一起封装
#define MyAppName "BYZCSetupMaker"
#define MyAppVersion "1.0.0"
#define MyAppPublisher "zcagz"
#define RootDir SourcePath + "..\\"
; 运行时文档目录：程序从 InnoPack.exe 同级的 docs\ 读取（本仓库不提交，见 build.ps1）
#define HasDocs FileExists(SourcePath + "..\\docs\\CHANGELOG.txt")

[Setup]
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppPublisher={#MyAppPublisher}
DefaultDirName={autopf}\BYZCSetupMaker
DefaultGroupName={#MyAppName}
DisableProgramGroupPage=yes
OutputDir={#RootDir}\build\out
OutputBaseFilename=BYZCSetupMaker_v{#MyAppVersion}_安装程序
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
PrivilegesRequired=admin
ArchitecturesAllowed=x86compatible
ArchitecturesInstallIn64BitMode=x64compatible
AllowNoIcons=yes
UninstallDisplayIcon={app}\BYZCSetupMaker.exe
VersionInfoProductName={#MyAppName}
VersionInfoVersion={#MyAppVersion}
VersionInfoCompany={#MyAppPublisher}

[Languages]
Name: "chs"; MessagesFile: "{#RootDir}\Compiler\Languages\ChineseSimplified.isl"
Name: "cht"; MessagesFile: "{#RootDir}\Compiler\Languages\ChineseTraditional.isl"

[Tasks]
Name: "desktopicon"; Description: "创建桌面快捷方式"; GroupDescription: "附加图标："

[Files]
Source: "{#RootDir}\BYZCSetupMaker.exe"; DestDir: "{app}"; Flags: ignoreversion
#if HasDocs
Source: "{#RootDir}\docs\*"; DestDir: "{app}\docs"; Flags: ignoreversion
#endif
Source: "{#RootDir}\Compiler\*"; DestDir: "{app}\Compiler"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{group}\BYZCSetupMaker"; Filename: "{app}\BYZCSetupMaker.exe"
Name: "{group}\卸载 BYZCSetupMaker"; Filename: "{uninstallexe}"
Name: "{autodesktop}\BYZCSetupMaker"; Filename: "{app}\BYZCSetupMaker.exe"; Tasks: desktopicon

[Run]
Filename: "{app}\BYZCSetupMaker.exe"; Description: "立即运行 BYZCSetupMaker"; Flags: nowait postinstall skipifsilent
