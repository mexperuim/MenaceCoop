<# A SECOND FRIEND JOINS over real Steam P2P, one account: M1 hosts, M2 joins and is synced, then M3 enters the lobby.
   One question per run: does M3 get a seat and a synced campaign, and again after its link is lost? No mission.
   Every fault below hits M3 only:
   -GuestUptime N : days added to the Windows uptime the mod sees (25 to 49 = the old clock was negative)
   -DropLink N : the host loses the link N s after the seat, without telling M3
   -LoseHello : the host's pings and first hello never arrive
   -Old : every rig uses the Steam handshake of 5.4.1 (must fail where the fix passes)
   Exit 0 = connected (and reconnected), 1 = not, 2 = closed by the yield tool, 3 = the run itself failed. #>
param([double]$GuestUptime = 0, [int]$DropLink = 0, [switch]$LoseHello, [switch]$Old, [int]$Wait = 60, [string]$Name = "steam")
$ErrorActionPreference = "Stop"
. "$PSScriptRoot\RigPaths.ps1"
. "$GameDir\_Tools\RigGraphics\RigGraphics.ps1"
. "$GameDir\_Tools\Beside-User.ps1"
$rigs = @(1..3 | ForEach-Object { Get-RigPath $_ })
$save = Join-Path $RepoRoot "testsave\coop_start.save"; Assert-CurrentSave $save $rigs[0]
function Get-Mine { @(Get-Process Menace -ErrorAction SilentlyContinue | Where-Object { $_.Path -and (Split-Path $_.Path) -in $rigs }) }
function Read-Log($r) { $fs = [IO.File]::Open("$r\MelonLoader\Latest.log", 'Open', 'Read', 'ReadWrite,Delete'); try { (New-Object IO.StreamReader($fs)).ReadToEnd() } finally { $fs.Dispose() } }
function Get-Saves { $h = [ordered]@{}; Get-ChildItem "$env:USERPROFILE\AppData\LocalLow\Overhype Studios\Menace\Saves" -File | ForEach-Object { $h[$_.Name] = (Get-FileHash $_.FullName).Hash }; $h }
if ((Get-Mine).Count) { throw "M1, M2 or M3 already runs" }
if (-not (Get-Process steam -ErrorAction SilentlyContinue)) { throw "Steam is not running" }
$settings = Get-SharedSettings; $saves = Get-Saves
$out = "$RepoRoot\_runs\$Name-$(Get-Date -Format 'yyyy-MM-dd-HHmmss')"; New-Item -ItemType Directory $out | Out-Null
$yield = "$out\yield.log"; $code = 3; $why = "?"
$lobbyFile = Join-Path ([IO.Path]::GetTempPath()) "MenaceCoop-selftest-lobby.txt"
if (Test-Path $lobbyFile) { Remove-Item $lobbyFile }
function Start-One($rig, [string[]]$a) {
    Wait-BesideUser $rig low
    $console = Join-Path (Get-ItemProperty HKCU:\Software\Valve\Steam).SteamPath "logs\console_log.txt"
    $offset = (Get-Item $console).Length
    Start-RigGame $rig $a
    $p = Get-Process Menace | Where-Object { $_.Path -eq "$rig\Menace.exe" } | Select-Object -First 1
    Start-Process powershell -WindowStyle Hidden -ArgumentList '-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', "`"$GameDir\_Tools\Watch-YieldToMain.ps1`"", '-RigPid', $p.Id, '-StartOffset', $offset, '-Log', "`"$yield`""
}
try {
    foreach ($r in $rigs) { Install-RigGraphics $r low; Clear-RigSaves $r; Clear-RigLog $r }
    Copy-Item $save (Join-Path $rigs[0] "UserData\coop_test.save") -Force
    $run = New-RunId
    $common = @(Get-RigGraphicsArgs low) + @("-coop_run", $run)
    if ($Old) { $common += "-coop_oldsteam" }
    $lose = if ($LoseHello) { @("-coop_losehello") } else { @() }
    Start-One $rigs[0] ($common + $lose + @("-coop_steamself", "host2", "-coop_name", "M1-host", "-coop_droplink", "$DropLink"))
    if (-not (Wait-SaveGuard $rigs[0] $run)) { throw "host did not prove its save guard" }
    Start-One $rigs[1] ($common + @("-coop_steamself", "guest", "-coop_name", "M2-first"))
    if (-not (Wait-SaveGuard $rigs[1] $run)) { throw "M2 did not prove its save guard" }
    Start-One $rigs[2] ($common + @("-coop_steamself", "guest2", "-coop_name", "M3-late", "-coop_uptime", "$GuestUptime"))
    if (-not (Wait-SaveGuard $rigs[2] $run)) { throw "M3 did not prove its save guard" }
    $enters = "the second player enters the lobby now"; $drop = "dropping the player's Steam link now"
    $until = (Get-Date).AddMinutes(5)
    while (-not ((Read-Log $rigs[0]).Contains($enters) -and (Read-Log $rigs[2]) -match 'Entered lobby')) {
        if ((Get-Date) -gt $until -or (Get-Mine).Count -lt 3) { throw "M2 was not synced, or M3 never entered the lobby" }; Start-Sleep 1 }
    $code = 1; $t0 = Get-Date; $mark = $enters; $stage = "joining"
    $until = $t0.AddSeconds($Wait)
    while ((Get-Date) -lt $until) {
        Start-Sleep 1
        if ((Get-Mine).Count -lt 3) { $code = 3; $stage += ", a game exited"; break }
        $t = Read-Log $rigs[0]; $at = $t.LastIndexOf($mark); if ($at -lt 0) { continue }
        $t = $t.Substring($at)
        if ($t -notmatch '-> seat 2;' -or $t -notmatch 'M3-late.* confirmed sync complete') { continue }
        "{0}: M3 has a seat and is synced after {1:0} s" -f $stage, ((Get-Date) - $t0).TotalSeconds
        if ($DropLink -and $mark -eq $enters) { $mark = $drop; $stage = "after the lost link"; $t0 = Get-Date; $until = $t0.AddSeconds($Wait + $DropLink); continue }
        $code = 0; break
    }
    $why = if ($code) { "M3 NOT connected and synced ($stage)" } else { "M3 connected and synced" }
} catch { $why = "ERROR: $($_.Exception.Message)" }
finally {
    Get-Mine | Stop-Process -Force; Start-Sleep 3
    foreach ($i in 0..2) {
        $log = "$($rigs[$i])\MelonLoader\Latest.log"
        if (Test-Path $log) { Copy-Item $log "$out\m$($i+1).log" }
        Install-RigGraphics $rigs[$i] off
    }
    if (Test-Path $lobbyFile) { Remove-Item $lobbyFile }
    $d = Compare-SharedSettings $settings (Get-SharedSettings); if (@($d.Bad).Count) { "SHARED SETTINGS CHANGED:"; $d.Bad }
    $after = Get-Saves
    $c = @(@($saves.Keys) + @($after.Keys) | Sort-Object -Unique | Where-Object { $saves[$_] -ne $after[$_] })
    if ($c.Count) { "SHARED SAVES CHANGED: $($c -join ', ')" } else { "shared saves unchanged: $($saves.Count)" }
    if ((Test-Path $yield) -and (Select-String $yield -Pattern "rig pid \d+ closed" -Quiet)) { Get-Content $yield | Select-Object -Last 4; $code = 2 }
}
"$Name (old $Old, M3 +$GuestUptime d, drop $DropLink, lose hello $LoseHello): $why"; "logs: $out"
exit $code
