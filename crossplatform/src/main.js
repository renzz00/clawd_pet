// Clawd Pet for macOS and Linux (Electron). The simulation lives in pet.js; this file is the platform side:
// a transparent, click-through overlay window on every display, the frame loop, the hook endpoint the plugin's
// clawd-hook script posts to, the right-click menu, and launching Claude, finding the CLI, sounds and settings.
'use strict';
const { app, BrowserWindow, Menu, screen, ipcMain, shell, powerSaveBlocker, dialog } = require('electron');
const fs = require('fs');
const os = require('os');
const path = require('path');
const http = require('http');
const { execFile, spawn } = require('child_process');
const { World, Mood } = require('./pet');
const Events = require('./core/events');
const Sprite = require('./core/sprite');
const { Usage, now: unixNow } = require('./core/usage');

const PORT = 47291; // the clawd-hook script posts here (localhost only)
const mac = process.platform === 'darwin', linux = process.platform === 'linux', win = process.platform === 'win32';

// Linux: Wayland doesn't let a window place itself or stay on top, so run under XWayland (X11) like other desktop
// pets; transparent windows need the compositor's ARGB visuals.
if (linux) {
  app.commandLine.appendSwitch('ozone-platform', 'x11');
  app.commandLine.appendSwitch('enable-transparent-visuals');
}
app.setPath('userData', path.join(app.getPath('appData'), 'clawd-pet')); // a fixed place the hook script can find
if (!app.requestSingleInstanceLock()) app.exit(0);

// ---- settings and the event log, in userData
const dataDir = app.getPath('userData');
const settingsFile = path.join(dataDir, 'settings.json');
let settingsData = {};
try { settingsData = JSON.parse(fs.readFileSync(settingsFile, 'utf8')) || {}; } catch (err) { /* first run */ }
const settings = {
  get: (k, def) => (k in settingsData ? settingsData[k] : def),
  set: (k, v) => {
    settingsData[k] = v;
    try { fs.mkdirSync(dataDir, { recursive: true }); fs.writeFileSync(settingsFile, JSON.stringify(settingsData, null, 2)); } catch (err) { /* not worth crashing over */ }
  },
};
const logFile = path.join(dataDir, 'events.log');
function log(line) {
  try {
    fs.mkdirSync(dataDir, { recursive: true });
    if (fs.existsSync(logFile) && fs.statSync(logFile).size > 100 * 1024) fs.renameSync(logFile, path.join(dataDir, 'events.old.log'));
    const d = new Date(), p2 = n => String(n).padStart(2, '0');
    fs.appendFileSync(logFile, `${p2(d.getHours())}:${p2(d.getMinutes())}:${p2(d.getSeconds())}.${String(d.getMilliseconds()).padStart(3, '0')}  ${line}\n`);
  } catch (err) { /* logging must never break the pet */ }
}

// ---- finding things on this computer
const home = os.homedir();
const onPath = name => (process.env.PATH || '').split(path.delimiter).map(d => path.join(d, name)).find(f => { try { return fs.statSync(f).isFile(); } catch (err) { return false; } });

// The claude CLI. Apps started from the Dock or a launcher don't get your shell's PATH, so look in the usual
// install places, then ask your login shell.
let claudeBin = null;
function findClaude() {
  if (claudeBin) return Promise.resolve(claudeBin);
  if (win) return Promise.resolve(claudeBin = 'claude');
  const known = [onPath('claude'), path.join(home, '.local/bin/claude'), path.join(home, '.claude/local/claude'), '/opt/homebrew/bin/claude',
    '/usr/local/bin/claude', path.join(home, '.npm-global/bin/claude'), path.join(home, '.bun/bin/claude')].find(f => f && fs.existsSync(f));
  if (known) return Promise.resolve(claudeBin = known);
  return new Promise(resolve => {
    execFile(process.env.SHELL || '/bin/sh', ['-ilc', 'command -v claude'], { timeout: 8000 }, (err, out) => {
      const line = String(out || '').trim().split('\n').pop();
      resolve(line && line.startsWith('/') && fs.existsSync(line) ? (claudeBin = line) : null);
    });
  });
}

