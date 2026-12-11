第三方编译器说明
================

BYZCSetupMaker 打包时需要两个外部工具：

  Inno Setup 编译器 (ISCC.exe)   —— 生成 EXE 安装程序
  WiX Toolset (wix.dll)         —— 生成 MSI 安装包

为了方便离线使用，程序会优先在自身目录下查找它们。
请把工具放到下面任意一个位置即可（都不需要写进环境变量）：

  Compiler\ISCC.exe
  Compiler\InnoSetup\ISCC.exe
  Compiler\WiX\wix.dll      （配合 .NET 6+ 运行时的 dotnet.exe）

也可以在程序的「设置 - 构建环境」里手动填写 ISCC.exe、wix.dll 与 dotnet.exe 的路径，
填写后优先使用指定路径，配置保存在 %APPDATA%\InnoPack\settings.ini。

如果都不存在，程序会按“注册表 → Program Files → PATH”的顺序查找系统已安装版本；
仍然找不到时，界面上的“检测环境完整性”与“下载缺失环境”可一键下载安装。


为什么不随 Git 仓库分发
-----------------------
这两个都是第三方产品，各自有独立的许可协议，且体量较大（Inno Setup 约 24 MB，
WiX 约 9 MB），不适合直接提交进源码仓库：

  Inno Setup
    Copyright (C) 1997-2026 Jordan Russell. All rights reserved.
    Portions Copyright (C) 2000-2026 Martijn Laan. All rights reserved.
    许可：Inno Setup License
    https://jrsoftware.org/isinfo.php

    Inno Setup 允许再分发，但要求保留版权声明与许可条件原文。
    如果确实要随安装包分发，请把它的 license.txt 一并附上，
    详见本目录说明末尾的“若要内置”一节。

  WiX Toolset
    Copyright (C) .NET Foundation
    许可：Microsoft Reciprocal License (MS-RL)
    https://wixtoolset.org/

因此本仓库只提供源码，.gitignore 已排除 Compiler\InnoSetup\ 与 Compiler\WiX\。
语言文件（Compiler\Languages\*.isl）体积很小且由 Inno Setup 社区维护，
保留在仓库中，方便在离线/未装 Inno Setup 的机器上也能正确输出中文与日文向导。


若要内置（本地打包发布时）
--------------------------
1. 从官方渠道取得 Inno Setup 7 与 WiX CLI，解出可再分发的文件，放入
   Compiler\InnoSetup\ 与 Compiler\WiX\。
2. 把 Inno Setup 的 license.txt 复制为 Compiler\InnoSetup\license.txt，
   并保留其中的版权声明原文（不可修改）。
3. 编译并手动封装 BYZCSetupMaker 自身的安装程序：

   ```
   powershell -ExecutionPolicy Bypass -File build.ps1
   Compiler\InnoSetup\ISCC.exe build\make_installer.iss
   ```

   build\make_installer.iss 会把 BYZCSetupMaker.exe、docs 文档与 Compiler 目录
   一起封进去；build.ps1 只编译 exe，不会自动调用它。
4. 发布前再核对一次两个第三方许可的最新版本，它们可能随版本更新。
