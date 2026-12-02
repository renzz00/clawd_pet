// Checks for the macOS/Linux port, runnable with plain Node (npm test): the same ground as the Windows app's
// --selftest, plus the simulation driven through a fake environment.
'use strict';
const fs = require('fs');
const os = require('os');
const path = require('path');
const Sprite = require('../src/core/sprite');
const Events = require('../src/core/events');
const Physics = require('../src/core/physics');
const { Usage } = require('../src/core/usage');
const { World, Pet, Mood, HueBlush } = require('../src/pet');

let fails = 0;
const check = (ok, what) => { console.log((ok ? 'ok   ' : 'FAIL ') + what); if (!ok) fails++; };
const P = json => Events.parse(json, '');

// ---- hooks -> moods
check(P('{"hook_event_name":"UserPromptSubmit"}').Kind === 'think', 'prompt -> thinking');
check(P('{"hook_event_name":"PreToolUse","tool_name":"Write"}').Kind === 'write', 'Write -> book and quill');
check(P('{"hook_event_name":"PreToolUse","tool_name":"Bash"}').Kind === 'exec' && P('{"hook_event_name":"PreToolUse","tool_name":"PowerShell"}').Kind === 'exec', 'Bash/PowerShell -> keyboard');
check(P('{"hook_event_name":"PreToolUse","tool_name":"Read"}').Kind === 'read' && P('{"hook_event_name":"PreToolUse","tool_name":"WebFetch"}').Kind === 'read', 'Read/WebFetch -> reading');
check(P('{"hook_event_name":"PreToolUse","tool_name":"Grep"}').Kind === 'search' && P('{"hook_event_name":"PreToolUse","tool_name":"WebSearch"}').Kind === 'search', 'Grep/WebSearch -> searching');
check(P('{"hook_event_name":"PreToolUse","tool_name":"TodoWrite"}').Kind === 'plan' && P('{"hook_event_name":"PreToolUse","tool_name":"mcp__ccd_turn__update_plan"}').Kind === 'plan', 'task lists -> planning');
check(P('{"hook_event_name":"PreToolUse","tool_name":"mcp__x__y"}').Kind === 'think', 'other tools -> thinking');
check(P('{"hook_event_name":"PermissionRequest","tool_name":"Bash"}').Kind === 'ask' && P('{"hook_event_name":"PreToolUse","tool_name":"AskUserQuestion"}').Kind === 'ask' &&
  P('{"hook_event_name":"Notification","notification_type":"permission_prompt"}').Kind === 'ask' && P('{"hook_event_name":"Notification","notification_type":"idle_prompt"}').Kind === '' &&
  P('{"hook_event_name":"PermissionRequest","tool_name":"Bash","agent_id":"a1"}').Kind === 'ask', 'permission prompts and questions (a subagent\'s too) -> asking you');
check(P('{"hook_event_name":"PostToolUseFailure","tool_name":"Bash","error":"x"}').Kind === 'oops' && P('{"hook_event_name":"PostToolUseFailure","is_interrupt":true}').Kind === 'toolDone', 'a failed tool -> oops, not on Esc');
check(P('{"hook_event_name":"PreCompact","trigger":"auto"}').Kind === 'compact' && P('{"hook_event_name":"PostCompact","trigger":"manual"}').Topic === 'manual' &&
  P('{"hook_event_name":"StopFailure"}').Kind === 'failed' && P('{"hook_event_name":"SessionEnd"}').Kind === 'sessionEnd', 'compacting, a failed turn, a session ending');
const sp = Events.parse('{"hook_event_name":"PreToolUse","tool_name":"Agent","tool_input":{"subagent_type":"Explore","description":"find hooks"}}', 'local_abc-123');
check(sp.Kind === 'spawn' && sp.Tier === 'Haiku' && sp.Topic === 'find hooks' && sp.Host === 'local_abc-123', 'Explore agent -> Haiku mini');
check(P('{"hook_event_name":"PreToolUse","tool_name":"Task","tool_input":{"model":"fable"}}').Tier === 'Fable', 'model override -> Fable');
check(P('{"hook_event_name":"PreToolUse","tool_name":"Agent","tool_input":{"subagent_type":"general-purpose"}}').Inherit, 'no model of its own -> inherits');
check(P('{"hook_event_name":"PreToolUse","tool_name":"Edit","agent_id":"a1"}').Kind === '', 'subagent tool calls leave the main pet alone');
check(P('not json').Kind === '' && P('[1]').Kind === '', 'malformed payloads are ignored');
check(P('﻿{"hook_event_name":"Stop"}').Kind === 'turnEnd', 'a byte-order mark in front of the JSON is fine');
let pending = 's1', stop;
[stop, pending] = Events.takeStop(pending, P('{"hook_event_name":"PreToolUse","tool_name":"Bash","session_id":"s2"}'));
check(!stop && pending === 's1', 'stop waits for its own session');
[stop, pending] = Events.takeStop(pending, P('{"hook_event_name":"PostToolUse","tool_name":"Bash","session_id":"s1"}'));
check(stop && pending === null, 'stop is delivered once on the next tool hook');
[stop, pending] = Events.takeStop('s1', P('{"hook_event_name":"Stop","session_id":"s1"}'));
check(!stop && pending === null, 'a finished turn cancels a pending stop');
check(Events.sessionLink('local_abc-123') === 'claude://code/continue?session=local_abc-123' && Events.sessionLink('local_x&evil=1').endsWith('=last'), 'session links are validated');

