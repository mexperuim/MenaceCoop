<# The equipment test with co-op ALONE: puts _runs\dll-loadout\<Build>.dll on M1+M2, takes the
   auto combat mod off them for the run, and puts it back. -WaitFor: start once these installs are idle. #>
param([ValidateSet("old", "new")][string]$Build = "new", [string[]]$WaitFor = @())
$ErrorActionPreference = "Stop"
. "$PSScriptRoot\RigPaths.ps1"
function Get-Games { @(Get-Process Menace -ErrorAction SilentlyContinue | ForEach-Object { $_.Path }) }
if ($WaitFor.Count) {
    $free = 0
    while ($free -lt 6) {       # a minute in a row: a relaunch between two runs is not the end
        $busy = @(Get-Games | Where-Object { (Split-Path (Split-Path $_) -Leaf) -in $WaitFor }).Count
        if ($busy) { $free = 0 } else { $free++ }
        Start-Sleep 10
    }
}
$games = Get-Games
if ($games.Count -gt 2) { throw "no two free slots: $($games -join ', ')" }
$mods = 1, 2 | ForEach-Object { Join-Path (Get-RigPath $_) "Mods" }
try {
    foreach ($m in $mods) {
        Copy-Item "$(Split-Path $PSScriptRoot)\_runs\dll-loadout\$Build.dll" "$m\MenaceCoop.dll" -Force
        if (Test-Path "$m\MenaceAutoCombat.dll") { Move-Item "$m\MenaceAutoCombat.dll" "$m\MenaceAutoCombat.dll.off" -Force }
    }
    "started $(Get-Date -Format HH:mm:ss), build $Build"
    & "$PSScriptRoot\Run-Slot.ps1" -Mode loadout
} finally { foreach ($m in $mods) { if (Test-Path "$m\MenaceAutoCombat.dll.off") { Move-Item "$m\MenaceAutoCombat.dll.off" "$m\MenaceAutoCombat.dll" -Force } } }
