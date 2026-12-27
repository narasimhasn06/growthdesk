# GrowthDesk Day 30 in one go: .NET build, the stack with the MCP server and its two migrations, all tests, web.
# Run from anywhere:  powershell -ExecutionPolicy Bypass -File .\scripts\day30-run.ps1
# Stop "npm run dev" first: Step 6 reinstalls the web packages. Safe to run again. No new setting today.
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

Step 'Step 2: Python lint and tests, inside Docker (expect "All checks passed!", then 181 passed and 80 skipped)'
docker build --target test --progress plain --no-cache-filter test -t agents-test services/agents
if ($LASTEXITCODE -ne 0) { Fail 'The Python tests or the image build failed. Paste the last 40 lines into the chat.' }

Step 'Step 3: the stack, with the MCP server'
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
Write-Host "`nMCP without a token (expect 401 and the address where Claude reads how to sign in):"
try { Invoke-WebRequest http://localhost:8090/api/mcp -Method Post -ContentType 'application/json' -Body '{}' -UseBasicParsing -TimeoutSec 30 | Out-Null; Write-Host 'It answered without a token: that is wrong.' -ForegroundColor Red }
catch {
    $r = $_.Exception.Response
    if (-not $r) { Fail 'The gateway did not answer on /api/mcp.' }
    $h = if ($r.Headers -is [System.Net.WebHeaderCollection]) { $r.Headers['WWW-Authenticate'] } else { "$($r.Headers.WwwAuthenticate)" }
    Write-Host "$([int]$r.StatusCode)  $h"
}
try {
    $meta = Invoke-RestMethod http://localhost:8090/.well-known/oauth-protected-resource/api/mcp
    Write-Host "Resource (expect http://localhost:5174/api/mcp): $($meta.resource)"
    $body = @{ email = 'viewer@growthdesk.test'; password = (EnvValue 'SEED_DEFAULT_PASSWORD') } | ConvertTo-Json
    $login = Invoke-RestMethod -Method Post http://localhost:8090/api/auth/login -ContentType 'application/json' -Body $body
    $auth = @{ Authorization = "Bearer $($login.accessToken)" }
    $mine = @(Invoke-RestMethod http://localhost:8090/api/oauth/connections -Headers $auth | ForEach-Object { $_ })
    $people = Invoke-RestMethod "http://localhost:8090/api/crm/w/harbourline/contacts?pageSize=1" -Headers $auth
    $notes = @(Invoke-RestMethod "http://localhost:8090/api/crm/w/harbourline/contacts/$($people.items[0].id)/notes" -Headers $auth | ForEach-Object { $_ })
    Write-Host "As Vera: $($mine.Count) connections, $($notes.Count) notes on the first contact (expect 0 and 0 the first time)"
} catch { Fail "The check as Vera failed: $($_.Exception.Message). Paste this and: docker compose logs gateway crm-api --tail 30" }
Write-Host "`nERROR lines from the agents service and the gateway (expect none):"
docker compose logs agents-api gateway --since 10m 2>$null | Select-String 'ERROR|Traceback' -CaseSensitive

Write-Host "`nERR lines from the CRM (expect none):"
docker compose logs crm-api --since 10m 2>$null | Select-String 'ERR' -CaseSensitive

Step 'Step 4: all Python tests against Postgres (expect 261 passed)'
$exists = docker compose exec -T postgres psql -U growthdesk -d postgres -tAc "SELECT 1 FROM pg_database WHERE datname = 'agents_test'"
if ("$exists".Trim() -ne '1') { docker compose exec -T postgres createdb -U growthdesk agents_test }
$env:PGPASSWORD = EnvValue 'POSTGRES_PASSWORD'
docker run --rm --network growthdesk_default -e PGPASSWORD -e AGENTS_TEST_DB="host=postgres dbname=agents_test user=growthdesk" agents-test pytest
$kbCode = $LASTEXITCODE
Remove-Item Env:PGPASSWORD -ErrorAction SilentlyContinue

Step 'Step 5: .NET tests (expect 607 passed)'
$pg = EnvValue 'POSTGRES_PASSWORD'
$env:TEST_DB = "Host=localhost;Port=5434;Database=growthdesk_test;Username=growthdesk;Password=$pg;SSL Mode=Disable"
dotnet test GrowthDesk.slnx
$testCode = $LASTEXITCODE
Remove-Item Env:TEST_DB -ErrorAction SilentlyContinue

Step 'Step 6: web packages, lint and build (expect 0 warnings, 0 errors, then "built in")'
Push-Location web
npm ci
$ciCode = $LASTEXITCODE
npm run lint
$lintCode = $LASTEXITCODE
npm run build
$webCode = $LASTEXITCODE
Pop-Location

Step 'Done'
if ($kbCode -ne 0) { Write-Host 'The Python tests failed: paste the last 40 lines of Step 4 into the chat.' -ForegroundColor Yellow }
if ($testCode -ne 0) { Write-Host 'Some tests failed: paste the failures (or the last 40 lines) into the chat.' -ForegroundColor Yellow }
if ($ciCode -ne 0) { Write-Host 'npm ci failed: stop "npm run dev" and run the script again.' -ForegroundColor Yellow }
if ($lintCode -ne 0 -or $webCode -ne 0) { Write-Host 'The web lint or build failed: paste the lines above into the chat.' -ForegroundColor Yellow }
if ($kbCode -eq 0 -and $testCode -eq 0 -and $ciCode -eq 0 -and $lintCode -eq 0 -and $webCode -eq 0) {
    Write-Host 'All steps finished. Paste Step 3 from "MCP without a token" down and the two test summary lines into the chat. Next: Step 2 of the guide.' -ForegroundColor Green
}