// ---- transcripts and Claude Desktop's session settings
const tmp = fs.mkdtempSync(path.join(os.tmpdir(), 'clawd-test-'));
const tr = path.join(tmp, 't.jsonl');
fs.writeFileSync(tr, '{"type":"assistant","message":{"model":"claude-opus-5-5"}}\n{"type":"user","message":{"content":"quoted: \\"model\\":\\"claude-haiku-5-5\\""}}\n{"type":"assistant","message":{"model":"claude-sonnet-5-5"}}\n');
check(Events.mainTierFromTranscript(tr) === 'Sonnet', 'main model = newest assistant message');
fs.writeFileSync(tr, '{"type":"assistant","message":{"stop_reason":"tool_use"}}\n{"type":"user"}\n');
check(!Events.turnFinished(tr), 'turn: a tool result last means still working');
fs.appendFileSync(tr, '{"type":"assistant","message":{"stop_reason":"end_turn"}}\n{"type":"system"}\n');
check(Events.turnFinished(tr), 'turn: an end_turn reply means the turn is over');
check(Events.mainTierFromTranscript(path.join(tmp, 'nope')) === null && !Events.turnFinished(path.join(tmp, 'nope')), 'a missing transcript changes nothing');
const sess = path.join(tmp, 'Claude', 'claude-code-sessions', 'acct', 'org');
fs.mkdirSync(sess, { recursive: true });
fs.writeFileSync(path.join(sess, 'local_abc-1.json'), '{"sessionSettings":{"ultracode":true}}');
fs.writeFileSync(path.join(sess, 'local_abc-2.json'), '{"sessionSettings":{}}');
const roots = [path.join(tmp, 'Claude'), path.join(tmp, 'missing')];
check(Events.ultracodeFromDesktop(roots, 'local_abc-1') === true && Events.ultracodeFromDesktop(roots, 'local_abc-2') === false, 'ultracode read from the session settings');
check(Events.ultracodeFromDesktop(roots, 'local_nope') === null && Events.ultracodeFromDesktop(roots, '../x') === null, 'ultracode: no file or an odd id leaves it alone');
fs.rmSync(tmp, { recursive: true, force: true });

// ---- usage
const at = new Date(2026, 10, 30, 2, 15, 0);
const u = Usage.fromUsageText('Current session: 10% used · resets Nov 30, 5:50am (America/New_York)\nCurrent week (all models): 72% used · resets Nov 30, 7pm (America/New_York)\n', at);
check(u && u.Five === 10 && u.Week === 72 && u.FiveReset === new Date(2026, 10, 30, 5, 50).getTime() / 1000 && u.WeekReset === new Date(2026, 10, 30, 19, 0).getTime() / 1000, '/usage: exact percentages and reset times');
const ultra = Usage.fromUsageText('Current week (all models): 42% used · resets Dec 3, 9am (UTC)', at);
check(ultra && ultra.Five < 0 && !ultra.SawFive && ultra.rows(at.getTime() / 1000)[0] === '5-hour: no limit on your plan', '/usage with no session line (Ultra)');
check(Usage.fromUsageText('Current week (all models): 5% used · resets Jan 2, 12am (UTC)', new Date(2026, 11, 31, 9)).WeekReset === new Date(2027, 0, 2, 0, 0).getTime() / 1000, '/usage reset dates roll into the next year');
check(Usage.fromUsageText('Error: not logged in', at) === null, '/usage errors leave usage alone');
const back = Usage.parse(u.serialize());
check(back && back.Five === 10 && back.WeekReset === u.WeekReset && back.SawFive && Usage.parse(null) === null && Usage.parse('x|y') === null, 'usage survives a restart');
const nowS = 1000000;
const pro = new Usage(); pro.Five = 80; pro.FiveReset = nowS + 600; pro.Week = 30; pro.WeekReset = nowS + 86400;
check(Math.abs(pro.fatigue(nowS) - 0.8) < 1e-9 && !pro.exhausted(nowS) && pro.fatigue(nowS + 700) < 0.31, 'usage: the fuller window sets how tired he is, and resets');

