# GrowthDesk Day 18, Steps 1 to 6 in one go: build, migration Day18AdminApi, stack, a signed local stock webhook
# (a product, then its stock falling to 4), tests, web lint and build.
# Run from anywhere:  powershell -ExecutionPolicy Bypass -File .\scripts\day18-run.ps1
# Safe to run again: it skips the migration when it exists. The Admin API itself is tried from the Commerce page (Step 8).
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

Step 'Step 2: migration Day18AdminApi'
$migrations = 'services\crm\GrowthDesk.Crm.Api\Data\Migrations'
$existing = Get-ChildItem $migrations -Filter '*_Day18AdminApi.cs' | Where-Object Name -notlike '*.Designer.cs'
if ($existing) {
    Write-Host "Already there: $($existing.Name)"
} else {
    $env:Jwt__SigningKey = 'design-time-only-signing-key-0123456789abcdef'
    $env:ConnectionStrings__Crm = 'Host=localhost;Port=5434;Database=growthdesk;Username=growthdesk;Password=unused'
    dotnet ef migrations add Day18AdminApi -p services\crm\GrowthDesk.Crm.Api -o Data\Migrations
    $code = $LASTEXITCODE
    Remove-Item Env:Jwt__SigningKey, Env:ConnectionStrings__Crm -ErrorAction SilentlyContinue
    if ($code -ne 0) { Fail 'dotnet ef migrations add failed. Paste the lines above into the chat.' }
    $existing = Get-ChildItem $migrations -Filter '*_Day18AdminApi.cs' | Where-Object Name -notlike '*.Designer.cs'
}
Write-Host 'What the migration does (Up: expect AddColumn x9: workspaces LowStockAt, ShopCurrency, ShopLocationId, ShopLocationName,'
Write-Host '  ShopLocations, ShopName, ShopSyncedAt; product_variants InventoryUpdatedAt; order_lines CurrentQuantity; one CreateIndex;'
Write-Host '  nothing dropped or altered):'
$upOnly = (Get-Content $existing.FullName -Raw) -split 'protected override void Down', 2 | Select-Object -First 1
$upFile = Join-Path $env:TEMP 'day18-up.cs'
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
Write-Host "`nNew columns (expect 9 rows):"
Sql "SELECT table_name, column_name FROM information_schema.columns WHERE table_schema = 'crm' AND ((table_name = 'workspaces' AND column_name IN ('ShopName','ShopCurrency','ShopLocationId','ShopLocationName','ShopLocations','ShopSyncedAt','LowStockAt')) OR (table_name = 'product_variants' AND column_name = 'InventoryUpdatedAt') OR (table_name = 'order_lines' AND column_name = 'CurrentQuantity')) ORDER BY 1, 2;"
$clientId = EnvValue 'SHOPIFY_CLIENT_ID'
if ($clientId) { Write-Host "`nSHOPIFY_CLIENT_ID is set in .env: the Commerce page will show 'Admin API Connected'." }
else { Write-Host "`nSHOPIFY_CLIENT_ID is empty in .env: the Commerce page will show 'Admin API Not set up' until you add the app's credentials (Step 7)." -ForegroundColor Yellow }

Step 'Step 4: a signed stock webhook through the gateway (expect Queued twice, then Done twice; the second note says 12 to 4, low on stock)'
$secret = EnvValue 'SHOPIFY_WEBHOOK_SECRET'
if (-not $secret) { Fail 'SHOPIFY_WEBHOOK_SECRET is empty in .env: run scripts\day17-run.ps1 once, or set it, then run this again.' }
$shop = (EnvValue 'SHOPIFY_STORE_DOMAIN'); if (-not $shop) { $shop = 'northpaw-treats-demo.myshopify.com' }
$productId = 3000000000000 + (Get-Random -Minimum 1 -Maximum 999999999)
$itemId = $productId + 500
$then = (Get-Date).ToUniversalTime().AddMinutes(-5).ToString('yyyy-MM-ddTHH:mm:ssZ')
$now = (Get-Date).ToUniversalTime().ToString('yyyy-MM-ddTHH:mm:ssZ')
$product = '{"id":' + $productId + ',"title":"Day 18 Check Chews","status":"active","tags":"dog","updated_at":"' + $then + '",' +
    '"variants":[{"id":' + ($productId + 1) + ',"title":"Default Title","sku":"NP-D18","price":"9.99","inventory_quantity":12,"inventory_item_id":' + $itemId + '}]}'
$level = '{"inventory_item_id":' + $itemId + ',"available":4,"updated_at":"' + $now + '"}'
$hmac = New-Object System.Security.Cryptography.HMACSHA256
$hmac.Key = [Text.Encoding]::UTF8.GetBytes($secret)
$deliveries = @()
function Hook($topic, $body) {
    $bytes = [Text.Encoding]::UTF8.GetBytes($body)
    $delivery = [guid]::NewGuid().ToString()
    $script:deliveries += $delivery
    $headers = @{ 'X-Shopify-Topic' = $topic; 'X-Shopify-Shop-Domain' = $shop; 'X-Shopify-Webhook-Id' = $delivery;
        'X-Shopify-Hmac-Sha256' = [Convert]::ToBase64String($hmac.ComputeHash($bytes)) }
    try {
        $r = Invoke-WebRequest 'http://localhost:8090/api/hooks/shopify/northpaw' -Method Post -Body $bytes -ContentType 'application/json' -Headers $headers -UseBasicParsing
        return "$($r.StatusCode) $($r.Content)"
    } catch { return "$([int]$_.Exception.Response.StatusCode)" }
}
Write-Host "  products/update:         $(Hook 'products/update' $product)"
Start-Sleep 3
Write-Host "  inventory_levels/update: $(Hook 'inventory_levels/update' $level)"
Start-Sleep 5
Write-Host "`nThe deliveries after the worker's pass:"
Sql "SELECT ""Topic"", ""Status"", ""Note"" FROM crm.commerce_events WHERE ""DeliveryId"" IN ('$($deliveries -join "','")') ORDER BY ""ReceivedAt"";"

Step 'Step 5: tests (expect 455 passed: 433 + 18 Admin API rule tests + 4 Admin API tests)'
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
    Write-Host 'Steps 1 to 6 finished. Paste this whole output into the chat. Next: the Dev Dashboard app (Step 7) and the screen checks (Step 8).' -ForegroundColor Green
}
