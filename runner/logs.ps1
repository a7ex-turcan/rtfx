<#
  Prints, as JSON, where a job is: the end of its worker.log, the agent's last few messages and the
  last few commands it ran. A client runs this over ssh, because the alternative is downloading the
  whole stream log to read its last lines.

    pwsh -NoProfile -File C:\rtfx\logs.ps1 -Id 20261127-140000-ab12 -Tail 40
#>
param(
  [Parameter(Mandatory)][string]$Id,
  [int]$Tail = 40,
  [string]$Root = $PSScriptRoot
)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'lib.ps1')
if ($Id -notmatch $RtfxIdPattern) { throw "job id '$Id' is not valid" }
$Tail = [Math]::Max(1, [Math]::Min($Tail, 500))
$jobDir = Join-Path (Join-Path $Root 'jobs') $Id
if (-not (Test-Path -LiteralPath $jobDir)) { throw "there is no job $Id" }

function Limit([string]$Text, [int]$Length) {
  if ($null -eq $Text) { return $null }
  if ($Text.Length -le $Length) { return $Text }
  return $Text.Substring(0, $Length) + " ... ($($Text.Length - $Length) more characters)"
}

$status = Get-JobStatus $jobDir
$job = Read-JsonFile (Join-Path $jobDir 'job.json')
$agent = if ($job -is [Collections.IDictionary] -and $job.agent) { [string]$job.agent }
         elseif ($status -is [Collections.IDictionary] -and $status.agent) { [string]$status.agent }
         else { 'copilot' }

$workerLog = @()
$logFile = Join-Path $jobDir 'worker.log'
if (Test-Path -LiteralPath $logFile) { $workerLog = @(Get-Content -LiteralPath $logFile -Tail $Tail) }

