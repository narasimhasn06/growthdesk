# GrowthDesk Day 22, Steps 1 to 5 in one go: build, migration Day22Payments, a local webhook secret, stack, tests, web lint and build.
# Run from anywhere:  powershell -ExecutionPolicy Bypass -File .\scripts\day22-run.ps1
# Safe to run again: it skips the migration when it exists and keeps a webhook secret already in .env.
$ErrorActionPreference = 'Continue'
Set-Location (Split-Path $PSScriptRoot -Parent)
function Step($text) { Write-Host "`n=== $text ===" -ForegroundColor Cyan }
function Fail($text) { Write-Host "STOPPED: $text" -ForegroundColor Red; exit 1 }
function Sql($query) { $query | docker compose exec -T postgres psql -U growthdesk -d growthdesk }
function EnvValue($name) {
    $line = Select-String -Path .env -Pattern "^$name=" | Select-Object -First 1
    if ($line) { return ($line.Line -split '=', 2)[1].Trim().Trim('"') } else { return '' }
}

Step 'Step 1: build (expect 0 errors; the warnings are listed for the tidy-up)'
$buildLog = dotnet build GrowthDesk.slnx -v q -nologo 2>&1
$buildCode = $LASTEXITCODE
$buildLog | Select-String ' error ' | ForEach-Object { $_.Line }
Write-Host "`nWarnings (each once):"
$buildLog | Select-String ' warning ' | ForEach-Object { ($_.Line -replace '^\s*', '') -replace ' \[.*\]$', '' } | Sort-Object -Unique
if ($buildCode -ne 0) { Fail 'The build failed. Paste the error lines (CS....) into the chat.' }

Step 'Step 2: migration Day22Payments'
$migrations = 'services\crm\GrowthDesk.Crm.Api\Data\Migrations'
$existing = Get-ChildItem $migrations -Filter '*_Day22Payments.cs' | Where-Object Name -notlike '*.Designer.cs'
if ($existing) {
    Write-Host "Already there: $($existing.Name)"
} else {
    $env:Jwt__SigningKey = 'design-time-only-signing-key-0123456789abcdef'
    $env:ConnectionStrings__Crm = 'Host=localhost;Port=5434;Database=growthdesk;Username=growthdesk;Password=unused'
    dotnet ef migrations add Day22Payments -p services\crm\GrowthDesk.Crm.Api -o Data\Migrations
    $code = $LASTEXITCODE
    Remove-Item Env:Jwt__SigningKey, Env:ConnectionStrings__Crm -ErrorAction SilentlyContinue
    if ($code -ne 0) { Fail 'dotnet ef migrations add failed. Paste the lines above into the chat.' }
    $existing = Get-ChildItem $migrations -Filter '*_Day22Payments.cs' | Where-Object Name -notlike '*.Designer.cs'
}
Write-Host 'What the migration does (Up: expect three CreateTable, access_offers, payments and access_grants, and their indexes; nothing dropped or altered):'
$upOnly = (Get-Content $existing.FullName -Raw) -split 'protected override void Down', 2 | Select-Object -First 1
$upFile = Join-Path $env:TEMP 'day22-up.cs'
Set-Content $upFile $upOnly
Select-String -Path $upFile -Pattern 'migrationBuilder\.(CreateTable|DropTable|AddColumn|DropColumn|AlterColumn|CreateIndex|DropIndex|RenameColumn)' -Context 0, 2 |
    ForEach-Object { '  ' + $_.Line.Trim() + ' ' + ($_.Context.PostContext -join ' ').Trim() }

