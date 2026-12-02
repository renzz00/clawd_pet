// Clawd's pixel art, ported from the Windows app's Sprite class (claude_pet.cs). The grid, body color
// rgb(215,119,87), eye color, blink timing and prop palette come from the official Clawd art in the Claude Code CLI.
// Colors are 0xRRGGBB numbers, so cells compare by value. Used by the simulation (Node) and the overlay renderer.
(function (root, factory) {
  if (typeof module === 'object' && module.exports) module.exports = factory();
  else root.Sprite = factory();
})(typeof self !== 'undefined' ? self : this, function () {
  'use strict';
  const rgb = (r, g, b) => (r << 16) | (g << 8) | b;
  const hex = h => parseInt(h.slice(1), 16);
  const R = c => (c >> 16) & 255, G = c => (c >> 8) & 255, B = c => c & 255;

  const Clawd = rgb(215, 119, 87); // clawd_body in the CLI theme
  const Eye = hex('#141414'), Page = hex('#f4efe4'), Spine = hex('#c9bfae'), Cover = hex('#8a5a3b'),
    Ink = hex('#5f6b7a'), Shaft = hex('#be8e5c'), Feather = hex('#e9edf2'), Cloud = 0xffffff,
    Brain = hex('#f2a5b5'), Fold = hex('#c86a82'), Shout = hex('#4aa3ff'), Flush = hex('#e5383b'), Snore = hex('#d3dcff'),
    WandTip = hex('#f5ecff'), GlowIn = hex('#c084fc'), GlowOut = hex('#8b3fd9');
  const Steam = hex('#9aa3ad'), Sweat = hex('#7cc4ff'), SweatTrail = hex('#c4e4ff'), Star = hex('#fde047');
  const KeyBase = hex('#3a3f47'), KeyCap = hex('#d7dbe0'), KeyLit = hex('#fde047');
  const Lens = hex('#cfeaff'), Rim = hex('#8a94a3'), Board = hex('#a0703c'), Tick = hex('#4ade80'), Gloom = hex('#5b6270'), Bolt = hex('#fde047');
  const FableScale = 0.85; // x Clawd: bigger than the other subagents (2/3), smaller than the main agent

  const Tier = { Haiku: 'Haiku', Sonnet: 'Sonnet', Opus: 'Opus', Fable: 'Fable' };
  const Tiers = ['Haiku', 'Sonnet', 'Opus', 'Fable'];

  // lighter = higher model; Opus is Clawd's own color
  function tierColor(t) {
    switch (t) {
      case 'Haiku': return rgb(166, 82, 54);
      case 'Sonnet': return rgb(190, 99, 69);
      case 'Fable': return rgb(240, 160, 126);
      default: return Clawd;
    }
  }

  function pose(over) {
    return Object.assign({
      Facing: 1, Legs: 0, Arms: 'out', Blink: false, LookDown: false, Book: false, Hurt: false, Sit: false, Asleep: false,
      Reading: false, Typing: false, Calling: false, Scared: false, Sparkle: 0, Glow: 0, BubbleSide: 0, Say: 0,
      Glass: -1, Clip: -1, Pages: 0, Storm: false, Rain: 0, Ink: 0, Quill: 0, EyeShift: 0, Flip: -1, Key: 0,
      Bubble: null, Fatigue: 0, Blush: -1, Sweat: -1, Snooze: -1,
    }, over || {});
  }

  const cell = (x, y, c, flat) => ({ x, y, c, flat: !!flat });
  const lerp = (a, b, k) => rgb(Math.trunc(R(a) + (R(b) - R(a)) * k), Math.trunc(G(a) + (G(b) - G(a)) * k), Math.trunc(B(a) + (B(b) - B(a)) * k));

  // Grid coordinates facing right: body cols 2..14, arms 0..1 / 15..16, legs at 2,4,12,14.
  function body(p, c) {
    let cells = [];
    const rows = 8, ay = 4;
    const add = (x, y) => cells.push(cell(x, y, c, false));
    for (let y = 0; y < rows; y++) for (let x = 2; x <= 14; x++) add(x, y);

    if (p.Arms !== 'none' && p.Arms !== 'front') { add(0, ay); add(1, ay); add(0, ay + 1); add(1, ay + 1); } // back arm
    switch (p.Arms) {
      case 'none': case 'back': break; // fidgeting: arms tucked in, or only one out
      case 'front': add(15, ay); add(16, ay); add(15, ay + 1); add(16, ay + 1); break;
      case 'up':
        cells = cells.filter(k => !(k.x <= 1 && k.y >= ay)); add(1, ay); add(0, ay - 1); add(0, ay - 2);
        add(15, ay); add(16, ay - 1); add(16, ay - 2);
        if (p.Calling) // like the lines off a megaphone, fanning from straight up to straight out
          for (const [dx, dy] of [[0, -2], [0, -3], [2, -2], [3, -3], [2, 0], [3, 0]]) {
            cells.push(cell(16 + dx, ay - 2 + dy, Shout, true)); // right hand
            cells.push(cell(0 - dx, ay - 2 + dy, Shout, true));  // left hand, mirrored
          }
        break;
      case 'write': add(15, ay - 1); add(16, ay - 1); break; // the hand is drawn with the quill
      case 'read': add(16, ay + 3); break;                     // a hand under the book
      case 'type': add(15, ay); for (let x = 16; x <= p.Key; x++) add(x, ay + 1); break; // reaching for the key
      case 'gesture': add(15, ay); add(16, ay - 1); break;     // front hand up a little, talking with it
      case 'raise': add(15, ay); add(16, ay - 1); for (let y = ay - 5; y <= ay - 2; y++) add(17, y); break; // hand up high
      case 'glass': add(15, ay); add(16, ay); break;           // holding the magnifying glass's handle
      case 'press': break;                                     // drawn with the page stack he's pressing down
      default: add(15, ay); add(16, ay); add(15, ay + 1); add(16, ay + 1); break;
    }

    const legs = [2, 4, 12, 14];
    for (let i = 0; i < 4; i++) {
      const lifted = p.Legs === 3 || (p.Legs === 1 && i % 2 === 1) || (p.Legs === 2 && i % 2 === 0);
      add(legs[i], rows);
      if (!lifted) add(legs[i], rows + 1);
    }

    // As the usage limit is used, red builds up on his head: a blush across the top that spreads further down
    // (fading out over a few rows) as the limit nears. Body only; his legs keep their color.
    if (p.Fatigue > 0) {
      const band = 3, line = p.Fatigue * (6 + band), red = p.Blush >= 0 ? p.Blush : Flush;
      for (let i = 0; i < cells.length; i++) {
        const k = Math.max(0, Math.min(1, (line - cells[i].y) / band)) * 0.8; // never quite flat red
        if (k > 0 && cells[i].c === c && cells[i].y < rows) cells[i] = cell(cells[i].x, cells[i].y, lerp(c, red, k), false);
      }
    }

    if (p.Asleep) for (const x of [3, 4, 12, 13]) cells.push(cell(x, 3, Eye, true)); // eyes shut: two little lines
    else if (p.Hurt) // eyes squeezed shut: > <
      for (const [x, y] of [[4, 1], [5, 2], [4, 3], [13, 1], [12, 2], [13, 3]]) cells.push(cell(x, y, Eye, true));
    else if (!p.Blink) {
      const e1 = (p.Facing === 0 ? 4 : 5) + p.EyeShift, e2 = (p.Facing === 0 ? 12 : 13) + p.EyeShift;
      const top = p.Scared ? 1 : p.LookDown || p.Fatigue >= 0.5 ? 3 : 2; // scared: wide open; past half, heavy eyelids
      for (let y = top; y <= 3; y++) { cells.push(cell(e1, y, Eye, true)); cells.push(cell(e2, y, Eye, true)); }
    }
    if (p.Sweat >= 0) { // a bead of sweat running down beside his face
      cells.push(cell(15, p.Sweat, Sweat, true));
      if (p.Sweat > 0) cells.push(cell(15, p.Sweat - 1, SweatTrail, true));
    }
    if (p.Book) addBook(cells, p, c, ay);
    if (p.Reading) addReadingBook(cells, p, ay);
    if (p.Typing) addKeyboard(cells, p, ay);
    if (p.Glass >= 0) addGlass(cells, p, ay);
    if (p.Clip >= 0) addClipboard(cells, p, ay);
    if (p.Pages > 0) addPages(cells, p, c, ay);
    if (p.Storm) addStorm(cells, p);
    if (p.Sit) { // legs tucked under, body on the floor
      cells = cells.filter(k => k.y < rows);
      for (let i = 0; i < cells.length; i++) cells[i] = cell(cells[i].x, cells[i].y + 2, cells[i].c, cells[i].flat);
    }
    return cells;
  }

  // Z's drifting up and to the side off a sleeping Clawd, two at a time, half a cycle apart; never mirrored.
  function zzz(p) {
    const cells = [];
    if (p.Snooze < 0) return cells;
    const z = ['####', '..#.', '.#..', '####'];
    for (const u of [p.Snooze, (p.Snooze + 0.5) % 1]) {
      if (u > 0.85) continue; // fades out at the top
      const x0 = 11 + Math.trunc(u * 4), y0 = (p.Sit ? 2 : 0) - 5 - Math.trunc(u * 7);
      for (let y = 0; y < 4; y++) for (let x = 0; x < 4; x++) if (z[y][x] === '#') cells.push(cell(x0 + x, y0 + y, Snore, true));
    }
    return cells;
  }

  function addBook(cells, p, bodyColor, ay) {
    for (let x = 9; x <= 17; x++) cells.push(cell(x, ay + 3, Cover));
    for (let y = ay; y <= ay + 2; y++) for (let x = 10; x <= 16; x++) cells.push(cell(x, y, x === 13 ? Spine : Page));
    const cols = [10, 11, 12, 14, 15, 16];
    const n = p.Ink % 14; let qx = 10, qy = ay + 1; // 12 words fill the spread, then the page turns
    for (let i = 0; i < n && i < 12; i++) {
      const page = Math.trunc(i / 6), k = i % 6;
      qx = cols[page * 3 + k % 3]; qy = ay + 1 + Math.trunc(k / 3);
      cells.push(cell(qx, qy, Ink, true));
    }
    const tx = qx + p.Quill;
    cells.push(cell(tx, qy, Eye, true));            // nib
    cells.push(cell(tx + 1, qy - 1, Shaft));
    cells.push(cell(tx + 2, qy - 2, bodyColor));    // hand
    for (const [fx, fy] of [[3, 3], [2, 4], [3, 4], [4, 4], [3, 5], [4, 5], [4, 6]]) cells.push(cell(tx + fx, qy - fy, Feather));
  }

  // Ultracode: a sparkle beside his head, on the side away from whatever he's doing, radiating purple and
  // pulsing between a tight glow and a wider burst. Never mirrored.
  function sparkle(p) {
    const cells = [];
    if (p.Sparkle === 0) return cells;
    const ty = p.Calling ? -4 : 0; // above the blue lines while he's calling
    const tx = p.Sparkle > 0 ? 19 : 16 - 19;
    const phase = p.Glow % 4;
    if (phase !== 3) for (const [dx, dy] of [[-1, 0], [1, 0], [0, -1], [0, 1]]) cells.push(cell(tx + dx, ty + dy, GlowIn, true));
    if (phase >= 1) for (const [dx, dy] of [[-2, 0], [2, 0], [0, -2], [0, 2]]) cells.push(cell(tx + dx, ty + dy, phase === 2 ? GlowIn : GlowOut, true));
    if (phase === 2) for (const [dx, dy] of [[-2, -2], [2, -2], [2, 2]]) cells.push(cell(tx + dx, ty + dy, GlowOut, true));
    cells.push(cell(tx, ty, WandTip, true)); // the bright center, drawn last
    return cells;
  }

  // An open book held up in front of him, as wide as his writing book; every so often a page turns right to left.
  function addReadingBook(cells, p, ay) {
    for (let x = 14; x <= 22; x++) cells.push(cell(x, ay + 2, Cover));
    for (let y = ay - 1; y <= ay + 1; y++) for (let x = 15; x <= 21; x++) cells.push(cell(x, y, x === 18 ? Spine : Page));
    for (const x of [15, 16, 17, 19, 20, 21]) cells.push(cell(x, ay, Ink, true)); // lines of text
    for (const x of [15, 16, 19]) cells.push(cell(x, ay + 1, Ink, true));
    if (p.Flip >= 0) { // the turning page, lifted a row above the spread
      const fx = 21 - Math.trunc(p.Flip * 6.99);
      for (let y = ay - 2; y <= ay; y++) cells.push(cell(fx, y, Page));
    }
  }

  // A magnifying glass held up at eye level, swept back and forth; a glint on the lens.
  function addGlass(cells, p, ay) {
    const sw = p.Glass % 2, x0 = 18 + sw, y0 = -3;
    cells.push(cell(17, ay - 1, Cover)); // the handle, up from his hand
    cells.push(cell(18 + sw, ay - 2, Cover));
    if (sw === 1) cells.push(cell(18, ay - 1, Cover));
    for (let y = 0; y < 5; y++) for (let x = 0; x < 5; x++) {
      const edge = x === 0 || x === 4 || y === 0 || y === 4, corner = (x === 0 || x === 4) && (y === 0 || y === 4);
      if (!corner) cells.push(cell(x0 + x, y0 + y, edge ? Rim : Lens, !edge)); // a round rim around the lens
    }
    cells.push(cell(x0 + 1, y0 + 1, 0xffffff, true)); // glint
  }

  // A clipboard held in front of him; the boxes get ticked one by one.
  function addClipboard(cells, p, ay) {
    for (let y = ay - 3; y <= ay + 2; y++) for (let x = 15; x <= 19; x++) cells.push(cell(x, y, Board));
    for (let x = 16; x <= 18; x++) cells.push(cell(x, ay - 4, KeyBase)); // the clip
    for (let r = 0; r < 4; r++) {
      const y = ay - 2 + r;
      cells.push(cell(16, y, r < p.Clip ? Tick : KeyCap, true));
      cells.push(cell(17, y, Page, true));
      cells.push(cell(18, y, r % 2 === 0 ? Ink : Page, true));
    }
  }

  // A stack of pages in front of him that he presses down, flatter and flatter.
  function addPages(cells, p, bodyColor, ay) {
    const top = 8 - p.Pages, hy = top - 1; // the hand rests on top of the stack
    for (let y = top; y <= 7; y++) for (let x = 16; x <= 21; x++) cells.push(cell(x, y, (7 - y) % 2 === 0 ? Page : Spine));
    for (let y = Math.min(ay, hy); y <= Math.max(ay, hy); y++) cells.push(cell(15, y, bodyColor));
    for (let x = 16; x <= 18; x++) cells.push(cell(x, hy, bodyColor));
  }

  // A dark cloud over his head, raining, with a flash of lightning now and then.
  function addStorm(cells, p) {
    for (const x of [5, 6, 7, 9, 10, 11]) cells.push(cell(x, -7, Gloom));
    for (let x = 4; x <= 12; x++) cells.push(cell(x, -6, Gloom));
    for (let x = 3; x <= 13; x++) cells.push(cell(x, -5, Gloom));
    const drops = [4, 7, 10, 13];
    for (let i = 0; i < drops.length; i++) cells.push(cell(drops[i], -4 + (p.Rain + i * 2) % 3, Sweat, true));
    if (p.Rain % 7 === 0) for (const [x, y] of [[8, -4], [7, -3], [8, -3], [7, -2]]) cells.push(cell(x, y, Bolt, true));
  }

  // A little keyboard in front of him; the key being pressed lights up.
  function addKeyboard(cells, p, ay) {
    for (let x = 13; x <= 20; x++) cells.push(cell(x, ay + 3, KeyBase));
    for (let x = 13; x <= 20; x++) cells.push(cell(x, ay + 2, x % 2 === 1 ? (x === p.Key ? KeyLit : KeyCap) : KeyBase));
  }

  // Doodles for imaginary chatter between Clawds ('i' ink, 'r' red): text, dots, a heart, music.
  const Talk = [
    ['ii.ii', '.....', 'iii.i'], ['i.iii', '.....', 'ii...'], ['.....', 'i.i.i', '.....'],
    ['rr.rr', 'rrrrr', '.rrr.'], ['.iiii', '.i..i', 'ii.ii'],
  ];

  // Thought bubble with a pixel brain ('p' brain, 'f' fold), or a speech bubble ("talk" doodles, "ask" a ?).
  // Placed by side, never mirrored.
  function bubble(p) {
    const cells = [];
    if (p.Bubble == null) return cells;
    const side = p.BubbleSide !== 0 ? p.BubbleSide : p.Facing < 0 ? -1 : 1;
    const talk = p.Bubble === 'talk' || p.Bubble === 'ask'; // speech bubbles, with a tail
    const g = p.Bubble === 'ask' ? ['.bbb.', 'b...b', '...b.', '..b..', '.....', '..b..']
      : talk ? Talk[p.Say % Talk.length] : [' ppfpp ', 'pfppfpp', 'ppfpppf', ' pppfp ', '   ff  '];
    const gw = g[0].length, bw = gw + 2, bh = g.length + 2;
    let x0 = talk ? 9 : 14;
    const y0 = (talk ? -2 : -3) - bh;
    if (side < 0) x0 = 16 - (x0 + bw - 1);
    for (let y = 0; y < bh; y++) for (let x = 0; x < bw; x++) {
      if ((y === 0 || y === bh - 1) && (x === 0 || x === bw - 1)) continue; // rounded corners
      const ch = y >= 1 && y <= g.length && x >= 1 && x <= gw ? g[y - 1][x - 1] : ' ';
      const col = ch === 'p' ? Brain : ch === 'f' ? Fold : ch === 'i' ? Ink : ch === 'r' ? Flush : ch === 'b' ? Shout : Cloud;
      cells.push(cell(x0 + x, y0 + y, col, ch !== ' ' && ch !== '.'));
    }
    if (talk) cells.push(cell(side > 0 ? 10 : 6, -2, Cloud)); // the tail, down to his mouth
    else { cells.push(cell(8 + 4 * side, -1, Cloud)); cells.push(cell(8 + 5 * side, -2, Cloud)); } // thought dots
    return cells;
  }

  // HSL like .NET's Color.GetBrightness / GetSaturation / GetHue.
  function hsl(c) {
    const r = R(c) / 255, g = G(c) / 255, b = B(c) / 255, max = Math.max(r, g, b), min = Math.min(r, g, b), l = (max + min) / 2;
    if (max === min) return { h: 0, s: 0, l };
    const d = max - min, s = l <= 0.5 ? d / (max + min) : d / (2 - max - min);
    let h = max === r ? (g - b) / d : max === g ? 2 + (b - r) / d : 4 + (r - g) / d;
    h *= 60; if (h < 0) h += 360;
    return { h, s, l };
  }

  // The same lightness and saturation in another hue (0..360): extra Clawds wear a color of their own,
  // still lighter for a higher model.
  function withHue(c, hue) {
    const { s: sat, l } = hsl(c);
    const q = l < 0.5 ? l * (1 + sat) : l + sat - l * sat, p = 2 * l - q, h = hue / 360;
    const ch = tc => {
      tc = tc < 0 ? tc + 1 : tc > 1 ? tc - 1 : tc;
      const v = tc < 1 / 6 ? p + (q - p) * 6 * tc : tc < 0.5 ? q : tc < 2 / 3 ? p + (q - p) * (2 / 3 - tc) * 6 : p;
      return Math.round(Math.max(0, Math.min(1, v)) * 255);
    };
    return rgb(ch(h + 1 / 3), ch(h), ch(h - 1 / 3));
  }

  const css = c => '#' + c.toString(16).padStart(6, '0');
  const shade = (c, f) => { const k = v => Math.trunc(Math.max(0, Math.min(255, v * f))); return rgb(k(R(c)), k(G(c)), k(B(c))); };

  // Voxel look: every solid cell is a cube - a darker side face offset down-right, then the front face, then a lit
  // top edge wherever nothing sits on top of it. ctx is a canvas 2D context.
  function draw(ctx, cells, ox, oy, cs, mirror) {
    const d = Math.max(1, Math.trunc(cs / 3));
    const px = v => Math.round(v * cs); // cell edges land on whole pixels, so scaled cells stay crisp
    const solid = new Set();
    for (const c of cells) if (!c.flat) solid.add(c.x + ',' + c.y);
    for (let pass = 0; pass < 2; pass++)
      for (const c of cells) {
        const col = mirror ? 16 - c.x : c.x;
        const x = ox + px(col), y = oy + px(c.y), w = px(col + 1) - px(col), h = px(c.y + 1) - px(c.y);
        if (pass === 0) { if (!c.flat) { ctx.fillStyle = css(shade(c.c, 0.62)); ctx.fillRect(x + d, y + d, w, h); } continue; }
        ctx.fillStyle = css(c.c); ctx.fillRect(x, y, w, h);
        if (!c.flat && !solid.has(c.x + ',' + (c.y - 1))) { ctx.fillStyle = css(shade(c.c, 1.18)); ctx.fillRect(x, y, w, d); }
      }
  }

  // official: eyes shut from 55% to 62% of a 2.6 s loop
  function blinking(t, seed) { const u = ((t + seed) % 2.6) / 2.6; return u > 0.55 && u < 0.62; }

  return {
    rgb, hex, css, Clawd, Steam, Sweat, SweatTrail, Star, FableScale, Tier, Tiers, TalkCount: Talk.length,
    tierColor, pose, body, zzz, sparkle, bubble, withHue, hsl, draw, blinking,
  };
});
