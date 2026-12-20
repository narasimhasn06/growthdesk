# GrowthDesk Day 20, Steps 1 to 6 in one go: build, migration Day20Wholesale, stack, a signed local check (a rep with a
# code, then an order that uses the code and earns the rep 10%), tests, web lint and build.
# Run from anywhere:  powershell -ExecutionPolicy Bypass -File .\scripts\day20-run.ps1
# Safe to run again: it skips the migration when it exists. Wholesale accounts, reorders and QR codes are tried on the page (Step 7).
$ErrorActionPreference = 'Continue'
Set-Location (Split-Path $PSScriptRoot -Parent)
function Step($text) { Write-Host "`n=== $text ===" -ForegroundColor Cyan }
function Fail($text) { Write-Host "STOPPED: $text" -ForegroundColor Red; exit 1 }
function Sql($query) { $query | docker compose exec -T postgres psql -U growthdesk -d growthdesk }
function EnvValue($name) {
    $line = Select-String -Path .env -Pattern "^$name=" | Select-Object -First 1
    if ($line) { return ($line.Line -split '=', 2)[1].Trim() } else { return '' }
}

Step 'Step 1: build (expect 0 errors; the warnings are listed for the tidy-up)'
$buildLog = dotnet build GrowthDesk.slnx -v q -nologo 2>&1
$buildCode = $LASTEXITCODE
$buildLog | Select-String ' error ' | ForEach-Object { $_.Line }
Write-Host "`nWarnings (each once):"
$buildLog | Select-String ' warning ' | ForEach-Object { ($_.Line -replace '^\s*', '') -replace ' \[.*\]$', '' } | Sort-Object -Unique
if ($buildCode -ne 0) { Fail 'The build failed. Paste the error lines (CS....) into the chat.' }

Step 'Step 2: migration Day20Wholesale'
$migrations = 'services\crm\GrowthDesk.Crm.Api\Data\Migrations'
$existing = Get-ChildItem $migrations -Filter '*_Day20Wholesale.cs' | Where-Object Name -notlike '*.Designer.cs'
if ($existing) {
    Write-Host "Already there: $($existing.Name)"
} else {
    $env:Jwt__SigningKey = 'design-time-only-signing-key-0123456789abcdef'
    $env:ConnectionStrings__Crm = 'Host=localhost;Port=5434;Database=growthdesk;Username=growthdesk;Password=unused'
    dotnet ef migrations add Day20Wholesale -p services\crm\GrowthDesk.Crm.Api -o Data\Migrations
    $code = $LASTEXITCODE
    Remove-Item Env:Jwt__SigningKey, Env:ConnectionStrings__Crm -ErrorAction SilentlyContinue
    if ($code -ne 0) { Fail 'dotnet ef migrations add failed. Paste the lines above into the chat.' }
    $existing = Get-ChildItem $migrations -Filter '*_Day20Wholesale.cs' | Where-Object Name -notlike '*.Designer.cs'
}
Write-Host 'What the migration does (Up: expect CreateTable x3: sales_reps, commissions, wholesale_accounts, and their indexes;'
Write-Host '  nothing dropped or altered):'
$upOnly = (Get-Content $existing.FullName -Raw) -split 'protected override void Down', 2 | Select-Object -First 1
$upFile = Join-Path $env:TEMP 'day20-up.cs'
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
Write-Host "`nNew tables (expect 3 rows: commissions, sales_reps, wholesale_accounts):"
Sql "SELECT table_name FROM information_schema.tables WHERE table_schema = 'crm' AND table_name IN ('sales_reps','commissions','wholesale_accounts') ORDER BY 1;"

