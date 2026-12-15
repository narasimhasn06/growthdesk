# GrowthDesk Day 8, Steps 2 to 6 in one go: AI key check, migration, stack, a live AI check, tests, web lint and build.
# Run from anywhere:  powershell -ExecutionPolicy Bypass -File .\scripts\day8-run.ps1
# Safe to run again: it skips the migration when it exists.
$ErrorActionPreference = 'Continue'
Set-Location (Split-Path $PSScriptRoot -Parent)
function Step($text) { Write-Host "`n=== $text ===" -ForegroundColor Cyan }
function Fail($text) { Write-Host "STOPPED: $text" -ForegroundColor Red; exit 1 }
function Sql($query) { $query | docker compose exec -T postgres psql -U growthdesk -d growthdesk }
function EnvValue($name) {
    $line = Select-String -Path .env -Pattern "^$name=" | Select-Object -First 1
    if ($line) { return ($line.Line -split '=', 2)[1].Trim() } else { return '' }
}

Step 'Step 2: AI key in .env'
$provider = EnvValue 'AI_PROVIDER'
$key = if ($provider -eq 'Claude') { EnvValue 'ANTHROPIC_API_KEY' } else { EnvValue 'GEMINI_API_KEY' }
if ($provider -eq '') {
    Write-Host 'AI_PROVIDER is empty: Day 8 runs with keyword rules only (labels, no summaries or suggested replies).' -ForegroundColor Yellow
    Write-Host 'To switch AI on, add to .env:  AI_PROVIDER=Gemini  and  GEMINI_API_KEY=<key from aistudio.google.com/apikey>, then run this again.'
} elseif ($key -eq '') {
    Write-Host "AI_PROVIDER is $provider but its API key is empty: AI stays off." -ForegroundColor Yellow
} else {
    $model = EnvValue 'AI_MODEL'
    Write-Host "AI on: $provider, model $(if ($model) { $model } elseif ($provider -eq 'Claude') { 'claude-haiku-5-5' } else { 'gemini-3.5-flash-lite' }), key ending ...$($key.Substring([Math]::Max(0, $key.Length - 4)))"
}

Step 'Step 3: migration Day8Ai'
$migrations = 'services\crm\GrowthDesk.Crm.Api\Data\Migrations'
$existing = Get-ChildItem $migrations -Filter '*_Day8Ai.cs' | Where-Object Name -notlike '*.Designer.cs'
if ($existing) {
    Write-Host "Already there: $($existing.Name)"
} else {
    $env:Jwt__SigningKey = 'design-time-only-signing-key-0123456789abcdef'
    $env:ConnectionStrings__Crm = 'Host=localhost;Port=5434;Database=growthdesk;Username=growthdesk;Password=unused'
    dotnet ef migrations add Day8Ai -p services\crm\GrowthDesk.Crm.Api -o Data\Migrations
    $code = $LASTEXITCODE
    Remove-Item Env:Jwt__SigningKey, Env:ConnectionStrings__Crm -ErrorAction SilentlyContinue
    if ($code -ne 0) { Fail 'dotnet ef migrations add failed. Paste the lines above into the chat.' }
    $existing = Get-ChildItem $migrations -Filter '*_Day8Ai.cs' | Where-Object Name -notlike '*.Designer.cs'
}
Write-Host 'What the migration does (Up: expect AddColumn x17 (workspaces 3, conversations 9, inbox_messages 5), CreateTable x2 (reply_drafts, ai_eval_runs), no DropTable or DropColumn):'
$upOnly = (Get-Content $existing.FullName -Raw) -split 'protected override void Down', 2 | Select-Object -First 1
$upFile = Join-Path $env:TEMP 'day8-up.cs'
Set-Content $upFile $upOnly
Select-String -Path $upFile -Pattern 'migrationBuilder\.(CreateTable|DropTable|AddColumn|DropColumn|AlterColumn|DropIndex)' -Context 0, 2 |
    ForEach-Object { '  ' + $_.Line.Trim() + ' ' + ($_.Context.PostContext -join ' ').Trim() }