// Asks Claude Code for its own /usage report: works for Claude Desktop and the terminal alike, needs no credentials
// of ours and doesn't call the model. No hooks (Clawd would react to his own question), no saved session.
async function probeUsage() {
  const bin = await findClaude();
  if (!bin) return null;
  return new Promise(resolve => {
    execFile(bin, ['-p', '/usage', '--no-session-persistence', '--settings', '{"disableAllHooks":true}'],
      { cwd: os.tmpdir(), timeout: 30000, windowsHide: true, maxBuffer: 1 << 20 },
      (err, out) => resolve(Usage.fromUsageText(String(out || ''), new Date())));
  });
}

// Whether Claude Desktop or the Claude Code CLI is running.
function claudeOpen() {
  return new Promise(resolve => {
    if (win) return execFile('tasklist', ['/FO', 'CSV', '/NH'], { windowsHide: true }, (err, out) => resolve(err ? null : /"claude\.exe"/i.test(out)));
    execFile('ps', ['-A', '-o', 'args='], { maxBuffer: 8 << 20 }, (err, out) => {
      if (err) return resolve(null);
      resolve(String(out).split('\n').some(l => {
        const exe = path.basename(l.trim().split(/\s+/)[0] || '').toLowerCase();
        return exe === 'claude' || l.includes('@anthropic-ai/claude-code') || l.includes('/Claude.app/Contents/MacOS/Claude');
      }));
    });
  });
}

// Claude Desktop registers claude:// links; without it, Clawd opens a terminal running claude instead.
const desktopInstalled = () => { try { return !!app.getApplicationNameForProtocol('claude://'); } catch (err) { return false; } };
const desktopRoots = win ? [path.join(process.env.LOCALAPPDATA || '', 'Claude-Data')]
  : mac ? ['Claude', 'Claude-Data'].map(n => path.join(home, 'Library/Application Support', n))
  : ['Claude', 'Claude-Data'].map(n => path.join(process.env.XDG_CONFIG_HOME || path.join(home, '.config'), n));

function openMain(host, cwd) {
  if (desktopInstalled()) { shell.openExternal(Events.sessionLink(host)); return; }
  const dir = cwd && fs.existsSync(cwd) ? cwd : home;
  if (mac) {
    const q = s => "'" + s.replace(/'/g, "'\\''") + "'", as = s => '"' + s.replace(/\\/g, '\\\\').replace(/"/g, '\\"') + '"';
    execFile('osascript', ['-e', 'tell application "Terminal" to do script ' + as('cd ' + q(dir) + ' && claude'), '-e', 'tell application "Terminal" to activate']);
    return;
  }
  if (win) { const p = spawn('wt.exe', ['-d', dir, 'claude'], { detached: true, stdio: 'ignore' }); p.on('error', () => spawn('cmd.exe', ['/k', 'claude'], { cwd: dir, detached: true, stdio: 'ignore' })); return; }
  const terms = [['x-terminal-emulator', ['-e', 'claude']], ['gnome-terminal', ['--working-directory=' + dir, '--', 'claude']], ['konsole', ['--workdir', dir, '-e', 'claude']],
    ['xfce4-terminal', ['--working-directory=' + dir, '-x', 'claude']], ['kitty', ['--directory', dir, 'claude']], ['alacritty', ['--working-directory', dir, '-e', 'claude']],
    ['wezterm', ['start', '--cwd', dir, 'claude']], ['xterm', ['-e', 'claude']]];
  const t = terms.find(([name]) => onPath(name));
  if (t) spawn(t[0], t[1], { cwd: dir, detached: true, stdio: 'ignore' }).unref();
}
function openMini(host) { if (desktopInstalled() && host && Events.LocalId.test(host)) shell.openExternal(Events.sessionLink(host)); } // CLI only: nothing

// Linux (X11): is the active window fullscreen? Read with xprop every half second; without xprop, never hide.
let fullscreen = false, fsChecking = false, lastFsCheck = 0;
function checkFullscreen() {
  if (!linux || fsChecking || Date.now() - lastFsCheck < 500) return;
  fsChecking = true; lastFsCheck = Date.now();
  execFile('xprop', ['-root', '_NET_ACTIVE_WINDOW'], { timeout: 1000 }, (err, out) => {
    const id = /window id # (0x[0-9a-f]+)/i.exec(String(out || ''));
    if (err || !id || id[1] === '0x0') { fullscreen = false; fsChecking = false; return; }
    execFile('xprop', ['-id', id[1], '_NET_WM_STATE'], { timeout: 1000 }, (err2, out2) => {
      fullscreen = !err2 && String(out2).includes('_NET_WM_STATE_FULLSCREEN');
      fsChecking = false;
    });
  });
}