// ---- geometry
const two = [{ x: 0, y: 0, width: 1920, height: 1080 }, { x: 1920, y: 0, width: 1920, height: 1080 }];
let o = { x: 1925, y: 500, vx: 0, vy: 0 };
check(Physics.walls(two, o, 25, 30, false) === 0 && o.x === 1925, 'he can cross between monitors');
o = { x: 10, y: 500, vx: -3000, vy: 0 };
check(Physics.walls(two, o, 25, 30, true) === 3000 && o.x === 25 && o.vx > 0, 'an outer edge stops him, reports the hit and bounces');

// ---- sprites
const body = pz => Sprite.body(Sprite.pose(pz), Sprite.Clawd);
check(Sprite.sparkle(Sprite.pose({ Sparkle: 1 })).some(k => k.x === 19 && k.y === 0) && Sprite.sparkle(Sprite.pose({ Sparkle: -1 })).some(k => k.x === -3 && k.y === 0) &&
  Sprite.sparkle(Sprite.pose()).length === 0, 'ultracode: a sparkle on the side asked for');
check(Sprite.bubble(Sprite.pose({ Bubble: 'brain', Facing: -1, BubbleSide: 1 })).every(k => k.x >= 8), 'the thought bubble stays on the side it started on');
const page = 0xf4efe4, wide = pz => { const xs = body(pz).filter(k => k.c === page).map(k => k.x); return Math.max(...xs) - Math.min(...xs) + 1; };
check(wide({ Reading: true }) === wide({ Book: true }), 'the reading book is as wide as the writing book');
const lum = c => Sprite.hsl(c).l, blue = Sprite.withHue(Sprite.Clawd, 210);
check((blue & 255) > (blue >> 16) && Math.abs(lum(blue) - lum(Sprite.Clawd)) < 0.01 && Sprite.withHue(Sprite.Clawd, Sprite.hsl(Sprite.Clawd).h) === Sprite.Clawd &&
  lum(Sprite.withHue(Sprite.tierColor('Haiku'), 125)) < lum(Sprite.withHue(Sprite.tierColor('Fable'), 125)), 'extra Clawds: a new color, same lightness, lighter for a higher model');
const red = (b, row) => Math.max(...b.filter(k => !k.flat && k.y === row && k.x >= 2 && k.x <= 14).map(k => ((k.c >> 16) & 255) - ((k.c >> 8) & 255)));
check(red(body({ Fatigue: 0.3 }), 0) > red(body({}), 0) && red(body({ Fatigue: 0.9 }), 5) > red(body({}), 5) && body({ Fatigue: 0.9 }).filter(k => !k.flat && k.y >= 8).every(k => k.c === Sprite.Clawd),
  'usage: red builds up on his head, legs untouched');
check(red(body({ Fatigue: 0.9, Blush: HueBlush[3] }), 0) < red(body({ Fatigue: 0.9 }), 0), 'an extra Clawd\'s blush is his own, softer red');
check(Pet.sweatRate(0.2, false) === 0 && Pet.sweatRate(0.6, false) > 0 && Pet.sweatRate(0, true) > 0, 'sweat: none early, more near the limit, always while flailing');

// ---- the plugin: one hooks.json for every platform
const root = path.join(__dirname, '..', '..');
const hooks = JSON.parse(fs.readFileSync(path.join(root, 'plugin', 'hooks', 'hooks.json'), 'utf8')).hooks;
const entries = Object.values(hooks).flatMap(g => g.flatMap(x => x.hooks));
check(Events.Events.every(e => e in hooks) && 'SessionStart' in hooks && entries.every(h => h.command === '${CLAUDE_PLUGIN_ROOT}/bin/clawd-hook' && Array.isArray(h.args)),
  'the plugin hooks every event (and SessionStart) through bin/clawd-hook, in exec form');
const script = fs.readFileSync(path.join(root, 'plugin', 'bin', 'clawd-hook'), 'utf8');
check(script.startsWith('#!/bin/sh\n') && !script.includes('\r') && script.includes('127.0.0.1:47291/hook') && script.includes("X-Clawd-Pet: 1"), 'the hook script: sh, LF line endings, posts to the app');
check(fs.readFileSync(path.join(__dirname, '..', 'src', 'main.js'), 'utf8').includes('const PORT = 47291'), 'the app listens where the hook script posts');

