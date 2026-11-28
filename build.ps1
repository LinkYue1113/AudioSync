# AudioSync 编译脚本
# 只使用 Windows 自带的 .NET Framework 4.8 编译器（csc.exe），不需要安装 .NET SDK / Visual Studio。
#   用法：  powershell -ExecutionPolicy Bypass -File build.ps1
param(
    [switch]$Run,
    [switch]$SelfTest
)

$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot

$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path $csc)) {
    $csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319\csc.exe'
}
if (-not (Test-Path $csc)) { throw "找不到 csc.exe，请确认系统已安装 .NET Framework 4.x" }

$sources = Get-ChildItem -Path (Join-Path $root 'src') -Recurse -Filter *.cs |
           Sort-Object FullName |
           ForEach-Object { $_.FullName }

if ($sources.Count -eq 0) { throw "src 目录下没有 .cs 文件" }

$out = Join-Path $root 'AudioSync.exe'

# 若程序正在运行，先结束它，否则写文件会失败
$prevEap = $ErrorActionPreference
$ErrorActionPreference = 'Continue'
& cmd /c "taskkill /IM AudioSync.exe /F >nul 2>&1"
$ErrorActionPreference = $prevEap

# 沙箱里 taskkill 常被拒绝；此时旧进程仍锁着 exe。把旧文件改名腾出路径（镜像仍持有句柄也能改名）。
if (Test-Path $out) {
    try {
        Remove-Item -LiteralPath $out -Force -ErrorAction Stop
    } catch {
        $old = Join-Path $root 'AudioSync.old.exe'
        if (Test-Path $old) { Remove-Item -LiteralPath $old -Force -ErrorAction SilentlyContinue }
        try { Rename-Item -LiteralPath $out -NewName 'AudioSync.old.exe' -Force -ErrorAction Stop }
        catch { throw "AudioSync.exe 被占用且无法改名，请手动关掉正在运行的 AudioSync 后重试" }
    }
}

$cscArgs = @(
    '/nologo',
    '/target:winexe',
    '/platform:anycpu',
    '/langversion:5',
    '/optimize+',
    '/warn:4',
    '/utf8output',
    ('/out:' + $out),
    ('/win32manifest:' + (Join-Path $root 'app.manifest')),
    ('/win32icon:' + (Join-Path $root 'app.ico')),
    '/r:System.dll',
    '/r:System.Core.dll',
    '/r:System.Drawing.dll',
    '/r:System.Windows.Forms.dll'
) + $sources

& $csc $cscArgs
if ($LASTEXITCODE -ne 0) { throw "编译失败，退出码 $LASTEXITCODE" }

Write-Host ""
Write-Host "编译成功 -> $out" -ForegroundColor Green
Write-Host ""

if ($SelfTest) {
    & cmd /c "`"$out`" --selftest"
    $report = Join-Path $root 'selftest-report.txt'
    if (Test-Path $report) { Get-Content $report -Encoding UTF8 }
}

if ($Run) {
    # 注意：本机沙箱下 Start-Process 会挂死，用 cmd /c start 启动
    & cmd /c start "" "$out"
}