// ---- the overlays: one transparent window per display, click-through except where a Clawd is
let overlays = [];
let displays = [];
function readDisplays() {
  const primary = screen.getPrimaryDisplay();
  displays = screen.getAllDisplays().sort((a, b) => (a.id === primary.id ? -1 : b.id === primary.id ? 1 : 0))
    .map(d => ({ id: d.id, bounds: d.bounds, workArea: d.workArea }));
}

function createOverlays() {
  for (const o of overlays) if (!o.win.isDestroyed()) o.win.destroy();
  readDisplays();
  overlays = displays.map(d => {
    const w = new BrowserWindow({
      x: d.bounds.x, y: d.bounds.y, width: d.bounds.width, height: d.bounds.height,
      transparent: true, frame: false, resizable: false, movable: false, minimizable: false, maximizable: false, fullscreenable: false,
      skipTaskbar: true, hasShadow: false, focusable: false, alwaysOnTop: true, show: false, enableLargerThanScreen: true,
      backgroundColor: '#00000000', type: mac ? 'panel' : undefined, // a mac panel never activates the app when clicked
      webPreferences: { preload: path.join(__dirname, 'preload.js'), contextIsolation: true, nodeIntegration: false, sandbox: true,
        backgroundThrottling: false, autoplayPolicy: 'no-user-gesture-required' },
    });
    w.setAlwaysOnTop(true, mac ? 'status' : 'screen-saver'); // mac: above the Dock and menu bar, below menus
    if (mac) w.setVisibleOnAllWorkspaces(true, { visibleOnFullScreen: false }); // a fullscreen app's Space stays Clawd-free
    w.setIgnoreMouseEvents(true, { forward: true });
    w.loadFile(path.join(__dirname, 'overlay.html'));
    w.once('ready-to-show', () => w.showInactive());
    return { win: w, display: d, through: true, shown: true };
  });
}

// ---- the world
const clock = process.hrtime.bigint();
let world;
const env = {
  now: () => Number(process.hrtime.bigint() - clock) / 1e9,
  cursor: () => screen.getCursorScreenPoint(),
  displays: () => displays,
  hiddenAt: () => fullscreen,
  play: name => { const o = overlays.find(x => !x.win.isDestroyed()); if (o) o.win.webContents.send('sound', name); },
  log, settings, openMain, openMini, probeUsage, claudeOpen,
  ultracode: host => Events.ultracodeFromDesktop(desktopRoots, host),
  quit: () => app.quit(),
};

let lastPaint = 0;
function frame() {
  if (!world) return;
  checkFullscreen();
  const fast = world.tick();
  // the mouse goes to the overlay only over a Clawd or a mini, or while one is held
  const c = env.cursor(), grab = world.holding || world.hitTest(c) != null;
  for (const o of overlays) {
    if (o.win.isDestroyed()) continue;
    const b = o.display.bounds, here = c.x >= b.x && c.x < b.x + b.width && c.y >= b.y && c.y < b.y + b.height;
    const through = !(grab && (here || world.holding));
    if (through !== o.through) { o.through = through; o.win.setIgnoreMouseEvents(through, { forward: true }); }
    const show = !fullscreen; // nothing over a fullscreen game
    if (show !== o.shown) { o.shown = show; if (show) o.win.showInactive(); else o.win.hide(); }
  }
  const t = env.now();
  if (fast || t - lastPaint >= 1 / 30) { // every frame while something flies; ~30 fps is plenty for strolling
    lastPaint = t;
    const scene = world.scene();
    for (const o of overlays) if (!o.win.isDestroyed() && o.shown) o.win.webContents.send('frame', { origin: { x: o.display.bounds.x, y: o.display.bounds.y }, ...scene });
  }
}

// ---- mouse, from the overlays
ipcMain.on('mouse', (event, type, button) => {
  if (!world) return;
  if (type === 'down' && button === 0) world.leftDown();
  else if (type === 'up' && button === 0) world.leftUp();
  else if (type === 'released' && world.buttonDown) world.leftUp(); // the button came up somewhere we didn't hear it
  else if (type === 'menu') {
    const hit = world.hitTest(env.cursor());
    if (hit) showMenu(hit.pet, BrowserWindow.fromWebContents(event.sender));
  }
});

