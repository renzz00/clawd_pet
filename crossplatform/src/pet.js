// The Clawds themselves: moods, poses, walking, physics, subagent minis, chatting, being thrown, usage.
// Ported from the Windows app's PetForm (claude_pet.cs) with the window plumbing taken out: everything here is in
// screen coordinates (DIPs), and the platform (Electron, or a test) is reached only through `env`:
//   env.now()            seconds, monotonic         env.cursor()      {x, y}
//   env.displays()       [{bounds, workArea}]       env.hiddenAt(x,y) a fullscreen app covers that spot
//   env.play(name)       beep | ouch | ask | sad     env.log(line)
//   env.settings         {get(k, def), set(k, v)}   env.openMain(host, cwd), env.openMini(host)
//   env.probeUsage()     Promise<Usage|null>         env.ultracode(host) -> true/false/null
//   env.claudeOpen()     Promise<bool>               env.quit()
'use strict';
const Sprite = require('./core/sprite');
const Events = require('./core/events');
const Physics = require('./core/physics');
const { Usage, now: unixNow } = require('./core/usage');

const Mood = { Idle: 'Idle', Thinking: 'Thinking', Reading: 'Reading', Searching: 'Searching', Writing: 'Writing', Executing: 'Executing',
  Planning: 'Planning', Asking: 'Asking', Compacting: 'Compacting', Attention: 'Attention', Failed: 'Failed' };

// Extra Clawds each wear a color of their own (the original stays orange), kept clear of his red flush and the
// purple sparkle. Lightness still follows the model.
const Hues = [210, 125, 50, 180, 320, 265];
const HueNames = ['blue', 'green', 'yellow', 'teal', 'pink', 'violet'];
// The red that builds up on each one's head as the limit nears, mixed to sit with his color.
const HueBlush = [Sprite.rgb(146, 72, 104), Sprite.rgb(150, 88, 52), Sprite.rgb(198, 88, 46), Sprite.rgb(150, 82, 62), Sprite.rgb(196, 52, 92), Sprite.rgb(150, 50, 96)];

const CELL = 3, MINI_CELL = 2, GRAVITY = 2600, SLAM = 2000, DRAG_START = 4;
const clamp = (v, m) => Math.max(-m, Math.min(m, v));
const rnd = () => Math.random();
const rndInt = (a, b) => a + Math.floor(Math.random() * (b - a)); // a <= n < b

function screenAt(env, x, y) {
  const ds = env.displays();
  const hit = ds.find(d => x >= d.bounds.x && x < d.bounds.x + d.bounds.width && y >= d.bounds.y && y < d.bounds.y + d.bounds.height);
  if (hit) return hit;
  let best = ds[0], bd = Infinity; // off every screen: the nearest one
  for (const d of ds) {
    const b = d.bounds, dx = Math.max(0, b.x - x, x - (b.x + b.width)), dy = Math.max(0, b.y - y, y - (b.y + b.height));
    if (dx * dx + dy * dy < bd) { bd = dx * dx + dy * dy; best = d; }
  }
  return best;
}
const bottomOf = r => r.y + r.height, rightOf = r => r.x + r.width;
const sameScreen = (a, b) => a.bounds.x === b.bounds.x && a.bounds.y === b.bounds.y;

class World {
  constructor(env) {
    this.env = env;
    this.pets = [];
    this.t = env.now();
    this.savedUsage = env.settings.get('Usage', null);
    this.usage = Usage.parse(this.savedUsage);
    this.nextUsageCheck = this.t + 3; this.lastUsageCheck = -999; this.usageChecking = false; // first check a few seconds in
    this.nextChat = this.t + 20;
    this.lastClaudeCheck = -999; this.claudeSeen = 0; this.claudeChecking = false;
    this.buttonDown = false; // the left button, as the overlays last heard it
    this.pets.push(new Pet(this, null));
  }

  get first() { return this.pets[0]; }

  // One frame for every Clawd. Returns whether anything is moving fast (frames should come quickly).
  tick() {
    const t = this.env.now();
    this.t = t;
    this.checkUsage(); this.maybeChat(); this.checkClaudeOpen();
    for (const p of this.pets.slice()) p.tick(t);
    return this.pets.some(p => p.dragging || p.airborne || p.parts.some(q => !q.Drop) || p.minis.some(m => m.Air || m.Held));
  }

  // ---- Claude Code's hooks
  // Returns the reply for the hook: a stop for "Stop current turn", else ''.
  hook(json, host) {
    const e = Events.parse(json, host);
    const pet = this.route(e);
    let stop = false;
    if (pet) {
      [stop, pet.stopSession] = Events.takeStop(pet.stopSession, e);
      pet.apply(e);
      if (stop) pet.setMood(Mood.Idle);
    }
    const sid = e.Session.length > 8 ? e.Session.slice(0, 8) : e.Session;
    this.env.log((e.Event || '(no event)') + (e.Tool ? ' ' + e.Tool : '') + (e.AgentType ? ' [' + e.AgentType + ']' : '') + (e.InSubagent ? ' (subagent)' : '') +
      '  session ' + sid + (pet ? '  -> Clawd ' + (this.pets.indexOf(pet) + 1) + ' ' + pet.mood : '') + (stop ? '  [stop delivered]' : ''));
    return stop ? '{"continue":false,"stopReason":"Stopped from Clawd Pet"}' : '';
  }

  // Each Claude Code session gets its own Clawd. A session's first main-agent event claims a Clawd: the original if
  // he's free, else one that's been quiet for 10 minutes, else a new one that arrives beside the original.
  route(e) {
    const first = this.first;
    if (e.Session === '') return first;
    const owner = this.pets.find(p => p.ownSession === e.Session);
    if (owner) return owner;
    if (e.Event === '') return null;
    if (e.InSubagent) return first; // a subagent event never starts a Clawd of its own
    if (e.Kind === '' || e.Kind === 'sessionEnd') return null; // nothing to show, or a session no Clawd follows has ended
    const free = this.pets.find(p => p.ownSession == null) || this.pets.find(p => p.quiet && p.leaveAt === Infinity) || this.newClawd();
    free.claim(e.Session);
    return free;
  }

  newClawd() {
    const p = new Pet(this, this.first);
    this.pets.push(p);
    p.puff(p.petX, p.petY - p.tall / 2, 0xffffff, Sprite.Steam, false);
    return p;
  }

