// Plan usage: Claude Code's own /usage report, parsed. Ported from the Windows app's Usage class (claude_pet.cs).
'use strict';

const now = () => Math.floor(Date.now() / 1000);

class Usage {
  constructor() { this.Five = -1; this.Week = -1; this.FiveReset = 0; this.WeekReset = 0; this.SawFive = false; } // % used; -1 not reported

  // a window past its reset time is back to 0, even if no newer data has arrived
  static live(pct, reset, t) { return pct < 0 ? -1 : reset > 0 && t >= reset ? 0 : Math.min(100, pct); }

  fatigue(t) { return Math.max(0, Math.max(Usage.live(this.Five, this.FiveReset, t), Usage.live(this.Week, this.WeekReset, t))) / 100; }
  exhausted(t) { return Usage.live(this.Five, this.FiveReset, t) >= 100 || Usage.live(this.Week, this.WeekReset, t) >= 100; }

  // the two menu rows: 5-hour, then weekly
  rows(t) {
    const f = Usage.live(this.Five, this.FiveReset, t), w = Usage.live(this.Week, this.WeekReset, t);
    const when = (reset, day) => reset <= 0 ? '' : '  ·  resets ' + new Date(reset * 1000).toLocaleString(undefined,
      day ? { weekday: 'short', hour: 'numeric', minute: '2-digit' } : { hour: 'numeric', minute: '2-digit' });
    return [
      f > 0 ? '5-hour: ' + Math.round(f) + '%' + when(this.FiveReset, false) : f === 0 || this.SawFive ? '5-hour: 0%' : '5-hour: no limit on your plan',
      w > 0 ? 'Weekly: ' + Math.round(w) + '%' + when(this.WeekReset, true) : w === 0 ? 'Weekly: 0%' : 'Weekly: not reported',
    ];
  }

  // Parses Claude Code's /usage report ("Current session: 10% used · resets Nov 30, 5:50am (...)").
  // The session line is the 5-hour window; a plan without one (Ultra) has no such line.
  static fromUsageText(text, at) {
    const u = new Usage();
    let any = false;
    const re = /^\s*Current (session|week \(all models\)):\s*(\d+(?:\.\d+)?)% used(?:\s*\S\s*resets\s+([^(\r\n]+?))?\s*(?:\([^)]*\))?\s*$/gm;
    for (const m of (text || '').matchAll(re)) {
      const pct = parseFloat(m[2]), reset = Usage.resetAt((m[3] || '').trim(), at || new Date());
      if (m[1] === 'session') { u.Five = pct; u.FiveReset = reset; } else { u.Week = pct; u.WeekReset = reset; }
      any = true;
    }
    u.SawFive = u.Five >= 0;
    return any ? u : null;
  }

  // "Nov 30, 5:50am", "Dec 2, 7pm" or "5:50am", read as this computer's local time (the zone the CLI prints for)
  static resetAt(text, at) {
    const m = /^(?:([A-Za-z]{3}) (\d{1,2}),?\s*)?(\d{1,2})(?::(\d{2}))?\s*(am|pm)$/i.exec(text);
    if (!m) return 0;
    const hour = parseInt(m[3], 10) % 12 + (m[5].toLowerCase() === 'pm' ? 12 : 0), minute = m[4] ? parseInt(m[4], 10) : 0;
    let d;
    if (m[1]) {
      const month = ['jan', 'feb', 'mar', 'apr', 'may', 'jun', 'jul', 'aug', 'sep', 'oct', 'nov', 'dec'].indexOf(m[1].toLowerCase());
      if (month < 0) return 0;
      d = new Date(at.getFullYear(), month, parseInt(m[2], 10), hour, minute, 0);
      if (d < new Date(at.getTime() - 2 * 86400000)) d.setFullYear(d.getFullYear() + 1); // "Jan 2" seen on Dec 31
    } else {
      d = new Date(at.getFullYear(), at.getMonth(), at.getDate(), hour, minute, 0);
      if (d < at) d.setDate(d.getDate() + 1);
    }
    return Math.floor(d.getTime() / 1000);
  }

  serialize() { return [this.Five, this.FiveReset, this.Week, this.WeekReset, this.SawFive ? 1 : 0].join('|'); }

  static parse(text) {
    if (typeof text !== 'string') return null; // nothing saved yet
    const f = text.split('|');
    if (f.length < 5 || f.slice(0, 4).some(v => isNaN(parseFloat(v)))) return null;
    const u = new Usage();
    u.Five = parseFloat(f[0]); u.FiveReset = parseInt(f[1], 10); u.Week = parseFloat(f[2]); u.WeekReset = parseInt(f[3], 10); u.SawFive = f[4] === '1';
    return u;
  }
}

module.exports = { Usage, now };
