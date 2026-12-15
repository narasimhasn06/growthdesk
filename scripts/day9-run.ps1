# GrowthDesk Day 9 Part A, Steps 1 to 6 in one go: build, .env key, migration, stack and a live journey check, tests,
# web lint and build.
# Run from anywhere:  powershell -ExecutionPolicy Bypass -File .\scripts\day9-run.ps1
# Safe to run again: it skips the migration when it exists and keeps the key once made.
$ErrorActionPreference = 'Continue'
Set-Location (Split-Path $PSScriptRoot -Parent)
function Step($text) { Write-Host "`n=== $text ===" -ForegroundColor Cyan }
function Fail($text) { Write-Host "STOPPED: $text" -ForegroundColor Red; exit 1 }
function Sql($query) { $query | docker compose exec -T postgres psql -U growthdesk -d growthdesk }
function NewSecret() { -join ((1..40) | ForEach-Object { '0123456789abcdefghijklmnopqrstuvwxyz'[(Get-Random -Maximum 36)] }) }
function EnvValue($name) {
    $line = Select-String -Path .env -Pattern "^$name=" | Select-Object -First 1
    if ($line) { return ($line.Line -split '=', 2)[1].Trim() } else { return '' }
}

Step 'Step 1: build (expect 0 errors)'
dotnet build GrowthDesk.slnx -v q -nologo
if ($LASTEXITCODE -ne 0) { Fail 'The build failed. Paste the error lines (CS....) into the chat.' }

Step 'Step 2: the n8n journey key in .env'
if ((EnvValue 'N8N_JOURNEY_WEBHOOK_KEY') -eq '') {
    $existing = Select-String -Path .env -Pattern '^N8N_JOURNEY_WEBHOOK_KEY=' -Quiet
    if ($existing) { (Get-Content .env) -replace '^N8N_JOURNEY_WEBHOOK_KEY=.*', "N8N_JOURNEY_WEBHOOK_KEY=$(NewSecret)" | Set-Content .env -Encoding ASCII }
    else {
        # start on a new line even when .env does not end with one
        if ((Get-Content .env -Raw) -notmatch "`n$") { Add-Content .env '' -Encoding ASCII }
        Add-Content .env "N8N_JOURNEY_WEBHOOK_KEY=$(NewSecret)" -Encoding ASCII
    }
    Write-Host 'Added N8N_JOURNEY_WEBHOOK_KEY (a random value) to .env. You paste it into n8n in Step 8; it is not shown here.'
} else { Write-Host 'N8N_JOURNEY_WEBHOOK_KEY already set' }

Step 'Step 3: migration Day9Journeys'
$migrations = 'services\crm\GrowthDesk.Crm.Api\Data\Migrations'
$existing = Get-ChildItem $migrations -Filter '*_Day9Journeys.cs' | Where-Object Name -notlike '*.Designer.cs'
if ($existing) {
    Write-Host "Already there: $($existing.Name)"
} else {
    $env:Jwt__SigningKey = 'design-time-only-signing-key-0123456789abcdef'
    $env:ConnectionStrings__Crm = 'Host=localhost;Port=5434;Database=growthdesk;Username=growthdesk;Password=unused'
    dotnet ef migrations add Day9Journeys -p services\crm\GrowthDesk.Crm.Api -o Data\Migrations
    $code = $LASTEXITCODE
    Remove-Item Env:Jwt__SigningKey, Env:ConnectionStrings__Crm -ErrorAction SilentlyContinue
    if ($code -ne 0) { Fail 'dotnet ef migrations add failed. Paste the lines above into the chat.' }
    $existing = Get-ChildItem $migrations -Filter '*_Day9Journeys.cs' | Where-Object Name -notlike '*.Designer.cs'
}
Write-Host 'What the migration does (Up: expect CreateTable x4 (journeys, journey_steps, journey_enrollments, journey_events),'
Write-Host '  AddColumn x7 (workspaces 2, contacts 1, outbound_messages 4), no DropTable or DropColumn):'
$upOnly = (Get-Content $existing.FullName -Raw) -split 'protected override void Down', 2 | Select-Object -First 1
$upFile = Join-Path $env:TEMP 'day9-up.cs'
Set-Content $upFile $upOnly
Select-String -Path $upFile -Pattern 'migrationBuilder\.(CreateTable|DropTable|AddColumn|DropColumn|AlterColumn|DropIndex)' -Context 0, 2 |
    ForEach-Object { '  ' + $_.Line.Trim() + ' ' + ($_.Context.PostContext -join ' ').Trim() }

