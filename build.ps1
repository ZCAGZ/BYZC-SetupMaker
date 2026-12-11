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
# 嵌入自定义清单：声明支持的 Windows 版本，避免系统把本程序当成安装程序而弹 UAC
$manifest = Join-Path $root 'src\app.manifest'
if (Test-Path $manifest) { $common += ('/win32manifest:' + $manifest) }
& $csc $common '/target:winexe' ('/out:' + $out) $src $res
if ($LASTEXITCODE -ne 0) { throw "编译失败 (exit $LASTEXITCODE)" }

# 安装程序由作者手动封装，这里不再自动调用 ISCC。

Get-Item $out | Select-Object FullName, Length, LastWriteTime