  // A pretend Clawd for another session, on the next model along; he goes home after 2 minutes.
  previewClawd() {
    const p = this.newClawd();
    p.ownSession = 'preview ' + this.pets.length; // never a real session id
    p.mainTier = Sprite.Tiers[(this.pets.length - 1) % Sprite.Tiers.length];
    p.leaveAt = p.t + 120;
    return p;
  }

  // ---- usage: Claude Code's own /usage report, every 5 minutes and shortly after a turn ends
  setUsage(u, save) {
    if (this.usage) u.SawFive = u.SawFive || this.usage.SawFive; // remember a 5-hour window existed even after it resets
    this.usage = u;
    const text = u.serialize();
    if (save && text !== this.savedUsage) { this.env.settings.set('Usage', text); this.savedUsage = text; }
  }

  usageSoon() { this.nextUsageCheck = Math.min(this.nextUsageCheck, Math.max(this.t + 3, this.lastUsageCheck + 60)); }

  checkUsage() {
    if (this.t < this.nextUsageCheck || this.usageChecking) return;
    this.usageChecking = true;
    this.lastUsageCheck = this.t;
    this.nextUsageCheck = this.t + 300;
    Promise.resolve(this.env.probeUsage()).then(u => { if (u) this.setUsage(u, true); }, () => {}).then(() => { this.usageChecking = false; });
  }

  // ---- Clawd only stays out while Claude is open (Claude Desktop or the Claude Code CLI). After 20 s with neither,
  // he quits; the next session's SessionStart hook brings him back.
  checkClaudeOpen() {
    if (this.t - this.lastClaudeCheck < 5 || this.claudeChecking) return;
    this.lastClaudeCheck = this.t;
    this.claudeChecking = true;
    Promise.resolve(this.env.claudeOpen()).then(open => {
      if (open == null) return; // couldn't tell: stay
      if (open || this.claudeSeen === 0) this.claudeSeen = this.t; // counts from his start, too
      else if (this.t - this.claudeSeen > 20) { this.env.log('Claude is closed: Clawd goes home'); this.env.quit(); }
    }, () => {}).then(() => { this.claudeChecking = false; });
  }

  // ---- now and then two free Clawds on the same monitor walk up to each other and chat for a bit
  maybeChat() {
    if (this.t < this.nextChat || this.pets.length < 2) return;
    this.nextChat = this.t + 3; // look again soon
    const free = this.pets.filter(p => p.free && p.chatWith == null);
    for (const a of free) for (const b of free)
      if (a !== b && sameScreen(a.screen(), b.screen())) { this.startChat(a, b); return; }
  }

  startChat(a, b) {
    a.endChat(); b.endChat();
    this.nextChat = a.t + 30 + rnd() * 40;
    const wa = a.screen().workArea;
    const mid = Math.max(wa.x + 80, Math.min(rightOf(wa) - 80, (a.petX + b.petX) / 2)), gap = 44;
    const say = rndInt(0, Sprite.TalkCount);
    for (const p of [a, b]) {
      p.chatWith = p === a ? b : a;
      p.chatLead = p === a;
      p.chatSpot = mid + (p.petX <= p.chatWith.petX ? -gap : gap);
      p.chatStart = p.t; p.chatTalkFrom = -1; p.chatSay = say;
    }
    if (a.chatSpot === b.chatSpot) b.chatSpot = mid + gap; // standing on the same spot
    this.env.log('Clawd ' + (this.pets.indexOf(a) + 1) + ' and ' + (this.pets.indexOf(b) + 1) + ' walk over to chat');
  }

  // ---- the mouse (the overlays report the left button; positions come from env.cursor())
  // What's under the cursor, topmost first: carried/held minis, then the Clawds, then the other minis.
  hitTest(c) {
    const inside = (r, pad) => r && c.x >= r.x - pad && c.x < r.x + r.width + pad && c.y >= r.y - pad && c.y < r.y + r.height + pad;
    for (const p of this.pets) for (const m of p.minis) if ((m.Carried || m.Held) && inside(m.rect, 1)) return { pet: p, mini: m };
    for (let i = this.pets.length - 1; i >= 0; i--) if (!this.pets[i].hidden && !this.pets[i].poofed && inside(this.pets[i].rect, 1)) return { pet: this.pets[i] };
    for (const p of this.pets) for (const m of p.minis) if (!p.hidden && inside(m.rect, 1)) return { pet: p, mini: m };
    return null;
  }

  // Something we're holding on to: the overlay must keep the mouse while this is true.
  get holding() { return this.pets.some(p => p.pressed || p.dragging || p.pressedMini); }

  leftDown() {
    this.buttonDown = true;
    const c = this.env.cursor(), hit = this.hitTest(c);
    if (!hit) return;
    if (hit.mini) { if (!hit.pet.dragging) { hit.pet.pressedMini = hit.mini; hit.pet.miniPressAt = c; } }
    else { hit.pet.pressed = true; hit.pet.pressAt = c; }
  }

  leftUp() {
    this.buttonDown = false;
    for (const p of this.pets) p.leftUp();
  }

  // ---- what the overlays draw: every Clawd, mini and particle, in screen coordinates
  scene() {
    const items = [], front = [], parts = [];
    for (const p of this.pets) {
      if (p.hidden) continue;
      for (const m of p.minis) if (m.draw) (m.Carried || m.Held ? front : items).push(m.draw);
      if (p.draw && !p.poofed) items.push(p.draw);
      for (const q of p.parts) if (q.Life / q.Max > 0.15) parts.push([Math.round(q.X), Math.round(q.Y), MINI_CELL + 1, q.C]);
    }
    return { items: items.concat(front), parts };
  }
}

