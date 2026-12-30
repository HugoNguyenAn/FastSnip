param(
    [ValidateSet('Worktree', 'Staged', 'All')]
    [string]$Mode = 'Worktree',
    [switch]$FailOnWarn
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent (Split-Path -Parent $MyInvocation.MyCommand.Path)
Set-Location $root

$errors = New-Object System.Collections.Generic.List[string]
$warnings = New-Object System.Collections.Generic.List[string]

# 1. Always verify app.manifest exists and declares PerMonitorV2
$manifestPath = Join-Path $root 'app.manifest'
if (-not (Test-Path $manifestPath)) {
    $errors.Add("MISSING: app.manifest not found at $manifestPath")
} else {
    $manifestText = Get-Content $manifestPath -Raw
    if ($manifestText -notmatch 'PerMonitorV2') {
        $errors.Add("MANIFEST: app.manifest must declare PerMonitorV2 dpiAwareness")
    }
}

# 2. Verify build.ps1 embeds app.manifest
$buildPath = Join-Path $root 'build.ps1'
if (Test-Path $buildPath) {
    $buildText = Get-Content $buildPath -Raw
    if ($buildText -notmatch '/win32manifest:') {
        $errors.Add("BUILD: build.ps1 must pass /win32manifest:`"`$root\app.manifest`" to csc.exe")
    }
}

# 3. Collect lines to scan (Smart Diff-Only for Staged/Worktree to avoid blocking legacy code)
$rawPixelPattern = '(?:\bWidth|\bHeight|\bSize|\bLocation|\bMinimumSize|\bPadding|\bMargin)\s*=\s*(?:new\s+(?:Size|Point|Padding)\s*\(\s*(?:[^)]*\b\d{2,}\b)|\d{2,})'
$scaleSafePattern = '(?:DeviceDpi|GetDpiScale|Scale\(|DpiHelper|Math\.Round|S\(\d+\)|AutoSize|//\s*dpi-ok)'

function Scan-DiffLines([string[]]$diffOutput, [string]$label) {
    $currentFile = ''
    foreach ($line in $diffOutput) {
        if ($line -match '^\+\+\+\s+b/(.+)$') {
            $currentFile = $Matches[1]
            continue
        }
        if ($currentFile -notmatch '^src/.*\.cs$') { continue }
        if ($line -match '^\+[^+]') {
            $code = $line.Substring(1)
            if ($code -match '^\s*//') { continue }
            if ($code -match $rawPixelPattern -and $code -notmatch $scaleSafePattern) {
                $warnings.Add("[$label] ${currentFile}: unscaled raw pixel literal -> $($code.Trim())")
            }
        }
    }
}

if ($Mode -eq 'Staged') {
    $diff = @(git diff --cached -U0 -- 'src/*.cs')
    Scan-DiffLines -diffOutput $diff -label 'Staged'
} elseif ($Mode -eq 'Worktree') {
    $diff = @(git diff -U0 -- 'src/*.cs')
    Scan-DiffLines -diffOutput $diff -label 'Worktree'
} else {
    $files = Get-ChildItem (Join-Path $root 'src') -Filter '*.cs' -File
    foreach ($f in $files) {
        $lines = Get-Content $f.FullName
        for ($i = 0; $i -lt $lines.Count; $i++) {
            $code = $lines[$i]
            if ($code -match '^\s*//') { continue }
            if ($code -match $rawPixelPattern -and $code -notmatch $scaleSafePattern) {
                $warnings.Add("[All] src/$($f.Name):$($i + 1) -> $($code.Trim())")
            }
        }
    }
}

if ($warnings.Count -gt 0) {
    Write-Host "[DPI-UI WARN] Found $($warnings.Count) potential unscaled UI pixel literal(s):" -ForegroundColor Yellow
    $warnings | Select-Object -First 20 | ForEach-Object { Write-Host "  - $_" -ForegroundColor Yellow }
    if ($warnings.Count -gt 20) {
        Write-Host "  ... and $($warnings.Count - 20) more." -ForegroundColor Yellow
    }
}

if ($errors.Count -gt 0) {
    Write-Host "[DPI-UI ERROR] Blocking issues found:" -ForegroundColor Red
    $errors | ForEach-Object { Write-Host "  - $_" -ForegroundColor Red }
    exit 1
}

if ($FailOnWarn -and $warnings.Count -gt 0) {
    Write-Host "[DPI-UI FAIL] Failing due to -FailOnWarn." -ForegroundColor Red
    exit 1
}

Write-Host "[DPI-UI OK] Mode=$Mode | Errors=0 | Warnings=$($warnings.Count)" -ForegroundColor Green
exit 0