Step 'Step 3: a local Razorpay webhook secret, then the stack'
if (-not (EnvValue 'RAZORPAY_WEBHOOK_SECRET')) {
    $secret = -join ((1..32) | ForEach-Object { '{0:x}' -f (Get-Random -Maximum 16) })
    if (Select-String -Path .env -Pattern '^RAZORPAY_WEBHOOK_SECRET=' -Quiet) {
        (Get-Content .env) -replace '^RAZORPAY_WEBHOOK_SECRET=.*$', "RAZORPAY_WEBHOOK_SECRET=$secret" | Set-Content .env
    } else {
        Add-Content .env "`nRAZORPAY_WEBHOOK_SECRET=$secret"
    }
    Write-Host 'RAZORPAY_WEBHOOK_SECRET was empty in .env: a local-only value was put there (not shown). Razorpay never calls localhost, so it only matters for the check.'
} else { Write-Host 'RAZORPAY_WEBHOOK_SECRET is set in .env (kept as it is).' }
if (EnvValue 'RAZORPAY_KEY_ID') { Write-Host 'RAZORPAY_KEY_ID is set: the Payments page will show "API keys set" and can create real test links.' }
else { Write-Host 'RAZORPAY_KEY_ID is empty: the Payments page will show "No API keys" until you add the test keys (Step 7). The samples work without them.' -ForegroundColor Yellow }

docker compose up -d --build
if ($LASTEXITCODE -ne 0) { Fail 'docker compose up failed. Paste the lines above into the chat.' }
Write-Host 'Waiting for the gateway and the services...'
$ok = $false
foreach ($i in 1..45) {
    try { Invoke-RestMethod http://localhost:8090/health -TimeoutSec 3 | Out-Null; $ok = $true; break } catch { Start-Sleep 2 }
}
if (-not $ok) { Fail 'The gateway did not answer on http://localhost:8090/health within 90 seconds.' }
Start-Sleep 15
Write-Host "`nERR lines in the last 10 minutes (expect none):"
docker compose logs crm-api messaging-api gateway --since 10m 2>$null | Select-String 'ERR' -CaseSensitive
Write-Host "`nThe new tables (expect 3 rows: access_grants, access_offers, payments):"
Sql "SELECT table_name FROM information_schema.tables WHERE table_schema = 'crm' AND table_name IN ('access_offers','payments','access_grants') ORDER BY 1;"
Write-Host "`nThe Razorpay hook through the gateway, unsigned (expect 401: the signature is checked):"
try {
    Invoke-WebRequest http://localhost:8090/api/hooks/razorpay/northpaw -Method Post -Body '{}' -ContentType 'application/json' -UseBasicParsing | Out-Null
    Write-Host 'It answered 2xx: that is wrong, paste this into the chat.' -ForegroundColor Red
} catch { Write-Host "Answered $([int]$_.Exception.Response.StatusCode)" }

Step 'Step 4: tests (expect 512 passed: 502 + 6 payment rule tests + 4 payment tests)'
$pg = EnvValue 'POSTGRES_PASSWORD'
$env:TEST_DB = "Host=localhost;Port=5434;Database=growthdesk_test;Username=growthdesk;Password=$pg;SSL Mode=Disable"
dotnet test GrowthDesk.slnx
$testCode = $LASTEXITCODE
Remove-Item Env:TEST_DB -ErrorAction SilentlyContinue

Step 'Step 5: web lint and build (expect 0 warnings, 0 errors, then "built in")'
Push-Location web
npm run lint
$lintCode = $LASTEXITCODE
npm run build
$webCode = $LASTEXITCODE
Pop-Location

Step 'Done'
if ($testCode -ne 0) { Write-Host 'Some tests failed: paste the failures (or the last 40 lines) into the chat.' -ForegroundColor Yellow }
if ($lintCode -ne 0 -or $webCode -ne 0) { Write-Host 'The web lint or build failed: paste the lines above into the chat.' -ForegroundColor Yellow }
if ($testCode -eq 0 -and $lintCode -eq 0 -and $webCode -eq 0) {
    Write-Host 'Steps 1 to 5 finished. Paste Steps 1 to 3 and the test summary line into the chat. Next: the Payments page (Step 6).' -ForegroundColor Green
}