class Pet {
  constructor(world, near) {
    this.world = world; this.env = world.env;
    this.hue = -1;
    this.minis = []; this.parts = [];
    this.mood = Mood.Idle;
    this.ownSession = null; this.stopSession = null;
    this.chatWith = null; this.chatSpot = 0; this.chatLead = false; this.chatStart = 0; this.chatTalkFrom = -1; this.chatSay = 0;
    this.scaredUntil = 0; this.scaredDir = 0; this.leaveAt = Infinity; this.oopsUntil = 0; this.poofed = false; this.thrown = false;
    this.thinkSide = 1; this.facing = 1;
    this.t = world.t; this.moodStart = this.t; this.lastEvent = this.t; this.pauseUntil = 0; this.hurtUntil = 0;
    this.lastModelRead = -999; this.stopAsked = 0; this.lastTurnCheck = 0; this.previewing = false; this.ultracode = false;
    this.sweatDue = 0; this.lastUltraCheck = 0; this.wandPreviewUntil = 0; this.lastTranscript = '';
    this.vx = 0; this.vy = 0; this.dragVX = 0; this.dragVY = 0; this.fatigue = 0;
    this.moving = false; this.airborne = false; this.knocked = false; this.pressed = false; this.dragging = false; this.slammed = false;
    this.hidden = false; this.exhausted = false;
    this.pressAt = null; this.lastCursor = null; this.miniPressAt = null; this.miniLast = null; this.pressedMini = null;
    this.lastHost = ''; this.lastCwd = ''; this.lastSession = '';
    this.rect = null; this.draw = null;

    const ds = this.env.displays();
    const wa = near == null ? ds[0].workArea : near.screen().workArea;
    this.petX = this.targetX = this.anchorX = near == null ? wa.x + wa.width * 0.7
      : Math.max(wa.x + 40, Math.min(rightOf(wa) - 40, near.petX + (rnd() < 0.5 ? -1 : 1) * 90));
    this.petY = bottomOf(wa);
    this.mainTier = 'Opus';
    if (near == null) { const saved = this.env.settings.get('MainModel', 'Opus'); if (Sprite.Tiers.includes(saved)) this.mainTier = saved; }
    else { // the first color no other Clawd is wearing
      this.hue = Hues.findIndex((_, i) => world.pets.every(p => p.hue !== i));
      if (this.hue < 0) this.hue = rndInt(0, Hues.length); // more Clawds than colors
    }
  }

  get halfW() { return 17 * CELL / 2; }
  get tall() { return 10 * CELL; }
  get isOriginal() { return this.world.pets[0] === this; }
  get busy() { return this.mood !== Mood.Idle && this.mood !== Mood.Attention && this.mood !== Mood.Failed; }
  get leaving() { return this.t > this.leaveAt - 1.5; } // waving goodbye, then gone in a puff
  get slow() { return 1 - 0.6 * this.fatigue; } // 1 when fresh, 0.4 at the limit: stretches steps, hops and pauses
  // Subagents are out and the main agent has gone quiet for a few seconds: he sits down and fidgets until they're back.
  get waiting() { return this.minis.length > 0 && (this.mood === Mood.Idle || (this.mood === Mood.Thinking && this.t - this.lastEvent > 4)); }
  // On one tool call: when it finishes, he goes back to thinking.
  get atWork() { return [Mood.Reading, Mood.Searching, Mood.Writing, Mood.Executing, Mood.Planning, Mood.Asking].includes(this.mood); }
  get quiet() { return this.t - this.lastEvent > 600 && this.minis.length === 0 && !this.busy && !this.dragging; } // free for another session
  // Free to wander, and so to chat: idle, on his feet, awake, not scared, sitting, hidden or leaving.
  get free() { return this.mood === Mood.Idle && !this.airborne && !this.dragging && !this.exhausted && !this.waiting && this.t >= this.hurtUntil && this.t >= this.scaredUntil && !this.hidden && !this.leaving; }
  get gravityOn() { return this.env.settings.get('Gravity', true); }
  get minisOn() { return this.env.settings.get('Subagents', true); }

  screen() { return screenAt(this.env, this.petX, this.petY - 1); }
  miniGround() { return bottomOf(this.screen().workArea); } // minis gather on the taskbar under him
  groundAt(x, y) { return bottomOf(screenAt(this.env, x, y - 1).workArea); }
  screens() { return this.env.displays().map(d => d.bounds); }
  number() { return this.world.pets.indexOf(this) + 1; }

  // His model's shade, in his own color if he's an extra Clawd. His minis wear it too.
  tint(tier) { return this.hue < 0 ? Sprite.tierColor(tier) : Sprite.withHue(Sprite.tierColor(tier), Hues[this.hue]); }

  claim(session) {
    this.ownSession = session; this.stopSession = null; this.lastTranscript = ''; this.lastHost = '';
    this.lastModelRead = -999; // read the new session's model right away
  }

  setMainTier(tier) {
    if (tier == null || tier === this.mainTier) return;
    this.mainTier = tier;
    if (this.isOriginal) this.env.settings.set('MainModel', tier); // the original remembers his color across restarts
    this.env.log('Clawd ' + this.number() + ' is on ' + tier + (this.hue >= 0 ? ' (' + HueNames[this.hue] + ')' : ''));
  }

  fake(kind, tier) { return { Kind: kind, Tier: tier || 'Opus', AgentType: 'preview', Topic: 'preview', Host: this.lastHost, Event: '', Session: '', InSubagent: false, Transcript: '', Model: '', Cwd: '', Inherit: false }; }

  apply(e) {
    const t = this.t;
    if (!e.InSubagent && e.Session !== '') this.lastSession = e.Session;
    if (!e.InSubagent) {
      if (e.Transcript !== '' && e.Event !== '') this.lastTranscript = e.Transcript;
      if (e.Model !== '') this.setMainTier(Events.tierOf(e.Model, ''));
      else if (e.Transcript !== '' && t - this.lastModelRead > 2) { this.lastModelRead = t; this.setMainTier(Events.mainTierFromTranscript(e.Transcript)); }
    }
    if (e.Kind === '') return;
    if (e.Host !== '') this.lastHost = e.Host;
    if (e.Cwd !== '') this.lastCwd = e.Cwd;
    this.lastEvent = t;
    this.previewing = e.Event === ''; // a Preview click, not Claude Code: no turn to watch the transcript for
    switch (e.Kind) {
      case 'think': this.setMood(Mood.Thinking); break;
      case 'read': this.setMood(Mood.Reading); break;
      case 'search': this.setMood(Mood.Searching); break;
      case 'write': this.setMood(Mood.Writing); break;
      case 'exec': this.setMood(Mood.Executing); break;
      case 'plan': this.setMood(Mood.Planning); break;
      case 'ask': this.setMood(Mood.Asking); break;
      case 'compact': this.setMood(Mood.Compacting); break;
      case 'compactDone': if (this.mood === Mood.Compacting) this.setMood(e.Topic === 'manual' ? Mood.Idle : Mood.Thinking); break; // /compact isn't a turn
      case 'toolDone': if (this.atWork) this.setMood(Mood.Thinking); break;
      case 'oops': // a tool failed: a wince and a puff of smoke, then back to thinking
        this.oopsUntil = t + 0.9;
        this.puff(this.petX + this.facing * this.halfW * 0.6, this.petY - this.tall, Sprite.Steam, 0xffffff, false);
        if (this.atWork) this.setMood(Mood.Thinking);
        break;
      case 'spawn': this.spawn(e); if (!this.atWork && e.Event !== '') this.setMood(Mood.Thinking); break; // a Preview spawn isn't Claude working
      case 'agentDone': this.despawn(e.AgentType); break;
      case 'turnEnd':
        if (!(this.mood === Mood.Attention && t - this.moodStart < 15)) this.setMood(Mood.Attention); // the transcript may have told us first
        this.world.usageSoon(); // a turn just used some
        break;
      case 'failed': // the turn died on an API error: a rain cloud instead of the jumping
        this.setMood(Mood.Failed);
        this.world.usageSoon(); // maybe a limit was hit
        break;
      case 'sessionEnd': // the session closed: an extra Clawd waves goodbye and goes; the original is free again
        this.setMood(Mood.Idle);
        if (this.isOriginal) this.ownSession = null;
        else this.leaveAt = Math.min(this.leaveAt, t + 1.5);
        break;
    }
  }

