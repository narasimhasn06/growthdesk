# GrowthDesk Day 5, Steps 2 to 4 in one go: migration, stack, Day 5 upgrade checks, tests.
# Run from anywhere:  powershell -ExecutionPolicy Bypass -File .\scripts\day5-run.ps1
# Safe to run again: it skips the migration when it already exists.
$ErrorActionPreference = 'Continue'
Set-Location (Split-Path $PSScriptRoot -Parent)
function Step($text) { Write-Host "`n=== $text ===" -ForegroundColor Cyan }
function Fail($text) { Write-Host "STOPPED: $text" -ForegroundColor Red; exit 1 }
function Sql($query) { $query | docker compose exec -T postgres psql -U growthdesk -d growthdesk }

Step 'Step 2: migration Day5ScoringConsent'
$migrations = 'services\crm\GrowthDesk.Crm.Api\Data\Migrations'
$existing = Get-ChildItem $migrations -Filter '*_Day5ScoringConsent.cs' | Where-Object Name -notlike '*.Designer.cs'
if ($existing) {
    Write-Host "Already there: $($existing.Name)"
} else {
    $env:Jwt__SigningKey = 'design-time-only-signing-key-0123456789abcdef'
    $env:ConnectionStrings__Crm = 'Host=localhost;Port=5434;Database=growthdesk;Username=growthdesk;Password=unused'
    dotnet ef migrations add Day5ScoringConsent -p services\crm\GrowthDesk.Crm.Api -o Data\Migrations
    $code = $LASTEXITCODE
    Remove-Item Env:Jwt__SigningKey, Env:ConnectionStrings__Crm -ErrorAction SilentlyContinue
    if ($code -ne 0) { Fail 'dotnet ef migrations add failed. Paste the lines above into the chat.' }
    $existing = Get-ChildItem $migrations -Filter '*_Day5ScoringConsent.cs' | Where-Object Name -notlike '*.Designer.cs'
}
Write-Host 'What the migration does (expect CreateTable x3 (scoring_rules, consent_records, outbound_messages), AddColumn x12, CreateIndex, no DropTable or DropColumn):'
Select-String -Path $existing.FullName -Pattern 'migrationBuilder\.(CreateTable|DropTable|AddColumn|DropColumn|DropIndex|CreateIndex)' -Context 0, 1 |
    ForEach-Object { '  ' + $_.Line.Trim() + ' ' + ($_.Context.PostContext -join ' ').Trim() }

Step 'Step 3: stack'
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
docker compose logs crm-api gateway --since 10m 2>$null | Select-String 'ERR' -CaseSensitive
Write-Host "`nDay 5 upgrade lines (expect three; none if it already ran before):"
docker compose logs crm-api --since 10m 2>$null | Select-String 'Day 5 upgrade'
Write-Host "`nRules, texting hours and leads by band (expect rules in each workspace, 8-20, Hot/Warm/Cool counts):"
Sql 'SELECT w."Slug", w."HotAt", w."WarmAt", w."TextingStartHour" || ''-'' || w."TextingEndHour" AS texting, (SELECT count(*) FROM crm.scoring_rules r WHERE r."WorkspaceId" = w."Id") AS rules FROM crm.workspaces w ORDER BY 1;'
Sql 'SELECT w."Slug", l."Temperature", count(*) FROM crm.leads l JOIN crm.workspaces w ON w."Id" = l."WorkspaceId" JOIN crm.stages s ON s."Id" = l."StageId" WHERE s."Kind" = ''Open'' GROUP BY 1, 2 ORDER BY 1, 2;'
Write-Host 'Consent and opt-outs (expect one opted-out person per workspace: Sophie, Megan, Yousef):'
Sql 'SELECT w."Slug", c."FirstName" || '' '' || c."LastName" AS opted_out FROM crm.contacts c JOIN crm.workspaces w ON w."Id" = c."WorkspaceId" WHERE c."OptedOutAt" IS NOT NULL ORDER BY 1;'

Step 'Step 4: tests (expect 134 passed)'
$pg = ((Select-String -Path .env -Pattern '^POSTGRES_PASSWORD=').Line -split '=', 2)[1]
$env:TEST_DB = "Host=localhost;Port=5434;Database=growthdesk_test;Username=growthdesk;Password=$pg;SSL Mode=Disable"
dotnet test GrowthDesk.slnx
$testCode = $LASTEXITCODE
Remove-Item Env:TEST_DB -ErrorAction SilentlyContinue

Step 'Done'
if ($testCode -ne 0) { Write-Host 'Some tests failed: paste the failures into the chat.' -ForegroundColor Yellow }
else { Write-Host 'Steps 2 to 4 finished. Paste this whole output into the chat.' -ForegroundColor Green }
