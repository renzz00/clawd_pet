// Pure geometry so it can be self-tested without real monitors. Ported from the Windows app's Physics class.
// Screens are {x, y, width, height}; o is {x, y, vx, vy} and is updated in place (feet at x,y).
'use strict';

const on = (screens, x, y) => screens.some(r => x >= r.x && x < r.x + r.width && y >= r.y && y < r.y + r.height);

// Keeps a box (feet at x,y; halfW to each side, h tall) on the monitors. Crossing into a neighbouring monitor is
// allowed; an outer edge clamps it. Returns how fast it was moving into an outer edge.
function walls(screens, o, halfW, h, bounce) {
  const mx = Math.trunc(o.x), my = Math.trunc(o.y - h / 2);
  let sb = screens[0], best = Infinity;
  for (const r of screens) { // the monitor his middle is on, or the nearest one
    const dx = Math.max(0, r.x - mx, mx - (r.x + r.width - 1)), dy = Math.max(0, r.y - my, my - (r.y + r.height - 1));
    if (dx * dx + dy * dy < best) { best = dx * dx + dy * dy; sb = r; }
  }
  const left = sb.x, right = sb.x + sb.width, top = sb.y, bottom = sb.y + sb.height;
  let hit = 0;
  if (o.x - halfW <= left && !on(screens, left - 1, my)) { o.x = left + halfW; hit = Math.max(hit, -o.vx); if (bounce && o.vx < 0) o.vx = -o.vx * 0.35; }
  if (o.x + halfW >= right && !on(screens, right, my)) { o.x = right - halfW; hit = Math.max(hit, o.vx); if (bounce && o.vx > 0) o.vx = -o.vx * 0.35; }
  if (o.y - h <= top && !on(screens, mx, top - 1)) { o.y = top + h; hit = Math.max(hit, -o.vy); if (bounce && o.vy < 0) o.vy = -o.vy * 0.35; }
  if (o.y >= bottom && !on(screens, mx, bottom)) { o.y = bottom; hit = Math.max(hit, o.vy); if (bounce && o.vy > 0) o.vy = -o.vy * 0.35; }
  return hit;
}

module.exports = { walls };