Step 'Step 4: a rep at 10%, then an order of 50.00 that uses the code (expect Queued, then Done; the note ends "commission D20-... 5.00 USD (code D20-...)")'
$secret = EnvValue 'SHOPIFY_WEBHOOK_SECRET'
if (-not $secret) { Fail 'SHOPIFY_WEBHOOK_SECRET is empty in .env: run scripts\day17-run.ps1 once, or set it, then run this again.' }
$shop = (EnvValue 'SHOPIFY_STORE_DOMAIN'); if (-not $shop) { $shop = 'northpaw-treats-demo.myshopify.com' }
$orderId = 6000000000000 + (Get-Random -Minimum 1 -Maximum 999999999)
$repCode = "D20-$($orderId % 100000)"
$now = (Get-Date).ToUniversalTime().ToString('yyyy-MM-ddTHH:mm:ssZ')
Write-Host "  a rep with code $repCode at 10%:"
Sql "INSERT INTO crm.sales_reps (""Id"", ""WorkspaceId"", ""Name"", ""Email"", ""Code"", ""CommissionPercent"", ""Active"", ""Sample"", ""CreatedAt"") SELECT gen_random_uuid(), w.""Id"", 'Day 20 Script', NULL, '$repCode', 10, true, false, now() FROM crm.workspaces w WHERE w.""Slug"" = 'northpaw';"
$order = '{"id":' + $orderId + ',"name":"#D20-' + ($orderId % 1000) + '","email":"day20.check@example.com","currency":"USD",' +
    '"created_at":"' + $now + '","updated_at":"' + $now + '","subtotal_price":"50.00","total_discounts":"0.00","total_price":"50.00",' +
    '"financial_status":"paid","test":true,"discount_codes":[{"code":"' + $repCode.ToLower() + '","amount":"0.00","type":"percentage"}],' +
    '"line_items":[{"id":' + ($orderId + 1) + ',"title":"Day 20 Check Box","quantity":1,"current_quantity":1,"price":"50.00"}],"refunds":[],' +
    '"customer":{"id":' + ($orderId + 3) + ',"email":"day20.check@example.com","first_name":"Day20","last_name":"Check"}}'
$hmac = New-Object System.Security.Cryptography.HMACSHA256
$hmac.Key = [Text.Encoding]::UTF8.GetBytes($secret)
$bytes = [Text.Encoding]::UTF8.GetBytes($order)
$delivery = [guid]::NewGuid().ToString()
$headers = @{ 'X-Shopify-Topic' = 'orders/create'; 'X-Shopify-Shop-Domain' = $shop; 'X-Shopify-Webhook-Id' = $delivery;
    'X-Shopify-Hmac-Sha256' = [Convert]::ToBase64String($hmac.ComputeHash($bytes)) }
try {
    $r = Invoke-WebRequest 'http://localhost:8090/api/hooks/shopify/northpaw' -Method Post -Body $bytes -ContentType 'application/json' -Headers $headers -UseBasicParsing
    Write-Host "  orders/create: $($r.StatusCode) $($r.Content)"
} catch { Write-Host "  orders/create: $([int]$_.Exception.Response.StatusCode)" }
Start-Sleep 5
Write-Host "`nThe delivery after the worker's pass:"
Sql "SELECT ""Topic"", ""Status"", ""Note"" FROM crm.commerce_events WHERE ""DeliveryId"" = '$delivery';"
Write-Host "The commission (expect Pending, Basis 50.00, Amount 5.00):"
Sql "SELECT c.""Via"", c.""Status"", c.""Basis"", c.""Amount"", c.""Currency"" FROM crm.commissions c JOIN crm.sales_reps r ON r.""Id"" = c.""RepId"" WHERE r.""Code"" = '$repCode';"

Step 'Step 5: tests (expect 486 passed: 470 + 13 wholesale rule tests + 3 wholesale tests)'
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
$webCode = $LASTEXITCODE
Pop-Location

Step 'Done'
if ($testCode -ne 0) { Write-Host 'Some tests failed: paste the failures into the chat.' -ForegroundColor Yellow }
if ($lintCode -ne 0 -or $webCode -ne 0) { Write-Host 'The web lint or build failed: paste the lines above into the chat.' -ForegroundColor Yellow }
if ($testCode -eq 0 -and $lintCode -eq 0 -and $webCode -eq 0) {
    Write-Host 'Steps 1 to 6 finished. Paste this whole output into the chat. Next: the screen checks on the Wholesale and Reps tabs (Step 7).' -ForegroundColor Green
}