function showMenu(pet, owner) {
  const rows = world.usage ? world.usage.rows(unixNow()) : ['Usage: checking...', null];
  const sep = { type: 'separator' };
  const template = [
    { label: rows[0], enabled: false }, rows[1] ? { label: rows[1], enabled: false } : null, sep,
    { label: 'Open Claude', click: () => openMain(pet.lastHost, pet.lastCwd) },
    { label: pet.stopSession ? "Stopping at Claude's next step..." : 'Stop current turn', enabled: !pet.stopSession && pet.busy && pet.lastSession !== '',
      click: () => { pet.stopSession = pet.lastSession; pet.stopAsked = pet.t; } },
    sep,
    { label: 'Gravity', type: 'checkbox', checked: settings.get('Gravity', true), click: it => settings.set('Gravity', it.checked) }, // every Clawd
    { label: 'Subagents', type: 'checkbox', checked: settings.get('Subagents', true), click: it => settings.set('Subagents', it.checked) },
    sep,
    { label: 'Preview', submenu: previewMenu(pet) },
    { label: 'Set up the Claude Code plugin', click: () => installPlugin(true) },
    { label: 'Quit', click: () => app.quit() }, // every Clawd
  ].filter(Boolean);
  Menu.buildFromTemplate(template).popup({ window: owner || undefined });
}

// Try every state by hand. Spawns here don't count as Claude working, and the next real event replaces the rest.
function previewMenu(pet) {
  const items = [];
  for (const [label, kind] of [['Thinking', 'think'], ['Reading', 'read'], ['Searching', 'search'], ['Writing', 'write'], ['Executing', 'exec'],
    ['Planning', 'plan'], ['Asking you', 'ask'], ['Compacting', 'compact'], ['Tool failed', 'oops']])
    items.push({ label, click: () => pet.apply(pet.fake(kind)) });
  for (const tier of Sprite.Tiers) items.push({ label: 'Spawn ' + tier + ' subagent', click: () => pet.apply(pet.fake('spawn', tier)) });
  items.push({ label: 'Subagent finished', click: () => pet.apply(pet.fake('agentDone')) });
  items.push({ label: 'Waiting on subagents', click: () => { pet.apply(pet.fake('spawn', pet.mainTier)); pet.setMood(Mood.Idle); } }); // sits until "Subagent finished"
  items.push({ label: 'Turn ends', click: () => pet.apply(pet.fake('turnEnd')) });
  items.push({ label: 'Turn fails (API error)', click: () => pet.apply(pet.fake('failed')) });
  items.push({ label: 'Thrown (runs off scared)', click: () => pet.scare(0) });
  items.push({ type: 'separator' });
  items.push({ label: "Another session's Clawd (2 min)", click: () => world.previewClawd() });
  items.push({ label: 'Clawds chat', click: () => { pet.setMood(Mood.Idle); world.startChat(pet, world.pets.find(p => p !== pet && p.free) || world.previewClawd()); } });
  items.push({ label: 'Send extra Clawds away', click: () => { for (const p of world.pets.slice(1)) p.leaveAt = Math.min(p.leaveAt, p.t + 1.5); } }); // they wave goodbye and go
  items.push({ type: 'separator' });
  for (const tier of Sprite.Tiers) items.push({ label: 'Main agent on ' + tier, click: () => { pet.mainTier = tier; } }); // until Claude Code names the real model
  items.push({ label: 'Ultracode sparkle on/off', click: () => { pet.ultracode = !pet.ultracode; pet.wandPreviewUntil = pet.t + 30; } }); // 30 s before the real setting is read again
  items.push({ type: 'separator' });
  for (const pct of [0, 60, 75, 90, 100]) // the next real /usage check replaces these
    items.push({ label: pct === 100 ? 'Limit hit (1 minute)' : pct === 0 ? 'Usage at 0% (fresh)' : 'Usage at ' + pct + '%', click: () => {
      const u = new Usage(); u.Five = pct; u.FiveReset = unixNow() + (pct === 100 ? 60 : 3600); u.Week = pct / 2; u.WeekReset = unixNow() + 86400; u.SawFive = true;
      world.setUsage(u, false);
    } });
  return items;
}

