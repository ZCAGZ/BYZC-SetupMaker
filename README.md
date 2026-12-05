# BYZCSetupMaker

基于 [Inno Setup](https://jrsoftware.org/isinfo.php) 的图形化安装包制作工具。
选文件 → 点下一步 → 得到安装程序，全程可视化操作，无需写一行脚本。

- **开发者**：zcagz
- **博客**：<https://byzc.rf.gd>
- **当前版本**：1.0.0
- **许可**：GPLv3（第三方组件另见文末说明）

---

## 功能

- **六步向导**：选文件 → 快捷方式与格式 → 软件名称与协议 → 开发者信息 → 高级选项 → 打包
- **两种输出**：EXE 安装程序（Inno Setup）与 MSI 安装包（WiX）
- **工程导入**：支持 Visual Basic 的 `.lst` 与 InstallShield 的 `.iwz` / `.ipr`
- **三语界面**：简体中文 / English / 日本語，右上角一键切换
- **亮色 / 暗色主题**
- **高级选项**：可直接填写 Inno Setup 指令，也可追加 `[Setup]` `[Files]` `[Icons]` `[Run]` `[Registry]` `[Code]` 原始片段
- **安装向导三语**：生成的安装程序可同时包含中文、英语、日语，安装时自由切换
- **环境自检**：一键检查编译器是否就绪，缺失时可在线下载安装
- **自动生成卸载程序**：登记到「设置 - 应用」，开始菜单含「卸载 XXX」

## 截图

![安装过程](http://byzc.rf.gd/img/1.png)
![安装过程](http://byzc.rf.gd/img/2.png)
![安装过程](http://byzc.rf.gd/img/3.png)
![安装过程](http://byzc.rf.gd/img/4.png)

## 快速开始

### 直接运行

双击 `BYZCSetupMaker.exe`（需要 .NET Framework 4.x，Windows 10/11 自带）。

### 从源码编译

只需要 Windows 自带的 C# 编译器，**不需要** Visual Studio 或 .NET SDK：

```powershell
powershell -ExecutionPolicy Bypass -File build.ps1
```

等价的命令：

```bat
C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe ^
  /target:winexe /platform:anycpu /optimize+ /codepage:65001 ^
  /out:BYZCSetupMaker.exe ^
  src\Packager.cs src\AssemblyInfo.cs ^
  /r:System.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll ^
  /r:System.Core.dll /r:System.IO.Compression.dll ^
  /r:System.IO.Compression.FileSystem.dll ^
  /win32icon:src\app.ico ^
  /resource:src\app.ico,InnoPack.app.ico ^
  /resource:src\app.png,InnoPack.app.png
```

### 打包所需的编译器

见 [Compiler/README.md](Compiler/README.md)。程序按以下顺序查找：

1. `Compiler\ISCC.exe` 或 `Compiler\InnoSetup\ISCC.exe`
2. 注册表中登记的 Inno Setup 6 / 7
3. `C:\Program Files\Inno Setup 6|7\ISCC.exe`
4. `PATH`

都没有时，界面里的「检测环境完整性」→「手动安装环境」可以一键下载。

> **本仓库不含 Inno Setup 与 WiX 的二进制文件**（第三方产品，体量较大），
> `.gitignore` 已排除。语言文件保留在 `Compiler\Languages\`。

## 命令行打包

`BYZCSetupMaker.exe --build 参数文件.xml`，示例见 [`build/test_req.xml`](build/test_req.xml)。

常用属性（不区分大小写）：

| 属性 | 说明 |
| --- | --- |
| `name` / `version` | 软件名、版本号 |
| `publisher` / `email` / `copyright` | 开发者、邮箱、版权 |
| `publisherUrl` / `supportUrl` | 发布者网址、支持网址 |
| `output` / `outname` | 输出目录、输出文件名 |
| `mainexe` / `group` | 主程序（安装目录内相对路径）、开始菜单文件夹 |
| `format` | `exe` 或 `msi` |
| `langs` | 安装向导语言，如 `chs,en,ja` |
| `desktop` / `startmenu` | `true` / `false` |
| `compression` `solid` `archallowed` `arch64` `privileges` `wizardstyle` `outputbase` `assoc` `defaultdirname` `extrasetup` `extrafiles` `extracode` | 对应高级选项 |

退出码：`0` 成功、`1` 打包失败、`2` 参数错误、`3` 异常。

## 目录结构

```
.
  build.ps1                 编译脚本
  src/Packager.cs           全部源码（C# WinForms）
  src/AssemblyInfo.cs       版本与作者信息
  src/app.ico               程序图标（同时嵌入为资源）
  src/app.png               顶栏小图标（嵌入为资源）
  Compiler/Languages/       语言文件（简/繁中文、日文、英文）
  Compiler/README.md        第三方编译器放置说明
  build/make_installer.iss  把 BYZCSetupMaker 自身打包成安装程序
  build/test_req.xml        命令行打包示例
  BYZCSetupMaker.exe        编译产物（不提交）
```

运行时文档（更新日志、版权声明、许可协议）是三份独立的 txt，
放在 `BYZCSetupMaker.exe` 同级的 `docs\` 目录里，程序在**运行时读取**：
改完重新打开程序即可生效，无需重新编译。

> 本仓库不提交 `docs/`。请从本项目的 Releases 下载完整发行包，
> 或参照 `build.ps1` 末尾的说明自行放置。

## 参与贡献

1. Fork 本仓库并新建分支
2. 修改 `src/` 下的源码
3. 用 `build.ps1` 确认编译通过，并用 `build/test_req.xml` 跑一次命令行打包
4. 提交 Pull Request

源码是单文件、零依赖目标框架，提交前请保持这一风格（不引入 NuGet 包）。

## 许可

本项目采用 [GNU General Public License v3.0](LICENSE)（GPLv3）发布。
你可以自由使用、修改和再分发本软件，但分发时必须同样以 GPLv3 开源，
并提供完整的源代码。

第三方组件（各自遵循其原有许可，不受本项目 GPLv3 影响）：

- **Inno Setup** © 1997-2026 Jordan Russell, © 2000-2026 Martijn Laan —
  [Inno Setup License](https://jrsoftware.org/isinfo.php)
- **WiX Toolset** © .NET Foundation —
  [MS-RL](https://wixtoolset.org/)

由本工具生成的安装程序使用 Inno Setup 的安装引擎，其分发仍需遵守 Inno Setup 的许可条款。