$messages = [Collections.Generic.List[object]]::new()
$commands = [Collections.Generic.List[object]]::new()
$pending = @{}
$events = 0
$file = Join-Path $jobDir "$agent.jsonl"
if (Test-Path -LiteralPath $file) {
  # The agent may still be writing the file, so open it for shared reading.
  $stream = [IO.FileStream]::new($file, [IO.FileMode]::Open, [IO.FileAccess]::Read, [IO.FileShare]::ReadWrite -bor [IO.FileShare]::Delete)
  $reader = [IO.StreamReader]::new($stream, [Text.Encoding]::UTF8)
  try {
    if ($agent -eq 'copilot') {
      while ($null -ne ($line = $reader.ReadLine())) {
        if (-not $line.StartsWith('{')) { continue }
        $events++
        $wanted = $line.StartsWith('{"type":"assistant.message"') -and -not $line.StartsWith('{"type":"assistant.message_')
        $wanted = $wanted -or $line.StartsWith('{"type":"tool.execution_start"') -or $line.StartsWith('{"type":"tool.execution_complete"')
        if (-not $wanted) { continue }
        try { $entry = $line | ConvertFrom-Json -AsHashtable } catch { continue }
        $data = $entry.data
        if ($data -isnot [Collections.IDictionary]) { continue }
        switch ([string]$entry.type) {
          'assistant.message' {
            if ($data.content -is [string] -and $data.content.Trim()) {
              $messages.Add([ordered]@{ at = $entry.timestamp; text = (Limit $data.content 4000) })
              if ($messages.Count -gt 5) { $messages.RemoveAt(0) }
            }
          }
          'tool.execution_start' {
            $what = ''
            if ($data.arguments -is [Collections.IDictionary]) {
              $what = if ($data.arguments.command) { [string]$data.arguments.command } else { [string]$data.arguments.path }
            }
            $pending[[string]$data.toolCallId] = [ordered]@{ at = $entry.timestamp; tool = $data.toolName; what = (Limit $what 300); ok = $null }
            $commands.Add($pending[[string]$data.toolCallId])
            if ($commands.Count -gt 12) { $commands.RemoveAt(0) }
          }
          'tool.execution_complete' {
            $call = $pending[[string]$data.toolCallId]
            if ($call) { $call.ok = [bool]$data.success; $pending.Remove([string]$data.toolCallId) }
          }
        }
      }
    }
    elseif ($agent -eq 'claude') {
      while ($null -ne ($line = $reader.ReadLine())) {
        if (-not $line.StartsWith('{')) { continue }
        $events++
        if (-not $line.Contains('"type":"assistant"') -and -not $line.Contains('"type":"user"')) { continue }
        try { $entry = $line | ConvertFrom-Json -AsHashtable } catch { continue }
        if ($entry -isnot [Collections.IDictionary]) { continue }
        $msg = $entry.message
        if ($msg -isnot [Collections.IDictionary]) { continue }
        if ($entry.type -eq 'assistant') {
          $texts = @()
          foreach ($block in @($msg.content)) {
            if ($block -isnot [Collections.IDictionary]) { continue }
            if ($block.type -eq 'text' -and $block.text -is [string] -and $block.text.Trim()) {
              $texts += $block.text
            }
            elseif ($block.type -eq 'tool_use') {
              $what = ''
              if ($block.input -is [Collections.IDictionary]) {
                $what = if ($block.input.command) { [string]$block.input.command }
                        elseif ($block.input.file_path) { [string]$block.input.file_path }
                        elseif ($block.input.path) { [string]$block.input.path }
                        elseif ($block.input.pattern) { [string]$block.input.pattern }
                        else { '' }
              }
              $call = [ordered]@{ at = $entry.timestamp; tool = $block.name; what = (Limit $what 300); ok = $null }
              if ($block.id) { $pending[[string]$block.id] = $call }
              $commands.Add($call)
              if ($commands.Count -gt 12) { $commands.RemoveAt(0) }
            }
          }
          if ($texts.Count -gt 0) {
            $messages.Add([ordered]@{ at = $entry.timestamp; text = (Limit ($texts -join "`n") 4000) })
            if ($messages.Count -gt 5) { $messages.RemoveAt(0) }
          }
        }
        elseif ($entry.type -eq 'user') {
          foreach ($block in @($msg.content)) {
            if ($block -is [Collections.IDictionary] -and $block.type -eq 'tool_result' -and $block.tool_use_id) {
              $call = $pending[[string]$block.tool_use_id]
              if ($call) { $call.ok = -not [bool]$block.is_error; $pending.Remove([string]$block.tool_use_id) }
            }
          }
        }
      }
    }
    elseif ($agent -eq 'agy') {
      $stepText = @{}
      $openStep = $null
      while ($null -ne ($line = $reader.ReadLine())) {
        if (-not $line.StartsWith('{')) { continue }
        $events++
        if (-not $line.Contains('"event":"step_update"')) { continue }
        try { $entry = $line | ConvertFrom-Json -AsHashtable } catch { continue }
        if ($entry -isnot [Collections.IDictionary] -or $entry.event -ne 'step_update') { continue }
        $su = $entry.step_update
        if ($su -isnot [Collections.IDictionary]) { continue }
        $idx = [string]$su.step_index
        if ($su.step_type -eq 'agent_response') {
          if ($su.text_delta -is [string]) {
            if (-not $stepText.ContainsKey($idx)) { $stepText[$idx] = [Text.StringBuilder]::new() }
            [void]$stepText[$idx].Append($su.text_delta)
            $openStep = $idx
          }
          if ($su.state -eq 'DONE' -and $stepText.ContainsKey($idx)) {
            $text = $stepText[$idx].ToString().Trim()
            $stepText.Remove($idx)
            if ($openStep -eq $idx) { $openStep = $null }
            if ($text) {
              $messages.Add([ordered]@{ at = $null; text = (Limit $text 4000) })
              if ($messages.Count -gt 5) { $messages.RemoveAt(0) }
            }
          }
        }
        elseif ($su.step_type -eq 'tool') {
          $info = if ($su.tool_info -is [Collections.IDictionary]) { $su.tool_info } else { @{} }
          $params = if ($info.parameters -is [Collections.IDictionary]) { $info.parameters } else { @{} }
          if (-not $pending.ContainsKey($idx)) {
            $what = if ($params.CommandLine) { [string]$params.CommandLine }
                    elseif ($params.Path) { [string]$params.Path }
                    elseif ($params.DirectoryPath) { [string]$params.DirectoryPath }
                    elseif ($params.Query) { [string]$params.Query }
                    else { '' }
            $toolName = if ($su.tool_name) { [string]$su.tool_name } else { [string]$info.name }
            $pending[$idx] = [ordered]@{ at = $null; tool = $toolName; what = (Limit $what 300); ok = $null }
            $commands.Add($pending[$idx])
            if ($commands.Count -gt 12) { $commands.RemoveAt(0) }
          }
          if ($su.state -in @('DONE', 'ERROR', 'CANCELED')) {
            $pending[$idx].ok = ($su.state -eq 'DONE')
          }
        }
      }
      if ($null -ne $openStep -and $stepText.ContainsKey($openStep)) {
        $text = $stepText[$openStep].ToString().Trim()
        if ($text) {
          $messages.Add([ordered]@{ at = $null; text = (Limit $text 4000) })
          if ($messages.Count -gt 5) { $messages.RemoveAt(0) }
        }
      }
    }
  }
  finally { $reader.Dispose() }
}

[ordered]@{
  id        = $Id
  agent     = $agent
  state     = if ($status) { $status.state } else { 'unknown' }
  startedAt = if ($status) { $status.startedAt } else { $null }
  events    = $events
  workerLog = @($workerLog)
  messages  = @($messages)
  commands  = @($commands)
} | ConvertTo-Json -Depth 6 -EscapeHandling EscapeNonAscii
# ASCII only, with everything else escaped: over ssh this output passes through the console's code
# page, which turns a typographic quote in a message into a plain one and so breaks the JSON.