  setMood(m) {
    if (m === this.mood && m !== Mood.Attention) return;
    this.mood = m;
    this.moodStart = this.t;
    const loud = !this.hidden && !this.exhausted; // no sounds into a fullscreen game, or in his sleep
    if (m === Mood.Asking && loud) this.env.play('ask');
    if (m === Mood.Failed && loud) this.env.play('sad');
    if (m === Mood.Thinking || m === Mood.Searching) {
      this.thinkSide = this.facing;
      const wa = this.screen().workArea;
      this.anchorX = Math.max(wa.x + 80, Math.min(rightOf(wa) - 80, this.petX));
      this.targetX = this.anchorX + 50;
    }
    if (m === Mood.Attention && loud) this.env.play('beep');
    if (m === Mood.Idle) { this.targetX = this.petX; this.pauseUntil = this.t + 2; }
  }

  spawn(e) {
    const tier = e.Inherit ? this.mainTier : e.Tier; // no model of its own: same model as the main agent
    const b = this.tint(tier), j = rndInt(-9, 10); // every subagent gets its own slight shade
    const k = v => Math.max(0, Math.min(255, v));
    const m = {
      Tier: tier, AgentType: e.AgentType, Topic: e.Topic, Host: e.Host, Born: this.t, Seed: rnd() * 10,
      Color: Sprite.rgb(k(((b >> 16) & 255) + j), k(((b >> 8) & 255) + Math.trunc(j * 2 / 3)), k((b & 255) + Math.trunc(j / 2))),
      X: this.petX + this.facing * 24, Y: this.miniGround(), VX: 0, VY: 0, JitterX: 0, JitterY: 0, Facing: 1,
      Moving: false, Air: false, Carried: false, Held: false, Knocked: false, Thrown: false, ScaredUntil: 0, ScaredDir: 1, rect: null, draw: null,
    };
    this.minis.push(m);
    if (this.minisOn) this.puff(m.X, m.Y - 12, 0xffffff, Sprite.Steam, true);
  }

  // SubagentStop only names the agent type, so the oldest mini of that type goes first. A type with no mini
  // (Claude Desktop runs a helper agent of its own at the end of each turn) removes nothing.
  despawn(agentType) {
    const m = this.minis.find(x => x.AgentType === agentType);
    if (!m) return;
    this.minis.splice(this.minis.indexOf(m), 1);
    if (this.minisOn) this.puff(m.X, m.Y - 12, 0xffffff, Sprite.Steam, true);
  }

  // Drops of sweat per second: none until 35% of the limit, then more and more often; flailing makes him sweat regardless.
  static sweatRate(fatigue, flailing) { return Math.max(0, fatigue - 0.35) * 5 + (flailing ? 4 : 0); }

  // One drop off the top of his head, to one side; flung outward and upward while he's being swung around.
  sweat() {
    const side = rnd() < 0.5 ? -1 : 1, fling = this.dragging ? 1 : 0, life = 0.6 + rnd() * 0.4;
    this.parts.push({
      X: this.petX + side * this.halfW * 0.7, Y: this.petY - this.tall * 0.8, Life: life, Max: life, Drop: true, Ground: false,
      VX: side * (20 + rnd() * 40 + fling * (80 + rnd() * 140)), VY: -(rnd() * 50 + fling * (60 + rnd() * 120)),
      C: rndInt(0, 3) === 0 ? Sprite.SweatTrail : Sprite.Sweat,
    });
  }

  puff(x, y, a, b, ground) {
    for (let i = 0; i < 14; i++) {
      const ang = rnd() * Math.PI * 2, v = 25 + rnd() * 45, life = 0.35 + rnd() * 0.3;
      this.parts.push({ X: x, Y: y, VX: Math.cos(ang) * v, VY: Math.sin(ang) * v, Life: life, Max: life, C: i % 3 === 0 ? a : b, Ground: ground, Drop: false });
    }
  }

  // Thrown: once he's down (and done seeing stars) he runs off for a few seconds, scared.
  scare(dir) {
    this.scaredUntil = Math.max(this.t, this.hurtUntil) + 3.5;
    this.scaredDir = dir !== 0 ? dir : rnd() < 0.5 ? -1 : 1;
    this.endChat();
  }

  endChat() {
    const o = this.chatWith;
    if (o == null) return;
    this.chatWith = null; this.chatTalkFrom = -1; this.targetX = this.petX;
    this.pauseUntil = this.t + 1 + rnd() * 2; // a moment before wandering off
    o.endChat();
  }

