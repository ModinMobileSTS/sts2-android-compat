# Runs the Performance-option scenario tests in the Steam PC game and prints the report.
#   .\run-pc-smoke.ps1                                  every scenario under every preset
#   .\run-pc-smoke.ps1 -Preset potato -Scenario neow    only some (both take several values)
#   .\run-pc-smoke.ps1 -Keep                            leave the mod installed afterwards
# Steam must be running. Runs are never saved; the mod is removed again when done (unless -Keep).
param(
    [string[]]$Preset = @(),
    [string[]]$Scenario = @(),
    [string]$GameDir = "C:\Program Files (x86)\Steam\steamapps\common\Slay the Spire 2",
    [int]$TimeoutMinutes = 20,
    [switch]$Keep
)
$ErrorActionPreference = "Stop"
$project = Join-Path $PSScriptRoot "STS2PcSmoke.csproj"
$modDir = Join-Path $GameDir "mods\STS2PcSmoke"
$reportDir = Join-Path $modDir "launcher\render_selftest"
$report = Join-Path $reportDir "report.txt"

if (Get-Process SlayTheSpire2 -ErrorAction SilentlyContinue) { throw "Slay the Spire 2 is already running; close it first." }

$dotnet = if (Test-Path "C:\Program Files\dotnet\dotnet.exe") { "C:\Program Files\dotnet\dotnet.exe" } else { "dotnet" }
& $dotnet build $project -c Release -nologo -v q "-p:GameDir=$GameDir"
if ($LASTEXITCODE -ne 0) { throw "build failed" }

New-Item -ItemType Directory -Force (Join-Path $modDir "launcher") | Out-Null
Copy-Item (Join-Path $PSScriptRoot "bin\Release\net9.0\STS2PcSmoke.dll") $modDir -Force
Copy-Item (Join-Path $PSScriptRoot "STS2PcSmoke.json") $modDir -Force
if (Test-Path $reportDir) { Remove-Item $reportDir -Recurse -Force }
$flag = @($Preset | ForEach-Object { "preset $_" }) + @($Scenario | ForEach-Object { "scenario $_" }) + "quit"
Set-Content (Join-Path $modDir "launcher\render_selftest.flag") $flag -Encoding ascii

$started = Get-Date
Write-Host "Starting the game; the tests take a few minutes. Don't touch the game window."
# Through Steam: started directly, the game has no Steam app id and refuses to run
Start-Process "steam://rungameid/2868840"
$deadline = $started.AddMinutes($TimeoutMinutes)
while ((Get-Date) -lt $deadline -and -not (Test-Path $report)) { Start-Sleep -Seconds 5 }
# The game quits by itself once the report is written; give it a moment
$exitBy = (Get-Date).AddSeconds(30)
while ((Get-Date) -lt $exitBy -and (Get-Process SlayTheSpire2 -ErrorAction SilentlyContinue)) { Start-Sleep -Seconds 2 }

$failed = $true
if (Test-Path $report) {
    $out = Join-Path $PSScriptRoot "results"
    if (Test-Path $out) { Remove-Item $out -Recurse -Force }
    Copy-Item $reportDir $out -Recurse
    $text = Get-Content (Join-Path $out "report.txt")
    $text | ForEach-Object { if ($_ -like "FAIL*") { Write-Host $_ -ForegroundColor Red } elseif ($_ -like "PASS*") { Write-Host $_ -ForegroundColor Green } else { Write-Host $_ } }
    $failed = ($text | Where-Object { $_ -like "FAIL*" -or $_ -like "Self-test aborted*" }).Count -gt 0 -or -not ($text | Where-Object { $_ -like "Done:*" })
    Write-Host "Screenshots and report: $out"
} else {
    Write-Host "No report after $TimeoutMinutes minutes. Game log: $env:APPDATA\SlayTheSpire2\logs\godot.log" -ForegroundColor Red
    Get-Process SlayTheSpire2 -ErrorAction SilentlyContinue | Stop-Process
}
if (-not $Keep) { Remove-Item $modDir -Recurse -Force -ErrorAction SilentlyContinue }
if ($failed) { exit 1 }

