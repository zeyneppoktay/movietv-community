<#
.SYNOPSIS
  Runs the AI Discovery browser smoke tests against a FRESH, DISPOSABLE database under %TEMP%.

.DESCRIPTION
  Safe by construction (see README.md): it refuses to run unless the database is a new file under %TEMP%, proves with config-probe.cs
  that the app will use it BEFORE the app starts, verifies again from the running app BEFORE any test, compares the real development
  database to a hash baseline, stops only the processes it started, and never deletes evidence, databases or browser profiles.

.EXAMPLE
  .\run-smoke.ps1                                           # full matrix: Edge + Chrome x 360/768/1280/1440, main + outage phases
  .\run-smoke.ps1 -Browsers edge -Widths 1280 -SkipOutage   # one quick combination
#>
[CmdletBinding()]
param(
  [string]$Suite = "mood",
  [string[]]$Browsers = @("edge", "chrome"),
  [string[]]$Widths = @("360", "768", "1280", "1440"),
  [int]$Port = 5222,
  [int]$DebugPort = 9333,
  [string]$OutDir = "",
  [ValidateSet("register", "demo")][string]$Login = "register",
  [switch]$SkipOutage,
  [switch]$ShowAllChecks,
  [int]$CommandTimeoutSeconds = 30,     # a DevTools command that gets no answer for this long fails (and the combination is retried once)
  [int]$ComboTimeoutSeconds = 300       # one browser x width combination may not run longer than this
)

$ErrorActionPreference = "Stop"
$Browsers = @($Browsers | ForEach-Object { $_ -split "," } | Where-Object { $_ })     # "-File ... -Browsers edge,chrome" arrives as one string
$Widths = @($Widths | ForEach-Object { $_ -split "," } | Where-Object { $_ })