  tick(now) {
    const dt = Math.min(0.05, now - this.t);
    this.t = now;
    const t = now, env = this.env, world = this.world;
    if (!this.isOriginal) {
      if (this.quiet && t - this.lastEvent > 1200) this.leaveAt = Math.min(this.leaveAt, t + 1.5); // his session has been quiet 20 minutes
      if (this.leaving) this.endChat();
      if (!this.poofed && t > this.leaveAt - 0.35) { this.poofed = true; this.puff(this.petX, this.petY - this.tall / 2, 0xffffff, Sprite.Steam, false); }
      if (t > this.leaveAt) { world.pets.splice(world.pets.indexOf(this), 1); return; }
    }
    if (this.stopSession != null && t - this.stopAsked > 120) this.stopSession = null; // a stop nobody picked up never lingers
    if (t - this.lastUltraCheck > 3 && t > this.wandPreviewUntil) { // Ultracode can be toggled any time, not just between hooks
      this.lastUltraCheck = t;
      const on = env.ultracode(this.lastHost);
      if (on != null) this.ultracode = on;
    }
    // quiet for a few seconds while "busy": check whether the turn actually ended without a Stop hook reaching us
    if (this.busy && !this.previewing && t - this.lastEvent > 6 && t - this.lastTurnCheck > 2 && this.lastTranscript !== '') {
      this.lastTurnCheck = t;
      if (Events.turnFinished(this.lastTranscript)) {
        env.log('transcript shows the turn ended (no Stop hook arrived)  -> Attention');
        this.stopSession = null;
        this.setMood(Mood.Attention);
      }
    }
    const unix = unixNow();
    this.fatigue = world.usage ? world.usage.fatigue(unix) : 0;
    this.exhausted = !!world.usage && world.usage.exhausted(unix);

    if (!this.dragging) this.hidden = env.hiddenAt(this.petX, this.petY - this.tall / 2);
    if (this.hidden) return;

    const c = env.cursor();
    if (this.pressed && !this.dragging && !this.slammed && Math.abs(c.x - this.pressAt.x) + Math.abs(c.y - this.pressAt.y) > DRAG_START) {
      this.dragging = this.airborne = true;
      this.lastCursor = c;
      this.dragVX = this.dragVY = 0;
    }
    this.handleMiniPress(c);
    if (this.chatWith != null) {
      const o = this.chatWith;
      if (this.chatTalkFrom < 0 && Math.abs(this.petX - this.chatSpot) < 2 && Math.abs(o.petX - o.chatSpot) < 2) { // both there
        this.chatTalkFrom = o.chatTalkFrom = t;
        env.log('Clawd ' + this.number() + ' and ' + o.number() + ' start talking');
      }
      const why = !world.pets.includes(o) ? 'the other left' : !this.free ? 'Clawd ' + this.number() + ' got busy' : !o.free ? 'Clawd ' + o.number() + ' got busy'
        : this.chatTalkFrom < 0 ? (t - this.chatStart > 25 ? 'never met up' : null) : t - this.chatTalkFrom > 9.6 ? 'done talking' : null;
      if (why != null) { env.log('chat over: ' + why); this.endChat(); }
    }
    if (this.dragging) this.drag(c, dt);
    else if (this.airborne) this.fly(dt);
    else this.stroll(dt);

    if (this.busy && this.mood !== Mood.Asking && t - this.lastEvent > 300) this.setMood(Mood.Idle); // lost the Stop hook (a question can wait longer)
    if (this.mood === Mood.Asking && t - this.lastEvent > 1800) this.setMood(Mood.Idle);
    if ((this.mood === Mood.Attention || this.mood === Mood.Failed) && t - this.moodStart > 15) this.setMood(Mood.Idle);
    this.updateMinis(dt, c);
    if (!this.exhausted) { // asleep at the limit, he stops sweating
      this.sweatDue += Pet.sweatRate(this.fatigue, this.dragging || t < this.scaredUntil) * dt;
      for (; this.sweatDue >= 1; this.sweatDue--) this.sweat();
    }
    const damp = Math.pow(0.042, dt); // the same drag at any framerate
    for (const p of this.parts) {
      p.Life -= dt; p.X += p.VX * dt; p.Y += p.VY * dt;
      if (p.Drop) p.VY += GRAVITY * 0.5 * dt; // sweat falls
      else { p.VX *= damp; p.VY *= damp; }
    }
    this.parts = this.parts.filter(p => p.Life > 0);
    this.layout();
  }

  // He dangles from the cursor by the top of his head; hitting an outer screen edge too fast hurts.
  drag(c, dt) {
    if (dt > 0) {
      const k = Math.min(1, dt / 0.03); // smoothing that behaves the same at any framerate
      this.dragVX += ((c.x - this.lastCursor.x) / dt - this.dragVX) * k;
      this.dragVY += ((c.y - this.lastCursor.y) / dt - this.dragVY) * k;
    }
    this.lastCursor = c;
    const o = { x: c.x, y: c.y + this.tall, vx: this.dragVX, vy: this.dragVY };
    const hit = Physics.walls(this.screens(), o, this.halfW, this.tall, false);
    this.petX = o.x; this.petY = o.y;
    if (hit > SLAM) {
      this.dragging = false;
      this.slammed = this.thrown = true; // forcibly dropped: the rest of this press is ignored
      this.vx = -clamp(this.dragVX, SLAM) * 0.3; // knocked back off the edge
      this.vy = -clamp(this.dragVY, SLAM) * 0.3;
      this.hurt();
      for (const m of this.minis) if (m.Carried) this.scatter(m, this.vx, this.vy, true); // the whole bundle comes off the cursor
    }
  }

  release() {
    const g = this.gravityOn; // without gravity he stays exactly where you let go
    this.vx = g ? clamp(this.dragVX * 0.7, SLAM * 1.5) : 0;
    this.vy = g ? clamp(this.dragVY * 0.7, SLAM * 1.5) : 0;
    this.airborne = true;
    this.thrown = Math.abs(this.vx) + Math.abs(this.vy) > 500; // a throw, not just being set down
    for (const m of this.minis) if (m.Carried) this.scatter(m, this.vx, this.vy, false);
  }

  // Thrown minis each fly off at a slightly different angle and speed, with a little pop upward.
  scatter(m, bvx, bvy, knocked) {
    m.Carried = false;
    m.Knocked = knocked;
    m.Thrown = this.thrown; // thrown along with him: scared too
    if (!this.gravityOn && !knocked) { m.VX = m.VY = 0; return; } // no gravity: they hover with him
    const a = (rnd() - 0.5) * 0.6, sp = 0.4 + rnd() * 0.2; // about half his throw, so they land near him
    m.VX = (bvx * Math.cos(a) - bvy * Math.sin(a)) * sp + (rnd() - 0.5) * 140;
    m.VY = (bvx * Math.sin(a) + bvy * Math.cos(a)) * sp - (60 + rnd() * 110);
  }

