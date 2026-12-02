# clawd_pet

A tiny voxel Clawd that walks on your taskbar (Windows) or Dock and panels (macOS, Linux) and reacts to Claude Code.

![Seven Clawds for seven sessions, each busy with something different](gifs/all_working.gif)

| Claude Code does | Clawd does | |
|---|---|---|
| nothing | wanders the taskbar, blinks on the official 2.6 s cycle | ![idle](gifs/idle.gif) |
| thinks (prompt sent, other tools) | prances, brain thought-bubble (stays on the side he faced when the thought started) | ![thinking](gifs/thinking.gif) |
| reads (`Read` / `WebFetch` / `NotebookRead`) | holds up an open book (as wide as his writing book), eyes running along the lines, pages turning | ![reading](gifs/reading.gif) |
| searches (`Grep` / `Glob` / `WebSearch` / `ToolSearch`) | peers through a magnifying glass, sweeping it as he slowly paces | ![searching](gifs/searching.gif) |
| `Write` / `Edit` / `MultiEdit` / `NotebookEdit` | pulls out a book and quill and jots | ![writing](gifs/writing.gif) |
| runs commands (`Bash` / `PowerShell`) | types on a little keyboard, keys lighting up | ![executing](gifs/executing.gif) |
| plans (`TodoWrite` / `TaskCreate` / `TaskUpdate` / `EnterPlanMode`, Claude Desktop's task list) | ticks items off a clipboard | ![planning](gifs/planning.gif) |
| needs you (a permission prompt, `AskUserQuestion`, a plan to approve, an MCP form; a subagent's too) | faces you with his hand up and a "?" bubble, tapping a foot, with a short "hm?" chirp | ![asking you](gifs/asking_you.gif) |
| a tool fails (`PostToolUseFailure`, not when you press Esc) | a quick `> <` wince and a puff of smoke | ![tool failed](gifs/tool_failed.gif) |
| compacts the conversation (`PreCompact` / `PostCompact`) | squashes a stack of pages flatter and flatter | ![compacting](gifs/compacting.gif) |
| the turn dies on an API error (`StopFailure`) | droops under a little rain cloud with lightning for ~15 s, with a sad "bwomp" (instead of the jumping) | ![turn fails](gifs/turn_fails.gif) |
| the session closes (`SessionEnd`) | an extra Clawd waves goodbye and leaves in a puff; the original is freed for the next session | |
| spawns a subagent (`Agent` / `Task`) | a mini Clawd poofs out: Haiku darkest, Sonnet darker, Opus, Fable lightest and 0.85x Clawd's size (bigger than the other minis, smaller than him); a subagent with no model of its own matches the main agent | <img src="gifs/subagents_all_models.gif" width="300"> |
| subagent finishes (`SubagentStop`) | that mini poofs away | ![subagent finished](gifs/subagent_finished.gif) |
| waits on subagents (they're running, main agent quiet) | sits down, eyes open and glancing around, arms popping in and out as he fidgets | <img src="gifs/waiting_on_subagents.gif" width="300"> |
| turn ends (`Stop`) | pleading beep, then jumps and waves for ~15 s with little blue lines bursting from his hands | ![turn ends](gifs/turn_ends.gif) |
| a fullscreen game/app is in front on his monitor | hides | |

A subagent on each model poofing out (Haiku, Sonnet, Opus, Fable):

![Haiku subagent](gifs/subagent_haiku.gif) ![Sonnet subagent](gifs/subagent_sonnet.gif) ![Opus subagent](gifs/subagent_opus.gif) ![Fable subagent](gifs/subagent_fable.gif)

## Install
You need Windows 10 or 11 and Claude Code (in the terminal or in Claude Desktop).

1. Download `clawd_pet.zip` and unzip it anywhere.
2. Double-click `install.cmd` in the `clawd_pet` folder.
3. Start a Claude Code session: Clawd walks out onto your taskbar.

The installer copies Clawd to `%LOCALAPPDATA%\claude_pet`, so you can delete the zip and the unzipped folder afterwards.
If you only use Claude Desktop and don't have the `claude` command, the installer prints two `/plugin` commands to
type into Claude Code instead.

**Update:** right-click Clawd, **Quit**, then run the new version's `install.cmd`.

### macOS and Linux
Clawd Pet for macOS and Linux is a separate app (`crossplatform/`, see below) with the same Clawd, states and menu.
Download the file for your system from the [Releases page](https://github.com/renzz00/clawd_pet/releases):

| System | File | Install |
|---|---|---|
| macOS (Apple silicon or Intel) | `clawd-pet-<version>-arm64.dmg` / `-x64.dmg` | open it and drag **Clawd Pet** to Applications |
| Debian, Ubuntu, Mint | `clawd-pet-<version>-amd64.deb` / `-arm64.deb` | `sudo apt install ./clawd-pet-*.deb` |
| Fedora, RHEL, openSUSE | `clawd-pet-<version>-x86_64.rpm` / `-aarch64.rpm` | `sudo dnf install ./clawd-pet-*.rpm` |
| any other Linux | `clawd-pet-<version>-x86_64.AppImage` / `-arm64.AppImage` | `chmod +x clawd-pet-*.AppImage`, then run it |

Start **Clawd Pet** once: he copies his plugin into his settings folder and installs it with the `claude` command, so
from then on he comes out when a Claude Code session starts and goes home when Claude closes. Without the `claude`
command he says so; install Claude Code, then right-click him, **Set up the Claude Code plugin**.

The app isn't notarized by Apple: the first time, right-click **Clawd Pet** in Applications and choose **Open** (or
run `xattr -dr com.apple.quarantine "/Applications/Clawd Pet.app"`). The hook script needs `curl`, which macOS and
nearly every Linux desktop have.

**Uninstall:** quit Clawd, run these, then delete `%LOCALAPPDATA%\claude_pet`:

```powershell
claude plugin uninstall clawd_pet@clawd_pet-local
claude plugin marketplace remove clawd_pet-local
```

Click Clawd: opens the Claude Desktop session that last talked to him (`claude://code/continue?session=...`),
or a terminal running `claude` if Desktop isn't installed. Click a mini: opens its parent session in Desktop;
CLI-only, minis do nothing. Right-click Clawd for **Preview** (try every state, including waiting on subagents,
being thrown, another session's Clawd (leaves after 2 minutes), two Clawds chatting, and sending the extras away) and **Quit**.

**Ultracode:** while the session runs on Ultracode a purple sparkle pulses beside his head, always on the side away from what he's doing (behind him as he walks, opposite his book, keyboard or thought bubble, above the blue lines when he calls you), so it never gets covered. Read every few seconds from Claude Desktop's settings for the session (`sessionSettings.ultracode`), so it follows the toggle live; terminal sessions have no such file, so no sparkle there. **Preview** has an on/off toggle.

![Ultracode sparkle](gifs/ultracode_idle.gif) ![Ultracode sparkle while thinking](gifs/ultracode_thinking.gif)

**Several sessions at once:** each Claude Code session gets its own Clawd. The original takes the first session; when another session starts working, a new Clawd poofs in beside him and follows only that session (thinking, tools, subagents, turn end, sparkle, Stop). The original is orange; each extra Clawd wears a color of his own (blue, green, yellow, teal, pink, violet, the first one free), and so do his minis. The model still shows as lightness: Haiku darkest, Fable lightest. The red that builds up with usage is mixed to match each color (plum on blue, olive brown on green, burnt orange on yellow, muted brown on teal, raspberry on pink, wine on violet). Usage, Gravity/Subagents and Quit are shared. An extra Clawd waves goodbye and leaves when his session ends, or after 20 quiet minutes with no subagents out; a quiet one is reused before a new one arrives. The event log says which Clawd got each event.

![Every color](gifs/colors_lineup.gif)

![orange](gifs/color_orange.gif) ![blue](gifs/color_blue.gif) ![green](gifs/color_green.gif) ![yellow](gifs/color_yellow.gif) ![teal](gifs/color_teal.gif) ![pink](gifs/color_pink.gif) ![violet](gifs/color_violet.gif)

The usage red mixed to each color, every turn ending at once, and the extras waving goodbye:

![Several Clawds at 75% usage](gifs/all_usage_75.gif)
![Every turn ends](gifs/all_turn_ends.gif)
![Extra Clawds leaving](gifs/extras_leaving.gif)

**Chatting:** every so often two idle Clawds on the same monitor walk up to each other, face each other and chat for about 10 seconds, taking turns with little speech bubbles (gibberish lines, "...", a heart, music notes), bobbing and gesturing as they talk. Any work, a drag or a throw ends it.

![Two Clawds chatting](gifs/chat.gif)

**Throwing:** throw a Clawd (let go while moving fast, or slam him into an edge) and once he lands he runs off scared for a few seconds, eyes wide, arms flailing and sweating, away from where you threw him. Minis thrown with him, or by themselves, scurry off too and come back after.

![Thrown: runs off scared](gifs/thrown.gif)

**Clawd's own color** follows the main agent's model (read from the session transcript): Haiku darkest, then Sonnet, Opus, Fable lightest.

![Haiku](gifs/main_haiku.gif) ![Sonnet](gifs/main_sonnet.gif) ![Opus](gifs/main_opus.gif) ![Fable](gifs/main_fable.gif)

**Moving him:** click and hold to pick him up (he flails), drag him anywhere on any monitor, let go. With gravity on
he falls (you can throw him) and lands on the taskbar of the monitor he's over. Slam him into an outer screen edge
too fast and he yelps, drops, and sits dazed with `> <` eyes for a moment. Subagents grab on to the cursor with him and scatter in slightly different directions when he's thrown.
You can also pick up and throw any subagent by itself; a click without dragging still opens its session.

![Held on the cursor, flailing](gifs/held.gif)

**Turn ends** are taken from the Stop hook, or, if Claude Code goes quiet and the session transcript's newest reply
ended the turn, from that. Everything Clawd hears is logged to `%LOCALAPPDATA%\claude_pet\events.log`.

**Right-click Clawd:** your plan usage (5-hour and weekly) · Open Claude · Stop current turn · Gravity (off: he stays
where you let go) · Subagents (show/hide minis) · Preview · Quit. Gravity, Subagents and the last known usage are kept in
`HKCU\Software\claude_pet` across restarts.

**Usage limits:** as your 5-hour or weekly limit fills up, red builds up on his head: a blush across the top at first,
getting deeper and spreading further down (fading out over a few rows) as the limit nears. He also gets sluggish
(slower, heavier steps, lower hops, longer rests); past 50% his eyelids droop, and from 35% drops of sweat fly off his
head and fall, more and more often as the limit nears (past 65% a bead also runs down beside his face). Flailing on
the cursor makes him sweat too, flinging drops outward. When a limit is hit he's red all over, stops sweating, sits down with his eyes shut and Z's float up,
until its reset time. Every 5 minutes (and a few seconds after each turn) he quietly runs
`claude -p /usage` with hooks off and no saved session, which works for Claude Desktop and the terminal alike.
In a terminal session the numbers also come straight from the `rate_limits` block Claude Code gives its
status line, so `--install` also sets claude_pet as your status line (only if you don't have your own); it shows
`5h 34% | 7d 12%`. A plan with no 5-hour window (Ultra) never reports one, so the menu says "5-hour: no limit on
your plan" and only the weekly limit counts. Status lines run in the terminal CLI; until one has run, the menu says
usage shows after Claude Code's next reply. **Preview** has usage levels to try the looks.

![Usage at 60%](gifs/usage_60.gif) ![Usage at 75%](gifs/usage_75.gif) ![Usage at 90%](gifs/usage_90.gif) ![Limit hit](gifs/limit_hit.gif)

*60%, 75%, 90%, limit hit.*

**Framerate:** frames follow your monitor's refresh rate (about 170 fps measured while he falls), and drop to ~30 fps
when nothing is moving fast.
"Stop current turn" answers the session's next tool hook with `{"continue": false}`, so Claude stops at its next
tool step (it can't interrupt text that is already streaming).

## Official assets used
- Sprite grid, body color `rgb(215,119,87)`, eye color, blink timing, spoon/steam/pot palette: the Clawd pixel art
  inside the Claude Code CLI binary (`clawd_reference.svg` is the extracted original).
- `claude.ico`: Claude Desktop's tray icon, used as the exe's icon.
- Deep links: the `claude://code/continue` route Claude Desktop registers.

## Build
`build.cmd` (uses the csc.exe that ships with Windows; no SDK) builds `claude_pet.exe` and copies it into
`plugin\bin`. Quit Clawd first: the plugin runs that copy. `claude_pet.exe --selftest` runs the checks.
`package.cmd` then makes the release zip, `dist\clawd_pet.zip` (the plugin, its marketplace and `install.cmd`).

## macOS and Linux: how the port works
`crossplatform/` is an Electron app. The Windows app's logic is ported line for line to JavaScript
(`src/core/` for the sprites, hook events, usage and physics; `src/pet.js` for the Clawds themselves), and
`src/main.js` is the platform side:

- **Drawing:** one transparent overlay window per display, click-through except right over a Clawd or a mini (or while
  you hold one). macOS: a non-activating panel above the Dock; Linux: runs under X11 (XWayland on Wayland desktops,
  which don't let a window place itself or stay on top) and needs a compositor for transparency, as every modern
  desktop has.
- **Hooks:** the same plugin. `hooks.json` runs `bin/clawd-hook` in exec form (no shell): on macOS and Linux that's a
  `sh` script that posts the hook's JSON to the app on `127.0.0.1:47291` with `curl` and prints his reply; Windows
  finds `bin/clawd-hook.exe`. The endpoint only takes requests carrying the script's header and no `Origin`, so a web
  page can't reach it. On `SessionStart` with no app running, the script starts it (the app writes where it lives to
  `launch` in its settings folder).
- **Fullscreen:** macOS keeps him off a fullscreen app's Space; Linux checks the active window with `xprop`.
- **Clicking him:** opens the Claude Desktop session (`claude://`) where Desktop is installed, else a terminal running
  `claude` (Terminal on macOS; the first of `x-terminal-emulator`, GNOME Terminal, Konsole, Xfce Terminal, kitty,
  Alacritty, WezTerm or xterm on Linux).
- **Settings and log:** `settings.json` and `events.log` in `~/Library/Application Support/clawd-pet` (macOS) or
  `~/.config/clawd-pet` (Linux).
- **Not ported:** the terminal status line (a plugin can't set one; usage comes from `claude -p /usage`, as in Desktop).

Develop with Node 22 or newer: `cd crossplatform`, `npm ci`, `npm start` runs it from source (it works on Windows
too, for trying changes), `npm test` runs its checks. Packages: `npm run dist:linux` on Linux (`rpm` installed for
the .rpm), `npm run dist:mac` on a Mac, or push to GitHub and let `.github/workflows/build.yml` build them all
(Windows zip included).

**Releasing:** set the new version in `crossplatform/package.json` (`npm version 1.2.0 --no-git-tag-version` in
`crossplatform`), commit, then push a matching tag: `git tag v1.2.0` and `git push origin v1.2.0`.
`.github/workflows/release.yml` builds everything and publishes the GitHub release with the Windows zip and the macOS
and Linux packages attached. Bump `version` in `plugin/.claude-plugin/plugin.json` too whenever the plugin changes.
`npm run icon` redraws `build/icon.png` from the sprite.

## Running from source
This folder is a local plugin marketplace (`.claude-plugin\marketplace.json`) holding one plugin, `clawd_pet`
(`plugin\`: its manifest, `hooks\hooks.json`, `bin\clawd-hook.exe` and `bin\claude_pet.exe` for Windows, and the
`bin\clawd-hook` script for macOS and Linux). Install it once:

```powershell
claude plugin marketplace add <path to this folder>
claude plugin install clawd_pet@clawd_pet-local
```

It works for terminal and Claude Desktop sessions alike (both read your user plugins), starting with the next
session after you install.

- **Only while Claude is open:** the plugin's `SessionStart` hook brings Clawd out if he isn't already, and he goes
  home 20 s after the last Claude process (Claude Desktop or the CLI) closes. Quit from his menu and he stays away
  until the next session starts.
- **Talking to Claude Code:** every event comes straight from the plugin's hooks (13 events plus `SessionStart`), and
  "Stop current turn" answers a hook with `{"continue": false}`. A plugin can't set your status line, so usage comes
  only from the `/usage` check described above.
- **Turn it off:** `claude plugin disable clawd_pet@clawd_pet-local` (or `uninstall`). The marketplace reads this
  folder directly, so a rebuild takes effect at the next session; bump `version` in `plugin\.claude-plugin\plugin.json`
  when you change the hooks.

`demo.ps1` plays a full ~70 s turn through the real hook path.

The old way still works without the plugin: run `claude_pet.exe` yourself and `claude_pet.exe --install` adds the
same hooks (and the status line) to `~/.claude/settings.json` (`--uninstall` removes them). Don't use both at once,
or every event arrives twice.
