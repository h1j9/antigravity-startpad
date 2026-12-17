param(
    [switch]$Test,
    [string]$Version = "2.0.0"
)

$ErrorActionPreference = "Stop"
$msbuild = "C:\Windows\Microsoft.NET\Framework64\v4.0.30319\MSBuild.exe"
if (-not (Test-Path $msbuild)) {
    throw "未找到系统内置 MSBuild: $msbuild"
}

$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$appProj = Join-Path $root "src\AntigravityStartpad.csproj"
$testProj = Join-Path $root "tests\StartpadTests.csproj"
$exePath = Join-Path $root "dist\Antigravity-Startpad.exe"
$releaseExePath = Join-Path $root ("dist\Antigravity-Startpad-{0}-win-x64.exe" -f $Version)

Write-Host "==> 编译反重力启动台 v$Version..." -ForegroundColor Cyan
& $msbuild $appProj /t:Rebuild /p:Configuration=Release /v:minimal
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

Copy-Item $exePath $releaseExePath -Force
$sizeKB = [Math]::Round((Get-Item $releaseExePath).Length / 1KB, 1)
Write-Host "编译完成: $releaseExePath ($sizeKB KB)" -ForegroundColor Green

if ($Test) {
    Write-Host "`n==> 编译并运行自动化测试..." -ForegroundColor Cyan
    & $msbuild $testProj /t:Rebuild /p:Configuration=Release /v:minimal
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

    $testExe = Join-Path $root "obj\tests\StartpadTests.exe"
    & $testExe
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
}