Step 'Step 4: stack and a live AI check'
docker compose up -d --build
if ($LASTEXITCODE -ne 0) { Fail 'docker compose up failed. Paste the lines above into the chat.' }
Write-Host 'Waiting for the gateway and the services...'
$ok = $false
foreach ($i in 1..45) {
    try { Invoke-RestMethod http://localhost:8090/health -TimeoutSec 3 | Out-Null; $ok = $true; break } catch { Start-Sleep 2 }
}
if (-not $ok) { Fail 'The gateway did not answer on http://localhost:8090/health within 90 seconds.' }
foreach ($i in 1..30) {
    if (docker compose logs crm-api --since 10m 2>$null | Select-String 'Day 8 upgrade|Now listening' -Quiet) { break }
    Start-Sleep 2
}
Start-Sleep 10

Write-Host "`nERR lines in the last 10 minutes (expect none):"
docker compose logs crm-api messaging-api gateway --since 10m 2>$null | Select-String 'ERR' -CaseSensitive
Write-Host "`nDay 8 upgrade lines (expect three; none if it already ran before):"
docker compose logs crm-api --since 10m 2>$null | Select-String 'Day 8 upgrade'

$stamp = Get-Date -Format 'HHmmss'
try {
    Send-MailMessage -SmtpServer localhost -Port 3025 -From 'Grace Day8 <grace.day8@example.org>' `
        -To 'harbourline@growthdesk.local' -Subject "Valuation this week? ($stamp)" `
        -Body "Hi, this is Grace. We'd like to sell our 2-bed flat on Elm Road. Could someone come and value it one evening this week?`n`nThanks, Grace" `
        -WarningAction SilentlyContinue
    Write-Host "`nSent a test email to GreenMail (subject 'Valuation this week? ($stamp)'). Waiting 45 seconds for the IMAP reader and the AI..."
} catch { Write-Host "Could not send to GreenMail on localhost:3025: $($_.Exception.Message)" -ForegroundColor Yellow }
Start-Sleep 45

Write-Host "`nAI lines (expect 'AI ai labels' with AI on, or 'AI rules labels' with it off; any 'failed' line: paste it):"
docker compose logs crm-api --since 10m 2>$null | Select-String 'AI (ai|rules) labels|AI message analysis' | Select-Object -Last 8
Write-Host "`nNewest labelled customer messages:"
Sql 'SELECT w."Slug", left(coalesce(m."Subject" || '': '', '''') || m."Body", 45) AS message, m."AiCategory", m."AiUrgency", m."AiMood", m."AiBy" FROM crm.inbox_messages m JOIN crm.workspaces w ON w."Id" = m."WorkspaceId" WHERE m."Direction" = ''In'' AND m."AiAt" IS NOT NULL ORDER BY m."AiAt" DESC LIMIT 6;'
Write-Host 'Approval queue (expect a Pending draft for Grace when AI is on):'
Sql 'SELECT w."Slug", d."Status", d."Channel", left(d."Body", 70) AS draft, d."Model" FROM crm.reply_drafts d JOIN crm.workspaces w ON w."Id" = d."WorkspaceId" ORDER BY d."CreatedAt" DESC LIMIT 5;'
Write-Host 'Threads flagged for a person:'
Sql 'SELECT w."Slug", left(c."LastPreview", 50) AS thread, c."HumanReason" FROM crm.conversations c JOIN crm.workspaces w ON w."Id" = c."WorkspaceId" WHERE c."NeedsHuman" ORDER BY c."LastMessageAt" DESC LIMIT 5;'
$anon = try { (Invoke-WebRequest 'http://localhost:8090/api/crm/w/harbourline/ai' -UseBasicParsing).StatusCode } catch { [int]$_.Exception.Response.StatusCode }
Write-Host "`nAI status without signing in (expect 401): $anon"

Step 'Step 5: tests (expect 230 passed: 194 + 28 AI rule tests + 6 AI database tests + 2 queue alert tests)'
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
    Write-Host 'Steps 2 to 6 finished. Paste this whole output into the chat. Next: npm run dev in web, sign in as Ava in the built-in browser.' -ForegroundColor Green
}
