// What Claude Code's hooks mean for Clawd. Ported from the Windows app's PetEvent class (claude_pet.cs).
'use strict';
const fs = require('fs');
const path = require('path');

const WriteTools = ['Write', 'Edit', 'MultiEdit', 'NotebookEdit'];
const ReadTools = ['Read', 'NotebookRead', 'WebFetch'];
const SearchTools = ['Grep', 'Glob', 'LS', 'WebSearch', 'ToolSearch'];
const ExecTools = ['Bash', 'PowerShell', 'BashOutput', 'KillShell', 'KillBash', 'Monitor'];
const PlanTools = ['TodoWrite', 'TaskCreate', 'TaskUpdate', 'EnterPlanMode'];
const AskTools = ['AskUserQuestion', 'ExitPlanMode']; // a question, or a plan to approve

// The hook events Clawd listens to (the plugin's hooks.json also has SessionStart, which brings him out).
const Events = ['UserPromptSubmit', 'PreToolUse', 'PostToolUse', 'PostToolUseFailure', 'PermissionRequest', 'PermissionDenied',
  'Notification', 'PreCompact', 'PostCompact', 'SubagentStop', 'Stop', 'StopFailure', 'SessionEnd'];

const LocalId = /^local_[A-Za-z0-9-]{1,64}$/; // the shape Claude Desktop accepts

function toolKind(tool) {
  const any = list => list.includes(tool);
  return any(WriteTools) ? 'write' : any(ReadTools) ? 'read' : any(SearchTools) ? 'search' : any(ExecTools) ? 'exec'
    : any(PlanTools) || tool.endsWith('__update_plan') ? 'plan' : any(AskTools) ? 'ask' : 'think'; // update_plan: Claude Desktop's task list
}

// null means "inherit": the agent runs on whatever the main agent runs on
function tierOf(model, agentType) {
  const m = (model || '').toLowerCase();
  if (m.includes('fable')) return 'Fable';
  if (m.includes('haiku')) return 'Haiku';
  if (m.includes('sonnet')) return 'Sonnet';
  if (m.includes('opus')) return 'Opus';
  // shortcut: only the built-in Explore agent is known to run on Haiku; custom agents' frontmatter model isn't read
  if (agentType === 'Explore') return 'Haiku';
  return null;
}

const str = (d, k) => (d && d[k] != null ? String(d[k]) : '');

// host: Claude Desktop's session id for the session (CLAUDE_CODE_HOST_SESSION_ID), '' in a terminal.
function parse(json, host) {
  const e = { Kind: '', Tier: 'Opus', Inherit: false, AgentType: '', Topic: '', Host: host || '', Cwd: '', Event: '', Session: '',
    Transcript: '', Model: '', Tool: '', InSubagent: false, Usage: null };
  let d;
  try { d = JSON.parse(String(json).replace(/^﻿/, '')); } catch (err) { return e; } // a byte-order mark from some shells' pipes
  if (!d || typeof d !== 'object') return e;
  e.Cwd = str(d, 'cwd');
  e.Session = str(d, 'session_id');
  e.Event = str(d, 'hook_event_name');
  e.InSubagent = 'agent_id' in d;
  e.Transcript = str(d, 'transcript_path');
  const tool = e.Tool = str(d, 'tool_name');
  const input = d.tool_input && typeof d.tool_input === 'object' ? d.tool_input : null;
  switch (e.Event) {
    case 'UserPromptSubmit': e.Kind = 'think'; break;
    case 'PreToolUse':
      if (tool === 'Task' || tool === 'Agent') {
        e.Kind = 'spawn';
        e.AgentType = str(input, 'subagent_type');
        e.Topic = str(input, 'description');
        const own = tierOf(str(input, 'model'), e.AgentType);
        e.Inherit = own == null;
        e.Tier = own || 'Opus';
      } else e.Kind = toolKind(tool);
      break;
    case 'PostToolUse': case 'PermissionDenied': e.Kind = 'toolDone'; break;
    case 'PostToolUseFailure': e.Kind = d.is_interrupt === true ? 'toolDone' : 'oops'; break; // Esc isn't a failure
    case 'PermissionRequest': e.Kind = 'ask'; break; // waiting on you to allow a tool
    case 'Notification': {
      const type = str(d, 'notification_type');
      if (type === 'permission_prompt' || type === 'elicitation_dialog') e.Kind = 'ask';
      break;
    }
    case 'PreCompact': e.Kind = 'compact'; break;
    case 'PostCompact': e.Kind = 'compactDone'; e.Topic = str(d, 'trigger'); break; // auto: mid-turn; manual: /compact
    case 'SubagentStop': e.Kind = 'agentDone'; e.AgentType = str(d, 'agent_type'); break;
    case 'Stop': e.Kind = 'turnEnd'; break;
    case 'StopFailure': e.Kind = 'failed'; break; // the turn died on an API error
    case 'SessionEnd': e.Kind = 'sessionEnd'; break;
  }
  // tool calls made inside a subagent carry agent_id: they are the mini's work, not the main pet's.
  // A subagent asking for permission still needs you, though.
  if (e.InSubagent && e.Kind !== 'agentDone' && e.Kind !== 'spawn' && e.Kind !== 'ask') e.Kind = '';
  return e;
}