$repo = (Resolve-Path (Join-Path $PSScriptRoot "..\..")).Path
$project = Join-Path $repo "src\MovieTV.Web\MovieTV.Web.csproj"
$projectDir = Split-Path $project
$realDb = Join-Path $repo "src\MovieTV.Web\App_Data\movietv.db"
$smokeJs = Join-Path $PSScriptRoot "smoke.js"
$probe = Join-Path $PSScriptRoot "config-probe.cs"
if (-not $OutDir) { $OutDir = Join-Path $env:TEMP ("movietv-smoke-" + (Get-Date -Format "yyyyMMdd-HHmmss")) }
$OutDir = [IO.Path]::GetFullPath($OutDir)
$tempRoot = [IO.Path]::GetFullPath($env:TEMP).TrimEnd("\") + "\"
$testDb = Join-Path $OutDir "movietv-smoke.db"
$baseline = $null

function Step($text) { Write-Host ""; Write-Host "== $text" -ForegroundColor Cyan }
# A failed SAFETY check aborts the whole run. (A failed smoke test does not abort: it is reported at the end.)
function Check($name, [bool]$ok) {
  if ($ok) { Write-Host ("  PASS  " + $name) -ForegroundColor Green } else { Write-Host ("  FAIL  " + $name) -ForegroundColor Red; throw "Safety check failed: $name" }
}
function Read-Shared($path) {
  if (-not (Test-Path $path)) { return "" }
  $fs = [IO.File]::Open($path, "Open", "Read", "ReadWrite"); $ms = New-Object IO.MemoryStream
  try { $fs.CopyTo($ms) } finally { $fs.Dispose() }
  return [Text.Encoding]::GetEncoding(28591).GetString($ms.ToArray())
}

function Assert-UsesTempDatabase {
  Check "the temporary database file was created by the app" (Test-Path $testDb)
  $procs = @(Get-CimInstance Win32_Process -Filter "Name='MovieTV.Web.exe'")
  Check "exactly one MovieTV.Web process is running and its command line names the temporary database" ($procs.Count -eq 1 -and $procs[0].CommandLine.Contains($testDb))
  $content = (Read-Shared $testDb) + (Read-Shared ($testDb + "-wal"))
  Check "the migrations were applied INSIDE the temporary database" ($content.Contains("__EFMigrationsHistory"))
  Check "the real development database is byte-identical to the baseline" ((Get-FileHash $realDb).Hash -eq $baseline)
  Check "no SQLite side files (-wal, -shm, -journal) appeared next to the real database" (-not ((Test-Path ($realDb + "-wal")) -or (Test-Path ($realDb + "-shm")) -or (Test-Path ($realDb + "-journal"))))
}

function Start-App($label) {
  $env:ASPNETCORE_ENVIRONMENT = "Development"
  $env:ASPNETCORE_URLS = "http://localhost:$Port"
  $env:ConnectionStrings__Default = "Data Source=$testDb"
  $env:AI__RateLimitPerMinute = "1000"      # the suite sends more than the default 20 AI requests/minute per IP; this is the app's own setting
  $argText = "run --project `"$project`" --no-launch-profile -- `"--ConnectionStrings:Default=Data Source=$testDb`""
  $p = Start-Process -FilePath "dotnet" -ArgumentList $argText -PassThru -WindowStyle Hidden `
    -RedirectStandardOutput (Join-Path $OutDir "app-$label.log") -RedirectStandardError (Join-Path $OutDir "app-$label.err.log")
  $ready = $false
  for ($i = 0; $i -lt 150 -and -not $ready -and -not $p.HasExited; $i++) {
    try { $null = Invoke-WebRequest "http://localhost:$Port/" -UseBasicParsing -TimeoutSec 3; $ready = $true } catch { Start-Sleep -Seconds 1 }
  }
  Check "the app started and answers on http://localhost:$Port" $ready
  Assert-UsesTempDatabase
}

function Stop-App {
  # Only processes whose command line names THIS run's folder; children first.
  $mine = @(Get-CimInstance Win32_Process | Where-Object { $_.Name -in "MovieTV.Web.exe", "dotnet.exe" -and $_.CommandLine -and $_.CommandLine.Contains($OutDir) })
  foreach ($x in ($mine | Sort-Object { if ($_.Name -eq "MovieTV.Web.exe") { 0 } else { 1 } })) {
    Stop-Process -Id $x.ProcessId -ErrorAction SilentlyContinue; Start-Sleep -Seconds 2
  }
}

function Invoke-Phase($phase) {
  $nodeArgs = @($smokeJs, "--suite", $Suite, "--phase", $phase, "--browsers", ($Browsers -join ","), "--widths", ($Widths -join ","),
    "--base", "http://localhost:$Port", "--out", $OutDir, "--debug-port", "$DebugPort", "--login", $Login,
    "--command-timeout", "$CommandTimeoutSeconds", "--combo-timeout", "$ComboTimeoutSeconds")
  if ($ShowAllChecks) { $nodeArgs += "--verbose" }
  & node @nodeArgs | Out-Host          # show the output; the function returns only the exit code
  return $LASTEXITCODE
}

$phaseResults = [ordered]@{}
try {
  Step "Safety guards (any failure stops the run before anything is created)"
  Check "evidence folder is under %TEMP%" ($OutDir.StartsWith($tempRoot, [StringComparison]::OrdinalIgnoreCase))
  Check "evidence folder is outside the repository" (-not $OutDir.StartsWith($repo, [StringComparison]::OrdinalIgnoreCase))
  Check "evidence folder does not exist yet (every run is fresh; nothing is reused or deleted)" (-not (Test-Path $OutDir))
  Check "the temporary database path is not the real development database" ($testDb -ine $realDb)
  Check "port $Port is free" (-not (Get-NetTCPConnection -LocalPort $Port -State Listen -ErrorAction SilentlyContinue))
  Check "browser debug port $DebugPort is free" (-not (Get-NetTCPConnection -LocalPort $DebugPort -State Listen -ErrorAction SilentlyContinue))
  Check "no MovieTV.Web process is already running" (@(Get-Process MovieTV.Web -ErrorAction SilentlyContinue).Count -eq 0)
  Check "no TMDB token in the environment (it is read from User Secrets only)" (-not [Environment]::GetEnvironmentVariable("Tmdb__ReadAccessToken", "Process") -and -not [Environment]::GetEnvironmentVariable("Tmdb__ReadAccessToken", "User"))
  Check "Node.js 22 or newer is installed (built-in WebSocket)" ([int]((node --version) -replace "^v(\d+)\..*", '$1') -ge 22)
  Check "the .NET 10 SDK is installed" ((dotnet --version) -match "^10\.")
  & node $smokeJs --list-browsers --browsers ($Browsers -join ",")
  Check "every requested browser is installed" ($LASTEXITCODE -eq 0)
  $secretsId = ([regex]::Match((Get-Content $project -Raw), "<UserSecretsId>([^<]+)</UserSecretsId>")).Groups[1].Value
  $secretsFile = Join-Path $env:APPDATA "Microsoft\UserSecrets\$secretsId\secrets.json"
  $haveToken = $false
  if ($secretsId -and (Test-Path $secretsFile)) { $haveToken = [bool]((Get-Content $secretsFile -Raw | ConvertFrom-Json).PSObject.Properties["Tmdb:ReadAccessToken"]) }
  Check "User Secrets holds a TMDB token (yes/no only; the value is never read into the output)" $haveToken

  New-Item -ItemType Directory -Path $OutDir | Out-Null
  $baseline = (Get-FileHash $realDb).Hash
  Set-Content -Path (Join-Path $OutDir "real-db-baseline.sha256") -Value $baseline
  Write-Host "  real development database baseline (hash only, never opened): $($baseline.Substring(0, 16))..."

  Step "Proof, BEFORE the app starts, that it will use the temporary database"
  $env:ASPNETCORE_ENVIRONMENT = "Development"; $env:ASPNETCORE_URLS = "http://localhost:$Port"
  Remove-Item Env:ConnectionStrings__Default -ErrorAction SilentlyContinue
  $plain = (& dotnet run $probe -- $projectDir | Where-Object { $_ -match "^FULLPATH=" }) -replace "^FULLPATH=", ""
  Check "without an override the app would use the REAL development database (that is what this run prevents)" ($plain -ieq $realDb)
  $env:ConnectionStrings__Default = "Data Source=$testDb"
  $fixed = (& dotnet run $probe -- $projectDir "--ConnectionStrings:Default=Data Source=$testDb" | Where-Object { $_ -match "^FULLPATH=" }) -replace "^FULLPATH=", ""
  Check "with the override the effective database IS the temporary database" ($fixed -ieq $testDb)
  Check "with the override the effective database is NOT the real database" ($fixed -ine $realDb)
  Remove-Item Env:ConnectionStrings__Default -ErrorAction SilentlyContinue

  Step "Phase 1 of 2: main (live TMDB)"
  Start-App "main"
  $phaseResults["main"] = Invoke-Phase "main"
  Stop-App

  if (-not $SkipOutage) {
    Step "Phase 2 of 2: outage (app restarted on the same temporary database with an obviously fake TMDB token)"
    $env:Tmdb__ReadAccessToken = "invalid-token-for-smoke-outage-0000"
    Start-App "outage"
    $phaseResults["outage"] = Invoke-Phase "outage"
    Stop-App
    Remove-Item Env:Tmdb__ReadAccessToken -ErrorAction SilentlyContinue
  }
}
finally {
  Stop-App
  foreach ($v in "Tmdb__ReadAccessToken", "AI__RateLimitPerMinute", "ConnectionStrings__Default", "ASPNETCORE_ENVIRONMENT", "ASPNETCORE_URLS") { Remove-Item "Env:$v" -ErrorAction SilentlyContinue }
}

Step "Final verification"
$realOk = ((Get-FileHash $realDb).Hash -eq $baseline) -and -not ((Test-Path ($realDb + "-wal")) -or (Test-Path ($realDb + "-shm")))
Write-Host ("  real development database unchanged (hash equals the baseline): " + $realOk)
Write-Host "  app processes left running: $(@(Get-Process MovieTV.Web -ErrorAction SilentlyContinue).Count)"
Write-Host "  evidence kept (databases, logs, screenshots, browser profiles, JSON results): $OutDir"
foreach ($k in $phaseResults.Keys) { Write-Host ("  phase '{0}': {1}" -f $k, $(if ($phaseResults[$k] -eq 0) { "all checks passed" } else { "FAILED (exit code $($phaseResults[$k]))" })) }
if (-not $realOk) { throw "The real development database changed. Investigate before doing anything else." }
$failed = @($phaseResults.Values | Where-Object { $_ -ne 0 }).Count
exit $(if ($failed -gt 0) { 1 } else { 0 })
