# Builds Taskbar Widgets, runs the self-test, and only if every check passes,
# installs the new build into the folder the widgets run from.
#
# Run it from a terminal:
#   powershell -NoProfile -ExecutionPolicy Bypass -File install.ps1
#
# Where the widgets run from is read from install-target.txt next to this
# script (one line: the folder). That file is git-ignored because the path is
# personal. Or pass -Target "<folder>".
#
# It asks before it quits the running widgets. -Yes skips that question (for
# when the owner has already said yes in chat). -TestOnly stops after the test.
#
# What it changes in the target folder: TaskbarWidgets.exe (the new build),
# TaskbarWidgets.prev.exe (the build it replaced), and missing font files.
# Nothing else: config.json, widget.log and the rest are never touched.

param(
    [string]$Target,
    [switch]$Yes,
    [switch]$TestOnly
)

$ErrorActionPreference = 'Stop'
$here = Split-Path -Parent $MyInvocation.MyCommand.Path
Set-Location $here

function Stop-Here([string]$why) {
    Write-Host ""
    Write-Host "STOPPED: $why" -ForegroundColor Red
    Write-Host "Nothing was installed; the running widgets were not touched."
    exit 1
}

# --- where to install -------------------------------------------------------
if (-not $TestOnly) {
    if (-not $Target) {
        $targetFile = Join-Path $here 'install-target.txt'
        if (-not (Test-Path $targetFile)) {
            Stop-Here "no install folder. Put the folder the widgets run from in install-target.txt, or pass -Target."
        }
        $Target = (Get-Content $targetFile | Where-Object { $_.Trim() -ne '' } | Select-Object -First 1).Trim().Trim('"')
    }
    if (-not (Test-Path (Join-Path $Target 'config.json')) -and -not (Test-Path (Join-Path $Target 'TaskbarWidgets.exe'))) {
        Stop-Here "'$Target' doesn't look like the widgets' folder (no TaskbarWidgets.exe or config.json there)."
    }
    if ((Resolve-Path $Target).Path -eq (Resolve-Path $here).Path) {
        Stop-Here "the install folder is this source folder. Point it at the folder the widgets run from."
    }
}

# --- 1. build ---------------------------------------------------------------
Write-Host "1/3 Building..." -ForegroundColor Cyan
$newExe = Join-Path $here 'TaskbarWidgets.new.exe'
if (Test-Path $newExe) { Remove-Item $newExe -Force }
& cmd.exe /c "`"$here\build.cmd`" nostart"
if ($LASTEXITCODE -ne 0 -or -not (Test-Path $newExe)) { Stop-Here "the build failed (errors above)." }

# --- 2. self-test -----------------------------------------------------------
Write-Host "2/3 Running the self-test (about 30 seconds)..." -ForegroundColor Cyan
$results = Join-Path $here 'selftest-results.txt'
if (Test-Path $results) { Remove-Item $results -Force }
$p = Start-Process -FilePath $newExe -ArgumentList '--selftest' -WorkingDirectory $here -PassThru
if (-not $p.WaitForExit(300000)) {
    try { $p.Kill() } catch { }
    Stop-Here "the self-test didn't finish within 5 minutes."
}
if (-not (Test-Path $results)) { Stop-Here "the self-test wrote no results." }
$first = Get-Content $results -TotalCount 1
Write-Host "    $first"
if ($first -notmatch '^passed (\d+), failed 0$' -or [int]$Matches[1] -lt 1) {
    Get-Content $results | Select-String -Pattern 'FAIL|ABORTED' | Select-Object -First 20 | ForEach-Object { Write-Host "    $_" }
    Stop-Here "the self-test didn't pass (full list in selftest-results.txt)."
}
if ($TestOnly) { Write-Host "Build and self-test passed (test only, nothing installed)." -ForegroundColor Green; exit 0 }

# --- 3. install -------------------------------------------------------------
$liveExe = Join-Path $Target 'TaskbarWidgets.exe'
$prevExe = Join-Path $Target 'TaskbarWidgets.prev.exe'
$running = @(Get-Process TaskbarWidgets -ErrorAction SilentlyContinue | Where-Object {
    try { $_.Path -and ((Split-Path -Parent $_.Path).TrimEnd('\') -eq (Resolve-Path $Target).Path.TrimEnd('\')) } catch { $false }
})

if (-not $Yes) {
    $what = if ($running.Count) { "quit the running widgets, install the new build and start it again" } else { "install the new build and start it" }
    $answer = Read-Host "3/3 Ready to $what. Go ahead? (y/n)"
    if ($answer -notmatch '^(y|yes)$') { Write-Host "Not installed. The tested build is TaskbarWidgets.new.exe here."; exit 0 }
}
Write-Host "3/3 Installing..." -ForegroundColor Cyan

# the app has no window to close, so stop it by its process id
foreach ($proc in $running) {
    Write-Host "    quitting the running widgets (process $($proc.Id))"
    & taskkill.exe /PID $proc.Id /F | Out-Null
}
foreach ($proc in $running) { try { $proc.WaitForExit(10000) | Out-Null } catch { } }

# keep the replaced build, then copy the new one in (retry while Windows lets go of the file)
$copied = $false; $keptPrev = $false
for ($i = 0; $i -lt 10 -and -not $copied; $i++) {
    try {
        # once: a retry after a half-finished copy must not store the half-copied file as the "previous" build
        if (-not $keptPrev -and (Test-Path $liveExe)) { Copy-Item $liveExe $prevExe -Force }
        $keptPrev = $true
        Copy-Item $newExe $liveExe -Force
        $copied = $true
    } catch { Start-Sleep -Seconds 1 }
}

# fonts the app loads from its own folder: add any that are missing, never replace
$fontsFrom = Join-Path $here 'fonts'; $fontsTo = Join-Path $Target 'fonts'
# a font that can't be copied must never stop the app from starting again below
try {
    if (-not (Test-Path $fontsTo)) { New-Item -ItemType Directory $fontsTo | Out-Null }
    Get-ChildItem $fontsFrom -File | ForEach-Object {
        $dest = Join-Path $fontsTo $_.Name
        if (-not (Test-Path $dest)) { Copy-Item $_.FullName $dest }
    }
} catch { Write-Host "Couldn't copy a font ($($_.Exception.Message)); carrying on." -ForegroundColor Yellow }

Start-Process -FilePath $liveExe -WorkingDirectory $Target | Out-Null
if (-not $copied) {
    Write-Host "Couldn't replace TaskbarWidgets.exe (still in use), so the old build was started again." -ForegroundColor Red
    exit 1
}

# the app restarts itself once on launch to leave this terminal behind, so look for it by folder
$ok = $false
for ($i = 0; $i -lt 15 -and -not $ok; $i++) {
    Start-Sleep -Seconds 1
    $ok = [bool](Get-Process TaskbarWidgets -ErrorAction SilentlyContinue | Where-Object {
        try { $_.Path -eq $liveExe } catch { $false }
    })
}
if ($ok) {
    Write-Host "Installed and running. The previous build is kept as TaskbarWidgets.prev.exe." -ForegroundColor Green
    exit 0
}
Write-Host "Installed, but the widgets don't seem to be running. Check widget.log in the widgets' folder." -ForegroundColor Yellow
Write-Host "To go back: rename TaskbarWidgets.prev.exe to TaskbarWidgets.exe and start it."
exit 1