// ---- the simulation, through a fake environment
let clock = 0, played = [], logged = [], opened = [];
const store = {};
const env = {
  now: () => clock, cursor: () => ({ x: 100, y: 100 }), hiddenAt: () => false,
  displays: () => [{ bounds: { x: 0, y: 0, width: 1920, height: 1080 }, workArea: { x: 0, y: 0, width: 1920, height: 1040 } }],
  play: n => played.push(n), log: l => logged.push(l), settings: { get: (k, d) => (k in store ? store[k] : d), set: (k, v) => { store[k] = v; } },
  openMain: (h, c) => opened.push(['main', h, c]), openMini: h => opened.push(['mini', h]),
  probeUsage: () => Promise.resolve(null), ultracode: () => null, claudeOpen: () => Promise.resolve(true), quit: () => {},
};
const world = new World(env);
const run = s => { for (let i = 0; i < s * 60; i++) { clock += 1 / 60; world.tick(); } };
const hook = (ev, session, extra) => world.hook(JSON.stringify(Object.assign({ hook_event_name: ev, session_id: session }, extra || {})), '');
run(1);
check(world.pets.length === 1 && world.pets[0].petY === 1040, 'the original Clawd stands on the taskbar');
hook('UserPromptSubmit', 'a');
check(world.pets[0].mood === Mood.Thinking && world.pets[0].ownSession === 'a', 'the first session claims the original');
hook('PreToolUse', 'a', { tool_name: 'Grep' });
check(world.pets[0].mood === Mood.Searching, 'a search -> the magnifying glass');
hook('UserPromptSubmit', 'b');
check(world.pets.length === 2 && world.pets[1].ownSession === 'b' && world.pets[1].hue === 0, 'a second busy session brings a second Clawd, in blue');
hook('UserPromptSubmit', 'c');
check(world.pets.length === 3 && world.pets[2].hue === 1, 'a third, in green');
run(0.2);
check(world.pets[1].draw.color === Sprite.withHue(Sprite.tierColor('Opus'), 210), 'the blue Clawd wears his model\'s shade in blue');
world.pets[0].stopSession = 'a'; world.pets[0].stopAsked = world.pets[0].t;
check(hook('PostToolUse', 'a', { tool_name: 'Grep' }).includes('"continue":false') && hook('PostToolUse', 'b', { tool_name: 'Grep' }) === '', '"Stop current turn" answers only its own session');
hook('PermissionRequest', 'b', { tool_name: 'Bash' });
check(world.pets[1].mood === Mood.Asking && played.includes('ask'), 'a permission prompt: hand up, "hm?"');
hook('Stop', 'b'); hook('Stop', 'c');
check(world.pets[1].mood === Mood.Attention && played.includes('beep'), 'a turn end: jumping and the pleading beep');
run(16);
check(world.pets[1].mood === Mood.Idle && world.pets[2].mood === Mood.Idle, 'the jumping stops after ~15 s');
run(30);
check(logged.some(l => / and \d walk over to chat/.test(l)), 'two idle Clawds walk over to chat');
run(40);
check(logged.some(l => /start talking/.test(l)), 'and talk once they meet');
hook('SessionEnd', 'c');
run(2);
check(world.pets.length === 2 && world.pets.every(p => p.ownSession !== 'c'), 'a session that ends: its Clawd waves goodbye and goes');
hook('SessionEnd', 'never-seen');
check(world.pets.length === 2, 'the end of a session no Clawd follows changes nothing');
hook('PreToolUse', 'a', { tool_name: 'Agent', tool_input: { subagent_type: 'Explore' } });
run(0.5);
const scene = world.scene();
check(world.pets[0].minis.length === 1 && scene.items.length === 3, 'a subagent mini, drawn with both Clawds');
hook('SubagentStop', 'a', { agent_type: 'Explore', agent_id: 'x' });
check(world.pets[0].minis.length === 0, 'SubagentStop sends the mini away');
const p0 = world.pets[0];
world.pets.splice(1); // alone, so no wandering Clawd stands in front of him where we click
p0.setMood(Mood.Idle); p0.petX = p0.targetX = 600; run(0.1); // clear of the screen edges for the throw below
const r = p0.rect, mid = { x: r.x + r.width / 2, y: r.y + r.height / 2 };
env.cursor = () => mid;
world.leftDown(); world.leftUp();
check(opened.length === 1 && opened[0][0] === 'main', 'a click on Clawd opens Claude');
world.leftDown(); env.cursor = () => ({ x: mid.x + 300, y: mid.y - 400 }); run(0.05);
check(p0.dragging && world.holding, 'click and hold: he\'s picked up');
env.cursor = () => ({ x: mid.x + 600, y: mid.y - 400 }); run(0.05); world.leftUp();
check(p0.airborne && p0.thrown, 'let go while moving fast: he\'s thrown');
run(3);
check(!p0.airborne && p0.t < p0.scaredUntil, 'he lands and runs off scared');

console.log(fails === 0 ? 'selftest ok' : fails + ' check(s) FAILED');
process.exit(fails === 0 ? 0 : 1);
