# Publishes a new version on GitHub, which every installed copy (the owner's PCs and friends') then offers
# as an update, and which friends download to install:
#   https://github.com/Lemon-and-Vanilla/Taskbar-Widgets/releases/latest/download/TaskbarWidgets-Setup.exe
#
# Only when the owner says "release". Before running it, raise Version in src\Update.cs by one, commit and push.
#   powershell -NoProfile -ExecutionPolicy Bypass -File release.ps1 -Notes "What changed, in plain words"
#
# Needs the GitHub command line (gh), signed in once with "gh auth login", and the owner's release key: by default
# WidgetsKeys\release-signing-key.xml.locked in the Windows user folder (or -Key <file>), locked by signing-key.ps1 so
# only the owner's Windows account on this PC can use it. It is never in this repo.
# The installed apps only accept an update signed with it, so a release made without it (by anyone who gets
# into the GitHub account) is ignored.
# It builds, runs the self-test (also with German and Turkish number formats) and stops on any failure.

param([Parameter(Mandatory = $true)][string]$Notes, [string]$Key = (Join-Path $env:USERPROFILE 'WidgetsKeys\release-signing-key.xml.locked'))

$ErrorActionPreference = 'Stop'
$here = Split-Path -Parent $MyInvocation.MyCommand.Path
Set-Location $here
function Stop-Here([string]$why) { Write-Host "STOPPED: $why Nothing was published." -ForegroundColor Red; exit 1 }

if (-not (Get-Command gh -ErrorAction SilentlyContinue)) { Stop-Here "the GitHub command line (gh) isn't installed." }
$m = Select-String -Path src\Update.cs -Pattern 'public const int Version = (\d+);'
if (-not $m) { Stop-Here "couldn't read Version in src\Update.cs." }
$version = [int]$m.Matches[0].Groups[1].Value
$tag = "v$version"

if (-not (Test-Path $Key)) { Stop-Here "no locked release key at '$Key' (on a new PC: signing-key.ps1 -Restore <backup>)." }
Add-Type -AssemblyName System.Security
$rsa = New-Object System.Security.Cryptography.RSACryptoServiceProvider
$rsa.FromXmlString([Text.Encoding]::UTF8.GetString([Security.Cryptography.ProtectedData]::Unprotect([IO.File]::ReadAllBytes($Key), $null, 'CurrentUser')))
if ($rsa.PublicOnly) { Stop-Here "'$Key' is only the public half of the key." }
if ((Get-Content src\Update.cs -Raw) -notmatch [regex]::Escape($rsa.ToXmlString($false))) {
    Stop-Here "that key doesn't match the one built into the app (PublicKey in src\Update.cs)."
}

git fetch --quiet
if (git status --porcelain --untracked-files=no) { Stop-Here "there are changes not committed yet." }
if ((git rev-parse HEAD) -ne (git rev-parse '@{u}')) { Stop-Here "this branch isn't the same as GitHub's (push or pull first)." }
if ((git rev-parse --abbrev-ref HEAD) -ne 'main') { Stop-Here "releases come from main." }
& gh release view $tag *> $null
if ($LASTEXITCODE -eq 0) { Stop-Here "$tag is already released: raise Version in src\Update.cs first." }

& powershell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $here 'install.ps1') -TestOnly
if ($LASTEXITCODE -ne 0) { Stop-Here "the build or self-test failed." }
foreach ($culture in 'de-DE', 'tr-TR') {
    Start-Process .\TaskbarWidgets.new.exe -ArgumentList "--selftest --culture $culture" -Wait
    $first = Get-Content .\selftest-results.txt -TotalCount 1
    Write-Host "    $culture : $first"
    if ($first -notmatch '^passed \d+, failed 0$') { Stop-Here "the self-test failed with $culture number formats." }
}

$setup = Join-Path $here 'TaskbarWidgets-Setup.exe'
Copy-Item .\TaskbarWidgets.new.exe $setup -Force
$sig = "$setup.sig"
[IO.File]::WriteAllText($sig, [Convert]::ToBase64String($rsa.SignData([IO.File]::ReadAllBytes($setup), 'SHA256')))
& gh release create $tag $setup $sig --target main --title "Version $version" --notes $Notes
if ($LASTEXITCODE -ne 0) { Stop-Here "GitHub refused the release (message above)." }
Write-Host "Released $tag. Installed copies will offer it within 6 hours (or at their next start)." -ForegroundColor Green
