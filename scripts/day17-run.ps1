# GrowthDesk Day 17, Steps 1 to 7 in one go: build, migration Day17Commerce, a local signing secret if .env has none,
# stack, a signed local webhook (stored once, applied by the worker), tests, web lint and build.
# Run from anywhere:  powershell -ExecutionPolicy Bypass -File .\scripts\day17-run.ps1
# Safe to run again: it skips the migration when it exists and keeps the secret already in .env.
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

Step 'Step 2: migration Day17Commerce'
$migrations = 'services\crm\GrowthDesk.Crm.Api\Data\Migrations'
$existing = Get-ChildItem $migrations -Filter '*_Day17Commerce.cs' | Where-Object Name -notlike '*.Designer.cs'
if ($existing) {
    Write-Host "Already there: $($existing.Name)"
} else {
    $env:Jwt__SigningKey = 'design-time-only-signing-key-0123456789abcdef'
    $env:ConnectionStrings__Crm = 'Host=localhost;Port=5434;Database=growthdesk;Username=growthdesk;Password=unused'
    dotnet ef migrations add Day17Commerce -p services\crm\GrowthDesk.Crm.Api -o Data\Migrations
    $code = $LASTEXITCODE
    Remove-Item Env:Jwt__SigningKey, Env:ConnectionStrings__Crm -ErrorAction SilentlyContinue
    if ($code -ne 0) { Fail 'dotnet ef migrations add failed. Paste the lines above into the chat.' }
    $existing = Get-ChildItem $migrations -Filter '*_Day17Commerce.cs' | Where-Object Name -notlike '*.Designer.cs'
}
Write-Host 'What the migration does (Up: expect AddColumn x2 on workspaces: CommerceSetUpAt, ShopDomain; CreateTable x5:'
Write-Host '  commerce_events, orders, products, order_lines, product_variants; nothing dropped or altered):'
$upOnly = (Get-Content $existing.FullName -Raw) -split 'protected override void Down', 2 | Select-Object -First 1
$upFile = Join-Path $env:TEMP 'day17-up.cs'
Set-Content $upFile $upOnly
Select-String -Path $upFile -Pattern 'migrationBuilder\.(CreateTable|DropTable|AddColumn|DropColumn|AlterColumn|DropIndex|RenameColumn)' -Context 0, 2 |
    ForEach-Object { '  ' + $_.Line.Trim() + ' ' + ($_.Context.PostContext -join ' ').Trim() }

Step 'Step 3: a signing secret for the local check'
$secret = EnvValue 'SHOPIFY_WEBHOOK_SECRET'
if ($secret) {
    Write-Host 'SHOPIFY_WEBHOOK_SECRET is already in .env (kept as it is).'
} else {
    $bytes = New-Object byte[] 24
    [System.Security.Cryptography.RandomNumberGenerator]::Create().GetBytes($bytes)
    $secret = 'local-only-' + ([Convert]::ToBase64String($bytes) -replace '[+/=]', '')
    $envText = Get-Content .env -Raw
    if ($envText -match '(?m)^SHOPIFY_WEBHOOK_SECRET=') {
        $envText = $envText -replace '(?m)^SHOPIFY_WEBHOOK_SECRET=.*$', "SHOPIFY_WEBHOOK_SECRET=$secret"
    } else {
        $envText = $envText.TrimEnd() + "`r`nSHOPIFY_WEBHOOK_SECRET=$secret`r`n"
    }
    Set-Content .env $envText -NoNewline
    Write-Host 'Added a local-only SHOPIFY_WEBHOOK_SECRET to .env (not printed). The store''s real secret goes on Render (Step 9).'
}

Step 'Step 4: stack'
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
Write-Host "`nNew tables (expect 5 rows):"
Sql "SELECT table_name FROM information_schema.tables WHERE table_schema = 'crm' AND table_name IN ('commerce_events','orders','order_lines','products','product_variants') ORDER BY 1;"
Write-Host "`nStores (expect northpaw with its myshopify.com address, the others empty):"
Sql "SELECT ""Slug"", ""ShopDomain"" FROM crm.workspaces ORDER BY ""Slug"";"

Step 'Step 5: a signed webhook through the gateway (expect 401, then Queued, then Duplicate, then Done)'
$shop = (EnvValue 'SHOPIFY_STORE_DOMAIN'); if (-not $shop) { $shop = 'northpaw-treats-demo.myshopify.com' }
$orderId = 4000000000000 + (Get-Random -Minimum 1 -Maximum 999999999)
$now = (Get-Date).ToUniversalTime().ToString('yyyy-MM-ddTHH:mm:ssZ')
$body = '{"id":' + $orderId + ',"name":"#L' + ($orderId % 10000) + '","email":"day17.check@example.com","currency":"USD",' +
    '"created_at":"' + $now + '","updated_at":"' + $now + '","subtotal_price":"25.98","total_discounts":"0.00","total_price":"25.98",' +
    '"financial_status":"paid","fulfillment_status":null,"cancelled_at":null,"test":true,"discount_codes":[],"refunds":[],' +
    '"line_items":[{"id":' + ($orderId + 1) + ',"product_id":9100000001,"variant_id":9200000011,"sku":"NP-SAL-200","title":"Salmon Crunch Bites","quantity":2,"price":"12.99"}],' +
    '"customer":{"id":' + ($orderId + 2) + ',"email":"day17.check@example.com","first_name":"Day","last_name":"Seventeen"}}'
$bodyBytes = [Text.Encoding]::UTF8.GetBytes($body)
$hmac = New-Object System.Security.Cryptography.HMACSHA256
$hmac.Key = [Text.Encoding]::UTF8.GetBytes($secret)
$signature = [Convert]::ToBase64String($hmac.ComputeHash($bodyBytes))
$delivery = [guid]::NewGuid().ToString()
function Hook($sig) {
    $headers = @{ 'X-Shopify-Topic' = 'orders/create'; 'X-Shopify-Shop-Domain' = $shop; 'X-Shopify-Webhook-Id' = $delivery }
    if ($sig) { $headers['X-Shopify-Hmac-Sha256'] = $sig }
    try {
        $r = Invoke-WebRequest 'http://localhost:8090/api/hooks/shopify/northpaw' -Method Post -Body $bodyBytes -ContentType 'application/json' -Headers $headers -UseBasicParsing
        return "$($r.StatusCode) $($r.Content)"
    } catch { return "$([int]$_.Exception.Response.StatusCode)" }
}
Write-Host "  unsigned:      $(Hook $null)"
Write-Host "  signed:        $(Hook $signature)"
Write-Host "  same delivery: $(Hook $signature)"
Start-Sleep 5
Write-Host "`nThe delivery after the worker's pass (expect Done, 1 attempt, a note naming the order):"
Sql "SELECT ""Status"", ""Attempts"", ""Note"" FROM crm.commerce_events WHERE ""DeliveryId"" = '$delivery';"

Step 'Step 6: tests (expect 433 passed: 409 + 17 commerce rule tests + 7 commerce tests)'
$pg = EnvValue 'POSTGRES_PASSWORD'
$env:TEST_DB = "Host=localhost;Port=5434;Database=growthdesk_test;Username=growthdesk;Password=$pg;SSL Mode=Disable"
dotnet test GrowthDesk.slnx
$testCode = $LASTEXITCODE
Remove-Item Env:TEST_DB -ErrorAction SilentlyContinue

Step 'Step 7: web lint and build (expect 0 warnings, 0 errors, then "built in")'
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
    Write-Host 'Steps 1 to 7 finished. Paste this whole output into the chat. Next: npm run dev and the screen checks (Step 8).' -ForegroundColor Green
}
