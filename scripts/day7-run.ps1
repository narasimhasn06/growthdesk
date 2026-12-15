# GrowthDesk Day 7, Steps 2 to 4 in one go: rebuild the stack, run the tests, lint and build the web app.
# Run from anywhere:  powershell -ExecutionPolicy Bypass -File .\scripts\day7-run.ps1
# No migration and no new .env values today. Safe to run again.
$ErrorActionPreference = 'Continue'
Set-Location (Split-Path $PSScriptRoot -Parent)
function Step($text) { Write-Host "`n=== $text ===" -ForegroundColor Cyan }
function Fail($text) { Write-Host "STOPPED: $text" -ForegroundColor Red; exit 1 }
function EnvValue($name) {
    $line = Select-String -Path .env -Pattern "^$name=" | Select-Object -First 1
    if ($line) { return ($line.Line -split '=', 2)[1].Trim() } else { return '' }
}

Step 'Step 2: stack (crm-api rebuilt with the Day 7 list filters)'
docker compose up -d --build
if ($LASTEXITCODE -ne 0) { Fail 'docker compose up failed. Paste the lines above into the chat.' }
Write-Host 'Waiting for the gateway...'
$ok = $false
foreach ($i in 1..45) {
    try { Invoke-RestMethod http://localhost:8090/health -TimeoutSec 3 | Out-Null; $ok = $true; break } catch { Start-Sleep 2 }
}
if (-not $ok) { Fail 'The gateway did not answer on http://localhost:8090/health within 90 seconds.' }
Start-Sleep 5
Write-Host "`nERR lines in the last 10 minutes (expect none):"
docker compose logs crm-api messaging-api gateway --since 10m 2>$null | Select-String 'ERR' -CaseSensitive
Write-Host "`nUrgency filter without signing in (expect 401: the list needs a signed-in user):"
$anon = try { (Invoke-WebRequest 'http://localhost:8090/api/crm/w/harbourline/inbox/conversations?urgency=High' -UseBasicParsing).StatusCode } catch { [int]$_.Exception.Response.StatusCode }
Write-Host "  $anon"

Step 'Step 3: tests (expect 194 passed: 183 + 10 urgency rules + 1 inbox filter test)'
$pg = EnvValue 'POSTGRES_PASSWORD'
$env:TEST_DB = "Host=localhost;Port=5434;Database=growthdesk_test;Username=growthdesk;Password=$pg;SSL Mode=Disable"
dotnet test GrowthDesk.slnx
$testCode = $LASTEXITCODE
Remove-Item Env:TEST_DB -ErrorAction SilentlyContinue

Step 'Step 4: web lint and build (expect 0 warnings, 0 errors, then "built in")'
Push-Location web
npm run lint
$lintCode = $LASTEXITCODE
npm run build
$buildCode = $LASTEXITCODE
Pop-Location

Step 'Done'
if ($testCode -ne 0) { Write-Host 'Some tests failed: paste the failures into the chat.' -ForegroundColor Yellow }
if ($lintCode -ne 0 -or $buildCode -ne 0) { Write-Host 'The web lint or build failed: paste the lines above into the chat.' -ForegroundColor Yellow }
if ($testCode -eq 0 -and $lintCode -eq 0 -and $buildCode -eq 0) {
    Write-Host 'Steps 2 to 4 finished. Next: npm run dev in web, sign in as Ava in the built-in browser, then tell Claude.' -ForegroundColor Green
}