  hurt() {
    this.hurtUntil = this.t + 2.2;
    this.knocked = true; // a hurt Clawd falls even with gravity off
    this.airborne = true;
    if (!this.hidden) this.env.play('ouch');
    this.puff(this.petX, this.petY - this.tall / 2, Sprite.Star, 0xffffff, false);
  }

  fly(dt) {
    if (this.gravityOn || this.knocked) this.vy += GRAVITY * dt;
    else this.vx = this.vy = 0; // hovering where he was dropped
    this.petX += this.vx * dt;
    this.petY += this.vy * dt;
    const ground = bottomOf(this.screen().workArea);
    if (this.petY >= ground) {
      this.petY = ground;
      if (this.vy > 500) { this.vy = -this.vy * 0.3; this.vx *= 0.6; } // bounce
      else {
        this.airborne = this.knocked = false; this.vx = this.vy = 0; this.targetX = this.anchorX = this.petX; this.pauseUntil = this.t + 1;
        if (this.thrown) this.scare(Math.sign(this.petX - this.env.cursor().x)); // away from whoever threw him
        this.thrown = false;
      }
    }
    const o = { x: this.petX, y: this.petY, vx: this.vx, vy: this.vy };
    const hit = Physics.walls(this.screens(), o, this.halfW, this.tall, true);
    this.petX = o.x; this.petY = o.y; this.vx = o.vx; this.vy = o.vy;
    if (hit > SLAM) this.hurt(); // thrown into an edge
  }

  stroll(dt) {
    const wa = this.screen().workArea, t = this.t;
    this.petY = bottomOf(wa); // follows the taskbar/dock if it moves or resizes
    const speed = 28 * (1 - 0.75 * this.fatigue); // he slows down as the usage limit runs out
    this.moving = false;
    if (t < this.hurtUntil || this.exhausted || this.leaving) return; // seeing stars, asleep, or waving goodbye
    if (t < this.scaredUntil) { // running off after being thrown; turns back at the screen's edge
      const lo = wa.x + 30, hi = rightOf(wa) - 30;
      this.petX += this.scaredDir * 120 * dt;
      if (this.petX <= lo || this.petX >= hi) { this.scaredDir = -this.scaredDir; this.petX = Math.max(lo, Math.min(hi, this.petX)); }
      this.facing = this.scaredDir;
      this.moving = true;
      return;
    }
    if (this.waiting) return; // sitting, waiting on subagents
    switch (this.mood) {
      case Mood.Idle:
        if (this.chatWith != null) { // walk over to the other Clawd, then face him
          this.targetX = this.chatSpot;
          if (Math.abs(this.targetX - this.petX) >= 2) this.walk(speed * 1.3, dt);
          else this.facing = this.chatWith.petX > this.petX ? 1 : -1;
          break;
        }
        if (t < this.pauseUntil) break;
        if (Math.abs(this.targetX - this.petX) < 2) {
          this.pauseUntil = t + (1.5 + rnd() * 5) / this.slow; // longer rests when tired
          this.targetX = wa.x + 40 + rnd() * (wa.width - 80);
          break;
        }
        this.walk(speed, dt);
        break;
      case Mood.Thinking: // prance back and forth around where the thought started
      case Mood.Searching: // or, slower, peer around through the magnifying glass
        if (Math.abs(this.targetX - this.petX) < 2) this.targetX = this.anchorX + (this.targetX > this.anchorX ? -50 : 50);
        this.walk(speed * (this.mood === Mood.Searching ? 0.45 : 0.8), dt);
        break;
    }
    this.petX = Math.max(wa.x + 30, Math.min(rightOf(wa) - 30, this.petX));
  }

  walk(speed, dt) {
    const d = this.targetX - this.petX;
    this.petX += Math.sign(d) * Math.min(Math.abs(d), speed * dt);
    this.facing = d > 0 ? 1 : -1;
    this.moving = true;
  }

  miniCell(m) { return m.Tier === 'Fable' ? CELL * Sprite.FableScale : MINI_CELL; }

  updateMinis(dt, cursor) {
    const t = this.t;
    this.minis = this.minis.filter(m => t - m.Born <= 1800); // shortcut: a SubagentStop we never saw; 30 min fallback
    const screens = this.screens(), gap = 6;
    let left = 17 * CELL / 2 + gap, right = left; // line up beside Clawd by real widths
    for (let i = 0; i < this.minis.length; i++) {
      const m = this.minis[i], cs = this.miniCell(m), w = 17 * cs, h = 10 * cs, side = i % 2 === 0 ? -1 : 1, off = (side < 0 ? left : right) + w / 2;
      if (side < 0) left += w + gap; else right += w + gap;

      if (m.Held) { // dangling from the cursor by itself
        if (dt > 0) {
          const k = Math.min(1, dt / 0.03);
          m.VX += ((cursor.x - this.miniLast.x) / dt - m.VX) * k;
          m.VY += ((cursor.y - this.miniLast.y) / dt - m.VY) * k;
        }
        this.miniLast = cursor;
        const o = { x: cursor.x, y: cursor.y + h, vx: 0, vy: 0 };
        Physics.walls(screens, o, w / 2, h, false);
        m.X = o.x; m.Y = o.y;
        continue;
      }
      if (this.dragging && this.minisOn) { // they all grab on to the cursor with him
        if (!m.Carried) {
          m.Carried = m.Air = true;
          m.JitterX = (rnd() - 0.5) * 2 * this.halfW;
          m.JitterY = (2 + rnd() * 4) * CELL;
        }
        const k = Math.min(1, 14 * dt);
        m.X += (cursor.x + m.JitterX - m.X) * k;
        m.Y += (cursor.y + h + m.JitterY - m.Y) * k;
        m.VX = m.VY = 0;
        continue;
      }
      if (m.Air) {
        if (this.gravityOn || m.Knocked) m.VY += GRAVITY * dt;
        else m.VX = m.VY = 0;
        m.X += m.VX * dt;
        m.Y += m.VY * dt;
        const g = this.groundAt(m.X, m.Y);
        if (m.Y >= g) {
          m.Y = g;
          if (m.VY > 500) { m.VY = -m.VY * 0.3; m.VX *= 0.6; }
          else {
            m.Air = m.Knocked = false; m.VX = m.VY = 0;
            if (m.Thrown) { m.ScaredUntil = t + 3; m.ScaredDir = m.X >= cursor.x ? 1 : -1; } // runs off, away from you
            m.Thrown = false;
          }
        }
        const o = { x: m.X, y: m.Y, vx: m.VX, vy: m.VY };
        Physics.walls(screens, o, w / 2, h, true);
        m.X = o.x; m.Y = o.y; m.VX = o.vx; m.VY = o.vy;
        continue;
      }
      m.Y = this.groundAt(m.X, m.Y); // walking on whichever taskbar it landed on
      if (t < m.ScaredUntil) { // scared after a throw: scurries off, turning back at the screen's edge, then comes back
        const wa = screenAt(this.env, m.X, m.Y - 1).workArea;
        m.X += m.ScaredDir * 130 * dt;
        if (m.X < wa.x + w / 2 || m.X > rightOf(wa) - w / 2) { m.ScaredDir = -m.ScaredDir; m.X = Math.max(wa.x + w / 2, Math.min(rightOf(wa) - w / 2, m.X)); }
        m.Facing = m.ScaredDir;
        m.Moving = true;
        continue;
      }
      const target = this.petX + side * off, d = target - m.X;
      // follow smoothly (no stop-start while Clawd walks) and only turn while walking, so eyes don't flicker
      m.Moving = Math.abs(d) > (m.Moving ? 1 : 6);
      if (m.Moving) {
        m.X += Math.sign(d) * Math.min(75 * dt, Math.abs(d) * Math.min(1, 6 * dt));
        m.Facing = d > 0 ? 1 : -1;
      }
    }
  }

