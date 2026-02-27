# push.ps1 — Push to pixeltools-us/FabDims-3D-for-Revit
# Usage: ./push.ps1 [git push args, e.g. --tags]
#
# Windows Credential Manager caches ix-ath for github.com, so a plain
# git push fails on this repo. This script injects the pixeltools-us
# token into the remote URL for the push duration, then always restores
# the clean URL (try/finally ensures cleanup even on failure).
#
# No credentials are stored in this file — the token is fetched at
# runtime from gh's secure keyring and lives only in memory + a
# temporary git remote entry that is immediately wiped after push.

$cleanUrl = "https://github.com/pixeltools-us/FabDims-3D-for-Revit.git"

gh auth switch -u pixeltools-us | Out-Null
$token = gh auth token --hostname github.com
$remote = "https://pixeltools-us:${token}@github.com/pixeltools-us/FabDims-3D-for-Revit.git"

git remote set-url origin $remote
try {
    git push @args
} finally {
    git remote set-url origin $cleanUrl
    Clear-Variable token
}
