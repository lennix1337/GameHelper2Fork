# Syncs upstream offset updates from gahehe/GameHelper2Fork into this fork and rebuilds Release.
$ErrorActionPreference = 'Stop'

$repoRoot = Split-Path -Parent $MyInvocation.MyCommand.Path
Set-Location $repoRoot

$dirty = git status --porcelain
if ($dirty) {
    Write-Error "Working tree is not clean. Commit or stash changes before syncing.`n$dirty"
    exit 1
}

if (-not (git remote | Select-String -Quiet '^upstream$')) {
    Write-Error "Remote 'upstream' is not configured. Add it with: git remote add upstream https://github.com/gahehe/GameHelper2Fork.git"
    exit 1
}

Write-Host "=== Fetching upstream ==="
git fetch upstream

$incoming = git log --oneline HEAD..upstream/main
if (-not $incoming) {
    Write-Host "Already up to date with upstream/main."
    exit 0
}

Write-Host "=== Incoming upstream commits ==="
$incoming | ForEach-Object { Write-Host "  $_" }

Write-Host "=== Merging upstream/main ==="
git merge --no-edit upstream/main
if ($LASTEXITCODE -ne 0) {
    Write-Warning "Merge conflict detected. Aborting merge."
    git merge --abort
    exit 1
}

Write-Host "=== Rebuilding Release ==="
dotnet build "$repoRoot\GameOverlay.sln" -c Release
if ($LASTEXITCODE -ne 0) {
    Write-Error "Release build failed after merge."
    exit 1
}

Write-Host "=== Done! Run git push origin main when ready. ==="
