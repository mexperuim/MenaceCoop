<#
TERRAIN SYNCED, YES OR NO (MapCheck.cs + TerrainCheck.cs). A host and a really connected
partner load one battle and compare the map the moment it is up; then both games close.

    .\tools\Check-Terrain.ps1 -Biome forest                # the host opens planning, then hosts (the v5.4.0 bug)
    .\tools\Check-Terrain.ps1 -Biome forest -MoveBoulder   # one rock moved on the partner's side: must say DIFFERENT

Biomes: forest, icehell (no boulder to move there), rockydesert. Exit 0 = synced, 1 = different, 2 = no answer. Logs: _runs\terrain-<date>\.
#>
param([string]$Biome = "forest", [string]$Save = "coop_mid", [switch]$MoveBoulder, [int]$Minutes = 4)
$ErrorActionPreference = "Stop"
$t0 = Get-Date
. "$PSScriptRoot\RigPaths.ps1"
if (-not (Get-Process steam -ErrorAction SilentlyContinue)) { throw "Steam is not running." }
if (Get-Process Menace -ErrorAction SilentlyContinue | Where-Object { $_.Path -match '\\MenaceM\d\\Menace\.exe$' }) { throw "One of our rigs is running." }
$src = Join-Path $RepoRoot "testsave\$Save.save"
$rigs = @(1, 2) | ForEach-Object { Get-RigPath $_ }
Assert-CurrentSave $src $rigs[0]
$shared = "$env:USERPROFILE\AppData\LocalLow\Overhype Studios\Menace\Saves"
function State { (Get-ChildItem -LiteralPath $shared -File | Get-FileHash | ForEach-Object { $_.Path + $_.Hash }) -join "|" }
function Read-Log($rig) { $p = Join-Path $rig "MelonLoader\Latest.log"; if (-not (Test-Path $p)) { return "" }; $fs = [IO.File]::Open($p, 'Open', 'Read', 'ReadWrite,Delete'); try { (New-Object IO.StreamReader($fs)).ReadToEnd() } finally { $fs.Dispose() } }
function Stop-Ours { Get-Process Menace -ErrorAction SilentlyContinue | Where-Object { $_.Path -match '\\MenaceM[12]\\Menace\.exe$' } | Stop-Process -Force }
function Wait-Line($rig, $rx) { while ((Get-Date) -lt $until) { if ((Read-Log $rig) -match $rx -or (Read-Log $rigs[0]) -match '\[MAPCHECK\].*FAILED') { return }; Start-Sleep -Milliseconds 500 } }
Wait-RigPlaces 2   # before the snapshot: the user may play meanwhile
$before = State
$dir = Join-Path $RepoRoot ("_runs\terrain-" + (Get-Date -Format "yyyy-MM-dd-HHmmss")); New-Item -ItemType Directory $dir | Out-Null
$until = (Get-Date).AddMinutes($Minutes)
$base = @("-screen-fullscreen", "0", "-screen-width", "960", "-screen-height", "540", "-coop_test", "none", "-coop_rounds", "2", "-coop_players", "2", "-coop_port", "27555", "-coop_password", "rig-test-password")
$check = @("-coop_mapcheck"); if ($MoveBoulder) { $check += "move" }
try {
    foreach ($r in $rigs) { Clear-RigLog $r; Clear-RigSaves $r; Copy-Item $src (Join-Path $r "UserData\coop_test.save") -Force }
    $runs = @((New-RunId), (New-RunId))
    Start-RigGame $rigs[0] ($base + @("-coop_prepfirst", "-coop_biome", $Biome, "-coop_mapcheck", "-coop_name", "M1-host", "-coop_run", $runs[0]))
    Start-RigGame $rigs[1] ($base + @("-coop_guest", "127.0.0.1", "-coop_name", "M2-guest", "-coop_run", $runs[1]) + $check)
    foreach ($i in 0, 1) { if (-not (Wait-SaveGuard $rigs[$i] $runs[$i])) { throw "M$($i + 1) did not prove its save guard." } }
    Wait-Line $rigs[0] '\[MAPLAB\].*(hosting started|FAILED)'
    if ((Read-Log $rigs[0]) -match '\[MAPLAB\].*FAILED') { throw "the host could not open planning." }
    Wait-Line $rigs[1] '\[MAPCHECK\] \[DEVTOOLS\] (TERRAIN|FAILED)'
    Wait-Line $rigs[1] '\[TERRAIN\] (Map fingerprints MATCH|=+ MAPS DIFFER)'
} finally {
    Stop-Ours; Start-Sleep 2
    foreach ($i in 0, 1) { Copy-Item (Join-Path $rigs[$i] "MelonLoader\Latest.log") "$dir\m$($i + 1).log" -ErrorAction SilentlyContinue }
    Write-Host $(if ((State) -eq $before) { "Shared saves unchanged." } else { "*** SHARED SAVES CHANGED ***" })
}
foreach ($i in 1, 2) { Get-Content "$dir\m$i.log" | Where-Object { $_ -match '\[MAPLAB\]|\[MAPCHECK\]|\[TERRAIN\] (Map f|\d+ of|=+ MAPS)|Dropped a map' } | ForEach-Object { "m$i " + $_.Substring(0, [Math]::Min(900, $_.Length)) } }
$g = Get-Content "$dir\m2.log" -Raw
$objects = [regex]::Match($g, '\[MAPCHECK\] \[DEVTOOLS\] (TERRAIN SYNCED|TERRAIN DIFFERENT)').Groups[1].Value
$tiles = [regex]::Match($g, '\[TERRAIN\] (Map fingerprints MATCH|=+ MAPS DIFFER)').Groups[1].Value
$code = if (-not $objects -or -not $tiles -or $g -match '\[MAPCHECK\].*FAILED') { 2 } elseif ($objects -eq "TERRAIN SYNCED" -and $tiles -like "*MATCH") { 0 } else { 1 }
Write-Host "$(@('TERRAIN SYNCED', 'TERRAIN DIFFERENT', 'NO ANSWER')[$code]) ($Biome). Whole run: $([int]((Get-Date) - $t0).TotalSeconds) s. Logs: $dir"
exit $code
