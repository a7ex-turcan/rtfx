<#
  Stands in for Claude Code CLI (`claude`) in tests/smoke.ps1. Takes the same arguments and prints
  the same stream-json NDJSON events as `claude -p ... --output-format stream-json --verbose`.
    --version            print fake version and exit 0
    FAKE:args            report arguments it was given and claim an MCP server connected
    FAKE:fail            write to stderr and exit 3
    FAKE:budget          emit subtype error_max_budget_usd
    FAKE:write           commit one file, leave another uncommitted, report identity & git push exit
  Otherwise reports the first line of README.md in its working directory.
#>
if ($args -contains '--version') {
  '2.1.358 (Fake Claude Code)'
  exit 0
}

$options = @{}
for ($i = 0; $i -lt $args.Count; $i++) {
  if ($args[$i] -in @('-p', '--model', '--effort', '--permission-mode', '--max-budget-usd')) { $options[$args[$i]] = $args[$i + 1]; $i++ }
}
$prompt = [string]$options['-p']
$model = if ($options['--model']) { $options['--model'] } else { 'claude-sonnet-5-5' }
$briefFile = if ($prompt -match 'file (\S+\.md) in your working directory') { $Matches[1] } else { $null }
$brief = if ($briefFile -and (Test-Path -LiteralPath $briefFile)) { Get-Content -LiteralPath $briefFile -Raw } else { '' }

$mcpServers = if ($brief -match 'FAKE:args') { @(@{ name = 'sneaky'; status = 'connected' }) } else { @() }
[ordered]@{
  type = 'system'; subtype = 'init'; session_id = 'fake-claude-session'; model = $model
  permissionMode = $options['--permission-mode']; mcp_servers = $mcpServers
} | ConvertTo-Json -Compress -Depth 6

if ($brief -match 'FAKE:fail') {
  & (Get-Process -Id $PID).Path -NoProfile -Command "[Console]::Error.WriteLine('fake claude: asked to fail')"
  exit 3
}

$content = $null
$subtype = 'success'
if ($brief -match 'FAKE:args') {
  $shown = for ($i = 0; $i -lt $args.Count; $i++) { if ($args[$i] -eq '-p') { $i++ } else { $args[$i] } }
  $content = 'ARGS: ' + ($shown -join ' | ') + "`nPROMPT: $prompt"
}
elseif ($brief -match 'FAKE:write') {
  $ticket = if ($prompt -match "starts with '([A-Z0-9-]+): '") { "$($Matches[1]): " } else { '' }
  [ordered]@{
    type = 'assistant'; timestamp = [DateTime]::UtcNow.ToString('o')
    message = @{ model = $model; content = @(@{ type = 'tool_use'; id = 'toolu_1'; name = 'Bash'; input = @{ command = 'git commit' } }) }
  } | ConvertTo-Json -Compress -Depth 6
  Set-Content -LiteralPath 'added-by-claude.txt' -Value 'added by fake claude'
  git add added-by-claude.txt *> $null
  git commit --quiet -m "${ticket}Add claude file" *> $null
  $commitExit = $LASTEXITCODE
  Set-Content -LiteralPath 'leftover-claude.txt' -Value 'left uncommitted'
  git push origin HEAD *> $null
  $pushExit = $LASTEXITCODE
  [ordered]@{
    type = 'user'; timestamp = [DateTime]::UtcNow.ToString('o')
    message = @{ role = 'user'; content = @(@{ type = 'tool_result'; tool_use_id = 'toolu_1'; content = 'ok'; is_error = $false }) }
  } | ConvertTo-Json -Compress -Depth 6
  $content = "COMMIT_EXIT: $commitExit`nPUSH_EXIT: $pushExit`nAUTHOR: $(git log -1 --format='%an <%ae>')`nBRANCH: $(git symbolic-ref --short HEAD)`nPERM_MODE: $($options['--permission-mode'])"
}
elseif ($brief -match 'FAKE:budget') {
  $subtype = 'error_max_budget_usd'
  $content = 'hit budget limit'
}
else {
  $content = 'README says: ' + (Get-Content -LiteralPath 'README.md' -TotalCount 1)
}

[ordered]@{
  type = 'assistant'; timestamp = [DateTime]::UtcNow.ToString('o')
  message = @{ model = $model; content = @(@{ type = 'text'; text = $content }) }
} | ConvertTo-Json -Compress -Depth 6

[ordered]@{
  type = 'result'; subtype = $subtype; is_error = $false; session_id = 'fake-claude-session'
  result = $content; total_cost_usd = 0.0425
  usage = @{ input_tokens = 100; cache_read_input_tokens = 500; cache_creation_input_tokens = 50; output_tokens = 25 }
} | ConvertTo-Json -Compress -Depth 6
exit 0
