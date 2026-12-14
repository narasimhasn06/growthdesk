# Day 1: copy the reusable ClaimsDesk parts into GrowthDesk and rename them.
# Run once from the growthdesk folder. It only writes inside growthdesk.
$ErrorActionPreference = 'Stop'
$src = 'D:\ws\Projects\portfolio-build\claimsdesk'
$dst = 'D:\ws\Projects\portfolio-build\growthdesk'

$copies = [ordered]@{
  'shared\ClaimsDesk.Shared'                            = 'shared\GrowthDesk.Shared'
  'gateway\ClaimsDesk.Gateway'                          = 'gateway\GrowthDesk.Gateway'
  'services\notifications\ClaimsDesk.Notifications.Api' = 'services\messaging\GrowthDesk.Messaging.Api'
  'tests\ClaimsDesk.Tests'                              = 'tests\GrowthDesk.Tests'
  'tests\ClaimsDesk.Notifications.Tests'                = 'tests\GrowthDesk.Messaging.Tests'
  'web'                                                 = 'web'
}
$skipDirs  = 'bin','obj','node_modules','dist','test-results','playwright-report','Migrations','e2e','.vscode'
$skipFiles = '*.user','.env','.env.*','*.local'

foreach ($from in $copies.Keys) {
  $to = Join-Path $dst $copies[$from]
  if (Test-Path $to) { throw "$to already exists. Delete it first to re-run the copy." }
  robocopy (Join-Path $src $from) $to /E /XD $skipDirs /XF $skipFiles /NFL /NDL /NJH /NJS /NP | Out-Null
  if ($LASTEXITCODE -ge 8) { throw "robocopy failed for $from (exit $LASTEXITCODE)" }
}

# File names: ClaimsDesk.Gateway.csproj -> GrowthDesk.Gateway.csproj, and so on
Get-ChildItem $dst -Recurse -File | Where-Object { $_.Name -clike '*ClaimsDesk*' -and $_.FullName -notlike '*\docs\*' } |
  ForEach-Object { Rename-Item $_.FullName ($_.Name.Replace('ClaimsDesk.Notifications', 'GrowthDesk.Messaging').Replace('ClaimsDesk', 'GrowthDesk')) }
Get-ChildItem $dst -Recurse -File -Filter 'NotificationsDb.cs' | Rename-Item -NewName 'MessagingDb.cs'

# Text: exact, case-sensitive replacements, applied in this order.
# A list of pairs, not a hashtable: hashtable keys ignore case, so 'ClaimsDesk' and 'claimsdesk' would clash.
$pairs = @(
  @('ClaimsDesk.Notifications', 'GrowthDesk.Messaging'),
  @('services/notifications/',  'services/messaging/'),
  @('services\notifications\',  'services\messaging\'),
  @('NotificationsDb',          'MessagingDb'),
  @('ClaimsDesk',               'GrowthDesk'),
  @('claimsdesk',               'growthdesk'),
  @('Summit Billing Partners',  'Harbourline, Northpaw, Falcon'),
  @('summitbilling.test',       'growthdesk.test'),
  @('Biller',                   'Agent'),
  @('biller',                   'agent'),
  @('cd-theme',                 'gd-theme')
)
$textExt = '.cs','.csproj','.json','.ts','.tsx','.js','.html','.css','.md','.svg','.yaml','.yml'
$utf8 = New-Object System.Text.UTF8Encoding $false
$newId = [System.Text.RegularExpressions.MatchEvaluator] { "<UserSecretsId>$([guid]::NewGuid())</UserSecretsId>" }

foreach ($folder in $copies.Values) {
  Get-ChildItem (Join-Path $dst $folder) -Recurse -File |
    Where-Object { (($textExt -contains $_.Extension) -or $_.Name -eq 'Dockerfile') -and $_.Name -ne 'package-lock.json' } |
    ForEach-Object {
      $old = [IO.File]::ReadAllText($_.FullName)
      $new = $old
      foreach ($p in $pairs) { $new = $new.Replace($p[0], $p[1]) }
      $new = [regex]::Replace($new, '<UserSecretsId>[^<]+</UserSecretsId>', $newId)
      if ($new -ne $old) { [IO.File]::WriteAllText($_.FullName, $new, $utf8) }
    }
}
Write-Host 'Copied and renamed. Next: Step 3.'