  // Polls the left button rather than waiting for a mouse-up on the mini: it may have moved to another window.
  handleMiniPress(c) {
    const m = this.pressedMini;
    if (!m) return;
    if (!this.minis.includes(m)) { this.pressedMini = null; return; } // it finished while held
    if (!this.world.buttonDown) {
      this.pressedMini = null;
      if (!m.Held) { this.env.openMini(m.Host); return; } // a click, not a drag
      m.Held = false;
      const g = this.gravityOn; // without gravity it stays where you let go
      m.VX = g ? clamp(m.VX * 0.7, SLAM * 1.5) : 0;
      m.VY = g ? clamp(m.VY * 0.7, SLAM * 1.5) : 0;
      m.Thrown = Math.abs(m.VX) + Math.abs(m.VY) > 500;
      return;
    }
    if (!m.Held && Math.abs(c.x - this.miniPressAt.x) + Math.abs(c.y - this.miniPressAt.y) > DRAG_START) {
      m.Held = m.Air = true;
      m.Carried = false;
      m.VX = m.VY = 0;
      this.miniLast = c;
    }
  }

  leftUp() {
    const wasPressed = this.pressed, wasDragging = this.dragging, wasSlammed = this.slammed;
    this.pressed = this.dragging = this.slammed = false;
    if (wasDragging) { this.release(); return; }
    if (wasSlammed || !wasPressed) return;
    this.env.openMain(this.lastHost, this.lastCwd);
    if (this.mood === Mood.Attention) this.setMood(Mood.Idle);
  }

