# 编译 BYZCSetupMaker.exe（使用 Windows 自带的 C# 编译器，无需安装 Visual Studio / .NET SDK）
# 用法：右键“使用 PowerShell 运行”，或在命令行执行：
#       powershell -ExecutionPolicy Bypass -File build.ps1
# 注意：本文件必须保存为 UTF-8 with BOM，否则 Windows PowerShell 会把中文读成乱码。
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path $csc)) { $csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319\csc.exe' }
if (-not (Test-Path $csc)) { throw '未找到 .NET Framework 4.x 的 csc.exe' }

$out = Join-Path $root 'BYZCSetupMaker.exe'
$src = @(
    (Join-Path $root 'src\Packager.cs'),
    (Join-Path $root 'src\AssemblyInfo.cs')
)
$common = @(
    '/nologo', '/platform:anycpu', '/optimize+', '/codepage:65001',
    '/r:System.dll', '/r:System.Drawing.dll', '/r:System.Windows.Forms.dll', '/r:System.Core.dll',
    '/r:System.IO.Compression.dll', '/r:System.IO.Compression.FileSystem.dll'
)
$icon = Join-Path $root 'src\app.ico'
$res  = @(
    ('/resource:' + $icon + ',InnoPack.app.ico'),
    ('/resource:' + (Join-Path $root 'src\app.png') + ',InnoPack.app.png')
)
if (Test-Path $icon) { $common += ('/win32icon:' + $icon) }
& $csc $common '/target:winexe' ('/out:' + $out) $src $res
if ($LASTEXITCODE -ne 0) { throw "编译失败 (exit $LASTEXITCODE)" }

# 可选：把 BYZCSetupMaker 自身也封装成一个安装程序
$iss = Join-Path $root 'build\make_installer.iss'
if (Test-Path $iss) {
    $iscc = @(
        (Join-Path $root 'Compiler\ISCC.exe'),
        (Join-Path $root 'Compiler\InnoSetup\ISCC.exe'),
        (Join-Path $root '..\Compiler\InnoSetup\ISCC.exe'),
        'C:\Program Files (x86)\Inno Setup 6\ISCC.exe',
        'C:\Program Files\Inno Setup 6\ISCC.exe',
        'C:\Program Files\Inno Setup 7\ISCC.exe'
    ) | Where-Object { Test-Path $_ } | Select-Object -First 1
    if ($iscc) {
        & $iscc $iss
        if ($LASTEXITCODE -ne 0) { throw "打包安装程序失败 (exit $LASTEXITCODE)" }
    } else {
        Write-Warning '未找到 Inno Setup 编译器，跳过“封装 BYZCSetupMaker 安装程序”这一步。'
    }
}

# 运行时文档：程序从 InnoPack.exe 同级的 docs\ 读取更新日志 / 版权声明 / 许可协议。
# 本仓库不提交这三份 txt，请把发行包里的 docs\ 放到本目录（与 InnoPack.exe 同级）。
$docsDir = Join-Path $root 'docs'
if (-not (Test-Path (Join-Path $docsDir 'CHANGELOG.txt'))) {
    Write-Warning ('未找到 docs\CHANGELOG.txt：程序仍可正常打包，但“关于”窗口会提示文档缺失。' +
                   '请从 Releases 下载完整发行包，或自行创建 docs\ 并放入 CHANGELOG.txt / COPYRIGHT.txt / LICENSE.txt。')
}

Get-Item $out | Select-Object FullName, Length, LastWriteTime