// "Stop current turn" is delivered as the reply to that session's next main-thread tool hook.
// pending: { session } or null. Returns [deliverNow, newPending].
function takeStop(pending, e) {
  if (pending == null || e.InSubagent || e.Session !== pending) return [false, pending];
  if (e.Event === 'Stop' || e.Event === 'UserPromptSubmit') return [false, null]; // that turn is over: never stop the next one
  if (e.Event !== 'PreToolUse' && e.Event !== 'PostToolUse') return [false, pending];
  return [true, null];
}

function tail(file, bytes) {
  const fd = fs.openSync(file, 'r');
  try {
    const size = fs.fstatSync(fd).size, start = Math.max(0, size - bytes), buf = Buffer.alloc(size - start);
    const n = fs.readSync(fd, buf, 0, buf.length, start);
    return { text: buf.toString('utf8', 0, n), cut: start > 0 };
  } finally { fs.closeSync(fd); }
}

// True when the newest reply in the transcript ended the turn (stop_reason end_turn) and nothing came after it.
// A fallback for when the Stop hook never arrives.
function turnFinished(file) {
  try {
    const { text, cut } = tail(file, 256 * 1024);
    const lines = text.split('\n'), first = cut ? 1 : 0; // line 0 is only cut in half when we started mid-file
    for (let i = lines.length - 1; i >= first; i--) {
      if (lines[i].trim() === '') continue;
      let d; try { d = JSON.parse(lines[i]); } catch (err) { continue; }
      const type = str(d, 'type');
      if (type === 'user') return false; // a prompt or a tool result came after: still going
      if (type !== 'assistant') continue; // hook notes and other bookkeeping
      const why = str(d.message, 'stop_reason');
      if (why === 'end_turn') return true;
      if (why === 'tool_use') return false;
    }
  } catch (err) { /* no transcript: rely on the hooks */ }
  return false;
}

// The main agent's model, from the newest assistant message in its transcript (the tail is enough).
function mainTierFromTranscript(file) {
  try {
    const hits = [...tail(file, 256 * 1024).text.matchAll(/"model":"(claude-[^"]+)"/g)];
    return hits.length === 0 ? null : tierOf(hits[hits.length - 1][1], '');
  } catch (err) { return null; } // no transcript yet, or it moved
}

// Whether Ultracode is on. Claude Code never puts it in a request or the transcript; Claude Desktop keeps it in
// its settings file for the session: <root>/.../claude-code-sessions/.../<local_id>.json -> sessionSettings.ultracode.
// roots: folders that may hold Claude Desktop's data. null when there's no such file.
function ultracodeFromDesktop(roots, host) {
  if (!host || !LocalId.test(host)) return null; // it becomes part of a file name
  for (const dir of sessionDirs(roots)) {
    const file = find(dir, host + '.json', 4);
    if (!file) continue;
    try {
      const d = JSON.parse(fs.readFileSync(file, 'utf8'));
      return !!(d && d.sessionSettings && d.sessionSettings.ultracode === true);
    } catch (err) { return null; } // mid-write: try again on the next check
  }
  return null;
}

// claude-code-sessions folders up to two levels under each root (Windows: Claude-Data\claude_<id>\claude-code-sessions).
function sessionDirs(roots) {
  const out = [];
  for (const root of roots) {
    const walk = (dir, depth) => {
      let names; try { names = fs.readdirSync(dir, { withFileTypes: true }); } catch (err) { return; }
      for (const n of names) {
        if (!n.isDirectory()) continue;
        const p = path.join(dir, n.name);
        if (n.name === 'claude-code-sessions') out.push(p);
        else if (depth > 0) walk(p, depth - 1);
      }
    };
    walk(root, 2);
  }
  return out;
}

function find(dir, name, depth) {
  let names; try { names = fs.readdirSync(dir, { withFileTypes: true }); } catch (err) { return null; }
  for (const n of names) if (n.isFile() && n.name === name) return path.join(dir, n.name);
  if (depth > 0) for (const n of names) if (n.isDirectory()) { const f = find(path.join(dir, n.name), name, depth - 1); if (f) return f; }
  return null;
}

// Claude Desktop has no deep link into the Tasks pane; this one opens the owning Code session.
function sessionLink(host) { return 'claude://code/continue?session=' + (host && LocalId.test(host) ? host : 'last'); }

module.exports = { Events, LocalId, toolKind, tierOf, parse, takeStop, turnFinished, mainTierFromTranscript, ultracodeFromDesktop, sessionLink };
