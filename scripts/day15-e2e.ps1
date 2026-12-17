# GrowthDesk Day 15, Step 6: the Playwright end-to-end tests against a fresh, throw-away stack.
# Your normal stack (and its data, sign-ins and authenticators) is stopped, not touched, and started again at the end.
# The test stack has its own database volume and no outside keys (no Twilio, Brevo, Telegram, WhatsApp or AI), so
# nothing leaves your machine. Run from anywhere:  powershell -ExecutionPolicy Bypass -File .\scripts\day15-e2e.ps1
$ErrorActionPreference = 'Continue'
Set-Location (Split-Path $PSScriptRoot -Parent)
function Step($text) { Write-Host "`n=== $text ===" -ForegroundColor Cyan }
function NewSecret($n) { -join ((1..$n) | ForEach-Object { '0123456789abcdefghijklmnopqrstuvwxyz'[(Get-Random -Maximum 36)] }) }
$project = 'growthdesk-e2e'
$envFile = Join-Path $env:TEMP 'growthdesk-e2e.env'
$seed = 'E2e-Only-Seed-' + (NewSecret 8) + '!'

Step 'Stopping your normal stack (its data stays)'
docker compose stop

Step 'Starting a fresh test stack'
@(
    "POSTGRES_PASSWORD=$(NewSecret 24)",
    "JWT_SIGNING_KEY=$(NewSecret 64)",
    "SEED_DEFAULT_PASSWORD=$seed",
    "N8N_ENCRYPTION_KEY=$(NewSecret 40)",
    'LOGIN_LIMIT_PER_MINUTE=60',
    'REQUEST_LIMIT_PER_MINUTE=2000'
) | Set-Content $envFile -Encoding ASCII
docker compose -p $project --env-file $envFile up -d --build
$ok = $false
foreach ($i in 1..60) {
    try { Invoke-RestMethod http://localhost:8090/health -TimeoutSec 3 | Out-Null; $ok = $true; break } catch { Start-Sleep 2 }
}
if ($ok) {
    Write-Host 'Gateway up; giving the services 20 seconds to seed the demo data...'
    Start-Sleep 20

    Step 'Playwright (expect 1 setup + 10 tests passed)'
    Push-Location web
    npx playwright install chromium
    npm run build
    $env:E2E_PASSWORD = $seed
    Remove-Item e2e\.auth -Recurse -Force -ErrorAction SilentlyContinue
    npm run e2e
    $e2eCode = $LASTEXITCODE
    Remove-Item Env:E2E_PASSWORD -ErrorAction SilentlyContinue
    Pop-Location
} else {
    Write-Host 'The test stack did not answer on http://localhost:8090/health within 2 minutes.' -ForegroundColor Red
    docker compose -p $project --env-file $envFile logs --no-color --tail 40 gateway crm-api
    $e2eCode = 1
}

Step 'Removing the test stack and starting your normal stack again'
docker compose -p $project --env-file $envFile down -v
Remove-Item $envFile -ErrorAction SilentlyContinue
docker compose up -d

Step 'Done'
if ($e2eCode -eq 0) { Write-Host 'End-to-end tests passed. Paste the summary lines into the chat.' -ForegroundColor Green }
else { Write-Host 'Some end-to-end tests failed: paste the failures into the chat. Screenshots and traces are in web\test-results.' -ForegroundColor Yellow }
