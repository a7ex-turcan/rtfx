<#
  Prints the models an agent offers from the runner's cached catalog (models.json for copilot,
  models.agy.json for agy, models.claude.json for claude). When missing or older than -MaxAgeDays
  it asks the runner to refresh it first. -Refresh asks regardless of age.

    pwsh -NoProfile -File client\models.ps1
    pwsh -NoProfile -File client\models.ps1 -Agent agy
    pwsh -NoProfile -File client\models.ps1 -Agent claude -Refresh
#>
param(
  [ValidateSet('copilot', 'claude', 'agy')][string]$Agent = 'copilot',
  [switch]$Refresh,
  [double]$MaxAgeDays = 7,
  [double]$TimeoutMin = 12
)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'lib.ps1')
$config = Get-RtfxClientConfig

$suffix = if ($Agent -eq 'copilot') { '' } else { ".$Agent" }
$modelsRemote = "models$suffix.json"
$statusRemote = "models$suffix.status.json"
$requestRemote = "models$suffix.request"
$file = Join-Path $config.cache $modelsRemote

$models = Read-RunnerJson $config $modelsRemote $file
$stale = -not $models -or -not $models.fetchedAt -or ([DateTime]::UtcNow - (ConvertTo-UtcTime $models.fetchedAt)).TotalDays -gt $MaxAgeDays
if ($Refresh -or $stale) {
  $before = Read-RunnerJson $config $statusRemote
  $beforeStamp = if ($before) { "$($before.state) $($before.finishedAt)" } else { '' }
  Send-RunnerMarker $config $requestRemote "$(Get-UtcStamp) requested from $env:COMPUTERNAME"
  $until = [DateTime]::UtcNow.AddMinutes($TimeoutMin)
  $status = $null
  while ([DateTime]::UtcNow -lt $until) {
    Start-Sleep -Seconds 5
    $status = Read-RunnerJson $config $statusRemote
    if ($status -and $status.state -in @('done', 'failed') -and "$($status.state) $($status.finishedAt)" -ne $beforeStamp) { break }
  }
  if (-not $status -or $status.state -notin @('done', 'failed') -or "$($status.state) $($status.finishedAt)" -eq $beforeStamp) { throw "the runner did not refresh the $Agent model list within $TimeoutMin minutes; is it running?" }
  if ($status.state -eq 'failed') { throw "the runner could not refresh the $Agent model list: $($status.error)" }
  $models = Read-RunnerJson $config $modelsRemote $file
  if (-not $models) { throw "the runner says the $Agent model list is refreshed, but $modelsRemote is not there" }
}
$models | ConvertTo-Json -Depth 8
