<#
  Stands in for Antigravity CLI (`agy`) in tests/smoke.ps1. Takes the same arguments and prints
  the same stream-json NDJSON events as `agy -p ... --output-format stream-json`.
    models               print tab-separated model catalog and exit 0
    FAKE:args            report arguments and the parsed --settings JSON
    FAKE:fail            write to stderr and exit 4
    FAKE:write           commit one file, leave another uncommitted, report identity & git push exit
  Otherwise reports the first line of README.md in its working directory.
#>
if ($args.Count -ge 1 -and $args[0] -eq 'models') {
  'Fetching available models...'
  "gemini-4-neon-high`tGemini Neon (High)"
  "gemini-helium-low`tGemini Helium (Low)"
  exit 0
}

$options = @{}
for ($i = 0; $i -lt $args.Count; $i++) {
  if ($args[$i] -in @('-p', '--model', '--effort', '--settings')) { $options[$args[$i]] = $args[$i + 1]; $i++ }
}
$prompt = [string]$options['-p']
$model = if ($options['--model']) { $options['--model'] } else { 'gemini-4-neon-high' }
$briefFile = if ($prompt -match 'file (\S+\.md) in your working directory') { $Matches[1] } else { $null }
$brief = if ($briefFile -and (Test-Path -LiteralPath $briefFile)) { Get-Content -LiteralPath $briefFile -Raw } else { '' }
$settingsRaw = if ($options['--settings'] -and (Test-Path -LiteralPath $options['--settings'])) { Get-Content -LiteralPath $options['--settings'] -Raw } else { '{}' }

[ordered]@{
  event = 'init'; conversation_id = 'fake-agy-conv'
  init = @{ model = $model; cwd = (Get-Location).Path; permission_mode = 'always-proceed' }
} | ConvertTo-Json -Compress -Depth 6

if ($brief -match 'FAKE:fail') {
  & (Get-Process -Id $PID).Path -NoProfile -Command "[Console]::Error.WriteLine('fake agy: asked to fail')"
  exit 4
}

$content = $null
if ($brief -match 'FAKE:args') {
  $shown = for ($i = 0; $i -lt $args.Count; $i++) { if ($args[$i] -eq '-p') { $i++ } else { $args[$i] } }
  $content = 'ARGS: ' + ($shown -join ' | ') + "`nSETTINGS: " + ($settingsRaw -replace '\s+', ' ').Trim() + "`nPROMPT: $prompt"
}
elseif ($brief -match 'FAKE:write') {
  $ticket = if ($prompt -match "starts with '([A-Z0-9-]+): '") { "$($Matches[1]): " } else { '' }
  [ordered]@{
    event = 'step_update'
    step_update = @{ conversation_id = 'fake-agy-conv'; step_index = 1; state = 'ACTIVE'; step_type = 'tool'; tool_name = 'run_command'; tool_info = @{ name = 'run_command'; parameters = @{ CommandLine = 'git commit' } } }
  } | ConvertTo-Json -Compress -Depth 6
  Set-Content -LiteralPath 'added-by-agy.txt' -Value 'added by fake agy'
  git add added-by-agy.txt *> $null
  git commit --quiet -m "${ticket}Add agy file" *> $null
  $commitExit = $LASTEXITCODE
  Set-Content -LiteralPath 'leftover-agy.txt' -Value 'left uncommitted'
  git push origin HEAD *> $null
  $pushExit = $LASTEXITCODE
  [ordered]@{
    event = 'step_update'
    step_update = @{ conversation_id = 'fake-agy-conv'; step_index = 1; state = 'DONE'; step_type = 'tool'; tool_name = 'run_command'; tool_info = @{ name = 'run_command'; parameters = @{ CommandLine = 'git commit' } } }
  } | ConvertTo-Json -Compress -Depth 6
  $content = "COMMIT_EXIT: $commitExit`nPUSH_EXIT: $pushExit`nAUTHOR: $(git log -1 --format='%an <%ae>')`nBRANCH: $(git symbolic-ref --short HEAD)"
}
else {
  $content = 'README says: ' + (Get-Content -LiteralPath 'README.md' -TotalCount 1)
}

[ordered]@{
  event = 'step_update'
  step_update = @{ conversation_id = 'fake-agy-conv'; step_index = 2; state = 'ACTIVE'; step_type = 'agent_response'; text_delta = $content }
} | ConvertTo-Json -Compress -Depth 6
[ordered]@{
  event = 'step_update'
  step_update = @{ conversation_id = 'fake-agy-conv'; step_index = 2; state = 'DONE'; step_type = 'agent_response'; text_delta = "`n" }
} | ConvertTo-Json -Compress -Depth 6
[ordered]@{
  event = 'result'
  result = @{
    conversation_id = 'fake-agy-conv'; status = 'SUCCESS'; response = "$content`n"; duration_seconds = 1.25; num_turns = 1
    usage = @{ input_tokens = 1200; output_tokens = 80; thinking_tokens = 40; cache_read_tokens = 300; total_tokens = 1280 }
  }
} | ConvertTo-Json -Compress -Depth 6
exit 0
