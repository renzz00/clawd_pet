# Plays a realistic Claude Code turn through the real hook path, slowly enough to watch (~70 s).
# Usage: powershell -ExecutionPolicy Bypass -File demo.ps1
$exe = Join-Path $PSScriptRoot 'plugin\bin\claude_pet.exe' # any copy forwards to the running Clawd
if (-not (Test-Path $exe)) { $exe = Join-Path $PSScriptRoot 'claude_pet.exe' }
if (-not (Get-Process claude_pet -ErrorAction SilentlyContinue)) { Start-Process $exe; Start-Sleep 2 }
$t0 = Get-Date

function Step($say, $seconds, [string[]]$events) {
    "{0,5:n1}s  {1}" -f ((Get-Date) - $t0).TotalSeconds, $say
    foreach ($e in $events) { $e | & $exe hook | Out-Null }
    Start-Sleep -Milliseconds ($seconds * 1000)
}
function Pre($tool, $json) { '{"hook_event_name":"PreToolUse","tool_name":"' + $tool + '","tool_input":' + $json + '}' }
function Post($tool) { '{"hook_event_name":"PostToolUse","tool_name":"' + $tool + '"}' }
function Done($type) { '{"hook_event_name":"SubagentStop","agent_id":"demo","agent_type":"' + $type + '"}' }

Step 'Idle: wandering the taskbar' 5
Step 'You send a prompt: prancing with a brain thought-bubble' 6 '{"hook_event_name":"UserPromptSubmit"}'
Step 'Reading files: book held up, pages turning' 5 (Pre 'Read' '{}')
Step 'Running a command: typing on the keyboard' 5 (Post 'Read'), (Pre 'Bash' '{}')
Step 'Write tool: book and quill come out' 7 (Post 'Bash'), (Pre 'Write' '{}')
Step 'Write finished: back to thinking' 3 (Post 'Write')
Step 'Spawns an Explore subagent (Haiku: darkest)' 3 (Pre 'Agent' '{"subagent_type":"Explore","description":"Find the hook schema"}')
Step 'Spawns a Sonnet subagent (darker)' 3 (Pre 'Agent' '{"subagent_type":"code-reviewer","model":"sonnet","description":"Review the diff"}')
Step 'Spawns a general-purpose subagent (inherits: Opus, Clawd''s own color)' 3 (Pre 'Agent' '{"subagent_type":"general-purpose","description":"Write tests"}')
Step 'Spawns a Fable subagent (lighter, 1.5x Clawd's size)' 5 (Pre 'Agent' '{"subagent_type":"architect","model":"fable","description":"Plan the refactor"}')
Step 'Main agent edits a file while the minis wait' 6 (Pre 'Edit' '{}')
Step 'Subagents finish one by one: Haiku' 2.5 (Post 'Edit'), (Done 'Explore')
Step '... Sonnet' 2.5 (Done 'code-reviewer')
Step '... Opus' 2.5 (Done 'general-purpose')
Step '... Fable' 3 (Done 'architect')
Step 'Turn ends: three jumps, pleading beep, "!" (click him to open Claude)' 11 '{"hook_event_name":"Stop"}'
Step 'Back to wandering. Demo over.' 0
