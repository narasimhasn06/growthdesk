# GrowthDesk Day 24 in one go: .NET build, the Python tests, the stack with the agents service, .NET tests, web.
# Run from anywhere:  powershell -ExecutionPolicy Bypass -File .\scripts\day24-run.ps1
# Stop "npm run dev" first: Step 5 reinstalls the web packages. Safe to run again. There is no migration today.
$ErrorActionPreference = 'Continue'
Set-Location (Split-Path $PSScriptRoot -Parent)
function Step($text) { Write-Host "`n=== $text ===" -ForegroundColor Cyan }
function Fail($text) { Write-Host "STOPPED: $text" -ForegroundColor Red; exit 1 }
function EnvValue($name) {
    $line = Select-String -Path .env -Pattern "^$name=" | Select-Object -Last 1
    if ($line) { return ($line.Line -split '=', 2)[1].Trim().Trim('"') } else { return '' }
}
function StatusOf($url) {
    try { return [int](Invoke-WebRequest $url -UseBasicParsing -TimeoutSec 30).StatusCode }
    catch { if ($_.Exception.Response) { return [int]$_.Exception.Response.StatusCode } else { return 'no answer' } }
}

Step 'Step 1: build (expect 0 errors)'
$buildLog = dotnet build GrowthDesk.slnx -v q -nologo 2>&1
$buildCode = $LASTEXITCODE
$buildLog | Select-String ' error ' | ForEach-Object { $_.Line } | Sort-Object -Unique
if ($buildCode -ne 0) { Fail 'The build failed. Paste the error lines (CS....) into the chat.' }
Write-Host 'Build clean.'

Step 'Step 2: Python lint and tests, inside Docker (expect "All checks passed!" and "32 passed")'
docker build --target test --progress plain --no-cache-filter test services/agents
if ($LASTEXITCODE -ne 0) { Fail 'The Python tests or the image build failed. Paste the last 40 lines into the chat.' }

Step 'Step 3: the stack, now with agents-api'
docker compose up -d --build
if ($LASTEXITCODE -ne 0) { docker compose logs agents-api --tail 30; Fail 'docker compose up failed. Paste the lines above into the chat.' }
Write-Host 'Waiting for the gateway and the CRM...'
$ok = $false
foreach ($i in 1..60) {
    if ((StatusOf 'http://localhost:8090/health') -eq 200 -and (StatusOf 'http://localhost:8090/api/crm/ping') -eq 401) { $ok = $true; break }
    Start-Sleep 2
}
if (-not $ok) { Fail 'The gateway did not answer on http://localhost:8090/health within 2 minutes.' }
Start-Sleep 15
Write-Host "Agents without signing in (expect 401): $(StatusOf 'http://localhost:8090/api/agents/ping')"
try {
    $body = @{ email = 'viewer@growthdesk.test'; password = (EnvValue 'SEED_DEFAULT_PASSWORD') } | ConvertTo-Json
    $login = Invoke-RestMethod -Method Post http://localhost:8090/api/auth/login -ContentType 'application/json' -Body $body
    $auth = @{ Authorization = "Bearer $($login.accessToken)" }
    Write-Host "`nAs Vera (expect service agents, role Viewer; then Harbourline Estates, canManage False):"
    Invoke-RestMethod http://localhost:8090/api/agents/ping -Headers $auth | ConvertTo-Json -Compress
    Invoke-RestMethod http://localhost:8090/api/agents/w/harbourline/status -Headers $auth | ConvertTo-Json -Compress
} catch { Fail "The check as Vera failed: $($_.Exception.Message). Paste this and: docker compose logs agents-api --tail 30" }
Write-Host "`nERROR lines from the agents service (expect none):"
docker compose logs agents-api --since 10m 2>$null | Select-String 'ERROR|Traceback' -CaseSensitive

Step 'Step 4: .NET tests (expect 533 passed: 531 + 2 gateway tests)'
$pg = EnvValue 'POSTGRES_PASSWORD'
$env:TEST_DB = "Host=localhost;Port=5434;Database=growthdesk_test;Username=growthdesk;Password=$pg;SSL Mode=Disable"
dotnet test GrowthDesk.slnx
$testCode = $LASTEXITCODE
Remove-Item Env:TEST_DB -ErrorAction SilentlyContinue

Step 'Step 5: web packages, lint and build (expect 0 warnings, 0 errors, then "built in")'
Push-Location web
npm ci
$ciCode = $LASTEXITCODE
npm run lint
$lintCode = $LASTEXITCODE
npm run build
$webCode = $LASTEXITCODE
Pop-Location

Step 'Done'
if ($testCode -ne 0) { Write-Host 'Some tests failed: paste the failures (or the last 40 lines) into the chat.' -ForegroundColor Yellow }
if ($ciCode -ne 0) { Write-Host 'npm ci failed: stop "npm run dev" and run the script again.' -ForegroundColor Yellow }
if ($lintCode -ne 0 -or $webCode -ne 0) { Write-Host 'The web lint or build failed: paste the lines above into the chat.' -ForegroundColor Yellow }
if ($testCode -eq 0 -and $ciCode -eq 0 -and $lintCode -eq 0 -and $webCode -eq 0) {
    Write-Host 'All steps finished. Paste Steps 1 to 3 and the test summary line into the chat. Next: the Agents page (Step 2 of the guide).' -ForegroundColor Green
}
