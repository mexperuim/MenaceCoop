<#
Clean up after a test run WITHOUT touching anyone's own saves.

EVERY copy of MENACE on a machine -- your install and every rig -- shares ONE
Saves folder (%USERPROFILE%\AppData\LocalLow\Overhype Studios\Menace\Saves).
A run writes autosaves there, may push out your oldest ones, and replaces
latest.save (the game's "Continue"). You may also be playing, and saving, while
a test runs.

    .\tools\Test-Saves.ps1 -Backup              # before a run; prints the backup folder
    .\tools\Test-Saves.ps1 -Restore             # after it; uses the newest backup
    .\tools\Test-Saves.ps1 -Restore -From <dir> [-Logs <files or folders>]

THE RULE: -Restore changes a file only when the rigs' own logs prove that our
games wrote what is in it NOW, by name and SHA-256 ("[SAVEFILE] wrote <name>
sha256=<hash>", SaveFileLog.cs). Then it puts the backup's copy back, or deletes
the file if the backup has none. latest.save / latest.jpg carry no line of their
own: they count as ours when identical to a save / picture we wrote. A file our
game deleted ("[SAVEFILE] deleted <name>") is put back if it is still missing.
Everything else is left exactly as it is, and listed when it needs a look.

-Logs defaults to the rigs' logs and _runs\, those written since the backup.
Backups go to <repo>\_SaveBackups\ (gitignored). -SavesDir / -BackupRoot exist so
this script can be tested on a copy.
#>
param(
    [switch]$Backup,
    [switch]$Restore,
    [string]$From,
    [string[]]$Logs,
    [string]$SavesDir = (Join-Path $env:USERPROFILE "AppData\LocalLow\Overhype Studios\Menace\Saves"),
    [string]$BackupRoot = (Join-Path (Split-Path $PSScriptRoot -Parent) "_SaveBackups")
)
$ErrorActionPreference = "Stop"
if (-not (Test-Path -LiteralPath $SavesDir)) { throw "No Saves folder at $SavesDir" }

if ($Backup) {
    $dir = Join-Path $BackupRoot ("pre-run-" + (Get-Date -Format "yyyy-MM-dd-HHmmss"))
    New-Item -ItemType Directory -Force $dir | Out-Null
    Get-ChildItem -LiteralPath $SavesDir -File | Copy-Item -Destination $dir
    # A backup nobody checked is a guess: every file must read back identical.
    $files = @(Get-ChildItem -LiteralPath $SavesDir -File)
    foreach ($f in $files) {
        $copy = Join-Path $dir $f.Name
        if (-not (Test-Path -LiteralPath $copy) -or (Get-FileHash -LiteralPath $copy).Hash -ne (Get-FileHash -LiteralPath $f.FullName).Hash) {
            throw "Backup NOT good: $($f.Name) differs from its copy in $dir (is a game saving right now?). Nothing was changed; run it again."
        }
    }
    Write-Host "Backed up and verified $(@(Get-ChildItem -LiteralPath $dir).Count) files to $dir" -ForegroundColor Green
    return
}
if (-not $Restore) { throw "Use -Backup or -Restore." }

if (-not $From) {
    $From = (Get-ChildItem $BackupRoot -Directory -Filter "pre-run-*" -ErrorAction SilentlyContinue | Sort-Object CreationTime -Descending | Select-Object -First 1).FullName
    if (-not $From) { throw "No backups in $BackupRoot" }
}
if (-not (Test-Path -LiteralPath $From -PathType Container)) { throw "No backup at $From" }
$taken = (Get-Item -LiteralPath $From).CreationTime
Write-Host "Cleaning up against $From (taken $taken)"

# ---- what our games say they did ----------------------------------------------
if (-not $Logs) {
    . "$PSScriptRoot\RigPaths.ps1"
    $Logs = @(1..4 | ForEach-Object { Join-Path (Get-RigPath $_) "MelonLoader\Latest.log"; Join-Path (Get-RigPath $_) "MelonLoader\Logs" })
    $Logs += Join-Path (Split-Path $PSScriptRoot -Parent) "_runs"
}
$logFiles = @($Logs | Where-Object { Test-Path -LiteralPath $_ } | ForEach-Object { Get-ChildItem -LiteralPath $_ -Recurse -File -Filter *.log } |
    Where-Object { $_.LastWriteTime -ge $taken })
$wrote = @{}; $deleted = @{}; $saveHashes = @{}; $jpgHashes = @{}
foreach ($l in $logFiles) {
    $fs = [IO.File]::Open($l.FullName, 'Open', 'Read', 'ReadWrite')
    try { $text = (New-Object IO.StreamReader($fs)).ReadToEnd() } finally { $fs.Dispose() }
    foreach ($m in [regex]::Matches($text, '\[SAVEFILE\] wrote ([^\\/:*?"<>|\r\n]+) sha256=([0-9A-Fa-f]{64})')) {
        $n = $m.Groups[1].Value; $h = $m.Groups[2].Value.ToUpperInvariant()
        if (-not $wrote.ContainsKey($n)) { $wrote[$n] = @{} }
        $wrote[$n][$h] = $true
        if ($n -like '*.save') { $saveHashes[$h] = $true } elseif ($n -like '*.jpg') { $jpgHashes[$h] = $true }
    }
    foreach ($m in [regex]::Matches($text, '\[SAVEFILE\] deleted ([^\\/:*?"<>|\r\n]+)')) { $deleted[$m.Groups[1].Value.Trim()] = $true }
}
Write-Host "  proof: $($wrote.Count) file(s) written, $($deleted.Count) deleted, from $($logFiles.Count) log(s)"

function Get-Sha($p) { try { (Get-FileHash -LiteralPath $p -Algorithm SHA256 -ErrorAction Stop).Hash } catch { $null } }   # null: in use
function Test-Ours($name, $hash) {
    if (-not $hash) { return $false }
    if ($name -eq 'latest.save') { return $saveHashes.ContainsKey($hash) }
    if ($name -eq 'latest.jpg') { return $jpgHashes.ContainsKey($hash) }
    return $wrote.ContainsKey($name) -and $wrote[$name].ContainsKey($hash)
}

# ---- files that are there -------------------------------------------------------
$notOurs = 0
foreach ($f in Get-ChildItem -LiteralPath $SavesDir -File) {
    $saved = Join-Path $From $f.Name
    $inBackup = Test-Path -LiteralPath $saved
    $now = Get-Sha $f.FullName
    if ($inBackup -and $now -and $now -eq (Get-Sha $saved)) { continue }        # unchanged
    if (Test-Ours $f.Name $now) {
        if ($inBackup) { Copy-Item -LiteralPath $saved -Destination $f.FullName -Force; Write-Host "  put back $($f.Name)" }
        else { Remove-Item -LiteralPath $f.FullName -Force; Write-Host "  removed our $($f.Name)" }
    }
    elseif ($wrote.ContainsKey($f.Name)) { Write-Host "  LEFT ALONE: $($f.Name) -- we wrote it, but it has changed since or is in use" -ForegroundColor Yellow }
    else { $notOurs++; Write-Host "  left alone (not provably ours): $($f.Name)" -ForegroundColor DarkYellow }
}

# ---- files that are gone --------------------------------------------------------
foreach ($b in Get-ChildItem -LiteralPath $From -File) {
    $t = Join-Path $SavesDir $b.Name
    if (Test-Path -LiteralPath $t) { continue }
    if ($deleted.ContainsKey($b.Name)) { Copy-Item -LiteralPath $b.FullName -Destination $t; Write-Host "  put back $($b.Name) (our game had deleted it)" }
    else { Write-Host "  MISSING since the backup, not by a delete we logged: $($b.Name) -- its copy is in $From" -ForegroundColor Yellow }
}
Write-Host "Done. $notOurs new or changed file(s) were not provably ours and were not touched." -ForegroundColor Green
