<# Steam lobby + P2P between M1 (host) and M2 (guest) on one account, title screen only, no save loaded.
   One question per run: does the guest get a seat, and again after its link is lost?
   -HostUptime / -GuestUptime : days added to the Windows uptime the mod sees (25 to 49 = the old clock was negative)
   -DropLink N : the host loses the link N s after the seat, without telling the guest
   Exit 0 = connected (and reconnected), 1 = not, 2 = closed by the yield tool, 3 = the run itself failed. #>
param([double]$HostUptime = 0, [double]$GuestUptime = 0, [int]$DropLink = 0, [switch]$LoseHello, [int]$Wait = 60, [string]$Name = "steam")
$ErrorActionPreference = "Stop"
. "$PSScriptRoot\RigPaths.ps1"
. "$GameDir\_Tools\RigGraphics\RigGraphics.ps1"
. "$GameDir\_Tools\Beside-User.ps1"
$rigs = @((Get-RigPath 1), (Get-RigPath 2))
function Get-Mine { @(Get-Process Menace -ErrorAction SilentlyContinue | Where-Object { $_.Path -in "$($rigs[0])\Menace.exe", "$($rigs[1])\Menace.exe" }) }
function Read-Log($r) { $fs = [IO.File]::Open("$r\MelonLoader\Latest.log", 'Open', 'Read', 'ReadWrite,Delete'); try { (New-Object IO.StreamReader($fs)).ReadToEnd() } finally { $fs.Dispose() } }
function Get-Saves { $h = [ordered]@{}; Get-ChildItem "$env:USERPROFILE\AppData\LocalLow\Overhype Studios\Menace\Saves" -File | ForEach-Object { $h[$_.Name] = (Get-FileHash $_.FullName).Hash }; $h }
if ((Get-Mine).Count) { throw "M1 or M2 already runs" }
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
    $run = New-RunId
    $common = @(Get-RigGraphicsArgs low) + @("-coop_run", $run)
    $lose = if ($LoseHello) { @("-coop_losehello") } else { @() }
    Start-One $rigs[0] ($common + $lose + @("-coop_steamself", "host", "-coop_name", "M1-host", "-coop_uptime", "$HostUptime", "-coop_droplink", "$DropLink"))
    if (-not (Wait-SaveGuard $rigs[0] $run)) { throw "host did not prove its save guard" }
    Start-One $rigs[1] ($common + @("-coop_steamself", "guest", "-coop_name", "M2-guest", "-coop_uptime", "$GuestUptime"))
    if (-not (Wait-SaveGuard $rigs[1] $run)) { throw "guest did not prove its save guard" }
    $until = (Get-Date).AddMinutes(4)
    while ((Read-Log $rigs[1]) -notmatch 'Entered lobby') { if ((Get-Date) -gt $until -or (Get-Mine).Count -lt 2) { throw "the guest never entered the lobby" }; Start-Sleep 1 }
    $need = if ($DropLink) { 2 } else { 1 }; $n = 0; $code = 1; $why = "NOT connected $Wait s after the guest entered the lobby"
    $until = (Get-Date).AddSeconds($Wait + $DropLink)
    while ((Get-Date) -lt $until) {
        Start-Sleep 1
        if ((Get-Mine).Count -lt 2) { $code = 3; $why = "a game exited"; break }
        $t = Read-Log $rigs[0]
        $n = [regex]::Matches($t, '\[NET\] Steam P2P session with \d+ established').Count
        if ($n -ge $need) { $code = 0; $why = "connected"; Start-Sleep 8; break }
    }
    $why += " ($n of $need links made)"
} catch { $why = "ERROR: $($_.Exception.Message)" }
finally {
    Get-Mine | Stop-Process -Force; Start-Sleep 3
    foreach ($i in 0, 1) {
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
"$Name (host +$HostUptime d, guest +$GuestUptime d, drop $DropLink): $why"; "logs: $out"
exit $code
