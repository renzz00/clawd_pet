// Draws whatever the app sends for this display, in device pixels so the voxels stay crisp, and passes the mouse
// back. Plays Clawd's sounds, synthesized like the Windows app's (Sound class in claude_pet.cs).
'use strict';
const canvas = document.getElementById('c');
const ctx = canvas.getContext('2d');

function fit() {
  const dpr = window.devicePixelRatio || 1;
  canvas.width = Math.round(innerWidth * dpr); canvas.height = Math.round(innerHeight * dpr);
  canvas.style.width = innerWidth + 'px'; canvas.style.height = innerHeight + 'px';
}
addEventListener('resize', fit);
fit();

window.pet.onFrame(f => {
  const dpr = window.devicePixelRatio || 1, ox = f.origin.x, oy = f.origin.y;
  ctx.clearRect(0, 0, canvas.width, canvas.height);
  for (const it of f.items) {
    const x = (it.x - ox) * dpr, y = (it.y - oy) * dpr, cs = it.cs * dpr, p = it.pose;
    Sprite.draw(ctx, Sprite.body(p, it.color), x, y, cs, p.Facing < 0);
    Sprite.draw(ctx, Sprite.zzz(p), x, y, cs, false);
    Sprite.draw(ctx, Sprite.bubble(p), x, y, cs, false);
    Sprite.draw(ctx, Sprite.sparkle(p), x, y, cs, false);
  }
  for (const [x, y, s, c] of f.parts) { ctx.fillStyle = Sprite.css(c); ctx.fillRect(Math.round((x - ox) * dpr), Math.round((y - oy) * dpr), Math.round(s * dpr), Math.round(s * dpr)); }
});

// The window only gets the mouse over a Clawd (or while one is held), so every event here is for him.
addEventListener('mousedown', e => window.pet.mouse('down', e.button));
addEventListener('mouseup', e => window.pet.mouse('up', e.button));
addEventListener('contextmenu', e => { e.preventDefault(); window.pet.mouse('menu', 2); });
let lastRelease = 0;
addEventListener('mousemove', e => { // the button came up while we weren't told (another window got the release)
  if (e.buttons === 0 && performance.now() - lastRelease > 100) { lastRelease = performance.now(); window.pet.mouse('released', 0); }
});

// ---- sounds: pitch sweeps with a touch of the second harmonic, ~6 dB under the Windows app's first version
const RATE = 22050;
let audio = null;
function tone(out, f0, f1, dur, vibHz, vibDepth) {
  const n = Math.round(RATE * dur);
  let ph = 0;
  for (let i = 0; i < n; i++) {
    const u = i / n, env = Math.min(1, Math.min(u * 25, (1 - u) * 6));
    const f = (f0 + (f1 - f0) * u * u) * (1 + vibDepth * Math.sin(2 * Math.PI * vibHz * i / RATE));
    ph += 2 * Math.PI * f / RATE;
    out.push((Math.sin(ph) + 0.3 * Math.sin(2 * ph)) * env * 0.15);
  }
}
const gap = (out, s) => { for (let i = 0; i < Math.round(RATE * s); i++) out.push(0); };
const sounds = {
  beep: o => { tone(o, 760, 980, 0.11, 0, 0); gap(o, 0.06); tone(o, 640, 1320, 0.30, 0, 0); },  // pleading "bwip... bweee?"
  ouch: o => { tone(o, 1500, 520, 0.16, 38, 0.08); gap(o, 0.05); tone(o, 560, 330, 0.30, 9, 0.05); }, // "eek!" and a whimper
  ask: o => { tone(o, 560, 620, 0.08, 0, 0); gap(o, 0.04); tone(o, 620, 1040, 0.14, 0, 0); },     // a curious "hm?"
  sad: o => { tone(o, 420, 380, 0.14, 0, 0); gap(o, 0.05); tone(o, 380, 190, 0.42, 6, 0.03); },   // a deflated "bwomp"
};
const buffers = {};
window.pet.onSound(name => {
  if (!sounds[name]) return;
  audio = audio || new AudioContext();
  if (!buffers[name]) {
    const pcm = []; sounds[name](pcm);
    const b = audio.createBuffer(1, pcm.length, RATE); b.getChannelData(0).set(pcm); buffers[name] = b;
  }
  const src = audio.createBufferSource(); src.buffer = buffers[name]; src.connect(audio.destination); src.start();
});
