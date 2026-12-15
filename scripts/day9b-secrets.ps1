# Day 9 Part B: makes the production secrets for Render and Vercel and writes them to deploy\secrets.local.txt
# (git-ignored). Paste each value into Render/Vercel, store the file in your password manager, then delete it.
# Run from the growthdesk folder:  powershell -ExecutionPolicy Bypass -File scripts\day9b-secrets.ps1
$ErrorActionPreference = 'Stop'
$out = Join-Path $PSScriptRoot '..\deploy\secrets.local.txt'
if (Test-Path $out) { throw "deploy\secrets.local.txt already exists. Delete it first if you really want new values." }

function New-Random([int]$bytes) {
    $b = New-Object byte[] $bytes
    [System.Security.Cryptography.RandomNumberGenerator]::Create().GetBytes($b)
    return $b
}
function New-Base64([int]$bytes) { [Convert]::ToBase64String((New-Random $bytes)) }
function New-Hex([int]$bytes) { -join ((New-Random $bytes) | ForEach-Object { $_.ToString('x2') }) }
# Identity wants 12+ characters with upper, lower, digit and a symbol; letters and digits only otherwise,
# so the value survives PowerShell, Render and Vercel without quoting
function New-Password {
    $chars = 'ABCDEFGHJKLMNPQRSTUVWXYZabcdefghijkmnopqrstuvwxyz23456789'
    $body = -join ((New-Random 18) | ForEach-Object { $chars[$_ % $chars.Length] })
    return "Gd-$body-7x"
}

$lines = @(
    "# GrowthDesk production secrets, made $(Get-Date -Format 'yyyy-MM-dd HH:mm'). Never commit this file.",
    "",
    "# Render (growthdesk-api)",
    "Jwt__SigningKey=$(New-Base64 48)",
    "Internal__Key=$(New-Hex 32)",
    "Seed__DefaultPassword=$(New-Password)",
    "Seed__DemoViewerPassword=$(New-Password)",
    "",
    "# Vercel (growthdesk web) - VITE_DEMO_PASSWORD must equal Seed__DemoViewerPassword above",
    "VITE_DEMO_EMAIL=demo@growthdesk.test"
)
$demo = ($lines | Where-Object { $_ -like 'Seed__DemoViewerPassword=*' }) -replace '^Seed__DemoViewerPassword=', ''
$lines += "VITE_DEMO_PASSWORD=$demo"
Set-Content -Path $out -Value $lines -Encoding UTF8
Write-Host "Written: deploy\secrets.local.txt (git-ignored). Values are not shown here on purpose."
