<# One game on M1, nobody else connected: does Auto Combat play every squad?
   -How solo     co-op installed but off
   -How hosting  hosting, nobody has joined
   -AutoCombat   another MenaceAutoCombat.dll for this run; the rig's own comes back afterwards
   -PlayerSwitch the harness only opens the battle; auto combat's own switch fights it
   Exit 0 = the battle reached the round, 1 = it did not, 2 = closed for the user. Judge the log. #>
param([ValidateSet("solo", "hosting")][string]$How = "solo", [string]$AutoCombat = "", [int]$Round = 4, [int]$Minutes = 10, [switch]$PlayerSwitch)
$ErrorActionPreference = "Stop"
. "$PSScriptRoot\RigPaths.ps1"
. "$GameDir\_Tools\RigGraphics\RigGraphics.ps1"
. "$GameDir\_Tools\Beside-User.ps1"
$rig = Get-RigPath 1; $repo = Split-Path $PSScriptRoot -Parent
function Get-Mine { @(Get-Process Menace -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq "$rig\Menace.exe" }) }
function Read-Log { $fs = [IO.File]::Open("$rig\MelonLoader\Latest.log", 'Open', 'Read', 'ReadWrite,Delete'); try { (New-Object IO.StreamReader($fs)).ReadToEnd() } finally { $fs.Dispose() } }
function Get-Saves { $h = [ordered]@{}; Get-ChildItem "$env:USERPROFILE\AppData\LocalLow\Overhype Studios\Menace\Saves" -File | ForEach-Object { $h[$_.Name] = (Get-FileHash $_.FullName).Hash }; $h }
if ((Get-Mine).Count) { throw "M1 already runs" }
if (-not (Get-Process steam -ErrorAction SilentlyContinue)) { throw "Steam is not running" }
Assert-CurrentSave "$repo\testsave\coop_mid.save" $rig
Wait-RigPlaces 1
$settings = Get-SharedSettings; $saves = Get-Saves
$out = "$repo\_runs\alone-$How-$(Get-Date -Format 'yyyyMMdd-HHmmss')"; New-Item -ItemType Directory $out | Out-Null
$own = "$rig\Mods\MenaceAutoCombat.dll"; $why = "time is up"; $code = 1
try {
    Install-RigGraphics $rig low
    Copy-Item "$repo\testsave\coop_mid.save" "$rig\UserData\coop_test.save" -Force
    Clear-RigSaves $rig; Clear-RigLog $rig
    if ($AutoCombat) { Copy-Item $own "$out\own.dll"; Copy-Item -LiteralPath $AutoCombat $own -Force }
    "Auto Combat DLL: $((Get-FileHash $own -Algorithm MD5).Hash)"
    $run = New-RunId
    Start-RigGame $rig (@(Get-RigGraphicsArgs low) + @("-coop_run", $run, "-coop_host", "-coop_port", "7788", "-coop_password", "rig-test-password", "-coop_name", "M1-host", "-coop_test", "none", "-coop_alone", $How) + @(if ($PlayerSwitch) { "-coop_playerswitch" }))
    if (-not (Wait-SaveGuard $rig $run)) { throw "no save guard" }
    $until = (Get-Date).AddMinutes($Minutes)
    while ((Get-Date) -lt $until) {
        Start-Sleep 5
        if (-not (Get-Mine).Count) { $why = "the game exited"; break }
        $t = Read-Log
        if ([regex]::Matches($t, "\br=(\d+) ") | Where-Object { [int]$_.Groups[1].Value -ge $Round } | Select-Object -First 1) { $why = "round $Round"; $code = 0; break }
    }
} catch { $why = "ERROR: $($_.Exception.Message)" }
finally {
    Get-Mine | Stop-Process -Force; Start-Sleep 3
    if (Test-Path "$out\own.dll") { Copy-Item "$out\own.dll" $own -Force; Remove-Item "$out\own.dll" }
    Copy-Item "$rig\MelonLoader\Latest.log" "$out\m1.log" -ErrorAction SilentlyContinue
    Install-RigGraphics $rig off
    $d = Compare-SharedSettings $settings (Get-SharedSettings); if (@($d.Bad).Count) { "SHARED SETTINGS CHANGED:"; $d.Bad }
    $after = Get-Saves
    $c = @(@($saves.Keys) + @($after.Keys) | Sort-Object -Unique | Where-Object { $saves[$_] -ne $after[$_] })
    if ($c.Count) { "SHARED SAVES CHANGED: $($c -join ', ')" } else { "shared saves unchanged: $($saves.Count)" }
    if (Get-Yield) { "CLOSED FOR THE USER: $(Get-Yield)"; $code = 2 }
}
"alone $How ended: $why"; "LOGS: $out"
exit $code
