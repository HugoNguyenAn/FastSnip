param(
    [string]$ExePath = ''
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent (Split-Path -Parent $MyInvocation.MyCommand.Path)
if (-not $ExePath) { $ExePath = Join-Path $root 'FastSnip.exe' }

if (-not (Test-Path $ExePath)) {
    Write-Host "[DPI-RUNTIME ERROR] Binary not found: $ExePath" -ForegroundColor Red
    exit 1
}

# Check embedded manifest inside FastSnip.exe bytes for PerMonitorV2
$bytes = [System.IO.File]::ReadAllBytes($ExePath)
$ascii = [System.Text.Encoding]::UTF8.GetString($bytes)
if ($ascii -notmatch 'PerMonitorV2') {
    Write-Host "[DPI-RUNTIME ERROR] FastSnip.exe does NOT contain embedded PerMonitorV2 manifest!" -ForegroundColor Red
    exit 1
}

# Load assembly via ReflectionOnly or LoadFrom to enumerate Form types
try {
    $asm = [System.Reflection.Assembly]::LoadFrom($ExePath)
    $formTypes = @($asm.GetTypes() | Where-Object { $_.IsSubclassOf([System.Windows.Forms.Form]) -and -not $_.IsAbstract })
    Write-Host "[DPI-RUNTIME OK] Embedded PerMonitorV2 manifest verified. Forms found: $($formTypes.Count)" -ForegroundColor Green
    $formTypes | ForEach-Object { Write-Host "  - $($_.Name)" -ForegroundColor Gray }
    exit 0
} catch {
    Write-Host "[DPI-RUNTIME WARN] PerMonitorV2 verified; Reflection form scan skipped: $($_.Exception.Message)" -ForegroundColor Yellow
    exit 0
}