// ---- the hook endpoint: the plugin's clawd-hook script posts each hook's JSON here and prints our reply
function startServer() {
  const server = http.createServer((req, res) => {
    // only our hook script: it sends this header, which a web page can't add to a request to localhost without a
    // CORS preflight we never answer; a browser always sends Origin
    if (req.method !== 'POST' || req.url !== '/hook' || req.headers['x-clawd-pet'] !== '1' || req.headers.origin) { res.writeHead(403); res.end(); return; }
    const chunks = [];
    let size = 0;
    req.on('data', d => { size += d.length; if (size <= 64 << 20) chunks.push(d); }); // Write inputs carry whole files
    req.on('end', () => {
      let reply = '';
      try { if (world) reply = world.hook(Buffer.concat(chunks).toString('utf8'), String(req.headers['x-claude-host'] || '')); } catch (err) { log('hook error: ' + err.message); }
      res.writeHead(200, { 'Content-Type': 'application/json' });
      res.end(reply);
    });
  });
  server.on('error', err => log('hook endpoint: ' + err.message + ' (port ' + PORT + ')'));
  server.listen(PORT, '127.0.0.1');
}

// ---- connecting to Claude Code: the plugin (hooks.json + clawd-hook) ships inside the app. It's copied to a fixed
// place (the app's own path can change: AppImages mount somewhere new each run) and installed with the claude CLI.
function installPlugin(loud) {
  const src = path.join(process.resourcesPath, 'marketplace'), dest = path.join(dataDir, 'marketplace');
  const report = (ok, msg) => {
    log('plugin setup: ' + msg);
    if (ok) settings.set('PluginInstalled', app.getVersion());
    if (loud) dialog.showMessageBox({ type: ok ? 'info' : 'warning', message: ok ? 'Clawd is connected to Claude Code.' : 'Clawd could not set up his Claude Code plugin.', detail: msg });
  };
  if (!app.isPackaged || !fs.existsSync(src)) return report(false, 'Run from source: add the repository folder as a marketplace instead (see README).');
  try {
    fs.rmSync(dest, { recursive: true, force: true });
    fs.cpSync(src, dest, { recursive: true });
    fs.chmodSync(path.join(dest, 'plugin', 'bin', 'clawd-hook'), 0o755);
  } catch (err) { return report(false, 'Copying the plugin failed: ' + err.message); }
  findClaude().then(bin => {
    if (!bin) return report(false, 'The claude command was not found. Install Claude Code, then choose "Set up the Claude Code plugin" from his menu.');
    execFile(bin, ['plugin', 'marketplace', 'add', dest], { timeout: 60000 }, () => { // already added is fine
      execFile(bin, ['plugin', 'marketplace', 'update', 'clawd_pet-local'], { timeout: 60000 }, () => {
        execFile(bin, ['plugin', 'install', 'clawd_pet@clawd_pet-local'], { timeout: 60000 }, (err, out, errOut) => {
          const text = (String(out) + String(errOut)).trim();
          report(!err || /already installed/i.test(text), text || (err ? err.message : 'installed'));
        });
      });
    });
  });
}

// Where the hook script finds Clawd to bring him out on SessionStart.
function writeLaunchFile() {
  if (!app.isPackaged) return;
  const target = mac ? path.resolve(process.execPath, '../../..') /* the .app */ : process.env.APPIMAGE || process.execPath;
  try { fs.mkdirSync(dataDir, { recursive: true }); fs.writeFileSync(path.join(dataDir, 'launch'), target); } catch (err) { log('launch file: ' + err.message); }
}

app.whenReady().then(() => {
  if (mac && app.dock) app.dock.hide(); // no Dock icon: he lives on your screen
  if (mac) powerSaveBlocker.start('prevent-app-suspension'); // App Nap would freeze him
  writeLaunchFile();
  readDisplays();
  world = new World(env);
  log('Clawd Pet ' + app.getVersion() + ' started on ' + process.platform);
  // Linux compositors need a moment before transparent windows come up transparent
  setTimeout(() => {
    createOverlays();
    for (const ev of ['display-added', 'display-removed', 'display-metrics-changed']) screen.on(ev, createOverlays);
    const loop = () => { try { frame(); } catch (err) { log('frame: ' + err.stack); } setTimeout(loop, 16); };
    loop();
  }, linux ? 400 : 0);
  startServer();
  if (settings.get('PluginInstalled', null) !== app.getVersion()) installPlugin(false); // first run, or a new version
});
app.on('second-instance', () => {}); // already out
app.on('window-all-closed', () => {}); // overlays come and go with displays; Quit is in his menu