Step 'Step 4: stack and a live journey check'
docker compose up -d --build
if ($LASTEXITCODE -ne 0) { Fail 'docker compose up failed. Paste the lines above into the chat.' }
Write-Host 'Waiting for the gateway and the services...'
$ok = $false
foreach ($i in 1..45) {
    try { Invoke-RestMethod http://localhost:8090/health -TimeoutSec 3 | Out-Null; $ok = $true; break } catch { Start-Sleep 2 }
}
if (-not $ok) { Fail 'The gateway did not answer on http://localhost:8090/health within 90 seconds.' }
foreach ($i in 1..30) {
    if (docker compose logs crm-api --since 10m 2>$null | Select-String 'Day 9 upgrade|Now listening' -Quiet) { break }
    Start-Sleep 2
}
Write-Host 'Giving the journey worker 40 seconds for its first passes...'
Start-Sleep 40

Write-Host "`nERR lines in the last 10 minutes (expect none):"
docker compose logs crm-api messaging-api gateway --since 10m 2>$null | Select-String 'ERR' -CaseSensitive
Write-Host "`nDay 9 upgrade lines (expect three; none if it already ran before; a 'skipped' note means a stage was renamed):"
docker compose logs crm-api --since 10m 2>$null | Select-String 'Day 9 upgrade'
Write-Host "`nJourney worker lines (expect 'Journeys: 1 enrolled' or more once Emily's birthday is picked up):"
docker compose logs crm-api --since 10m 2>$null | Select-String 'Journeys: |Journey pass failed|Journeys for workspace' | Select-Object -Last 5

Write-Host "`nJourneys per workspace (expect harbourline 5, northpaw 2, falcon 3, all switched on):"
Sql 'SELECT w."Slug", count(*) AS journeys, count(*) FILTER (WHERE j."Active") AS switched_on FROM crm.journeys j JOIN crm.workspaces w ON w."Id" = j."WorkspaceId" GROUP BY w."Slug" ORDER BY w."Slug";'
Write-Host 'Latest journey activity (expect Emily Turner in Past-client birthday: Queued, Deferred or Blocked by consent):'
Sql 'SELECT to_char(e."At", ''HH24:MI:SS'') AS at, c."FirstName" || '' '' || c."LastName" AS contact, j."Name" AS journey, e."Step", e."Outcome", left(e."Detail", 70) AS detail FROM crm.journey_events e JOIN crm.journeys j ON j."Id" = e."JourneyId" JOIN crm.contacts c ON c."Id" = e."ContactId" ORDER BY e."Id" DESC LIMIT 6;'
$anon = try { (Invoke-WebRequest 'http://localhost:8090/api/crm/w/harbourline/journeys' -UseBasicParsing).StatusCode } catch { [int]$_.Exception.Response.StatusCode }
Write-Host "`nJourneys without signing in (expect 401): $anon"

Step 'Step 5: tests (expect 245 passed: 230 + 9 journey rule tests + 4 journey database tests + 2 WhatsApp template tests)'
$pg = EnvValue 'POSTGRES_PASSWORD'
$env:TEST_DB = "Host=localhost;Port=5434;Database=growthdesk_test;Username=growthdesk;Password=$pg;SSL Mode=Disable"
dotnet test GrowthDesk.slnx
$testCode = $LASTEXITCODE
Remove-Item Env:TEST_DB -ErrorAction SilentlyContinue

Step 'Step 6: web lint and build (expect 0 warnings, 0 errors, then "built in")'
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
    Write-Host 'Steps 1 to 6 finished. Paste this whole output into the chat. Next: npm run dev in web, sign in as Ava in the built-in browser.' -ForegroundColor Green
}
