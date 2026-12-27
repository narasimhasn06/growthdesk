# Day 29: measures the agents' prompts with the real model and logs the scores (docs/improvement.md).
#   powershell -ExecutionPolicy Bypass -File .\scripts\measure-prompts.ps1 -What "Why the prompt changed"
# Only a prompt that differs from the log is asked: first as it was in the last commit, then as it is in this folder. Uses the AI
# settings in .env. The scores land in services\agents\app\evaluation\log.json: commit that file with the prompt.
#   -Base HEAD~1        when the change is already committed
#   -Accept "reason"    logs a score that is worse than before, or below 70, with your reason
param(
    [Parameter(Mandatory = $true)][string]$What,
    [string]$Base = 'HEAD',
    [string]$Accept = ''
)
$ErrorActionPreference = 'Continue'
Set-Location (Split-Path $PSScriptRoot -Parent)
function Fail($text) { Write-Host "STOPPED: $text" -ForegroundColor Red; exit 1 }

$folder = Join-Path (Get-Location) '.measure'
New-Item -ItemType Directory -Force $folder | Out-Null
$tar = Join-Path $folder 'old.tar'
git archive -o $tar $Base services/agents/app
if ($LASTEXITCODE -ne 0) { Fail "git archive failed for $Base." }

Write-Host 'Building the agents image...' -ForegroundColor Cyan
docker compose build -q agents-api
if ($LASTEXITCODE -ne 0) { Fail 'The image build failed.' }

$run = @('compose', 'run', '--rm', '--no-deps', '-T',
    '-v', "$(Join-Path (Get-Location) 'services\agents\app\evaluation'):/srv/app/evaluation",
    '-v', "${tar}:/old.tar:ro",
    'agents-api', 'python', '-m', 'app.evaluation.run', '--old', '/old.tar', '--what', $What)
if ($Accept) { $run += @('--accept', $Accept) }
docker @run
$code = $LASTEXITCODE
if ($code -eq 0) { Write-Host 'Every prompt is measured and logged.' -ForegroundColor Green }
else { Write-Host 'Not everything is logged: paste the lines from "To measure" down into the chat. Running it again goes on with the rest.' -ForegroundColor Yellow }
exit $code
