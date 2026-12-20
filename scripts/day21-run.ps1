# GrowthDesk Day 21, Steps 1 to 5 in one go: build, migration Day21Discounts, stack, tests, web lint and build.
# Run from anywhere:  powershell -ExecutionPolicy Bypass -File .\scripts\day21-run.ps1
# Safe to run again: it skips the migration when it exists. The suggestions themselves are tried on the page (Step 6).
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

Step 'Step 2: migration Day21Discounts'
$migrations = 'services\crm\GrowthDesk.Crm.Api\Data\Migrations'
$existing = Get-ChildItem $migrations -Filter '*_Day21Discounts.cs' | Where-Object Name -notlike '*.Designer.cs'
if ($existing) {
    Write-Host "Already there: $($existing.Name)"
} else {
    $env:Jwt__SigningKey = 'design-time-only-signing-key-0123456789abcdef'
    $env:ConnectionStrings__Crm = 'Host=localhost;Port=5434;Database=growthdesk;Username=growthdesk;Password=unused'
    dotnet ef migrations add Day21Discounts -p services\crm\GrowthDesk.Crm.Api -o Data\Migrations
    $code = $LASTEXITCODE
    Remove-Item Env:Jwt__SigningKey, Env:ConnectionStrings__Crm -ErrorAction SilentlyContinue
    if ($code -ne 0) { Fail 'dotnet ef migrations add failed. Paste the lines above into the chat.' }
    $existing = Get-ChildItem $migrations -Filter '*_Day21Discounts.cs' | Where-Object Name -notlike '*.Designer.cs'
}
Write-Host 'What the migration does (Up: expect one CreateTable, discount_suggestions, and its indexes; nothing dropped or altered):'
$upOnly = (Get-Content $existing.FullName -Raw) -split 'protected override void Down', 2 | Select-Object -First 1
$upFile = Join-Path $env:TEMP 'day21-up.cs'
Set-Content $upFile $upOnly
Select-String -Path $upFile -Pattern 'migrationBuilder\.(CreateTable|DropTable|AddColumn|DropColumn|AlterColumn|CreateIndex|DropIndex|RenameColumn)' -Context 0, 2 |
    ForEach-Object { '  ' + $_.Line.Trim() + ' ' + ($_.Context.PostContext -join ' ').Trim() }

Step 'Step 3: stack'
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
Write-Host "`nThe new table (expect 1 row: discount_suggestions):"
Sql "SELECT table_name FROM information_schema.tables WHERE table_schema = 'crm' AND table_name = 'discount_suggestions';"
$provider = EnvValue 'AI_PROVIDER'
if ($provider) { Write-Host "AI is on ($provider): suggestions are worded by the model, within the rules' limits." }
else { Write-Host 'AI is off (AI_PROVIDER is empty in .env): the rules word the suggestions. Both are fine for Day 21.' }

Step 'Step 4: tests (expect 501 passed: 486 + 12 discount rule tests + 3 discount tests)'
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
    Write-Host 'Steps 1 to 5 finished. Paste Steps 1 to 3 and the test summary line into the chat. Next: the Suggestions tab (Step 6).' -ForegroundColor Green
}