  mainPose() {
    const t = this.t, f = this.fatigue;
    const p = Sprite.pose({ Facing: this.facing, Blink: Sprite.blinking(t, 0), Hurt: t < this.hurtUntil, Fatigue: f, Blush: this.hue >= 0 ? HueBlush[this.hue] : -1 });
    if (this.ultracode) { p.Sparkle = -this.facing; p.Glow = Math.trunc(t / 0.18); } // behind him, away from what he's doing
    const drip = t % 2.8; // past 65%, a sweat drop runs down beside his face every few seconds
    if (f >= 0.65 && drip < 0.9) p.Sweat = Math.trunc(drip / 0.9 * 4);
    const age = t - this.moodStart;
    let lift = 0;
    const done = () => ({ pose: p, lift });
    if (this.leaving && !this.dragging) { // waving goodbye before he goes
      p.Facing = 0; p.Arms = Math.trunc(t / 0.22) % 2 === 0 ? 'raise' : 'gesture';
      if (this.ultracode) p.Sparkle = -1; // clear of the waving hand
      return done();
    }
    if (this.dragging) { // flailing under the cursor
      p.Facing = 0; p.Blink = false;
      p.Arms = Math.trunc(t / 0.09) % 2 === 0 ? 'up' : 'out';
      p.Legs = Math.trunc(t / 0.07) % 2 + 1;
      return done();
    }
    if (this.airborne && (this.gravityOn || this.knocked)) { p.Facing = 0; p.Arms = 'up'; p.Legs = 3; return done(); } // falling
    if (this.exhausted) { // limit hit: sitting, eyes shut, Z's floating up
      p.Facing = 0; p.Sit = true; p.Asleep = true; p.Sweat = -1;
      p.Snooze = (t % 2.4) / 2.4;
      return done();
    }
    if (p.Hurt) { p.Facing = 0; return done(); } // dazed after landing
    if (t < this.scaredUntil) { // thrown: running off, eyes wide, arms flailing
      p.Scared = true; p.Blink = false;
      p.Arms = Math.trunc(t / 0.08) % 2 === 0 ? 'up' : 'out';
      p.Legs = Math.trunc(t / 0.06) % 2 + 1;
      return done();
    }
    if (this.waiting) { // sitting, awake: glancing around, arms popping in and out
      p.Facing = 0; p.Sit = true;
      const slot = Math.trunc(t / 0.3), h = Math.imul(slot, 2654435761) >>> 0; // a new fidget every 0.3 s, in no fixed pattern
      p.Arms = ['out', 'none', 'back', 'front', 'none', 'out', 'back', 'front'][(h >>> 13) % 8];
      p.EyeShift = [0, -1, 0, 1][Math.trunc(t / 1.7) % 4];
      return done();
    }
    switch (this.mood) {
      case Mood.Idle:
        p.Legs = this.moving ? Math.trunc(t * this.slow / 0.15) % 2 + 1 : 0; // heavier, slower steps as the limit nears
        if (this.chatWith != null && this.chatTalkFrom >= 0) { // taking turns: a doodle in a speech bubble, bobbing and gesturing
          const u = t - this.chatTalkFrom, line = Math.trunc(u / 1.6);
          if ((line % 2 === 0) === this.chatLead && u % 1.6 < 1.3) {
            p.Bubble = 'talk'; p.Say = this.chatSay + line * 3;
            p.Arms = Math.trunc(u / 0.3) % 2 === 0 ? 'out' : 'gesture';
            lift = Math.trunc(u / 0.15) % 2 === 0 ? 1 : 0;
          }
        }
        break;
      case Mood.Thinking: // the bubble stays on the side he faced when the thought started
        lift = Math.trunc(Math.abs(Math.sin(t * this.slow * Math.PI * 2)) * 2.2 * CELL * (0.5 + 0.5 * this.slow));
        p.Legs = Math.trunc(t * this.slow * 2) % 2 + 1;
        p.Bubble = 'brain'; p.BubbleSide = this.thinkSide;
        if (this.ultracode) p.Sparkle = -this.thinkSide;
        break;
      case Mood.Reading: { // eyes run along the lines; a page turns every couple of seconds
        p.Reading = true; p.Arms = 'read'; p.LookDown = true;
        p.EyeShift = Math.trunc(age / 0.4) % 2;
        const ph = age % 2.4;
        if (ph < 0.35) p.Flip = ph / 0.35;
        break;
      }
      case Mood.Searching: // peering through a magnifying glass, sweeping it as he slowly walks
        p.Legs = this.moving ? Math.trunc(t * this.slow / 0.2) % 2 + 1 : 0;
        p.Glass = Math.trunc(age / 0.5) % 2; p.Arms = 'glass'; p.EyeShift = p.Glass;
        break;
      case Mood.Planning: // ticking off a checklist on a clipboard
        p.Clip = Math.trunc(age / 0.7) % 5; p.Arms = 'read'; p.LookDown = true;
        p.EyeShift = Math.trunc(age / 0.35) % 2;
        break;
      case Mood.Asking: // hand up and a "?": he needs you to allow something or answer a question
        p.Facing = 0; p.Blink = Sprite.blinking(t, 0) && Math.trunc(age / 2.6) % 3 === 0; // mostly wide-eyed, looking at you
        p.Arms = 'raise'; p.Bubble = 'ask';
        if (this.ultracode) p.Sparkle = -1; // clear of the raised hand
        p.Legs = Math.trunc(age / 0.35) % 2; // tapping a foot
        break;
      case Mood.Compacting: // squashing a stack of pages flatter and flatter
        p.Pages = 4 - Math.trunc((age % 1.6) / 0.4); p.Arms = 'press'; p.LookDown = true;
        break;
      case Mood.Failed: // the turn died on an error: droopy under a little rain cloud
        p.Facing = 0; p.LookDown = true; p.Storm = true; p.Rain = Math.trunc(t / 0.15);
        break;
      case Mood.Writing:
        p.Book = true; p.Arms = 'write'; p.LookDown = true;
        p.Ink = Math.trunc(age / 0.15); p.Quill = Math.trunc(age / 0.075) % 2;
        break;
      case Mood.Executing: { // typing away: the hand hops between keys
        p.Typing = true; p.Arms = 'type'; p.LookDown = true;
        const stroke = Math.trunc(age / 0.09);
        p.Key = [15, 17, 19][(stroke * 7 + Math.trunc(stroke / 3)) % 3];
        break;
      }
      case Mood.Attention: { // jumping and waving for ~15 s, little blue lines bursting from his raised hands
        p.Facing = 0;
        const hop = 0.5 / this.slow, u = (age % hop) / hop;
        lift = Math.trunc(4 * u * (1 - u) * 5 * CELL * (0.5 + 0.5 * this.slow)); // tired: lower, slower hops
        p.Legs = lift > CELL ? 3 : 0;
        p.Arms = Math.trunc(age / (hop / 2)) % 2 === 0 ? 'up' : 'out';
        p.Calling = true;
        break;
      }
    }
    if (t < this.oopsUntil) p.Hurt = true; // a tool failed: a quick > < wince, whatever he's doing
    return done();
  }

  miniPose(m) {
    const t = this.t, cs = this.miniCell(m);
    const p = Sprite.pose({ Facing: m.Facing, Blink: Sprite.blinking(t, m.Seed) });
    let lift = 0;
    if (m.Carried || m.Held) { p.Facing = 0; p.Blink = false; p.Arms = Math.trunc((t + m.Seed) / 0.08) % 2 === 0 ? 'up' : 'out'; p.Legs = Math.trunc((t + m.Seed) / 0.06) % 2 + 1; }
    else if (m.Air && (this.gravityOn || m.Knocked)) { p.Facing = 0; p.Arms = 'up'; p.Legs = 3; }
    else if (t < m.ScaredUntil) { p.Scared = true; p.Blink = false; p.Arms = Math.trunc((t + m.Seed) / 0.08) % 2 === 0 ? 'up' : 'out'; p.Legs = Math.trunc((t + m.Seed) / 0.05) % 2 + 1; }
    else {
      p.Legs = m.Moving ? Math.trunc((t + m.Seed) / 0.12) % 2 + 1 : 0;
      const hp = (t + m.Seed) % 3.0;
      lift = hp < 0.35 ? Math.trunc(Math.sin(hp / 0.35 * Math.PI) * 3 * cs) : 0;
      if (lift > 0) p.Legs = 3;
    }
    return { pose: p, lift };
  }

  // Where he and his minis are drawn this frame (and so where they can be clicked).
  layout() {
    const box = (cx, bottom, cs) => {
      const x = Math.trunc(cx - 17 * cs / 2), y = Math.trunc(bottom) - Math.round(10 * cs); // 10 rows: body 8 + legs 2
      return { x, y, width: Math.round(17 * cs), height: Math.round(10 * cs) };
    };
    const { pose, lift } = this.mainPose();
    this.rect = box(this.petX, this.petY - lift, CELL);
    this.draw = { pose, color: this.tint(this.mainTier), cs: CELL, x: this.rect.x, y: this.rect.y };
    for (const m of this.minis) {
      const visible = this.minisOn && this.t - m.Born >= 0.2; // still inside the puff before that
      if (!visible) { m.rect = m.draw = null; continue; }
      const cs = this.miniCell(m), mp = this.miniPose(m);
      m.rect = box(m.X, m.Y - mp.lift, cs);
      m.draw = { pose: mp.pose, color: m.Color, cs, x: m.rect.x, y: m.rect.y };
    }
  }
}

module.exports = { World, Pet, Mood, Hues, HueNames, HueBlush, CELL };
