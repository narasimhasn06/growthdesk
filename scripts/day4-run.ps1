# GrowthDesk Day 4, Steps 3 to 5 in one go: migration, n8n key, stack, upgrade checks, tests.
# Run from anywhere:  powershell -ExecutionPolicy Bypass -File .\scripts\day4-run.ps1
# Safe to run again: it skips the migration and the n8n key when they already exist.
$ErrorActionPreference = 'Continue'
Set-Location (Split-Path $PSScriptRoot -Parent)
function Step($text) { Write-Host "`n=== $text ===" -ForegroundColor Cyan }
function Fail($text) { Write-Host "STOPPED: $text" -ForegroundColor Red; exit 1 }

Step 'Step 3: migration Day4Intake'
$migrations = 'services\crm\GrowthDesk.Crm.Api\Data\Migrations'
$existing = Get-ChildItem $migrations -Filter '*_Day4Intake.cs' | Where-Object Name -notlike '*.Designer.cs'
if ($existing) {
    Write-Host "Already there: $($existing.Name)"
} else {
    $env:Jwt__SigningKey = 'design-time-only-signing-key-0123456789abcdef'
    $env:ConnectionStrings__Crm = 'Host=localhost;Port=5434;Database=growthdesk;Username=growthdesk;Password=unused'
    dotnet ef migrations add Day4Intake -p services\crm\GrowthDesk.Crm.Api -o Data\Migrations
    $code = $LASTEXITCODE
    Remove-Item Env:Jwt__SigningKey, Env:ConnectionStrings__Crm -ErrorAction SilentlyContinue
    if ($code -ne 0) { Fail 'dotnet ef migrations add failed. Paste the lines above into the chat.' }
    $existing = Get-ChildItem $migrations -Filter '*_Day4Intake.cs' | Where-Object Name -notlike '*.Designer.cs'
}
Write-Host 'What the migration does (expect CreateTable intake_sources and intake_events, AddColumn x4, no DropTable):'
Select-String -Path $existing.FullName -Pattern 'migrationBuilder\.(CreateTable|DropTable|AddColumn|DropIndex|CreateIndex)' -Context 0, 1 |
    ForEach-Object { '  ' + $_.Line.Trim() + ' ' + ($_.Context.PostContext -join ' ').Trim() }

Step 'Step 4: n8n key in .env'
if (Select-String -Path .env -Pattern '^N8N_ENCRYPTION_KEY=.+' -Quiet) {
    Write-Host 'N8N_ENCRYPTION_KEY is already set; kept as it is.'
} else {
    $raw = Get-Content .env -Raw
    if ($raw -and -not $raw.EndsWith("`n")) { Add-Content .env '' }
    $bytes = New-Object byte[] 24
    [Security.Cryptography.RandomNumberGenerator]::Create().GetBytes($bytes)
    Add-Content .env ('N8N_ENCRYPTION_KEY=' + (($bytes | ForEach-Object { $_.ToString('x2') }) -join ''))
    Write-Host 'Added N8N_ENCRYPTION_KEY (keep it: n8n needs it to read its saved credentials).'
}

Step 'Step 4: stack'
docker compose up -d --build
if ($LASTEXITCODE -ne 0) { Fail 'docker compose up failed. Paste the lines above into the chat.' }
Write-Host 'Waiting for the gateway and the CRM service...'
$ok = $false
foreach ($i in 1..45) {
    try { Invoke-RestMethod http://localhost:8090/health -TimeoutSec 3 | Out-Null; $ok = $true; break } catch { Start-Sleep 2 }
}
if (-not $ok) { Fail 'The gateway did not answer on http://localhost:8090/health within 90 seconds.' }
foreach ($i in 1..30) {
    if (docker compose logs crm-api --since 10m 2>$null | Select-String 'Now listening|Application started' -Quiet) { break }
    Start-Sleep 2
}

Write-Host "`nERR lines in the last 10 minutes (expect none):"
docker compose logs crm-api gateway n8n --since 10m 2>$null | Select-String 'ERR' -CaseSensitive
Write-Host "`nDay 4 upgrade lines (expect three, each '0 left as typed'; none if it already ran before):"
docker compose logs crm-api --since 10m 2>$null | Select-String 'Day 4 upgrade'
Write-Host "`nWorkspaces (expect falcon AE, harbourline GB, northpaw US, all RoundRobin):"
'SELECT "Slug", "DefaultCountry", "RoutingMode" FROM crm.workspaces ORDER BY "Slug";' | docker compose exec -T postgres psql -U growthdesk -d growthdesk
Write-Host 'Phones (expect +1... and +44... only):'
'SELECT "Phone" FROM crm.contacts WHERE "Phone" IS NOT NULL ORDER BY "Phone" LIMIT 6;' | docker compose exec -T postgres psql -U growthdesk -d growthdesk
'SELECT count(*) AS phones_not_e164 FROM crm.contacts WHERE "Phone" IS NOT NULL AND "Phone" !~ ''^\+[1-9][0-9]{7,14}$'';' | docker compose exec -T postgres psql -U growthdesk -d growthdesk

Step 'Step 5: tests (expect 85 passed)'
$pg = ((Select-String -Path .env -Pattern '^POSTGRES_PASSWORD=').Line -split '=', 2)[1]
$env:TEST_DB = "Host=localhost;Port=5434;Database=growthdesk_test;Username=growthdesk;Password=$pg;SSL Mode=Disable"
dotnet test GrowthDesk.slnx
$testCode = $LASTEXITCODE
Remove-Item Env:TEST_DB -ErrorAction SilentlyContinue

Step 'Done'
if ($testCode -ne 0) { Write-Host 'Some tests failed: paste the failures into the chat.' -ForegroundColor Yellow }
else { Write-Host 'Steps 3 to 5 finished. Paste this whole output into the chat.' -ForegroundColor Green }
