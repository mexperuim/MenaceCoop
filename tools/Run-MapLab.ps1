<#
DOES ONE SEED MAKE ONE MAP ON BOTH MACHINES? (MapLab.cs; needs a dev build on M1 + M2)

    .\tools\Run-MapLab.ps1              # every biome x 3 seeds, pin off/on, M1 against M2

Compares the [MAPLAB] lines inside each game and between the two. Logs: _runs\maplab-<date>\.
#>
param([string]$Save = "coop_mid", [int]$Minutes = 9)
$ErrorActionPreference = "Stop"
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
Wait-RigPlaces 2   # before the snapshot: the user may play meanwhile
$before = State
$dir = Join-Path $RepoRoot ("_runs\maplab-" + (Get-Date -Format "yyyy-MM-dd-HHmmss")); New-Item -ItemType Directory $dir | Out-Null
try {
    foreach ($i in 0, 1) {
        $r = $rigs[$i]; Clear-RigLog $r; Clear-RigSaves $r
        Copy-Item $src (Join-Path $r "UserData\coop_test.save") -Force
        $run = New-RunId
        # Both as hosts on their own ports: the pin only works for a host or a connected game.
        Start-RigGame $r @("-screen-fullscreen", "0", "-screen-width", "960", "-screen-height", "540", "-coop_host", "-coop_port", "$(28555 + $i)", "-coop_password", "rig-test-password", "-coop_maplab", "-coop_run", $run)
        if (-not (Wait-SaveGuard $r $run)) { throw "$r did not prove its save guard." }
    }
    $until = (Get-Date).AddMinutes($Minutes)
    while ((Get-Date) -lt $until) {
        Start-Sleep 3
        $l = @($rigs | ForEach-Object { Read-Log $_ })
        if (@($l | Where-Object { $_ -match '\[MAPLAB\] \[DEVTOOLS\] (DONE|FAILED)' }).Count -eq 2) { break }
        if (@(Get-Process Menace -ErrorAction SilentlyContinue | Where-Object { $_.Path -match '\\MenaceM[12]\\' }).Count -lt 2) { Write-Host "A game exited."; break }
    }
} finally {
    Stop-Ours; Start-Sleep 2
    foreach ($i in 0, 1) { Copy-Item (Join-Path $rigs[$i] "MelonLoader\Latest.log") "$dir\m$($i + 1).log" -ErrorAction SilentlyContinue }
    Write-Host $(if ((State) -eq $before) { "Shared saves unchanged." } else { "*** SHARED SAVES CHANGED ***" })
}
$maps = @{}; $pts = @{}
foreach ($i in 1, 2) { foreach ($m in [regex]::Matches((Get-Content "$dir\m$i.log" -Raw), '\[MAPLAB\] \[DEVTOOLS\] (\S+) seed (\S+) pin (\S+) \| ([^\r\n]+?)(?: points ([^\r\n]+))?(?=\r|\n)')) {
    $k = "$($m.Groups[1].Value) $($m.Groups[2].Value)"; if (-not $maps[$k]) { $maps[$k] = [ordered]@{} }
    $maps[$k]["M$i $($m.Groups[3].Value)"] = $m.Groups[4].Value; $pts["$k M$i $($m.Groups[3].Value)"] = $m.Groups[5].Value } }
$bad = 0
foreach ($k in $maps.Keys | Sort-Object) {
    $g = @($maps[$k].GetEnumerator() | Group-Object Value)
    if ($g.Count -eq 1 -and $maps[$k].Count -eq 6 -and $g[0].Name -notmatch 'FAILED') { Write-Host "SAME   $k  $($g[0].Name)" }
    else { $bad++; Write-Host "DIFFER $k ($($maps[$k].Count) maps)"; foreach ($x in $g) { Write-Host "       [$(($x.Group | ForEach-Object Key) -join ', ')] $($x.Name)" } }
}
Write-Host "Props by type (type:count:hash), M1 off / M2 off2:"
foreach ($k in $maps.Keys | Sort-Object) { Write-Host "  $k`n     $($pts["$k M1 off"])`n     $($pts["$k M2 off2"])" }
Write-Host "$($maps.Count) seeds, $bad differ. Logs: $dir"
