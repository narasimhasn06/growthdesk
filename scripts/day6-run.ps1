# GrowthDesk Day 6, Steps 2 to 5 in one go: .env values, migration, stack, live inbox checks, tests.
# Run from anywhere:  powershell -ExecutionPolicy Bypass -File .\scripts\day6-run.ps1
# Safe to run again: it skips the migration when it exists and only adds .env values that are missing.
$ErrorActionPreference = 'Continue'
Set-Location (Split-Path $PSScriptRoot -Parent)
function Step($text) { Write-Host "`n=== $text ===" -ForegroundColor Cyan }
function Fail($text) { Write-Host "STOPPED: $text" -ForegroundColor Red; exit 1 }
function Sql($query) { $query | docker compose exec -T postgres psql -U growthdesk -d growthdesk }
function SqlValue($query) { ($query | docker compose exec -T postgres psql -U growthdesk -d growthdesk -t -A | Select-Object -First 1).Trim() }
function EnvValue($name) {
    $line = Select-String -Path .env -Pattern "^$name=" | Select-Object -First 1
    if ($line) { return ($line.Line -split '=', 2)[1].Trim() } else { return '' }
}
function NewSecret() { -join ((1..40) | ForEach-Object { '0123456789abcdefghijklmnopqrstuvwxyz'[(Get-Random -Maximum 36)] }) }
function HexHmac($secret, [byte[]]$bytes) {
    $h = New-Object System.Security.Cryptography.HMACSHA256 (,[Text.Encoding]::UTF8.GetBytes($secret))
    return -join ($h.ComputeHash($bytes) | ForEach-Object { $_.ToString('x2') })
}

Step 'Step 2: .env values for Day 6'
foreach ($name in 'INTERNAL_API_KEY', 'TELEGRAM_WEBHOOK_SECRET') {
    if ((EnvValue $name) -eq '') {
        $existing = Select-String -Path .env -Pattern "^$name=" -Quiet
        if ($existing) { (Get-Content .env) -replace "^$name=.*", "$name=$(NewSecret)" | Set-Content .env -Encoding ASCII }
        else { Add-Content .env "$name=$(NewSecret)" -Encoding ASCII }
        Write-Host "Added $name (a random value) to .env"
    } else { Write-Host "$name already set" }
}
if ((EnvValue 'WHATSAPP_VERIFY_TOKEN') -eq '') {
    Add-Content .env "WHATSAPP_VERIFY_TOKEN=$(NewSecret)" -Encoding ASCII
    Write-Host 'Added WHATSAPP_VERIFY_TOKEN (a random value) to .env'
}
Write-Host 'Live sending stays off unless you set CHANNELS_LIVE_SEND=true or list your own phone/email in CHANNELS_TEST_RECIPIENTS.'

Step 'Step 3: migration Day6Inbox'
$migrations = 'services\crm\GrowthDesk.Crm.Api\Data\Migrations'
$existing = Get-ChildItem $migrations -Filter '*_Day6Inbox.cs' | Where-Object Name -notlike '*.Designer.cs'
if ($existing) {
    Write-Host "Already there: $($existing.Name)"
} else {
    $env:Jwt__SigningKey = 'design-time-only-signing-key-0123456789abcdef'
    $env:ConnectionStrings__Crm = 'Host=localhost;Port=5434;Database=growthdesk;Username=growthdesk;Password=unused'
    dotnet ef migrations add Day6Inbox -p services\crm\GrowthDesk.Crm.Api -o Data\Migrations
    $code = $LASTEXITCODE
    Remove-Item Env:Jwt__SigningKey, Env:ConnectionStrings__Crm -ErrorAction SilentlyContinue
    if ($code -ne 0) { Fail 'dotnet ef migrations add failed. Paste the lines above into the chat.' }
    $existing = Get-ChildItem $migrations -Filter '*_Day6Inbox.cs' | Where-Object Name -notlike '*.Designer.cs'
}
Write-Host 'What the migration does when applied (Up: expect AddColumn x5, AlterColumn on Body, CreateTable x4 (inbox_channels, conversations, inbox_messages, chat_sessions), no DropTable or DropColumn):'
$upOnly = (Get-Content $existing.FullName -Raw) -split 'protected override void Down', 2 | Select-Object -First 1
$upFile = Join-Path $env:TEMP 'day6-up.cs'
Set-Content $upFile $upOnly
Select-String -Path $upFile -Pattern 'migrationBuilder\.(CreateTable|DropTable|AddColumn|DropColumn|AlterColumn|DropIndex)' -Context 0, 1 |
    ForEach-Object { '  ' + $_.Line.Trim() + ' ' + ($_.Context.PostContext -join ' ').Trim() }

