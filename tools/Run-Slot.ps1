<# M1 + M2 on the lowest graphics, also beside the user's game (_Tools\Beside-User.ps1, Watch-YieldToMain.ps1).
   -Mode loop : missions in a row from coop_start, each left after round 2 (#107)
   -Mode evac : the evac mission of coop_mid played until every squad is lost (#106, #105)
   -Mode kills : an enemy beside every squad, left after round 3 while squads live: kills and mood on the result screen (#86)
                  -Scenario gpanic,quietpanic,raze -Rounds 4 : another scenario on the same road
   -Mode loadout : both players change equipment at once, the host is paid and buys (#109, #108); ends before the battle (LoadoutLab.cs)
   -Release <zip> : the exact DLL out of a release zip, beside tools\RigGuard (the release has no save guard of its own).
                    The rigs get their own DLL back afterwards.
   Logs: _runs\<mode>-<stamp>\. Closes only MenaceM1/M2. Exit 2 = closed by the yield tool: start it again. #>
param([ValidateSet("loop", "evac", "kills", "loadout")][string]$Mode = "loop", [int]$Missions = 3, [int]$Minutes = 10, [string]$Release = "", [string]$Scenario = "perkfire", [int]$Rounds = 3)
$ErrorActionPreference = "Stop"
. "$PSScriptRoot\RigPaths.ps1"
. "$GameDir\_Tools\RigGraphics\RigGraphics.ps1"
. "$GameDir\_Tools\Beside-User.ps1"
$rigs = @((Get-RigPath 1), (Get-RigPath 2))
$repo = Split-Path $PSScriptRoot -Parent
function Get-Mine { @(Get-Process Menace -ErrorAction SilentlyContinue | Where-Object { $_.Path -in "$($rigs[0])\Menace.exe", "$($rigs[1])\Menace.exe" }) }
function Read-Log($r) { $fs = [IO.File]::Open("$r\MelonLoader\Latest.log", 'Open', 'Read', 'ReadWrite,Delete'); try { (New-Object IO.StreamReader($fs)).ReadToEnd() } finally { $fs.Dispose() } }
function Get-Saves { $h = [ordered]@{}; Get-ChildItem "$env:USERPROFILE\AppData\LocalLow\Overhype Studios\Menace\Saves" -File | ForEach-Object { $h[$_.Name] = (Get-FileHash $_.FullName).Hash }; $h }
if ((Get-Mine).Count) { throw "M1 or M2 already runs" }
if (-not (Get-Process steam -ErrorAction SilentlyContinue)) { throw "Steam is not running" }
Remove-Item "$env:TEMP\coop_loadlab.txt" -ErrorAction SilentlyContinue
$save = if ($Mode -notin "evac", "kills") { "coop_start" } else { "coop_mid" }
Assert-CurrentSave "$repo\testsave\$save.save" $rigs[0]
$relDll = ""; $relMd5 = ""
if ($Release) {
    $relDir = "$env:TEMP\coop_release_$(Get-Random)"
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    [IO.Compression.ZipFile]::ExtractToDirectory((Resolve-Path -LiteralPath $Release).Path, $relDir)
    $relDll = "$relDir\MenaceCoop.dll"; $relMd5 = (Get-FileHash -LiteralPath $relDll -Algorithm MD5).Hash
    & (Get-Dotnet) build "$PSScriptRoot\RigGuard\RigGuard.csproj" -c Release -v q -p:GameDir="$GameDir" | Out-Host
    if ($LASTEXITCODE -ne 0) { throw "RigGuard does not compile: no save guard, no run" }
}
Wait-RigPlaces 2   # before the snapshot: the user may play meanwhile
$settings = Get-SharedSettings; $saves = Get-Saves
$out = "$repo\_runs\$Mode-$(Get-Date -Format 'yyyy-MM-dd-HHmmss')"; New-Item -ItemType Directory $out | Out-Null
$why = "time is up"; $code = 0; $card = ""
try {
    foreach ($r in $rigs) {
        Install-RigGraphics $r low
        Copy-Item "$repo\testsave\$save.save" "$r\UserData\coop_test.save" -Force
        Clear-RigSaves $r; Clear-RigLog $r
        if ($relDll) {
            Copy-Item "$r\Mods\MenaceCoop.dll" "$out\own-$(Split-Path $r -Leaf).dll"
            Copy-Item "$PSScriptRoot\RigGuard\bin\Release\CoopRigGuard.dll" "$r\Mods\" -Force
            Copy-Item $relDll "$r\Mods\MenaceCoop.dll" -Force
        }
    }
    $run = New-RunId
    $common = @(Get-RigGraphicsArgs low) + @("-coop_run", $run, "-coop_players", "2", "-coop_port", "7788", "-coop_password", "rig-test-password")
    $h = @("-coop_host", "-coop_name", "M1-host")
    if ($Mode -eq "loop") { $common += @("-coop_test", "none", "-coop_rounds", "2", "-coop_loop") }
    elseif ($Mode -eq "loadout") { $common += @("-coop_test", "none", "-coop_rounds", "3", "-coop_loadouts"); if ($Minutes -lt 16) { $Minutes = 16 } }
    else { $common += @("-coop_test", $Scenario, "-coop_rounds", $(if ($Mode -eq "kills") { "$Rounds" } else { "12" })); $h += @("-coop_prepfirst", "-coop_biome", "forest") }
    Start-RigGame $rigs[0] ($common + $h)
    if (-not (Wait-SaveGuard $rigs[0] $run)) { throw "host did not prove its save guard" }
    Start-RigGame $rigs[1] ($common + @("-coop_guest", "127.0.0.1", "-coop_name", "M2-guest"))
    if (-not (Wait-SaveGuard $rigs[1] $run)) { throw "guest did not prove its save guard" }
    $until = (Get-Date).AddMinutes($Minutes)
    while ((Get-Date) -lt $until) {
        Start-Sleep 5
        if ((Get-Mine).Count -lt 2) { $why = "a game exited"; break }
        $t = Read-Log $rigs[0]; $g = Read-Log $rigs[1]
        if (-not $card -and $g -match 'LOADLAB\].*stock start|TURN\]|Old battle') {     # one reading while everybody is in a game
            $n = @(Get-Process Menace -ErrorAction SilentlyContinue).Count; $b = Get-CardBusy 10
            $card = "$n games: card $($b.Total) % busy, $(Get-GpuFree) MB graphics memory free"; $card
        }
        if ($Mode -eq "loop" -and [regex]::Matches($g, 'Old battle removed').Count -ge $Missions) { $why = "$Missions battles left"; Start-Sleep 20; break }
        if ($Mode -eq "loadout" -and $t -match 'LOADLAB\].*host: DONE') { $why = "equipment test done"; Start-Sleep 5; break }
        if ($Mode -in "evac", "kills" -and $t -match 'screen -> MissionResult') { $why = "result screen"; Start-Sleep 15; break }
        if ($t -match 'UIAUTO\] STOPPING') { $why = "autopilot stopped"; break }
    }
} catch { $why = "ERROR: $($_.Exception.Message)"; $code = 1 }
finally {
    # A stopped game can take half a minute to close on a busy PC, and its DLLs stay locked until then.
    $mine = Get-Mine; $mine | Stop-Process -Force
    foreach ($p in $mine) { try { if (-not $p.WaitForExit(180000)) { "pid $($p.Id) is still closing after 3 minutes" } } catch { "pid $($p.Id): $($_.Exception.Message)" } }
    Start-Sleep 3
    foreach ($i in 0, 1) {
        $log = "$($rigs[$i])\MelonLoader\Latest.log"
        if (Test-Path $log) { Copy-Item $log "$out\m$($i+1).log"; "M$($i+1) graphics: '$(Test-RigGraphicsLog $log low)'" }
        try { Install-RigGraphics $rigs[$i] off } catch { "CLEANUP: $($_.Exception.Message)" }
        $own = "$out\own-$(Split-Path $rigs[$i] -Leaf).dll"
        if ($relDll -and (Test-Path $own)) {
            $ran = (Get-FileHash "$($rigs[$i])\Mods\MenaceCoop.dll" -Algorithm MD5).Hash
            "M$($i+1) ran MenaceCoop.dll $ran$(if ($ran -ne $relMd5) { '  NOT THE RELEASE DLL' })"
            Copy-Item $own "$($rigs[$i])\Mods\MenaceCoop.dll" -Force; Remove-Item $own, "$($rigs[$i])\Mods\CoopRigGuard.dll" -Force -ErrorAction SilentlyContinue
        }
    }
    $d = Compare-SharedSettings $settings (Get-SharedSettings); if (@($d.Bad).Count) { "SHARED SETTINGS CHANGED:"; $d.Bad }
    $after = Get-Saves
    $c = @(@($saves.Keys) + @($after.Keys) | Sort-Object -Unique | Where-Object { $saves[$_] -ne $after[$_] })
    if ($c.Count) { "SHARED SAVES CHANGED: $($c -join ', ')" } else { "shared saves unchanged: $($saves.Count)" }
    $y = Get-Yield; if ($y) { "YIELDED: $y"; $code = 2 }
}
"$Mode ended: $why"; "logs: $out"
exit $code
