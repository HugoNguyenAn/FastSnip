param(
    [switch]$Start,
    [switch]$SkipDpiCheck
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
Set-Location $root

if (-not $SkipDpiCheck) {
    $dpiCheck = Join-Path $root 'scripts\check_dpi_ui.ps1'
    if (Test-Path $dpiCheck) {
        & $dpiCheck -Mode Worktree -FailOnWarn
        if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    }
}

$csc = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path $csc)) {
    throw "Required .NET Framework 4.x compiler not found at: $csc"
}

$outExe = Join-Path $root 'FastSnip.exe'
$refs = @(
    '/r:C:\Windows\Microsoft.NET\Framework64\v4.0.30319\System.Runtime.dll'
)
$winmdDir = 'C:\Windows\System32\WinMetadata'
foreach ($wm in @(
    'Windows.ApplicationModel.winmd',
    'Windows.Foundation.winmd',
    'Windows.Globalization.winmd',
    'Windows.Graphics.winmd',
    'Windows.Media.winmd',
    'Windows.Storage.winmd'
)) {
    $wmPath = Join-Path $winmdDir $wm
    if (Test-Path $wmPath) {
        $refs += "/r:$wmPath"
    }
}

& $csc /nologo /target:winexe /optimize+ /unsafe `
    /win32icon:"$root\FastSnip.ico" `
    /win32manifest:"$root\app.manifest" `
    @refs `
    /out:"$outExe" "$root\src\*.cs"

if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

if (-not $SkipDpiCheck) {
    $dpiVerify = Join-Path $root 'scripts\verify_dpi_runtime.ps1'
    if (Test-Path $dpiVerify) {
        & $dpiVerify -ExePath $outExe
        if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    }
}

$sizeKB = [math]::Round((Get-Item $outExe).Length / 1KB, 1)
Write-Host "Built FastSnip.exe ($sizeKB KB)" -ForegroundColor Green

if ($Start) {
    Start-Process -FilePath $outExe -WorkingDirectory $root
}
