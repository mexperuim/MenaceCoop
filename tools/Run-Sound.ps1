<# Turn sound with the exact DLLs out of two release zips, M1 + M2, lowest graphics (5.5.1: off by default).
     1. M2 alone, -OldRelease with fresh settings: the old version saves its own settings file.
     2. Battle: M1 fresh settings, M2 the settings of step 1. Silent until round 3, then the panel switch is pressed on both.
     3. Both again, to the title: the switch must still be ON; picture of the open panel.
   The rigs get their own DLL and settings back. Logs: _runs\sound-<stamp>\. Exit 2 = closed by the yield tool. #>
param([Parameter(Mandatory)][string]$Release, [Parameter(Mandatory)][string]$OldRelease)
$ErrorActionPreference = "Stop"
. "$PSScriptRoot\RigPaths.ps1"
. "$GameDir\_Tools\RigGraphics\RigGraphics.ps1"
. "$GameDir\_Tools\Beside-User.ps1"
$rigs = @((Get-RigPath 1), (Get-RigPath 2)); $repo = Split-Path $PSScriptRoot -Parent
function Get-Mine { @(Get-Process Menace -ErrorAction SilentlyContinue | Where-Object { $_.Path -in "$($rigs[0])\Menace.exe", "$($rigs[1])\Menace.exe" }) }
function Read-Log($r) { $p = "$r\MelonLoader\Latest.log"; if (-not (Test-Path $p)) { return "" }; $fs = [IO.File]::Open($p, 'Open', 'Read', 'ReadWrite,Delete'); try { (New-Object IO.StreamReader($fs)).ReadToEnd() } finally { $fs.Dispose() } }
function Get-Saves { $h = [ordered]@{}; Get-ChildItem "$env:USERPROFILE\AppData\LocalLow\Overhype Studios\Menace\Saves" -File | ForEach-Object { $h[$_.Name] = (Get-FileHash $_.FullName).Hash }; $h }
if ((Get-Mine).Count) { throw "M1 or M2 already runs" }
if (-not (Get-Process steam -ErrorAction SilentlyContinue)) { throw "Steam is not running" }
Assert-CurrentSave "$repo\testsave\coop_start.save" $rigs[0]
& (Get-Dotnet) build "$PSScriptRoot\RigGuard\RigGuard.csproj" -c Release -v q -p:GameDir="$GameDir" | Out-Host
if ($LASTEXITCODE -ne 0) { throw "RigGuard does not compile: no save guard, no run" }
Add-Type -AssemblyName System.IO.Compression.FileSystem
function Expand-Dll($zip) { $d = "$env:TEMP\coop_release_$(Get-Random)"; [IO.Compression.ZipFile]::ExtractToDirectory((Resolve-Path -LiteralPath $zip).Path, $d); "$d\MenaceCoop.dll" }
$new = Expand-Dll $Release; $old = Expand-Dll $OldRelease
$settings = Get-SharedSettings; $saves = Get-Saves
$out = "$repo\_runs\sound-$(Get-Date -Format 'yyyy-MM-dd-HHmmss')"; New-Item -ItemType Directory $out | Out-Null
$yield = "$out\yield.log"; $code = 0; $why = "done"
function Cfg($r) { "$r\UserData\MelonPreferences.cfg" }
# A player who never had the mod: no section of ours in the file.
function Clear-CoopSettings($r) {
    $keep = $true
    $lines = foreach ($l in [IO.File]::ReadAllLines((Cfg $r))) { if ($l -match '^\[(.+)\]') { $keep = $Matches[1] -notmatch '^MenaceCoop(_|$)' }; if ($keep) { $l } }
    [IO.File]::WriteAllLines((Cfg $r), [string[]]$lines)
}
function Start-One($rig, [string[]]$a) {
    Wait-BesideUser $rig low
    $offset = (Get-Item (Join-Path (Get-ItemProperty HKCU:\Software\Valve\Steam).SteamPath "logs\console_log.txt")).Length
    $run = New-RunId
    Clear-RigSaves $rig; Clear-RigLog $rig
    Start-RigGame $rig (@(Get-RigGraphicsArgs low) + @("-coop_run", $run) + $a)
    $p = Get-Mine | Where-Object { $_.Path -eq "$rig\Menace.exe" } | Select-Object -First 1
    Start-Process powershell -WindowStyle Hidden -ArgumentList '-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', "`"$GameDir\_Tools\Watch-YieldToMain.ps1`"", '-RigPid', $p.Id, '-StartOffset', $offset, '-Log', "`"$yield`""
    if (-not (Wait-SaveGuard $rig $run)) { throw "$(Split-Path $rig -Leaf) did not prove its save guard" }
}
function Wait-Line($r, $pattern, $minutes) {
    $until = (Get-Date).AddMinutes($minutes)
    while ((Read-Log $r) -notmatch $pattern) {
        if ((Get-Date) -gt $until) { throw "no '$pattern' in $(Split-Path $r -Leaf) after $minutes min" }
        if (-not (Get-Mine | Where-Object { $_.Path -eq "$r\Menace.exe" })) { throw "$(Split-Path $r -Leaf) exited" }
        Start-Sleep 2
    }
}
function Stop-Step($n) {
    Get-Mine | Stop-Process -Force; Start-Sleep 3
    foreach ($i in 0, 1) { if (Test-Path "$($rigs[$i])\MelonLoader\Latest.log") { Copy-Item "$($rigs[$i])\MelonLoader\Latest.log" "$out\$n-m$($i+1).log" }; Copy-Item (Cfg $rigs[$i]) "$out\$n-m$($i+1).cfg" }
}
foreach ($i in 0, 1) { Copy-Item "$($rigs[$i])\Mods\MenaceCoop.dll" "$out\own-m$($i+1).dll"; Copy-Item (Cfg $rigs[$i]) "$out\own-m$($i+1).cfg" }
try {
    foreach ($r in $rigs) {
        Install-RigGraphics $r low
        Copy-Item "$repo\testsave\coop_start.save" "$r\UserData\coop_test.save" -Force
        Copy-Item "$PSScriptRoot\RigGuard\bin\Release\CoopRigGuard.dll" "$r\Mods\" -Force
        Remove-Item "$r\UserData\soundcheck.jpg" -ErrorAction SilentlyContinue
        Clear-RigLog $r; Clear-CoopSettings $r
    }
    Copy-Item $old "$($rigs[1])\Mods\MenaceCoop.dll" -Force
    Start-One $rigs[1] @("-rig_saveprefs"); Wait-Line $rigs[1] 'SOUNDCHECK\] done' 3; Stop-Step 1
    foreach ($r in $rigs) { Copy-Item $new "$r\Mods\MenaceCoop.dll" -Force }
    $common = @("-coop_players", "2", "-coop_port", "7788", "-coop_password", "rig-test-password", "-coop_test", "none", "-coop_rounds", "4", "-coop_loop", "-rig_soundpress", "3")
    Start-One $rigs[0] ($common + @("-coop_host", "-coop_name", "M1-host"))
    Start-One $rigs[1] ($common + @("-coop_guest", "127.0.0.1", "-coop_name", "M2-guest"))
    Wait-Line $rigs[1] 'Old battle removed' 7; Stop-Step 2
    foreach ($r in $rigs) { Start-One $r @("-rig_soundlook") }
    foreach ($r in $rigs) { Wait-Line $r 'SOUNDCHECK\] done' 3 }
    Stop-Step 3
    foreach ($i in 0, 1) { Copy-Item "$($rigs[$i])\UserData\soundcheck.jpg" "$out\panel-m$($i+1).jpg" }
} catch { $why = "ERROR: $($_.Exception.Message)"; $code = 1; Stop-Step "fail" }
finally {
    Get-Mine | Stop-Process -Force; Start-Sleep 1
    foreach ($i in 0, 1) {
        $r = $rigs[$i]; Install-RigGraphics $r off
        Copy-Item "$out\own-m$($i+1).dll" "$r\Mods\MenaceCoop.dll" -Force; Copy-Item "$out\own-m$($i+1).cfg" (Cfg $r) -Force
        Remove-Item "$r\Mods\CoopRigGuard.dll", "$r\UserData\soundcheck.jpg" -Force -ErrorAction SilentlyContinue
    }
    Remove-Item "$out\own-*" -Force
    $d = Compare-SharedSettings $settings (Get-SharedSettings); if (@($d.Bad).Count) { "SHARED SETTINGS CHANGED:"; $d.Bad }
    $after = Get-Saves
    $c = @(@($saves.Keys) + @($after.Keys) | Sort-Object -Unique | Where-Object { $saves[$_] -ne $after[$_] })
    if ($c.Count) { "SHARED SAVES CHANGED: $($c -join ', ')" } else { "shared saves unchanged: $($saves.Count)" }
    if ((Test-Path $yield) -and (Select-String $yield -Pattern "rig pid \d+ closed" -Quiet)) { Get-Content $yield | Select-Object -Last 4; $code = 2 }
}
# Handovers to each side against the sounds that played, before and after the press.
foreach ($i in 1, 2) {
    $f = "$out\2-m$i.log"; if (-not (Test-Path $f)) { continue }
    $on = $false; $n = @{ "off" = @(0, 0); "on" = @(0, 0) }
    foreach ($l in Get-Content $f) {
        if ($l -match 'SOUNDCHECK\]') { $l; if ($l -match 'pressed') { $on = $true } }
        $k = if ($on) { "on" } else { "off" }
        if ($l -match "\[TURN\] Control -> Player $i ") { $n[$k][0]++ }
        if ($l -match 'Your turn: sound') { $n[$k][1]++ }
    }
    "M${i}: switch off: $($n.off[0]) handovers, $($n.off[1]) sounds; switch on: $($n.on[0]) handovers, $($n.on[1]) sounds"
}
foreach ($n in 1, 2, 3) { foreach ($i in 1, 2) { $f = "$out\$n-m$i.cfg"; if (Test-Path $f) { "$n-m${i}.cfg: " + ((Select-String $f -Pattern 'TurnSound =|WrittenByVersion' | ForEach-Object { $_.Line }) -join ' | ') } } }
Select-String "$out\3-m*.log" -Pattern 'SOUNDCHECK' -ErrorAction SilentlyContinue | ForEach-Object { $_.Line }
"ended: $why"; "logs: $out"
exit $code