Step 'Step 4: stack'
docker compose up -d --build
if ($LASTEXITCODE -ne 0) { Fail 'docker compose up failed. Paste the lines above into the chat.' }
Write-Host 'Waiting for the gateway and the services...'
$ok = $false
foreach ($i in 1..45) {
    try { Invoke-RestMethod http://localhost:8090/health -TimeoutSec 3 | Out-Null; $ok = $true; break } catch { Start-Sleep 2 }
}
if (-not $ok) { Fail 'The gateway did not answer on http://localhost:8090/health within 90 seconds.' }
foreach ($i in 1..30) {
    if (docker compose logs crm-api --since 10m 2>$null | Select-String 'Day 6 upgrade|Now listening' -Quiet) { break }
    Start-Sleep 2
}
Start-Sleep 5

Write-Host "`nERR lines in the last 10 minutes (expect none):"
docker compose logs crm-api messaging-api gateway --since 10m 2>$null | Select-String 'ERR' -CaseSensitive
Write-Host "`nDay 6 upgrade lines (expect three; none if it already ran before):"
docker compose logs crm-api --since 10m 2>$null | Select-String 'Day 6 upgrade'
Write-Host "`nIMAP line (expect: reading harbourline@growthdesk.local on greenmail:3143):"
docker compose logs messaging-api --since 10m 2>$null | Select-String 'IMAP' | Select-Object -Last 2
Write-Host "`nInbox channels per workspace:"
Sql 'SELECT w."Slug", c."Channel", c."Address", c."Label" FROM crm.inbox_channels c JOIN crm.workspaces w ON w."Id" = c."WorkspaceId" ORDER BY 1, 2;'
Write-Host 'Demo conversations (expect harbourline 3, northpaw 2, falcon 3 before the live checks):'
Sql 'SELECT w."Slug", count(*) AS conversations, sum(c."Unread") AS unread FROM crm.conversations c JOIN crm.workspaces w ON w."Id" = c."WorkspaceId" GROUP BY 1 ORDER BY 1;'

Step 'Step 5: live inbox checks through the gateway'
$stamp = Get-Date -Format 'HHmmss'

# 5a. Email: send a mail into the local GreenMail mailbox; the IMAP reader files it within about 20 seconds.
try {
    Send-MailMessage -SmtpServer localhost -Port 3025 -From 'Aisha Rahman <aisha.rahman@example.org>' `
        -To 'harbourline@growthdesk.local' -Subject "Viewing on Thursday ($stamp)" `
        -Body "Hello, could we move the valuation to Thursday evening?`n`nThanks, Aisha" -WarningAction SilentlyContinue
    Write-Host "5a. Email sent to GreenMail (subject 'Viewing on Thursday ($stamp)')"
} catch { Write-Host "5a. Could not send to GreenMail on localhost:3025: $($_.Exception.Message)" -ForegroundColor Yellow }

# 5b. WhatsApp: a signed Meta payload from a new number to Falcon's WhatsApp address.
$secret = EnvValue 'WHATSAPP_APP_SECRET'
$waAccount = SqlValue 'SELECT c."Address" FROM crm.inbox_channels c JOIN crm.workspaces w ON w."Id" = c."WorkspaceId" WHERE w."Slug" = ''falcon'' AND c."Channel" = ''WhatsApp'';'
if ($secret -eq '') {
    Write-Host '5b. Skipped: WHATSAPP_APP_SECRET is empty in .env.' -ForegroundColor Yellow
} else {
    $ts = [DateTimeOffset]::UtcNow.ToUnixTimeSeconds()
    $payload = '{"object":"whatsapp_business_account","entry":[{"id":"demo","changes":[{"field":"messages","value":{"messaging_product":"whatsapp",' +
        '"metadata":{"phone_number_id":"' + $waAccount + '"},"contacts":[{"profile":{"name":"Hassan Day6"},"wa_id":"447700955' + $stamp.Substring(3) + '"}],' +
        '"messages":[{"from":"447700955' + $stamp.Substring(3) + '","id":"wamid.day6' + $stamp + '","timestamp":"' + $ts + '","type":"text","text":{"body":"Hi, are there places left in the Saturday class?"}}]}}]}]}'
    $bytes = [Text.Encoding]::UTF8.GetBytes($payload)
    $sig = 'sha256=' + (HexHmac $secret $bytes)
    try {
        Invoke-WebRequest http://localhost:8090/api/channels/hooks/whatsapp -Method Post -Body $bytes -ContentType 'application/json' `
            -Headers @{ 'X-Hub-Signature-256' = $sig } -UseBasicParsing | Out-Null
        Write-Host '5b. Signed WhatsApp webhook accepted (200)'
        $bad = try { (Invoke-WebRequest http://localhost:8090/api/channels/hooks/whatsapp -Method Post -Body $bytes -ContentType 'application/json' `
            -Headers @{ 'X-Hub-Signature-256' = 'sha256=00' } -UseBasicParsing).StatusCode } catch { [int]$_.Exception.Response.StatusCode }
        Write-Host "    Same payload with a wrong signature: $bad (expect 401)"
    } catch { Write-Host "5b. WhatsApp webhook failed: $($_.Exception.Message)" -ForegroundColor Yellow }
}

# 5c. Telegram: an update with the secret token, to Falcon's bot.
$tg = EnvValue 'TELEGRAM_WEBHOOK_SECRET'
$n = [int]$stamp   # no leading zero in JSON numbers
$update = '{"update_id":' + $n + ',"message":{"message_id":' + $n + ',"date":' + [DateTimeOffset]::UtcNow.ToUnixTimeSeconds() +
    ',"chat":{"id":7000' + $stamp + ',"type":"private"},"from":{"id":7000' + $stamp + ',"first_name":"Tariq","last_name":"Day6"},"text":"Hello from Telegram"}}'
try {
    Invoke-WebRequest http://localhost:8090/api/channels/hooks/telegram -Method Post -Body ([Text.Encoding]::UTF8.GetBytes($update)) `
        -ContentType 'application/json' -Headers @{ 'X-Telegram-Bot-Api-Secret-Token' = $tg } -UseBasicParsing | Out-Null
    Write-Host '5c. Telegram webhook accepted (200)'
} catch { Write-Host "5c. Telegram webhook failed: $($_.Exception.Message)" -ForegroundColor Yellow }

# 5d. The internal endpoints are not reachable through the gateway.
$internal = try { (Invoke-WebRequest http://localhost:8090/internal/inbox/inbound -Method Post -Body '{}' -ContentType 'application/json' -UseBasicParsing).StatusCode } catch { [int]$_.Exception.Response.StatusCode }
Write-Host "5d. /internal through the gateway: $internal (expect 401 or 404: the gateway has no route to it)"

Write-Host 'Waiting 30 seconds for the IMAP reader...'
Start-Sleep 30
Write-Host "`nNewest inbound messages (expect Aisha's email, Hassan Day6's WhatsApp and Tariq Day6's Telegram near the top):"
Sql 'SELECT w."Slug", m."Channel", m."By", left(coalesce(m."Subject" || '': '', '''') || m."Body", 60) AS message, m."At" FROM crm.inbox_messages m JOIN crm.workspaces w ON w."Id" = m."WorkspaceId" WHERE m."Direction" = ''In'' ORDER BY m."At" DESC LIMIT 6;'
$key = SqlValue 'SELECT c."Address" FROM crm.inbox_channels c JOIN crm.workspaces w ON w."Id" = c."WorkspaceId" WHERE w."Slug" = ''harbourline'' AND c."Channel" = ''WebChat'';'
Write-Host "`nChat widget demo (Step 7): http://localhost:5174/chat-demo.html?ws=harbourline&key=$key" -ForegroundColor Green

Step 'Step 6: tests (expect 183 passed)'
$pg = EnvValue 'POSTGRES_PASSWORD'
$env:TEST_DB = "Host=localhost;Port=5434;Database=growthdesk_test;Username=growthdesk;Password=$pg;SSL Mode=Disable"
dotnet test GrowthDesk.slnx
$testCode = $LASTEXITCODE
Remove-Item Env:TEST_DB -ErrorAction SilentlyContinue

Step 'Done'
if ($testCode -ne 0) { Write-Host 'Some tests failed: paste the failures into the chat.' -ForegroundColor Yellow }
else { Write-Host 'Steps 2 to 6 finished. Paste this whole output into the chat.' -ForegroundColor Green }
