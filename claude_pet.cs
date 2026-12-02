// claude_pet: a tiny voxel Clawd that walks on your taskbar and reacts to Claude Code hooks.
// The sprite grid (8x8 cells: 13x8 body, 1x2 eyes, 2x2 arms, four 1x2 legs), body color rgb(215,119,87),
// eye color #141414, the 2.6 s blink cycle and the prop palette all come from the official Clawd pixel art
// shipped inside the Claude Code CLI (see clawd_reference.svg). The exe icon is Claude Desktop's tray icon.
// C# 5 on purpose: it builds with the csc.exe that ships with Windows (.NET Framework 4.x).
using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Media;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Win32;

static class Program
{
    public const string Title = "claude_pet";

    [STAThread]
    static int Main(string[] args)
    {
        string cmd = args.Length > 0 ? args[0].ToLowerInvariant() : "";
        if (cmd == "hook") return Hook.Send(false);
        if (cmd == "statusline") return Hook.Send(true);
        if (cmd == "--install" || cmd == "--uninstall") return Installer.Run(cmd == "--install");
        if (cmd == "--selftest") return SelfTest.Run();
        bool first;
        using (var one = new Mutex(true, "claude_pet_single_instance", out first)) // two sessions starting at once still make one pet
        {
            if (!first || Native.FindWindow(null, Title) != IntPtr.Zero) return 0; // already running
            Native.SetProcessDPIAware();
            Application.EnableVisualStyles();
            Application.Run(new PetForm()); // the original Clawd; more arrive for other busy sessions
        }
        return 0;
    }
}

// `claude_pet.exe hook` is what Claude Code runs for each hook: forward stdin to the running pet and exit.
// `claude_pet.exe statusline` is its status line command: same forwarding, and it prints the plan usage.
static class Hook
{
    public static int Send(bool statusLine)
    {
        try
        {
            string json;
            using (var r = new StreamReader(Console.OpenStandardInput(), new UTF8Encoding(false))) json = r.ReadToEnd();
            if (statusLine)
            {
                var u = Usage.FromStatus(new JavaScriptSerializer { MaxJsonLength = int.MaxValue }.DeserializeObject(json) as Dictionary<string, object>);
                byte[] text = Encoding.UTF8.GetBytes(u == null ? "" : u.Short(Usage.Now()));
                using (var o = Console.OpenStandardOutput()) o.Write(text, 0, text.Length);
            }
            IntPtr hwnd = Native.FindWindow(null, Program.Title);
            if (hwnd == IntPtr.Zero)
            {
                // A Claude Code session is starting and Clawd isn't out: bring him. Only on SessionStart, so a Quit
                // from his menu holds until the next session. Shell-started, so he doesn't hold Claude Code's pipes open.
                if (Regex.IsMatch(json, "\"hook_event_name\"\\s*:\\s*\"SessionStart\""))
                {
                    // the plugin runs this exe as bin\clawd-hook.exe; the pet itself is claude_pet.exe beside it
                    string pet = Path.Combine(Path.GetDirectoryName(Application.ExecutablePath), "claude_pet.exe");
                    Process.Start(new ProcessStartInfo(File.Exists(pet) ? pet : Application.ExecutablePath) { UseShellExecute = true });
                }
                return 0;
            }
            // set by Claude Desktop for the sessions it hosts (local_...); absent in a plain terminal
            string host = Environment.GetEnvironmentVariable("CLAUDE_CODE_HOST_SESSION_ID") ?? "";
            if (Native.SendString(hwnd, host + "\n" + json) == (IntPtr)2) // "Stop current turn" from Clawd's menu
            {
                Console.Out.Write("{\"continue\":false,\"stopReason\":\"Stopped from claude_pet\"}");
                Console.Out.Flush();
            }
        }
        catch { } // never get in Claude Code's way because the pet is unhappy
        return 0;
    }
}

enum Tier { Haiku, Sonnet, Opus, Fable }

class PetEvent
{
    public string Kind = ""; // think, read, search, write, exec, plan, ask, toolDone, oops, spawn, agentDone, compact, compactDone, turnEnd, failed, sessionEnd
    public Tier Tier = Tier.Opus;
    public bool Inherit;     // spawn without its own model: it runs on the main agent's model
    public string AgentType = "", Topic = "", Host = "", Cwd = "", Event = "", Session = "", Transcript = "", Model = "", Tool = "";
    public bool InSubagent;
    public Usage Usage;      // set when this is a status line refresh carrying rate_limits

    // "Stop current turn" is delivered as the reply to that session's next main-thread tool hook.
    public static bool TakeStop(ref string pending, PetEvent e)
    {
        if (pending == null || e.InSubagent || e.Session != pending) return false;
        if (e.Event == "Stop" || e.Event == "UserPromptSubmit") { pending = null; return false; } // that turn is over: never stop the next one
        if (e.Event != "PreToolUse" && e.Event != "PostToolUse") return false;
        pending = null;
        return true;
    }

    static readonly string[] WriteTools = { "Write", "Edit", "MultiEdit", "NotebookEdit" };
    static readonly string[] ReadTools = { "Read", "NotebookRead", "WebFetch" };
    static readonly string[] SearchTools = { "Grep", "Glob", "LS", "WebSearch", "ToolSearch" };
    static readonly string[] ExecTools = { "Bash", "PowerShell", "BashOutput", "KillShell", "KillBash", "Monitor" };
    static readonly string[] PlanTools = { "TodoWrite", "TaskCreate", "TaskUpdate", "EnterPlanMode" };
    static readonly string[] AskTools = { "AskUserQuestion", "ExitPlanMode" }; // a question, or a plan to approve

    static string ToolKind(string tool)
    {
        Func<string[], bool> any = list => Array.IndexOf(list, tool) >= 0;
        return any(WriteTools) ? "write" : any(ReadTools) ? "read" : any(SearchTools) ? "search" : any(ExecTools) ? "exec"
             : any(PlanTools) || tool.EndsWith("__update_plan") ? "plan" : any(AskTools) ? "ask" : "think"; // update_plan: Claude Desktop's task list
    }

    public static PetEvent Parse(string raw)
    {
        var e = new PetEvent();
        int nl = raw.IndexOf('\n');
        e.Host = nl >= 0 ? raw.Substring(0, nl).Trim() : "";
        var js = new JavaScriptSerializer { MaxJsonLength = int.MaxValue }; // Write inputs carry whole files
        var d = js.DeserializeObject(nl >= 0 ? raw.Substring(nl + 1) : raw) as Dictionary<string, object>;
        if (d == null) return e;
        e.Cwd = Str(d, "cwd");
        e.Session = Str(d, "session_id");
        e.Event = Str(d, "hook_event_name");
        e.InSubagent = d.ContainsKey("agent_id");
        e.Transcript = Str(d, "transcript_path");
        if (e.Event == "") // no hook name: a status line refresh, which also names the model
        {
            e.Usage = Usage.FromStatus(d);
            e.Model = Str(Get(d, "model") as Dictionary<string, object>, "id");
            return e;
        }
        string tool = e.Tool = Str(d, "tool_name");
        var input = Get(d, "tool_input") as Dictionary<string, object>;
        switch (e.Event)
        {
            case "UserPromptSubmit": e.Kind = "think"; break;
            case "PreToolUse":
                if (tool == "Task" || tool == "Agent")
                {
                    e.Kind = "spawn";
                    e.AgentType = Str(input, "subagent_type");
                    e.Topic = Str(input, "description");
                    Tier? own = TierOf(Str(input, "model"), e.AgentType);
                    e.Inherit = own == null;
                    e.Tier = own ?? Tier.Opus;
                }
                else e.Kind = ToolKind(tool);
                break;
            case "PostToolUse": case "PermissionDenied": e.Kind = "toolDone"; break;
            case "PostToolUseFailure": e.Kind = Get(d, "is_interrupt") is bool && (bool)Get(d, "is_interrupt") ? "toolDone" : "oops"; break; // Esc isn't a failure
            case "PermissionRequest": e.Kind = "ask"; break; // waiting on you to allow a tool
            case "Notification":
                string type = Str(d, "notification_type");
                if (type == "permission_prompt" || type == "elicitation_dialog") e.Kind = "ask";
                break;
            case "PreCompact": e.Kind = "compact"; break;
            case "PostCompact": e.Kind = "compactDone"; e.Topic = Str(d, "trigger"); break; // auto: mid-turn; manual: /compact
            case "SubagentStop": e.Kind = "agentDone"; e.AgentType = Str(d, "agent_type"); break;
            case "Stop": e.Kind = "turnEnd"; break;
            case "StopFailure": e.Kind = "failed"; break; // the turn died on an API error
            case "SessionEnd": e.Kind = "sessionEnd"; break;
        }
        // tool calls made inside a subagent carry agent_id: they are the mini's work, not the main pet's.
        // A subagent asking for permission still needs you, though.
        if (e.InSubagent && e.Kind != "agentDone" && e.Kind != "spawn" && e.Kind != "ask") e.Kind = "";
        return e;
    }

    // null means "inherit": the agent runs on whatever the main agent runs on
    public static Tier? TierOf(string model, string agentType)
    {
        string m = (model ?? "").ToLowerInvariant();
        if (m.Contains("fable")) return Tier.Fable;
        if (m.Contains("haiku")) return Tier.Haiku;
        if (m.Contains("sonnet")) return Tier.Sonnet;
        if (m.Contains("opus")) return Tier.Opus;
        // shortcut: only the built-in Explore agent is known to run on Haiku; custom agents' frontmatter model isn't read
        if (agentType == "Explore") return Tier.Haiku;
        return null;
    }

    // True when the newest reply in the transcript ended the turn (stop_reason end_turn) and nothing came after it.
    // A fallback for when the Stop hook never arrives.
    public static bool TurnFinished(string path)
    {
        try
        {
            string tail;
            int first;
            using (var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                long start = Math.Max(0, f.Length - 256 * 1024);
                f.Seek(start, SeekOrigin.Begin);
                var buf = new byte[f.Length - start];
                tail = Encoding.UTF8.GetString(buf, 0, f.Read(buf, 0, buf.Length));
                first = start > 0 ? 1 : 0; // line 0 is only cut in half when we started mid-file
            }
            var js = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
            var lines = tail.Split('\n');
            for (int i = lines.Length - 1; i >= first; i--)
            {
                if (lines[i].Trim() == "") continue;
                Dictionary<string, object> d;
                try { d = js.DeserializeObject(lines[i]) as Dictionary<string, object>; } catch { continue; }
                string type = Str(d, "type");
                if (type == "user") return false; // a prompt or a tool result came after: still going
                if (type != "assistant") continue; // hook notes and other bookkeeping
                string why = Str(Get(d, "message") as Dictionary<string, object>, "stop_reason");
                if (why == "end_turn") return true;
                if (why == "tool_use") return false;
            }
        }
        catch { } // no transcript: rely on the hooks
        return false;
    }

    // Whether Ultracode is on. Claude Code never puts it in a request or the transcript; Claude Desktop keeps it in
    // its settings file for the session: <root>\claude_*\claude-code-sessions\...\<local_id>.json -> sessionSettings.ultracode.
    // null when there's no such file (a terminal session, or not found).
    public static bool? UltracodeFromDesktop(string root, string host)
    {
        if (host == null || !Launcher.LocalId.IsMatch(host)) return null; // it becomes part of a file name
        try
        {
            foreach (var app in Directory.GetDirectories(root, "claude_*"))
            {
                string sessions = Path.Combine(app, "claude-code-sessions");
                if (!Directory.Exists(sessions)) continue;
                foreach (var file in Directory.EnumerateFiles(sessions, host + ".json", SearchOption.AllDirectories))
                {
                    string text;
                    using (var f = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                    using (var r = new StreamReader(f, Encoding.UTF8)) text = r.ReadToEnd();
                    var d = new JavaScriptSerializer { MaxJsonLength = int.MaxValue }.DeserializeObject(text) as Dictionary<string, object>;
                    object on;
                    var s = Get(d, "sessionSettings") as Dictionary<string, object>;
                    return s != null && s.TryGetValue("ultracode", out on) && on is bool && (bool)on;
                }
            }
        }
        catch { } // mid-write or unreadable: try again on the next check
        return null;
    }

    static readonly Regex ModelField = new Regex("\"model\":\"(claude-[^\"]+)\"");

    // The main agent's model, from the newest assistant message in its transcript (the tail is enough).
    public static Tier? MainTierFromTranscript(string path)
    {
        try
        {
            using (var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                long start = Math.Max(0, f.Length - 256 * 1024);
                f.Seek(start, SeekOrigin.Begin);
                var buf = new byte[f.Length - start];
                int n = f.Read(buf, 0, buf.Length);
                var hits = ModelField.Matches(Encoding.UTF8.GetString(buf, 0, n));
                return hits.Count == 0 ? null : TierOf(hits[hits.Count - 1].Groups[1].Value, "");
            }
        }
        catch { return null; } // no transcript yet, or it moved
    }

    static object Get(Dictionary<string, object> d, string k) { object v; return d != null && d.TryGetValue(k, out v) ? v : null; }
    static string Str(Dictionary<string, object> d, string k) { return Convert.ToString(Get(d, k)) ?? ""; }
}

struct Cell
{
    public int X, Y; public Color C; public bool Flat;
    public Cell(int x, int y, Color c, bool flat) { X = x; Y = y; C = c; Flat = flat; }
}

class Pose
{
    public int Facing = 1;      // 1 right, -1 left, 0 toward you
    public int Legs;            // 0 planted, 1/2 alternate steps, 3 tucked (airborne)
    public string Arms = "out"; // out, up, write
    public bool Blink, LookDown, Book, Hurt, Sit, Asleep, Reading, Typing, Calling, Scared; // Calling: blue lines from raised hands
    public int Sparkle;         // Ultracode: a purple sparkle beside his head on this side (-1 left, 1 right, 0 none); never mirrored
    public int Glow;            // the sparkle's pulse frame
    public int BubbleSide;      // the side his thought bubble is on (-1/1); 0: the side he faces
    public int Say;             // which doodle is in his speech bubble
    public int Glass = -1;      // searching: magnifying glass, swept 0/1; -1 none
    public int Clip = -1;       // planning: clipboard with this many items ticked; -1 none
    public int Pages;           // compacting: height of the page stack he's squashing; 0 none
    public bool Storm;          // the turn failed: a rain cloud over his head
    public int Rain;            // the rain and lightning frame
    public int Ink, Quill;      // writing progress, quill wiggle
    public int EyeShift;        // eyes moving along the lines while reading
    public float Flip = -1;     // 0..1 while a page is turning
    public int Key;             // keyboard column being pressed
    public string Bubble;       // null or "brain"
    public float Fatigue;       // 0..1: how much of the usage limit is gone
    public Color Blush;         // the red that builds up on his head; empty: the original's red
    public int Sweat = -1;      // row of a sweat drop running down his face, -1 for none
    public float Snooze = -1;   // 0..1 phase of the Z's while he sleeps, -1 for none
}

static class Sprite
{
    public static readonly Color Clawd = Color.FromArgb(215, 119, 87); // clawd_body in the CLI theme
    static readonly Color Eye = Hex("#141414"), Page = Hex("#f4efe4"), Spine = Hex("#c9bfae"), Cover = Hex("#8a5a3b"),
        Ink = Hex("#5f6b7a"), Shaft = Hex("#be8e5c"), Feather = Hex("#e9edf2"), Cloud = Color.White,
        Brain = Hex("#f2a5b5"), Fold = Hex("#c86a82"), Shout = Hex("#4aa3ff"),
        Flush = Hex("#e5383b"), Snore = Hex("#d3dcff"),
        WandTip = Hex("#f5ecff"), GlowIn = Hex("#c084fc"), GlowOut = Hex("#8b3fd9");
    public static readonly Color Steam = Hex("#9aa3ad"), Sweat = Hex("#7cc4ff"), SweatTrail = Hex("#c4e4ff");
    public const float FableScale = 0.85f; // x Clawd: bigger than the other subagents (2/3), smaller than the main agent
    static readonly Color KeyBase = Hex("#3a3f47"), KeyCap = Hex("#d7dbe0"), KeyLit = Hex("#fde047");
    static readonly Color Lens = Hex("#cfeaff"), Rim = Hex("#8a94a3"), Board = Hex("#a0703c"), Tick = Hex("#4ade80"), Gloom = Hex("#5b6270"), Bolt = Hex("#fde047");

    static Color Hex(string h) { return ColorTranslator.FromHtml(h); }

    // lighter = higher model; Opus is Clawd's own color
    public static Color TierColor(Tier t)
    {
        switch (t)
        {
            case Tier.Haiku: return Color.FromArgb(166, 82, 54);
            case Tier.Sonnet: return Color.FromArgb(190, 99, 69);
            case Tier.Fable: return Color.FromArgb(240, 160, 126);
            default: return Clawd;
        }
    }

    // Grid coordinates facing right: body cols 2..14, arms 0..1 / 15..16, legs at 2,4,12,14.
    public static List<Cell> Body(Pose p, Color c)
    {
        var cells = new List<Cell>();
        const int rows = 8, ay = 4;
        Action<int, int> add = (x, y) => cells.Add(new Cell(x, y, c, false));
        for (int y = 0; y < rows; y++) for (int x = 2; x <= 14; x++) add(x, y);

        if (p.Arms != "none" && p.Arms != "front") { add(0, ay); add(1, ay); add(0, ay + 1); add(1, ay + 1); } // back arm
        switch (p.Arms)
        {
            case "none": case "back": break; // fidgeting: arms tucked in, or only one out
            case "front": add(15, ay); add(16, ay); add(15, ay + 1); add(16, ay + 1); break;
            case "up": cells.RemoveAll(k => k.X <= 1 && k.Y >= ay); add(1, ay); add(0, ay - 1); add(0, ay - 2);
                       add(15, ay); add(16, ay - 1); add(16, ay - 2);
                       if (p.Calling) // like the lines off a megaphone, fanning from straight up to straight out
                           foreach (var d in new[] { new Point(0, -2), new Point(0, -3), new Point(2, -2), new Point(3, -3), new Point(2, 0), new Point(3, 0) })
                           {
                               cells.Add(new Cell(16 + d.X, ay - 2 + d.Y, Shout, true)); // right hand
                               cells.Add(new Cell(0 - d.X, ay - 2 + d.Y, Shout, true));  // left hand, mirrored
                           }
                       break;
            case "write": add(15, ay - 1); add(16, ay - 1); break; // the hand is drawn with the quill
            case "read": add(16, ay + 3); break;                     // a hand under the book
            case "type": add(15, ay); for (int x = 16; x <= p.Key; x++) add(x, ay + 1); break; // reaching for the key
            case "gesture": add(15, ay); add(16, ay - 1); break; // front hand up a little, talking with it
            case "raise": add(15, ay); add(16, ay - 1); for (int y = ay - 5; y <= ay - 2; y++) add(17, y); break; // hand up high, like in class
            case "glass": add(15, ay); add(16, ay); break; // holding the magnifying glass's handle
            case "press": break;                            // drawn with the page stack he's pressing down
            default: add(15, ay); add(16, ay); add(15, ay + 1); add(16, ay + 1); break;
        }

        int[] legs = { 2, 4, 12, 14 };
        for (int i = 0; i < 4; i++)
        {
            bool lifted = p.Legs == 3 || (p.Legs == 1 && i % 2 == 1) || (p.Legs == 2 && i % 2 == 0);
            add(legs[i], rows);
            if (!lifted) add(legs[i], rows + 1);
        }

        // As the usage limit is used, red builds up on his head: it starts as a blush across the top and spreads
        // further down (fading out over a few rows) as the limit nears. Body only; his legs keep their color.
        if (p.Fatigue > 0)
        {
            const float band = 3; // rows the red fades out over
            float line = p.Fatigue * (6 + band);
            Color red = p.Blush.IsEmpty ? Flush : p.Blush;
            for (int i = 0; i < cells.Count; i++)
            {
                float k = Math.Max(0, Math.Min(1, (line - cells[i].Y) / band)) * 0.8f; // never quite flat red
                if (k > 0 && cells[i].C == c && cells[i].Y < rows) cells[i] = new Cell(cells[i].X, cells[i].Y, Lerp(c, red, k), false);
            }
        }

        if (p.Asleep) // eyes shut: two little lines
            foreach (int x in new[] { 3, 4, 12, 13 }) cells.Add(new Cell(x, 3, Eye, true));
        else if (p.Hurt) // eyes squeezed shut: > <
            foreach (var e in new[] { new Point(4, 1), new Point(5, 2), new Point(4, 3), new Point(13, 1), new Point(12, 2), new Point(13, 3) })
                cells.Add(new Cell(e.X, e.Y, Eye, true));
        else if (!p.Blink)
        {
            int e1 = (p.Facing == 0 ? 4 : 5) + p.EyeShift, e2 = (p.Facing == 0 ? 12 : 13) + p.EyeShift;
            int top = p.Scared ? 1 : p.LookDown || p.Fatigue >= 0.5f ? 3 : 2; // scared: wide open; past half, heavy eyelids
            for (int y = top; y <= 3; y++) { cells.Add(new Cell(e1, y, Eye, true)); cells.Add(new Cell(e2, y, Eye, true)); }
        }
        if (p.Sweat >= 0) // a bead of sweat running down beside his face
        {
            cells.Add(new Cell(15, p.Sweat, Sweat, true));
            if (p.Sweat > 0) cells.Add(new Cell(15, p.Sweat - 1, SweatTrail, true));
        }
        if (p.Book) AddBook(cells, p, c, ay);
        if (p.Reading) AddReadingBook(cells, p, ay);
        if (p.Typing) AddKeyboard(cells, p, ay);
        if (p.Glass >= 0) AddGlass(cells, p, ay);
        if (p.Clip >= 0) AddClipboard(cells, p, ay);
        if (p.Pages > 0) AddPages(cells, p, c, ay);
        if (p.Storm) AddStorm(cells, p);
        if (p.Sit) // legs tucked under, body on the floor
        {
            cells.RemoveAll(k => k.Y >= rows);
            for (int i = 0; i < cells.Count; i++) cells[i] = new Cell(cells[i].X, cells[i].Y + 2, cells[i].C, cells[i].Flat);
        }
        return cells;
    }

    static Color Lerp(Color a, Color b, float k)
    {
        return Color.FromArgb((int)(a.R + (b.R - a.R) * k), (int)(a.G + (b.G - a.G) * k), (int)(a.B + (b.B - a.B) * k));
    }

    // Z's drifting up and to the side off a sleeping Clawd, two at a time, half a cycle apart; never mirrored.
    public static List<Cell> Zzz(Pose p)
    {
        var cells = new List<Cell>();
        if (p.Snooze < 0) return cells;
        string[] z = { "####", "..#.", ".#..", "####" };
        foreach (float u in new[] { p.Snooze, (p.Snooze + 0.5f) % 1 })
        {
            if (u > 0.85f) continue; // fades out at the top
            int x0 = 11 + (int)(u * 4), y0 = (p.Sit ? 2 : 0) - 5 - (int)(u * 7);
            for (int y = 0; y < 4; y++)
                for (int x = 0; x < 4; x++)
                    if (z[y][x] == '#') cells.Add(new Cell(x0 + x, y0 + y, Snore, true));
        }
        return cells;
    }

    static void AddBook(List<Cell> cells, Pose p, Color body, int ay)
    {
        for (int x = 9; x <= 17; x++) cells.Add(new Cell(x, ay + 3, Cover, false));
        for (int y = ay; y <= ay + 2; y++) for (int x = 10; x <= 16; x++) cells.Add(new Cell(x, y, x == 13 ? Spine : Page, false));
        int[] cols = { 10, 11, 12, 14, 15, 16 };
        int n = p.Ink % 14, qx = 10, qy = ay + 1; // 12 words fill the spread, then the page turns
        for (int i = 0; i < n && i < 12; i++)
        {
            int page = i / 6, k = i % 6;
            qx = cols[page * 3 + k % 3]; qy = ay + 1 + k / 3;
            cells.Add(new Cell(qx, qy, Ink, true));
        }
        int tx = qx + p.Quill;
        cells.Add(new Cell(tx, qy, Eye, true));               // nib
        cells.Add(new Cell(tx + 1, qy - 1, Shaft, false));
        cells.Add(new Cell(tx + 2, qy - 2, body, false));     // hand
        foreach (var f in new[] { new Point(3, 3), new Point(2, 4), new Point(3, 4), new Point(4, 4), new Point(3, 5), new Point(4, 5), new Point(4, 6) })
            cells.Add(new Cell(tx + f.X, qy - f.Y, Feather, false));
    }

    // Ultracode: a sparkle beside his head (where the wand's tip used to be), on the side away from whatever he's
    // doing, radiating purple and pulsing between a tight glow and a wider burst. Never mirrored.
    public static List<Cell> Sparkle(Pose p)
    {
        var cells = new List<Cell>();
        if (p.Sparkle == 0) return cells;
        int ty = p.Calling ? -4 : 0;                  // above the blue lines while he's calling
        int tx = p.Sparkle > 0 ? 19 : 16 - 19;
        int phase = p.Glow % 4;
        if (phase != 3) // the inner glow, off for one beat of four so it pulses
            foreach (var d in new[] { new Point(-1, 0), new Point(1, 0), new Point(0, -1), new Point(0, 1) })
                cells.Add(new Cell(tx + d.X, ty + d.Y, GlowIn, true));
        if (phase >= 1) // the outer burst, straight out on four sides
            foreach (var d in new[] { new Point(-2, 0), new Point(2, 0), new Point(0, -2), new Point(0, 2) })
                cells.Add(new Cell(tx + d.X, ty + d.Y, phase == 2 ? GlowIn : GlowOut, true));
        if (phase == 2) // sparkles on the diagonals at the peak
            foreach (var d in new[] { new Point(-2, -2), new Point(2, -2), new Point(2, 2) })
                cells.Add(new Cell(tx + d.X, ty + d.Y, GlowOut, true));
        cells.Add(new Cell(tx, ty, WandTip, true)); // the bright center, drawn last
        return cells;
    }

    // An open book held up in front of him, as wide as his writing book; every so often a page turns right to left.
    static void AddReadingBook(List<Cell> cells, Pose p, int ay)
    {
        for (int x = 14; x <= 22; x++) cells.Add(new Cell(x, ay + 2, Cover, false));
        for (int y = ay - 1; y <= ay + 1; y++)
            for (int x = 15; x <= 21; x++)
                cells.Add(new Cell(x, y, x == 18 ? Spine : Page, false));
        foreach (int x in new[] { 15, 16, 17, 19, 20, 21 }) cells.Add(new Cell(x, ay, Ink, true)); // lines of text
        foreach (int x in new[] { 15, 16, 19 }) cells.Add(new Cell(x, ay + 1, Ink, true));
        if (p.Flip >= 0) // the turning page, lifted a row above the spread
        {
            int fx = 21 - (int)(p.Flip * 6.99f);
            for (int y = ay - 2; y <= ay; y++) cells.Add(new Cell(fx, y, Page, false));
        }
    }

    // A magnifying glass held up at eye level, swept back and forth; a glint on the lens.
    static void AddGlass(List<Cell> cells, Pose p, int ay)
    {
        int sw = p.Glass % 2, x0 = 18 + sw, y0 = -3;
        cells.Add(new Cell(17, ay - 1, Cover, false));           // the handle, up from his hand
        cells.Add(new Cell(18 + sw, ay - 2, Cover, false));
        if (sw == 1) cells.Add(new Cell(18, ay - 1, Cover, false));
        for (int y = 0; y < 5; y++)
            for (int x = 0; x < 5; x++)
            {
                bool edge = x == 0 || x == 4 || y == 0 || y == 4, corner = (x == 0 || x == 4) && (y == 0 || y == 4);
                if (corner) continue;
                cells.Add(new Cell(x0 + x, y0 + y, edge ? Rim : Lens, !edge)); // a round rim around the lens
            }
        cells.Add(new Cell(x0 + 1, y0 + 1, Color.White, true));  // glint
    }

    // A clipboard held in front of him; the boxes get ticked one by one.
    static void AddClipboard(List<Cell> cells, Pose p, int ay)
    {
        for (int y = ay - 3; y <= ay + 2; y++) for (int x = 15; x <= 19; x++) cells.Add(new Cell(x, y, Board, false));
        for (int x = 16; x <= 18; x++) cells.Add(new Cell(x, ay - 4, KeyBase, false)); // the clip
        for (int r = 0; r < 4; r++)
        {
            int y = ay - 2 + r;
            cells.Add(new Cell(16, y, r < p.Clip ? Tick : KeyCap, true));
            cells.Add(new Cell(17, y, Page, true));
            cells.Add(new Cell(18, y, r % 2 == 0 ? Ink : Page, true));
        }
    }

    // A stack of pages in front of him that he presses down, flatter and flatter.
    static void AddPages(List<Cell> cells, Pose p, Color body, int ay)
    {
        int top = 8 - p.Pages, hy = top - 1; // the hand rests on top of the stack
        for (int y = top; y <= 7; y++) for (int x = 16; x <= 21; x++) cells.Add(new Cell(x, y, (7 - y) % 2 == 0 ? Page : Spine, false));
        for (int y = Math.Min(ay, hy); y <= Math.Max(ay, hy); y++) cells.Add(new Cell(15, y, body, false));
        for (int x = 16; x <= 18; x++) cells.Add(new Cell(x, hy, body, false));
    }

    // A dark cloud over his head, raining, with a flash of lightning now and then.
    static void AddStorm(List<Cell> cells, Pose p)
    {
        foreach (int x in new[] { 5, 6, 7, 9, 10, 11 }) cells.Add(new Cell(x, -7, Gloom, false));
        for (int x = 4; x <= 12; x++) cells.Add(new Cell(x, -6, Gloom, false));
        for (int x = 3; x <= 13; x++) cells.Add(new Cell(x, -5, Gloom, false));
        int[] drops = { 4, 7, 10, 13 };
        for (int i = 0; i < drops.Length; i++) cells.Add(new Cell(drops[i], -4 + (p.Rain + i * 2) % 3, Sweat, true));
        if (p.Rain % 7 == 0) foreach (var b in new[] { new Point(8, -4), new Point(7, -3), new Point(8, -3), new Point(7, -2) }) cells.Add(new Cell(b.X, b.Y, Bolt, true));
    }

    // A little keyboard in front of him; the key being pressed lights up.
    static void AddKeyboard(List<Cell> cells, Pose p, int ay)
    {
        for (int x = 13; x <= 20; x++) cells.Add(new Cell(x, ay + 3, KeyBase, false));
        for (int x = 13; x <= 20; x++)
            cells.Add(new Cell(x, ay + 2, x % 2 == 1 ? (x == p.Key ? KeyLit : KeyCap) : KeyBase, false));
    }

    // Doodles for imaginary chatter between Clawds ('i' ink, 'r' red): text, dots, a heart, music.
    static readonly string[][] Talk =
    {
        new[] { "ii.ii", ".....", "iii.i" }, new[] { "i.iii", ".....", "ii..." }, new[] { ".....", "i.i.i", "....." },
        new[] { "rr.rr", "rrrrr", ".rrr." }, new[] { ".iiii", ".i..i", "ii.ii" },
    };
    public static int TalkCount { get { return Talk.Length; } }

    // Thought bubble with a pixel brain ('p' brain, 'f' fold), or a speech bubble with a doodle when he's chatting.
    // Placed by side, never mirrored.
    public static List<Cell> Bubble(Pose p)
    {
        var cells = new List<Cell>();
        if (p.Bubble == null) return cells;
        int side = p.BubbleSide != 0 ? p.BubbleSide : p.Facing < 0 ? -1 : 1;
        bool talk = p.Bubble == "talk" || p.Bubble == "ask"; // speech bubbles, with a tail
        string[] g = p.Bubble == "ask" ? new[] { ".bbb.", "b...b", "...b.", "..b..", ".....", "..b.." }
                   : talk ? Talk[p.Say % Talk.Length] : new[] { " ppfpp ", "pfppfpp", "ppfpppf", " pppfp ", "   ff  " };
        int gw = g[0].Length, bw = gw + 2, bh = g.Length + 2, x0 = talk ? 9 : 14, y0 = (talk ? -2 : -3) - bh;
        if (side < 0) x0 = 16 - (x0 + bw - 1);
        for (int y = 0; y < bh; y++)
            for (int x = 0; x < bw; x++)
            {
                if ((y == 0 || y == bh - 1) && (x == 0 || x == bw - 1)) continue; // rounded corners
                char ch = y >= 1 && y <= g.Length && x >= 1 && x <= gw ? g[y - 1][x - 1] : ' ';
                Color col = ch == 'p' ? Brain : ch == 'f' ? Fold : ch == 'i' ? Ink : ch == 'r' ? Flush : ch == 'b' ? Shout : Cloud;
                cells.Add(new Cell(x0 + x, y0 + y, col, ch != ' ' && ch != '.'));
            }
        if (talk) cells.Add(new Cell(side > 0 ? 10 : 6, -2, Cloud, false)); // the tail, down to his mouth
        else // the little thought dots leading up to it
        {
            cells.Add(new Cell(8 + 4 * side, -1, Cloud, false));
            cells.Add(new Cell(8 + 5 * side, -2, Cloud, false));
        }
        return cells;
    }

    // The same lightness and saturation in another hue (0..360): extra Clawds wear a color of their own,
    // still lighter for a higher model.
    public static Color WithHue(Color c, float hue)
    {
        float l = c.GetBrightness(), sat = c.GetSaturation(); // .NET's "brightness" is HSL lightness
        float q = l < 0.5f ? l * (1 + sat) : l + sat - l * sat, p = 2 * l - q, h = hue / 360f;
        Func<float, int> ch = tc =>
        {
            tc = tc < 0 ? tc + 1 : tc > 1 ? tc - 1 : tc;
            float v = tc < 1 / 6f ? p + (q - p) * 6 * tc : tc < 0.5f ? q : tc < 2 / 3f ? p + (q - p) * (2 / 3f - tc) * 6 : p;
            return (int)Math.Round(Math.Max(0, Math.Min(1, v)) * 255);
        };
        return Color.FromArgb(ch(h + 1 / 3f), ch(h), ch(h - 1 / 3f));
    }

    static readonly Dictionary<int, SolidBrush> brushes = new Dictionary<int, SolidBrush>();
    public static void Fill(Graphics g, Color c, int x, int y, int w, int h)
    {
        SolidBrush b;
        if (!brushes.TryGetValue(c.ToArgb(), out b)) brushes[c.ToArgb()] = b = new SolidBrush(c);
        g.FillRectangle(b, x, y, w, h);
    }
    static Color Shade(Color c, float f)
    {
        Func<float, int> k = v => (int)Math.Max(0, Math.Min(255, v * f));
        return Color.FromArgb(k(c.R), k(c.G), k(c.B));
    }

    // Voxel look: every solid cell is a cube - a darker side face offset down-right, then the front face,
    // then a lit top edge wherever nothing sits on top of it.
    public static void Draw(Graphics g, List<Cell> cells, int ox, int oy, float cs, bool mirror)
    {
        int d = Math.Max(1, (int)(cs / 3));
        Func<int, int> px = v => (int)Math.Round(v * cs); // cell edges land on whole pixels, so 1.5x cells stay crisp
        var solid = new HashSet<long>();
        foreach (var c in cells) if (!c.Flat) solid.Add(((long)c.X << 32) ^ (uint)c.Y);
        for (int pass = 0; pass < 2; pass++)
            foreach (var c in cells)
            {
                int col = mirror ? 16 - c.X : c.X;
                int x = ox + px(col), y = oy + px(c.Y), w = px(col + 1) - px(col), h = px(c.Y + 1) - px(c.Y);
                if (pass == 0) { if (!c.Flat) Fill(g, Shade(c.C, 0.62f), x + d, y + d, w, h); continue; }
                Fill(g, c.C, x, y, w, h);
                if (!c.Flat && !solid.Contains(((long)c.X << 32) ^ (uint)(c.Y - 1))) Fill(g, Shade(c.C, 1.18f), x, y, w, d);
            }
    }

    public static bool Blinking(double t, double seed)
    {
        double u = ((t + seed) % 2.6) / 2.6; // official: eyes shut from 55% to 62% of a 2.6 s loop
        return u > 0.55 && u < 0.62;
    }
}

class Mini
{
    public Tier Tier; public Color Color; public string AgentType = "", Topic = "", Host = "";
    public float X, Y, VX, VY, JitterX, JitterY; // Y: screen y of its feet
    public int Facing = 1;
    public bool Moving, Air, Carried, Held, Knocked, InStrip, Thrown; // Held: you are dragging this one by itself
    public double Born, Seed, ScaredUntil;
    public int ScaredDir;
    public Stage Own;         // its own window while it's away from the strip: carried, flying, or far off
    public Rectangle HitRect; // where it was last drawn in Own
}

class Particle { public float X, Y, VX, VY, Life, Max; public Color C; public bool Ground, Drop; } // Ground: drawn with the minis; Drop: falls (sweat)

enum Mood { Idle, Thinking, Reading, Searching, Writing, Executing, Planning, Asking, Compacting, Attention, Failed }

// A transparent, always-on-top window that never takes focus; its empty (key-colored) pixels are click-through.
class Stage : Form
{
    public static readonly Color Key = Color.FromArgb(255, 0, 255);

    public Stage()
    {
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        TopMost = true;
        StartPosition = FormStartPosition.Manual;
        BackColor = Key;
        TransparencyKey = Key;
        DoubleBuffered = true;
        Cursor = Cursors.Hand;
    }

    protected override bool ShowWithoutActivation { get { return true; } }
    protected override CreateParams CreateParams
    {
        get { var cp = base.CreateParams; cp.ExStyle |= 0x80 /*TOOLWINDOW*/ | 0x08000000 /*NOACTIVATE*/ | 0x8 /*TOPMOST*/; return cp; }
    }
}

// Clawd lives in a small window that follows him; the minis share a strip on the taskbar under him, and a mini
// that's carried, flying or far away gets a small window of its own. Frames are paced by the display (DwmFlush).
class PetForm : Stage
{
    static readonly Color Star = ColorTranslator.FromHtml("#fde047"); // the flame yellow from the official art
    static readonly Stopwatch clock = Stopwatch.StartNew(); // one clock for every Clawd, so shared timings line up
    static readonly List<PetForm> pets = new List<PetForm>(); // pets[0] is the original Clawd; one more per busy session
    static Usage usage;                                       // the account's limits: the same for every Clawd
    static string savedUsage;
    static double nextUsageCheck = 3, lastUsageCheck = -999;  // first check a few seconds after starting
    static int usageChecking;
    string ownSession;                                        // the Claude Code session this Clawd follows
    // Extra Clawds each wear a color of their own (the original stays orange), kept clear of his red flush and
    // the purple sparkle. Lightness still follows the model.
    static readonly float[] Hues = { 210, 125, 50, 180, 320, 265 };
    static readonly string[] HueNames = { "blue", "green", "yellow", "teal", "pink", "violet" };
    // The red that builds up on each one's head as the limit nears, mixed to sit with his color like the
    // original's red sits with orange: plum on blue, brown on green and teal, burnt orange on yellow, and so on.
    static readonly Color[] HueBlush =
    {
        Color.FromArgb(146, 72, 104), Color.FromArgb(150, 88, 52), Color.FromArgb(198, 88, 46),
        Color.FromArgb(150, 82, 62), Color.FromArgb(196, 52, 92), Color.FromArgb(150, 50, 96),
    };
    readonly int hue = -1;                                    // index into Hues; -1 for the original's orange
    PetForm chatWith;                                         // the Clawd he's chatting with
    float chatSpot;                                           // where he stands for it
    bool chatLead;                                            // speaks first
    double chatStart, chatTalkFrom = -1;                      // when both got there and the talking began
    static double nextChat = 20;
    double scaredUntil, leaveAt = double.MaxValue;            // leaveAt: when an extra Clawd goes (session ended, quiet, or a Preview one)
    double oopsUntil;                                         // a tool just failed: wincing
    bool poofed;
    int scaredDir, chatSay, thinkSide = 1;
    bool thrown;                                              // let go while moving fast: scared once he lands
    readonly Random rnd = new Random();
    readonly List<Mini> minis = new List<Mini>();
    readonly List<Particle> parts = new List<Particle>();
    readonly List<Tuple<Rectangle, Mini>> miniRects = new List<Tuple<Rectangle, Mini>>();
    readonly Stage minisStage = new Stage();
    readonly SoundPlayer beep, ouch, ask, sad;
    readonly ContextMenuStrip petMenu = new ContextMenuStrip();
    readonly ToolStripLabel fiveRow, weekRow;
    readonly ToolStripMenuItem stopItem, gravityItem, minisItem;
    readonly float s, gravity, slamSpeed;
    readonly int cell, miniCell;
    Mood mood = Mood.Idle;
    Tier mainTier;
    double t, moodStart, lastEvent, pauseUntil, hurtUntil, lastVisCheck, lastTopmost, lastPaint, lastModelRead, lastRowUpdate;
    double stopAsked, lastTurnCheck;
    bool previewing, ultracode; // ultracode: the session runs on Ultracode, so he carries his wand
    float sweatDue;             // fraction of the next sweat drop built up so far
    double lastUltraCheck, wandPreviewUntil;
    static readonly string DesktopData = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Claude-Data");
    string lastTranscript = "";
    float petX, petY, targetX, anchorX, vx, vy, dragVX, dragVY; // petY: screen y of his feet
    float fatigue;
    int facing = 1, framePending;
    bool moving, airborne, knocked, pressed, dragging, slammed, hidden, exhausted;
    Point pressAt, lastCursor, miniPressAt, miniLast;
    Mini pressedMini; // a mini under a held-down left button
    Rectangle mainRect;
    string lastHost = "", lastCwd = "", lastSession = "", stopSession;

    float HalfW { get { return 17 * cell / 2f; } }
    float Tall { get { return 10 * cell; } }
    bool Busy { get { return mood != Mood.Idle && mood != Mood.Attention && mood != Mood.Failed; } }
    bool Leaving { get { return t > leaveAt - 1.5; } } // waving goodbye, then gone in a puff
    float Slow { get { return 1 - 0.6f * fatigue; } } // 1 when fresh, 0.4 at the limit: stretches steps, hops and pauses
    // Subagents are out and the main agent has gone quiet for a few seconds (blocked on them, or its turn is over):
    // he sits down and fidgets until they're back. The turn-end jumping still comes first.
    bool Waiting { get { return minis.Count > 0 && (mood == Mood.Idle || (mood == Mood.Thinking && t - lastEvent > 4)); } }
    // On one tool call: when it finishes, he goes back to thinking.
    bool AtWork { get { return mood == Mood.Reading || mood == Mood.Searching || mood == Mood.Writing || mood == Mood.Executing || mood == Mood.Planning || mood == Mood.Asking; } }
    bool IsOriginal { get { return pets.Count > 0 && pets[0] == this; } }
    bool Quiet { get { return t - lastEvent > 600 && minis.Count == 0 && !Busy && !dragging; } } // free for another session

    // near == null: the original Clawd. Otherwise an extra Clawd for another session, arriving beside him.
    public PetForm(PetForm near = null)
    {
        if (near == null) Text = Program.Title; // hooks find the original by this title; he hands events to the rest
        using (var gr = CreateGraphics()) s = gr.DpiX / 96f;
        cell = Math.Max(2, (int)Math.Round(3 * s));
        miniCell = Math.Max(1, cell * 2 / 3);
        gravity = 2600 * s;
        slamSpeed = 2000 * s; // px/s into an outer screen edge before it hurts
        var wa = near == null ? Screen.PrimaryScreen.WorkingArea : near.PetScreen().WorkingArea;
        petX = targetX = near == null ? wa.Left + wa.Width * 0.7f
                                      : Math.Max(wa.Left + 40 * s, Math.Min(wa.Right - 40 * s, near.petX + (rnd.Next(2) == 0 ? -1 : 1) * 90 * s));
        petY = wa.Bottom;
        mainTier = Tier.Opus;
        if (near == null)
        {
            savedUsage = Settings.GetText("Usage");
            usage = Usage.Parse(savedUsage);
            if (!Enum.TryParse(Settings.GetText("MainModel") ?? "", out mainTier)) mainTier = Tier.Opus;
        }
        else // the first color no other Clawd is wearing
        {
            hue = Enumerable.Range(0, Hues.Length).FirstOrDefault(i => pets.All(p => p.hue != i));
            if (pets.Any(p => p.hue == hue)) hue = rnd.Next(Hues.Length); // more Clawds than colors
        }
        t = clock.Elapsed.TotalSeconds;
        lastEvent = t;
        pets.Add(this);
        FormClosed += (o, e) =>
        {
            pets.Remove(this);
            minisStage.Dispose();
            foreach (var m in minis) if (m.Own != null) m.Own.Dispose();
        };

        beep = new SoundPlayer(new MemoryStream(Sound.PleadingBeep()));
        ouch = new SoundPlayer(new MemoryStream(Sound.HurtYelp()));
        ask = new SoundPlayer(new MemoryStream(Sound.AskChirp()));
        sad = new SoundPlayer(new MemoryStream(Sound.SadBwomp()));
        beep.Load(); ouch.Load(); ask.Load(); sad.Load();

        // right-click Clawd (or a mini)
        petMenu.ShowImageMargin = false; // only the check margin: a slimmer menu
        fiveRow = new ToolStripLabel();
        weekRow = new ToolStripLabel();
        UpdateUsageRows();
        petMenu.Items.Add(fiveRow);
        petMenu.Items.Add(weekRow);
        petMenu.Items.Add(new ToolStripSeparator());
        petMenu.Items.Add("Open Claude", null, (o, e) => Launcher.OpenMain(lastHost, lastCwd));
        stopItem = new ToolStripMenuItem("Stop current turn", null, (o, e) => { stopSession = lastSession; stopAsked = t; });
        petMenu.Items.Add(stopItem);
        petMenu.Items.Add(new ToolStripSeparator());
        gravityItem = new ToolStripMenuItem("Gravity") { CheckOnClick = true, Checked = Settings.Get("Gravity", true) };
        minisItem = new ToolStripMenuItem("Subagents") { CheckOnClick = true, Checked = Settings.Get("Subagents", true) };
        // the slim menu has no margin for Windows' own checkmarks, so the box is part of the text
        Action<ToolStripMenuItem, string> box = (it, name) => it.Text = (it.Checked ? "☑  " : "☐  ") + name;
        box(gravityItem, "Gravity");
        box(minisItem, "Subagents");
        gravityItem.CheckedChanged += (o, e) =>
        {
            Settings.Set("Gravity", gravityItem.Checked); box(gravityItem, "Gravity");
            foreach (var p in pets) p.gravityItem.Checked = gravityItem.Checked; // one setting for every Clawd
        };
        minisItem.CheckedChanged += (o, e) =>
        {
            Settings.Set("Subagents", minisItem.Checked); box(minisItem, "Subagents");
            foreach (var p in pets) p.minisItem.Checked = minisItem.Checked;
        };
        petMenu.Items.Add(gravityItem);
        petMenu.Items.Add(minisItem);
        petMenu.Opening += (o, e) =>
        {
            stopItem.Text = stopSession != null ? "Stopping at Claude's next step..." : "Stop current turn";
            stopItem.Enabled = stopSession == null && Busy && lastSession != "";
        };
        petMenu.Items.Add(new ToolStripSeparator());
        petMenu.Items.Add(PreviewMenu());
        petMenu.Items.Add("Quit", null, (o, e) => Application.Exit()); // every Clawd
        ContextMenuStrip = petMenu;
        minisStage.ContextMenuStrip = petMenu;

        MouseDown += (o, e) =>
        {
            if (petMenu.Visible) { petMenu.Close(); return; } // a click on Clawd just closes his menu
            if (e.Button == MouseButtons.Left && mainRect.Contains(e.Location)) { pressed = true; pressAt = Cursor.Position; }
        };
        MouseUp += OnLeftUp;
        minisStage.MouseDown += (o, e) => { var hit = miniRects.LastOrDefault(r => r.Item1.Contains(e.Location)); if (hit != null) PressMini(e, hit.Item2); };
        minisStage.Paint += (o, e) => PaintMinis(e.Graphics);
        PlaceWindows();
    }

    // The menu and any submenu open from it (Preview opens beside the menu, outside its bounds)
    static bool InMenu(ToolStripDropDown menu, Point p)
    {
        if (menu.Bounds.Contains(p)) return true;
        foreach (var item in menu.Items.OfType<ToolStripDropDownItem>())
            if (item.DropDown.Visible && InMenu(item.DropDown, p)) return true;
        return false;
    }

    // Try every state by hand. Spawns here don't count as Claude working, and the next real event replaces the rest.
    ToolStripMenuItem PreviewMenu()
    {
        var preview = new ToolStripMenuItem("Preview");
        foreach (var kind in new[] { "Thinking:think", "Reading:read", "Searching:search", "Writing:write", "Executing:exec", "Planning:plan",
                                     "Asking you:ask", "Compacting:compact", "Tool failed:oops" })
        {
            string k = kind.Split(':')[1];
            preview.DropDownItems.Add(kind.Split(':')[0], null, (o, e) => Apply(Fake(k, Tier.Opus)));
        }
        foreach (Tier tier in Enum.GetValues(typeof(Tier)))
        {
            Tier k = tier;
            preview.DropDownItems.Add("Spawn " + k + " subagent", null, (o, e) => Apply(Fake("spawn", k)));
        }
        preview.DropDownItems.Add("Subagent finished", null, (o, e) => Apply(Fake("agentDone", Tier.Opus)));
        preview.DropDownItems.Add("Waiting on subagents", null, (o, e) => { Apply(Fake("spawn", mainTier)); SetMood(Mood.Idle); }); // sits until "Subagent finished"
        preview.DropDownItems.Add("Turn ends", null, (o, e) => Apply(Fake("turnEnd", Tier.Opus)));
        preview.DropDownItems.Add("Turn fails (API error)", null, (o, e) => Apply(Fake("failed", Tier.Opus)));
        preview.DropDownItems.Add("Thrown (runs off scared)", null, (o, e) => Scare(0));
        preview.DropDownItems.Add(new ToolStripSeparator());
        preview.DropDownItems.Add("Another session's Clawd (2 min)", null, (o, e) => PreviewClawd());
        preview.DropDownItems.Add("Clawds chat", null, (o, e) =>
        {
            SetMood(Mood.Idle);
            StartChat(this, pets.FirstOrDefault(p => p != this && p.Free) ?? PreviewClawd());
        });
        preview.DropDownItems.Add("Send extra Clawds away", null, (o, e) =>
            { foreach (var p in pets.Skip(1)) p.leaveAt = Math.Min(p.leaveAt, p.t + 1.5); }); // they wave goodbye and go
        preview.DropDownItems.Add(new ToolStripSeparator());
        foreach (Tier tier in Enum.GetValues(typeof(Tier)))
        {
            Tier k = tier; // until Claude Code's next event names the real model
            preview.DropDownItems.Add("Main agent on " + k, null, (o, e) => mainTier = k);
        }
        preview.DropDownItems.Add("Ultracode sparkle on/off", null, (o, e) => { ultracode = !ultracode; wandPreviewUntil = t + 30; }); // 30 s before the real setting is read again
        preview.DropDownItems.Add(new ToolStripSeparator());
        foreach (int pct in new[] { 0, 60, 75, 90, 100 })
        {
            int k = pct; // the next real status line update replaces these
            preview.DropDownItems.Add(k == 100 ? "Limit hit (1 minute)" : k == 0 ? "Usage at 0% (fresh)" : "Usage at " + k + "%", null, (o, e) =>
                SetUsage(new Usage { Five = k, FiveReset = Usage.Now() + (k == 100 ? 60 : 3600), Week = k / 2, WeekReset = Usage.Now() + 86400, SawFive = true }, false));
        }
        return preview;
    }

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        var pacer = new Thread(() =>
        {
            var sw = Stopwatch.StartNew();
            while (true)
            {
                sw.Restart();
                if (Native.DwmFlush() != 0 || sw.ElapsedMilliseconds < 2) Thread.Sleep(6); // no composition to wait for: ~120 Hz
                if (Interlocked.Exchange(ref framePending, 1) == 1) continue; // the UI thread is still on the last frame
                try { BeginInvoke((Action)Frame); } catch { return; } // window closed
            }
        }) { IsBackground = true };
        pacer.Start();
    }

    void Frame() { try { Tick(); } finally { framePending = 0; } }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == Native.WM_COPYDATA)
        {
            string raw = Native.ReadString(m.LParam);
            bool stop = false;
            if (raw != null)
            {
                try
                {
                    var e = PetEvent.Parse(raw);
                    if (e.Usage != null) SetUsage(e.Usage, true); // the account's limits, whichever session reported them
                    var pet = Route(e);
                    if (pet != null)
                    {
                        string pending = pet.stopSession; // a local: forms can't safely hand their fields out by ref
                        stop = PetEvent.TakeStop(ref pending, e);
                        pet.stopSession = pending;
                        pet.Apply(e);
                        if (stop) pet.SetMood(Mood.Idle);
                    }
                    EventLog.Write((e.Event == "" ? "status line" : e.Event) + (e.Tool != "" ? " " + e.Tool : "") + (e.AgentType != "" ? " [" + e.AgentType + "]" : "") +
                                   (e.InSubagent ? " (subagent)" : "") + "  session " + (e.Session.Length > 8 ? e.Session.Substring(0, 8) : e.Session) +
                                   (pet == null ? "" : "  -> Clawd " + (pets.IndexOf(pet) + 1) + " " + pet.mood) + (stop ? "  [stop delivered]" : ""));
                }
                catch { } // malformed payloads are ignored
            }
            m.Result = (IntPtr)(stop ? 2 : 1); // 2 tells the hook to answer Claude Code with continue:false
            return;
        }
        base.WndProc(ref m);
    }

    // Each Claude Code session gets its own Clawd. A session's first main-agent event claims a Clawd: the original if
    // he's free, else one that's been quiet for 10 minutes, else a new one that arrives beside the original.
    static PetForm Route(PetEvent e)
    {
        var first = pets[0];
        if (e.Session == "") return first;
        var owner = pets.FirstOrDefault(p => p.ownSession == e.Session);
        if (owner != null) return owner;
        if (e.Event == "") return null;      // a status line from a session no Clawd follows: its usage was already taken
        if (e.InSubagent) return first;      // a subagent event never starts a Clawd of its own
        if (e.Kind == "" || e.Kind == "sessionEnd") return null; // nothing to show, or a session no Clawd follows has ended
        var free = pets.FirstOrDefault(p => p.ownSession == null) ?? pets.FirstOrDefault(p => p.Quiet && p.leaveAt == double.MaxValue) ?? NewClawd();
        free.Claim(e.Session);
        return free;
    }

    // Another Clawd poofs in beside the original.
    static PetForm NewClawd()
    {
        var p = new PetForm(pets[0]);
        p.Show();
        p.Puff(p.petX, p.petY - p.Tall / 2, Color.White, Sprite.Steam, false);
        return p;
    }

    // Free to wander, and so to chat: idle, on his feet, awake, not scared, sitting or hidden.
    bool Free { get { return mood == Mood.Idle && !airborne && !dragging && !exhausted && !Waiting && t >= hurtUntil && t >= scaredUntil && !hidden && !Leaving; } }

    // Now and then two free Clawds on the same monitor walk up to each other and chat for a bit.
    static void MaybeChat()
    {
        var first = pets[0];
        if (first.t < nextChat || pets.Count < 2) return;
        nextChat = first.t + 3; // look again soon
        var free = pets.Where(p => p.Free && p.chatWith == null).ToList();
        foreach (var a in free)
            foreach (var b in free)
                if (a != b && a.PetScreen().DeviceName == b.PetScreen().DeviceName) { StartChat(a, b); return; }
    }

    static void StartChat(PetForm a, PetForm b)
    {
        a.EndChat(); b.EndChat();
        nextChat = a.t + 30 + a.rnd.NextDouble() * 40;
        var wa = a.PetScreen().WorkingArea;
        float mid = Math.Max(wa.Left + 80 * a.s, Math.Min(wa.Right - 80 * a.s, (a.petX + b.petX) / 2)), gap = 44 * a.s;
        int say = a.rnd.Next(Sprite.TalkCount);
        foreach (var p in new[] { a, b })
        {
            p.chatWith = p == a ? b : a;
            p.chatLead = p == a;
            p.chatSpot = mid + (p.petX <= p.chatWith.petX ? -gap : gap);
            p.chatStart = p.t;
            p.chatTalkFrom = -1;
            p.chatSay = say;
        }
        if (a.chatSpot == b.chatSpot) b.chatSpot = mid + gap; // standing on the same spot
        EventLog.Write("Clawd " + (pets.IndexOf(a) + 1) + " and " + (pets.IndexOf(b) + 1) + " walk over to chat");
    }

    void EndChat()
    {
        var o = chatWith;
        if (o == null) return;
        chatWith = null;
        chatTalkFrom = -1;
        targetX = petX;
        pauseUntil = t + 1 + rnd.NextDouble() * 2; // a moment before wandering off
        o.EndChat();
    }

    // A pretend Clawd for another session, on the next model along; he goes home after 2 minutes.
    PetForm PreviewClawd()
    {
        var p = NewClawd();
        var tiers = (Tier[])Enum.GetValues(typeof(Tier));
        p.ownSession = "preview " + pets.Count; // never a real session id
        p.mainTier = tiers[(pets.Count - 1) % tiers.Length];
        p.leaveAt = p.t + 120;
        return p;
    }

    void Claim(string session)
    {
        ownSession = session;
        stopSession = null;
        lastTranscript = "";
        lastHost = "";
        lastModelRead = -999; // read the new session's model right away
    }

    PetEvent Fake(string kind, Tier tier)
    {
        return new PetEvent { Kind = kind, Tier = tier, AgentType = "preview", Topic = "preview", Host = lastHost };
    }

    void UpdateUsageRows()
    {
        var rows = usage == null ? new[] { "Usage: checking...", null } : usage.Rows(Usage.Now());
        if (fiveRow.Text != rows[0]) fiveRow.Text = rows[0];
        if (weekRow.Text != rows[1]) weekRow.Text = rows[1];
        weekRow.Visible = rows[1] != null;
    }

    void SetUsage(Usage u, bool save)
    {
        if (usage != null) u.SawFive |= usage.SawFive; // remember a 5-hour window existed even after it resets
        usage = u;
        string text = u.Serialize();
        if (save && text != savedUsage) { Settings.SetText("Usage", text); savedUsage = text; }
    }

    void SetMainTier(Tier? tier)
    {
        if (tier == null || tier == mainTier) return;
        mainTier = tier.Value;
        if (IsOriginal) Settings.SetText("MainModel", mainTier.ToString()); // the original remembers his color across restarts
        EventLog.Write("Clawd " + (pets.IndexOf(this) + 1) + " is on " + mainTier + (hue >= 0 ? " (" + HueNames[hue] + ")" : ""));
    }

    // His model's shade, in his own color if he's an extra Clawd. His minis wear it too.
    Color Tint(Tier tier) { return hue < 0 ? Sprite.TierColor(tier) : Sprite.WithHue(Sprite.TierColor(tier), Hues[hue]); }

    void Apply(PetEvent e)
    {
        if (!e.InSubagent && e.Session != "") lastSession = e.Session;
        if (!e.InSubagent)
        {
            if (e.Transcript != "" && e.Event != "") lastTranscript = e.Transcript;
            if (e.Model != "") SetMainTier(PetEvent.TierOf(e.Model, ""));
            else if (e.Transcript != "" && t - lastModelRead > 2) { lastModelRead = t; SetMainTier(PetEvent.MainTierFromTranscript(e.Transcript)); }
        }
        if (e.Kind == "") return;
        if (e.Host != "") lastHost = e.Host;
        if (e.Cwd != "") lastCwd = e.Cwd;
        lastEvent = t;
        previewing = e.Event == ""; // a Preview click, not Claude Code: no turn to watch the transcript for
        switch (e.Kind)
        {
            case "think": SetMood(Mood.Thinking); break;
            case "read": SetMood(Mood.Reading); break;
            case "search": SetMood(Mood.Searching); break;
            case "write": SetMood(Mood.Writing); break;
            case "exec": SetMood(Mood.Executing); break;
            case "plan": SetMood(Mood.Planning); break;
            case "ask": SetMood(Mood.Asking); break;
            case "compact": SetMood(Mood.Compacting); break;
            case "compactDone": if (mood == Mood.Compacting) SetMood(e.Topic == "manual" ? Mood.Idle : Mood.Thinking); break; // /compact isn't a turn
            case "toolDone": if (AtWork) SetMood(Mood.Thinking); break;
            case "oops": // a tool failed: a wince and a puff of smoke, then back to thinking
                oopsUntil = t + 0.9;
                Puff(petX + facing * HalfW * 0.6f, petY - Tall, Sprite.Steam, Color.White, false);
                if (AtWork) SetMood(Mood.Thinking);
                break;
            case "failed": // the turn died on an API error (overloaded, rate limited...): a rain cloud instead of the jumping
                SetMood(Mood.Failed);
                nextUsageCheck = Math.Min(nextUsageCheck, Math.Max(t + 3, lastUsageCheck + 60)); // maybe a limit was hit
                break;
            case "sessionEnd": // the session closed: an extra Clawd waves goodbye and goes; the original is free again
                SetMood(Mood.Idle);
                if (IsOriginal) ownSession = null;
                else leaveAt = Math.Min(leaveAt, t + 1.5);
                break;
            case "spawn": Spawn(e); if (!AtWork && e.Event != "") SetMood(Mood.Thinking); break; // a Preview spawn isn't Claude working
            case "agentDone": Despawn(e.AgentType); break;
            case "turnEnd":
                if (!(mood == Mood.Attention && t - moodStart < 15)) SetMood(Mood.Attention); // the transcript may have told us first
                nextUsageCheck = Math.Min(nextUsageCheck, Math.Max(t + 3, lastUsageCheck + 60)); // a turn just used some
                break;
        }
    }

    // Clawd only stays out while Claude is open: Claude Desktop and the Claude Code CLI both run as "claude".
    // After 20 s with neither, he quits; the next session's SessionStart hook brings him back.
    double lastClaudeCheck = -999, claudeSeen;
    void CheckClaudeOpen()
    {
        if (t - lastClaudeCheck < 5) return;
        lastClaudeCheck = t;
        var running = Process.GetProcessesByName("claude");
        bool open = running.Length > 0;
        foreach (var p in running) p.Dispose();
        if (open || claudeSeen == 0) claudeSeen = t; // counts from his start, too
        else if (t - claudeSeen > 20) { EventLog.Write("Claude is closed: Clawd goes home"); Application.Exit(); }
    }

    // Every 5 minutes (and shortly after a turn ends) Clawd asks Claude Code for /usage on a background thread.
    void CheckUsage()
    {
        if (t < nextUsageCheck || Interlocked.Exchange(ref usageChecking, 1) == 1) return;
        lastUsageCheck = t;
        nextUsageCheck = t + 300;
        ThreadPool.QueueUserWorkItem(_ =>
        {
            var u = UsageProbe.Run();
            try { BeginInvoke((Action)(() => { usageChecking = 0; if (u != null) SetUsage(u, true); })); }
            catch { } // closing
        });
    }

    void SetMood(Mood m)
    {
        if (m == mood && m != Mood.Attention) return;
        mood = m;
        moodStart = t;
        if (m == Mood.Asking && !hidden && !exhausted) ask.Play();
        if (m == Mood.Failed && !hidden && !exhausted) sad.Play();
        if (m == Mood.Thinking || m == Mood.Searching)
        {
            thinkSide = facing;
            var wa = PetScreen().WorkingArea;
            anchorX = Math.Max(wa.Left + 80 * s, Math.Min(wa.Right - 80 * s, petX));
            targetX = anchorX + 50 * s;
        }
        if (m == Mood.Attention && !hidden && !exhausted) beep.Play(); // no beeping into a fullscreen game, or in his sleep
        if (m == Mood.Idle) { targetX = petX; pauseUntil = t + 2; }
    }

    Screen PetScreen() { return Screen.FromPoint(new Point((int)petX, (int)petY - 1)); }
    float MiniGround() { return PetScreen().WorkingArea.Bottom; } // minis gather on the taskbar under him
    static float GroundAt(float x, float y) { return Screen.FromPoint(new Point((int)x, (int)y - 1)).WorkingArea.Bottom; }

    void Spawn(PetEvent e)
    {
        Tier tier = e.Inherit ? mainTier : e.Tier; // no model of its own: same model as the main agent
        Color b = Tint(tier);
        int j = rnd.Next(-9, 10); // every subagent gets its own slight shade
        Func<int, int> k = v => Math.Max(0, Math.Min(255, v));
        var m = new Mini
        {
            Tier = tier, AgentType = e.AgentType, Topic = e.Topic, Host = e.Host, Born = t, Seed = rnd.NextDouble() * 10,
            Color = Color.FromArgb(k(b.R + j), k(b.G + j * 2 / 3), k(b.B + j / 2)), X = petX + facing * 24 * s, Y = MiniGround(),
        };
        minis.Add(m);
        if (minisItem.Checked) Puff(m.X, m.Y - 12 * s, Color.White, Sprite.Steam, true);
    }

    void Despawn(string agentType)
    {
        // SubagentStop only names the agent type, so the oldest mini of that type goes first. A type with no mini
        // (Claude Desktop runs a helper agent of its own at the end of each turn) removes nothing.
        var m = minis.FirstOrDefault(x => x.AgentType == agentType);
        if (m == null) return;
        Remove(m);
        if (minisItem.Checked) Puff(m.X, m.Y - 12 * s, Color.White, Sprite.Steam, m.InStrip);
    }

    void Remove(Mini m)
    {
        minis.Remove(m);
        if (m.Own != null) m.Own.Dispose();
    }

    // Drops of sweat per second: none until 35% of the limit, then more and more often; flailing on the cursor
    // makes him sweat regardless.
    public static float SweatRate(float fatigue, bool flailing)
    {
        return Math.Max(0, fatigue - 0.35f) * 5 + (flailing ? 4 : 0);
    }

    // One drop off the top of his head, to one side; flung outward and upward while he's being swung around.
    void Sweat()
    {
        int side = rnd.Next(2) == 0 ? -1 : 1;
        float fling = dragging ? 1 : 0;
        float life = 0.6f + (float)rnd.NextDouble() * 0.4f;
        parts.Add(new Particle
        {
            X = petX + side * HalfW * 0.7f, Y = petY - Tall * 0.8f, Life = life, Max = life, Drop = true,
            VX = side * (float)(20 + rnd.NextDouble() * 40 + fling * (80 + rnd.NextDouble() * 140)) * s,
            VY = -(float)(rnd.NextDouble() * 50 + fling * (60 + rnd.NextDouble() * 120)) * s,
            C = rnd.Next(3) == 0 ? Sprite.SweatTrail : Sprite.Sweat,
        });
    }

    void Puff(float x, float y, Color a, Color b, bool ground)
    {
        for (int i = 0; i < 14; i++)
        {
            double ang = rnd.NextDouble() * Math.PI * 2, v = (25 + rnd.NextDouble() * 45) * s;
            float life = 0.35f + (float)rnd.NextDouble() * 0.3f;
            parts.Add(new Particle { X = x, Y = y, VX = (float)(Math.Cos(ang) * v), VY = (float)(Math.Sin(ang) * v), Life = life, Max = life, C = i % 3 == 0 ? a : b, Ground = ground });
        }
    }

    void Tick()
    {
        double now = clock.Elapsed.TotalSeconds;
        float dt = (float)Math.Min(0.05, now - t);
        t = now;
        if (IsOriginal) { CheckUsage(); MaybeChat(); CheckClaudeOpen(); } // once for the whole account
        else
        {
            if (Quiet && t - lastEvent > 1200) leaveAt = Math.Min(leaveAt, t + 1.5); // his session has been quiet 20 minutes
            if (Leaving) EndChat();
            if (!poofed && t > leaveAt - 0.35) { poofed = true; Puff(petX, petY - Tall / 2, Color.White, Sprite.Steam, false); }
            if (t > leaveAt) { Close(); return; }
        }
        if (stopSession != null && t - stopAsked > 120) stopSession = null; // a stop nobody picked up never lingers
        if (t - lastUltraCheck > 3 && t > wandPreviewUntil) // Ultracode can be toggled any time, not just between hooks
        {
            lastUltraCheck = t;
            bool? on = PetEvent.UltracodeFromDesktop(DesktopData, lastHost);
            if (on != null) ultracode = on.Value;
        }
        // quiet for a few seconds while "busy": check whether the turn actually ended without a Stop hook reaching us
        if (Busy && !previewing && t - lastEvent > 6 && t - lastTurnCheck > 2 && lastTranscript != "")
        {
            lastTurnCheck = t;
            if (PetEvent.TurnFinished(lastTranscript))
            {
                EventLog.Write("transcript shows the turn ended (no Stop hook arrived)  -> Attention");
                stopSession = null;
                SetMood(Mood.Attention);
            }
        }
        long unix = Usage.Now();
        fatigue = usage == null ? 0 : usage.Fatigue(unix);
        exhausted = usage != null && usage.Exhausted(unix);

        // the menu: a click anywhere outside closes it (our windows never take focus, so Windows won't)
        if (petMenu.Visible && (Native.Pressed(1) || Native.Pressed(2) || Native.Pressed(4)) && !InMenu(petMenu, Cursor.Position)) petMenu.Close();
        // keep its usage row current while it's closed, so it's measured at the right width when it opens
        if (!petMenu.Visible && t - lastRowUpdate > 1) { lastRowUpdate = t; UpdateUsageRows(); }

        if (!dragging && t - lastVisCheck > 0.03) // ~30 checks a second is instant enough and stays cheap
        {
            lastVisCheck = t;
            bool hide = Native.FullscreenForeground(PetScreen()); // only a fullscreen app on his own monitor
            if (hide != hidden)
            {
                hidden = hide;
                if (hide) { Hide(); minisStage.Hide(); foreach (var m in minis) if (m.Own != null) m.Own.Hide(); }
                else Show();
            }
            if (!hide && !petMenu.Visible && t - lastTopmost > 0.5) // never pushed above his own open menu
            {
                lastTopmost = t;
                Native.KeepTopmost(minisStage.Handle);
                Native.KeepTopmost(Handle);
            }
        }
        if (hidden) return;

        Point c = Cursor.Position;
        if (pressed && !dragging && !slammed && Math.Abs(c.X - pressAt.X) + Math.Abs(c.Y - pressAt.Y) > SystemInformation.DragSize.Width)
        {
            dragging = airborne = true;
            lastCursor = c;
            dragVX = dragVY = 0;
        }
        HandleMiniPress(c);
        if (chatWith != null)
        {
            var o = chatWith;
            if (chatTalkFrom < 0 && Math.Abs(petX - chatSpot) < 2 && Math.Abs(o.petX - o.chatSpot) < 2) // both there
            {
                chatTalkFrom = o.chatTalkFrom = t;
                EventLog.Write("Clawd " + (pets.IndexOf(this) + 1) + " and " + (pets.IndexOf(o) + 1) + " start talking");
            }
            string why = !pets.Contains(o) ? "the other left" : !Free ? "Clawd " + (pets.IndexOf(this) + 1) + " got busy" : !o.Free ? "Clawd " + (pets.IndexOf(o) + 1) + " got busy" :
                         chatTalkFrom < 0 ? (t - chatStart > 25 ? "never met up" : null) : t - chatTalkFrom > 9.6 ? "done talking" : null;
            if (why != null) { EventLog.Write("chat over: " + why); EndChat(); }
        }
        if (dragging) Drag(c, dt);
        else if (airborne) Fly(dt);
        else Stroll(dt);

        if (Busy && mood != Mood.Asking && t - lastEvent > 300) SetMood(Mood.Idle); // lost the Stop hook (a question can wait longer)
        if (mood == Mood.Asking && t - lastEvent > 1800) SetMood(Mood.Idle);
        if ((mood == Mood.Attention || mood == Mood.Failed) && t - moodStart > 15) SetMood(Mood.Idle);
        UpdateMinis(dt, c);
        if (!exhausted) // asleep at the limit, he stops sweating
        {
            sweatDue += SweatRate(fatigue, dragging || t < scaredUntil) * dt;
            for (; sweatDue >= 1; sweatDue--) Sweat();
        }
        float damp = (float)Math.Pow(0.042, dt); // same drag as before, now independent of framerate
        foreach (var p in parts)
        {
            p.Life -= dt; p.X += p.VX * dt; p.Y += p.VY * dt;
            if (p.Drop) p.VY += gravity * 0.5f * dt; // sweat falls
            else { p.VX *= damp; p.VY *= damp; }
        }
        parts.RemoveAll(p => p.Life <= 0);
        PlaceWindows();

        // every frame while something is flying; ~30 fps is plenty when everyone is just strolling
        bool fast = dragging || airborne || parts.Any(p => !p.Drop) || minis.Any(m => m.Air || m.Held); // sweat alone looks fine at ~30 fps
        if (fast || t - lastPaint >= 1 / 30.0)
        {
            lastPaint = t;
            Invalidate(); Update();
            if (minisStage.Visible) { minisStage.Invalidate(); minisStage.Update(); }
            foreach (var m in minis) if (m.Own != null && m.Own.Visible) { m.Own.Invalidate(); m.Own.Update(); }
        }
    }

    static Rectangle[] Screens() { return Screen.AllScreens.Select(x => x.Bounds).ToArray(); }
    static float Clamp(float v, float m) { return Math.Max(-m, Math.Min(m, v)); }

    // He dangles from the cursor by the top of his head; hitting an outer screen edge too fast hurts.
    void Drag(Point c, float dt)
    {
        if (dt > 0)
        {
            float k = Math.Min(1, dt / 0.03f); // smoothing that behaves the same at any framerate
            dragVX += ((c.X - lastCursor.X) / dt - dragVX) * k;
            dragVY += ((c.Y - lastCursor.Y) / dt - dragVY) * k;
        }
        lastCursor = c;
        petX = c.X;
        petY = c.Y + Tall;
        float hx = dragVX, hy = dragVY;
        if (Physics.Walls(Screens(), ref petX, ref petY, ref hx, ref hy, HalfW, Tall, false) > slamSpeed)
        {
            dragging = false;
            slammed = thrown = true; // forcibly dropped: the rest of this press is ignored
            vx = -Clamp(dragVX, slamSpeed) * 0.3f; // knocked back off the edge
            vy = -Clamp(dragVY, slamSpeed) * 0.3f;
            Hurt();
            foreach (var m in minis) if (m.Carried) Scatter(m, vx, vy, true); // the whole bundle comes off the cursor
        }
    }

    void Release()
    {
        bool g = gravityItem.Checked; // without gravity he stays exactly where you let go
        vx = g ? Clamp(dragVX * 0.7f, slamSpeed * 1.5f) : 0;
        vy = g ? Clamp(dragVY * 0.7f, slamSpeed * 1.5f) : 0;
        airborne = true;
        thrown = Math.Abs(vx) + Math.Abs(vy) > 500 * s; // a throw, not just being set down
        foreach (var m in minis) if (m.Carried) Scatter(m, vx, vy, false);
    }

    // Thrown: once he's down (and done seeing stars) he runs off for a few seconds, scared.
    void Scare(int dir)
    {
        scaredUntil = Math.Max(t, hurtUntil) + 3.5;
        scaredDir = dir != 0 ? dir : rnd.Next(2) == 0 ? -1 : 1;
        EndChat();
    }

    // Thrown minis each fly off at a slightly different angle and speed, with a little pop upward.
    void Scatter(Mini m, float bvx, float bvy, bool knocked)
    {
        m.Carried = false;
        m.Knocked = knocked;
        m.Thrown = thrown; // thrown along with him: scared too
        if (!gravityItem.Checked && !knocked) { m.VX = m.VY = 0; return; } // no gravity: they hover with him
        double a = (rnd.NextDouble() - 0.5) * 0.6;
        float sp = 0.4f + (float)rnd.NextDouble() * 0.2f; // about half his throw, so they land near him
        m.VX = (float)(bvx * Math.Cos(a) - bvy * Math.Sin(a)) * sp + (float)(rnd.NextDouble() - 0.5) * 140 * s;
        m.VY = (float)(bvx * Math.Sin(a) + bvy * Math.Cos(a)) * sp - (60 + (float)rnd.NextDouble() * 110) * s;
    }

    void Hurt()
    {
        hurtUntil = t + 2.2;
        knocked = true; // a hurt Clawd falls even with gravity off
        airborne = true;
        if (!hidden) ouch.Play();
        Puff(petX, petY - Tall / 2, Star, Color.White, false);
    }

    void Fly(float dt)
    {
        if (gravityItem.Checked || knocked) vy += gravity * dt;
        else vx = vy = 0; // hovering where he was dropped
        petX += vx * dt;
        petY += vy * dt;
        float ground = PetScreen().WorkingArea.Bottom;
        if (petY >= ground)
        {
            petY = ground;
            if (vy > 500 * s) { vy = -vy * 0.3f; vx *= 0.6f; } // bounce
            else
            {
                airborne = knocked = false; vx = vy = 0; targetX = anchorX = petX; pauseUntil = t + 1;
                if (thrown) Scare(Math.Sign(petX - Cursor.Position.X)); // away from whoever threw him
                thrown = false;
            }
        }
        if (Physics.Walls(Screens(), ref petX, ref petY, ref vx, ref vy, HalfW, Tall, true) > slamSpeed) Hurt(); // thrown into an edge
    }

    void Stroll(float dt)
    {
        var wa = PetScreen().WorkingArea;
        petY = wa.Bottom; // follows the taskbar if it moves or resizes
        float speed = 28 * s * (1 - 0.75f * fatigue); // he slows down as the usage limit runs out
        moving = false;
        if (t < hurtUntil || exhausted || Leaving) return; // seeing stars, asleep until the limit resets, or waving goodbye
        if (t < scaredUntil) // running off after being thrown; turns back at the screen's edge
        {
            float lo = wa.Left + 30 * s, hi = wa.Right - 30 * s;
            petX += scaredDir * 120 * s * dt;
            if (petX <= lo || petX >= hi) { scaredDir = -scaredDir; petX = Math.Max(lo, Math.Min(hi, petX)); }
            facing = scaredDir;
            moving = true;
            return;
        }
        if (Waiting) return; // sitting, waiting on subagents
        switch (mood)
        {
            case Mood.Idle:
                if (chatWith != null) // walk over to the other Clawd, then face him
                {
                    targetX = chatSpot;
                    if (Math.Abs(targetX - petX) >= 2) Walk(speed * 1.3f, dt);
                    else facing = chatWith.petX > petX ? 1 : -1;
                    break;
                }
                if (t < pauseUntil) break;
                if (Math.Abs(targetX - petX) < 2)
                {
                    pauseUntil = t + (1.5 + rnd.NextDouble() * 5) / Slow; // longer rests when tired
                    targetX = wa.Left + 40 * s + (float)rnd.NextDouble() * (wa.Width - 80 * s);
                    break;
                }
                Walk(speed, dt);
                break;
            case Mood.Thinking: // prance back and forth around where the thought started
            case Mood.Searching: // or, slower, peer around through the magnifying glass
                if (Math.Abs(targetX - petX) < 2) targetX = anchorX + (targetX > anchorX ? -50 : 50) * s;
                Walk(speed * (mood == Mood.Searching ? 0.45f : 0.8f), dt);
                break;
        }
        petX = Math.Max(wa.Left + 30 * s, Math.Min(wa.Right - 30 * s, petX));
    }

    void Walk(float speed, float dt)
    {
        float d = targetX - petX;
        petX += Math.Sign(d) * Math.Min(Math.Abs(d), speed * dt);
        facing = d > 0 ? 1 : -1;
        moving = true;
    }

    // Shows a window without letting it cover Clawd (unless asked) or his open menu.
    void Reveal(Stage st, bool clawdInFront)
    {
        st.Show();
        if (clawdInFront) Native.KeepTopmost(Handle);
        if (petMenu.Visible) Native.KeepTopmost(petMenu.Handle);
    }

    void PlaceWindows()
    {
        int w = 50 * cell, head = 32 * cell, foot = cell; // room for bubbles, props, strain lines, hops and puffs
        var b = new Rectangle((int)petX - w / 2, (int)petY - head, w, head + foot);
        if (Bounds != b) Bounds = b;

        var vs = SystemInformation.VirtualScreen;
        int mw = (int)(620 * s), mh = 22 * cell;
        float ground = MiniGround();
        var mb = new Rectangle((int)Math.Max(vs.Left, Math.Min(vs.Right - mw, petX - mw / 2f)), (int)ground - mh, mw, mh + foot);
        bool any = false;
        foreach (var m in minis)
        {
            float half = 17 * MiniCell(m) / 2;
            m.InStrip = !m.Air && Math.Abs(m.Y - ground) < 1 && m.X - half > mb.Left && m.X + half < mb.Right;
            any |= m.InStrip;
        }
        if (!hidden && minisItem.Checked && (any || parts.Any(p => p.Ground)))
        {
            if (minisStage.Bounds != mb) minisStage.Bounds = mb;
            if (!minisStage.Visible) Reveal(minisStage, true);
        }
        else if (minisStage.Visible) minisStage.Hide();

        foreach (var m in minis)
        {
            if (!hidden && minisItem.Checked && !m.InStrip && t - m.Born >= 0.2)
            {
                if (m.Own == null) CreateOwn(m);
                float cs = MiniCell(m);
                int ww = (int)(30 * cs), wh = (int)(18 * cs);
                var ob = new Rectangle((int)m.X - ww / 2, (int)(m.Y + cs) - wh, ww, wh);
                if (m.Own.Bounds != ob) m.Own.Bounds = ob;
                if (!m.Own.Visible) Reveal(m.Own, !m.Carried && !m.Held); // carried or held minis are in front of him
            }
            else if (m.Own != null && m.Own.Visible) m.Own.Hide();
        }
    }

    void CreateOwn(Mini m)
    {
        var st = new Stage { ContextMenuStrip = petMenu };
        st.Paint += (o, e) => m.HitRect = DrawMini(e.Graphics, m, st);
        st.MouseDown += (o, e) => { if (m.HitRect.Contains(e.Location)) PressMini(e, m); };
        m.Own = st;
    }

    float MiniCell(Mini m) { return m.Tier == Tier.Fable ? cell * Sprite.FableScale : miniCell; }

    void UpdateMinis(float dt, Point cursor)
    {
        foreach (var old in minis.Where(m => t - m.Born > 1800).ToList()) Remove(old); // shortcut: a SubagentStop we never saw; 30 min fallback
        var screens = Screens();
        float gap = 6 * s, left = 17 * cell / 2f + gap, right = left; // line up beside Clawd by real widths
        for (int i = 0; i < minis.Count; i++)
        {
            var m = minis[i];
            float cs = MiniCell(m), w = 17 * cs, h = 10 * cs, side = i % 2 == 0 ? -1 : 1, off = (side < 0 ? left : right) + w / 2;
            if (side < 0) left += w + gap; else right += w + gap;

            if (m.Held) // dangling from the cursor by itself
            {
                if (dt > 0)
                {
                    float k = Math.Min(1, dt / 0.03f);
                    m.VX += ((cursor.X - miniLast.X) / dt - m.VX) * k;
                    m.VY += ((cursor.Y - miniLast.Y) / dt - m.VY) * k;
                }
                miniLast = cursor;
                m.X = cursor.X;
                m.Y = cursor.Y + h;
                float hx = 0, hy = 0;
                Physics.Walls(screens, ref m.X, ref m.Y, ref hx, ref hy, w / 2, h, false);
                continue;
            }
            if (dragging && minisItem.Checked) // they all grab on to the cursor with him
            {
                if (!m.Carried)
                {
                    m.Carried = m.Air = true;
                    m.JitterX = (float)(rnd.NextDouble() - 0.5) * 2 * HalfW;
                    m.JitterY = (float)(2 + rnd.NextDouble() * 4) * cell;
                }
                float k = Math.Min(1, 14 * dt);
                m.X += (cursor.X + m.JitterX - m.X) * k;
                m.Y += (cursor.Y + h + m.JitterY - m.Y) * k;
                m.VX = m.VY = 0;
                continue;
            }
            if (m.Air)
            {
                if (gravityItem.Checked || m.Knocked) m.VY += gravity * dt;
                else m.VX = m.VY = 0;
                m.X += m.VX * dt;
                m.Y += m.VY * dt;
                float g = GroundAt(m.X, m.Y);
                if (m.Y >= g)
                {
                    m.Y = g;
                    if (m.VY > 500 * s) { m.VY = -m.VY * 0.3f; m.VX *= 0.6f; }
                    else
                    {
                        m.Air = m.Knocked = false; m.VX = m.VY = 0;
                        if (m.Thrown) { m.ScaredUntil = t + 3; m.ScaredDir = m.X >= cursor.X ? 1 : -1; } // runs off, away from you
                        m.Thrown = false;
                    }
                }
                Physics.Walls(screens, ref m.X, ref m.Y, ref m.VX, ref m.VY, w / 2, h, true);
                continue;
            }
            m.Y = GroundAt(m.X, m.Y); // walking on whichever taskbar it landed on
            if (t < m.ScaredUntil) // scared after a throw: scurries off, turning back at the screen's edge, then comes back
            {
                var wa = Screen.FromPoint(new Point((int)m.X, (int)m.Y - 1)).WorkingArea;
                m.X += m.ScaredDir * 130 * s * dt;
                if (m.X < wa.Left + w / 2 || m.X > wa.Right - w / 2) { m.ScaredDir = -m.ScaredDir; m.X = Math.Max(wa.Left + w / 2, Math.Min(wa.Right - w / 2, m.X)); }
                m.Facing = m.ScaredDir;
                m.Moving = true;
                continue;
            }
            float target = petX + side * off, d = target - m.X;
            // follow smoothly (no stop-start while Clawd walks) and only turn while walking, so eyes don't flicker
            m.Moving = Math.Abs(d) > (m.Moving ? 1 : 6) * s;
            if (m.Moving)
            {
                m.X += Math.Sign(d) * Math.Min(75 * s * dt, Math.Abs(d) * Math.Min(1f, 6 * dt));
                m.Facing = d > 0 ? 1 : -1;
            }
        }
    }

    Pose MainPose(out int lift)
    {
        var p = new Pose { Facing = facing, Blink = Sprite.Blinking(t, 0), Hurt = t < hurtUntil, Fatigue = fatigue, Blush = hue >= 0 ? HueBlush[hue] : Color.Empty };
        if (ultracode) { p.Sparkle = -facing; p.Glow = (int)(t / 0.18); } // behind him, away from what he's doing
        double drip = t % 2.8; // past 65%, a sweat drop runs down beside his face every few seconds
        if (fatigue >= 0.65f && drip < 0.9) p.Sweat = (int)(drip / 0.9 * 4);
        double age = t - moodStart;
        lift = 0;
        if (Leaving && !dragging) // waving goodbye before he goes
        {
            p.Facing = 0;
            p.Arms = (int)(t / 0.22) % 2 == 0 ? "raise" : "gesture";
            if (ultracode) p.Sparkle = -1; // clear of the waving hand
            return p;
        }
        if (dragging) // flailing under the cursor
        {
            p.Facing = 0; p.Blink = false;
            p.Arms = (int)(t / 0.09) % 2 == 0 ? "up" : "out";
            p.Legs = (int)(t / 0.07) % 2 + 1;
            return p;
        }
        if (airborne && (gravityItem.Checked || knocked)) { p.Facing = 0; p.Arms = "up"; p.Legs = 3; return p; } // falling
        if (exhausted) // limit hit: fully drained, sitting, eyes shut, Z's floating up
        {
            p.Facing = 0; p.Sit = true; p.Asleep = true; p.Sweat = -1;
            p.Snooze = (float)(t % 2.4 / 2.4);
            return p;
        }
        if (p.Hurt) { p.Facing = 0; return p; } // dazed after landing
        if (t < scaredUntil) // thrown: running off, eyes wide, arms flailing
        {
            p.Scared = true; p.Blink = false;
            p.Arms = (int)(t / 0.08) % 2 == 0 ? "up" : "out";
            p.Legs = (int)(t / 0.06) % 2 + 1;
            return p;
        }
        if (Waiting) // sitting like Limit Full, but awake: glancing around, arms popping in and out
        {
            p.Facing = 0; p.Sit = true;
            uint slot = (uint)(t / 0.3), h = slot * 2654435761u; // a new fidget every 0.3 s, in no fixed pattern
            p.Arms = new[] { "out", "none", "back", "front", "none", "out", "back", "front" }[(h >> 13) % 8];
            p.EyeShift = new[] { 0, -1, 0, 1 }[(int)(t / 1.7) % 4];
            return p;
        }
        switch (mood)
        {
            case Mood.Idle:
                p.Legs = moving ? (int)(t * Slow / 0.15) % 2 + 1 : 0; // heavier, slower steps as the limit nears
                if (chatWith != null && chatTalkFrom >= 0) // taking turns: a doodle in a speech bubble, bobbing and gesturing
                {
                    double u = t - chatTalkFrom;
                    int line = (int)(u / 1.6);
                    if ((line % 2 == 0) == chatLead && u % 1.6 < 1.3)
                    {
                        p.Bubble = "talk"; p.Say = chatSay + line * 3;
                        p.Arms = (int)(u / 0.3) % 2 == 0 ? "out" : "gesture";
                        lift = (int)(u / 0.15) % 2 == 0 ? Math.Max(1, cell / 3) : 0;
                    }
                }
                break;
            case Mood.Thinking: // the bubble stays on the side he faced when the thought started
                lift = (int)(Math.Abs(Math.Sin(t * Slow * Math.PI * 2)) * 2.2 * cell * (0.5f + 0.5f * Slow));
                p.Legs = (int)(t * Slow * 2) % 2 + 1;
                p.Bubble = "brain"; p.BubbleSide = thinkSide;
                if (ultracode) p.Sparkle = -thinkSide;
                break;
            case Mood.Reading: // eyes run along the lines; a page turns every couple of seconds
                p.Reading = true; p.Arms = "read"; p.LookDown = true;
                p.EyeShift = (int)(age / 0.4) % 2;
                double ph = age % 2.4;
                if (ph < 0.35) p.Flip = (float)(ph / 0.35);
                break;
            case Mood.Searching: // peering through a magnifying glass, sweeping it as he slowly walks
                p.Legs = moving ? (int)(t * Slow / 0.2) % 2 + 1 : 0;
                p.Glass = (int)(age / 0.5) % 2; p.Arms = "glass"; p.EyeShift = p.Glass;
                break;
            case Mood.Planning: // ticking off a checklist on a clipboard
                p.Clip = (int)(age / 0.7) % 5; p.Arms = "read"; p.LookDown = true;
                p.EyeShift = (int)(age / 0.35) % 2;
                break;
            case Mood.Asking: // hand up and a "?": he needs you to allow something or answer a question
                p.Facing = 0; p.Blink = Sprite.Blinking(t, 0) && (int)(age / 2.6) % 3 == 0; // mostly wide-eyed, looking at you
                p.Arms = "raise"; p.Bubble = "ask";
                if (ultracode) p.Sparkle = -1; // clear of the raised hand
                p.Legs = (int)(age / 0.35) % 2; // tapping a foot
                break;
            case Mood.Compacting: // squashing a stack of pages flatter and flatter
                p.Pages = 4 - (int)(age % 1.6 / 0.4); p.Arms = "press"; p.LookDown = true;
                break;
            case Mood.Failed: // the turn died on an error: droopy under a little rain cloud
                p.Facing = 0; p.LookDown = true; p.Storm = true; p.Rain = (int)(t / 0.15);
                break;
            case Mood.Writing:
                p.Book = true; p.Arms = "write"; p.LookDown = true;
                p.Ink = (int)(age / 0.15); p.Quill = (int)(age / 0.075) % 2;
                break;
            case Mood.Executing: // typing away: the hand hops between keys
                p.Typing = true; p.Arms = "type"; p.LookDown = true;
                int stroke = (int)(age / 0.09);
                p.Key = new[] { 15, 17, 19 }[(stroke * 7 + stroke / 3) % 3];
                break;
            case Mood.Attention: // jumping and waving for ~15 s, little blue lines bursting from his raised hands
                {
                    p.Facing = 0;
                    double hop = 0.5 / Slow, u = (age % hop) / hop;
                    lift = (int)(4 * u * (1 - u) * 5 * cell * (0.5f + 0.5f * Slow)); // tired: lower, slower hops
                    p.Legs = lift > cell ? 3 : 0;
                    p.Arms = (int)(age / (hop / 2)) % 2 == 0 ? "up" : "out";
                    p.Calling = true;
                }
                break;
        }
        if (t < oopsUntil) p.Hurt = true; // a tool failed: a quick > < wince, whatever he's doing
        return p;
    }

    static Rectangle DrawClawd(Graphics g, Pose p, Color c, float cs, float cx, int bottom)
    {
        int ox = (int)(cx - 17 * cs / 2), oy = bottom - (int)Math.Round(10 * cs); // 10 rows: body 8 + legs 2
        Sprite.Draw(g, Sprite.Body(p, c), ox, oy, cs, p.Facing < 0);
        Sprite.Draw(g, Sprite.Zzz(p), ox, oy, cs, false);
        Sprite.Draw(g, Sprite.Bubble(p), ox, oy, cs, false);
        Sprite.Draw(g, Sprite.Sparkle(p), ox, oy, cs, false);
        return new Rectangle(ox, oy, (int)Math.Round(17 * cs), (int)Math.Round(10 * cs));
    }

    void DrawParts(Graphics g, bool ground, Form on)
    {
        foreach (var p in parts)
            if (p.Ground == ground && p.Life / p.Max > 0.15f)
                Sprite.Fill(g, p.C, (int)(p.X - on.Left), (int)(p.Y - on.Top), miniCell + 1, miniCell + 1);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        int lift;
        var pose = MainPose(out lift);
        if (!poofed) mainRect = DrawClawd(e.Graphics, pose, Tint(mainTier), cell, petX - Left, (int)(petY - Top) - lift); // full size, his session's model
        else mainRect = Rectangle.Empty; // gone in a puff
        DrawParts(e.Graphics, false, this);
    }

    Rectangle DrawMini(Graphics g, Mini m, Form on)
    {
        float cs = MiniCell(m);
        var p = new Pose { Facing = m.Facing, Blink = Sprite.Blinking(t, m.Seed) };
        int lift = 0;
        if (m.Carried || m.Held) { p.Facing = 0; p.Blink = false; p.Arms = (int)((t + m.Seed) / 0.08) % 2 == 0 ? "up" : "out"; p.Legs = (int)((t + m.Seed) / 0.06) % 2 + 1; }
        else if (m.Air && (gravityItem.Checked || m.Knocked)) { p.Facing = 0; p.Arms = "up"; p.Legs = 3; }
        else if (t < m.ScaredUntil) { p.Scared = true; p.Blink = false; p.Arms = (int)((t + m.Seed) / 0.08) % 2 == 0 ? "up" : "out"; p.Legs = (int)((t + m.Seed) / 0.05) % 2 + 1; }
        else
        {
            p.Legs = m.Moving ? (int)((t + m.Seed) / 0.12) % 2 + 1 : 0;
            double hp = (t + m.Seed) % 3.0;
            lift = hp < 0.35 ? (int)(Math.Sin(hp / 0.35 * Math.PI) * 3 * cs) : 0;
            if (lift > 0) p.Legs = 3;
        }
        return DrawClawd(g, p, m.Color, cs, m.X - on.Left, (int)(m.Y - on.Top) - lift);
    }

    void PaintMinis(Graphics g)
    {
        miniRects.Clear();
        foreach (var m in minis)
            if (m.InStrip && t - m.Born >= 0.2) // still inside the puff before that
                miniRects.Add(Tuple.Create(DrawMini(g, m, minisStage), m));
        DrawParts(g, true, minisStage);
    }

    void OnLeftUp(object sender, MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Left) return;
        bool wasPressed = pressed, wasDragging = dragging, wasSlammed = slammed;
        pressed = dragging = slammed = false;
        if (wasDragging) { Release(); return; }
        if (wasSlammed || !wasPressed) return;
        Launcher.OpenMain(lastHost, lastCwd);
        if (mood == Mood.Attention) SetMood(Mood.Idle);
    }

    void PressMini(MouseEventArgs e, Mini m)
    {
        if (petMenu.Visible) { petMenu.Close(); return; }
        if (e.Button != MouseButtons.Left || dragging) return;
        pressedMini = m;
        miniPressAt = Cursor.Position;
    }

    // Followed by polling the button rather than MouseUp: the window that got the press can change mid-drag
    // (a mini leaves the shared strip for its own window), and a hidden window never hears the release.
    void HandleMiniPress(Point c)
    {
        var m = pressedMini;
        if (m == null) return;
        if (!minis.Contains(m)) { pressedMini = null; return; } // it finished while held
        int vk = SystemInformation.MouseButtonsSwapped ? 2 : 1; // the async key state reads physical buttons
        if (!Native.Pressed(vk))
        {
            pressedMini = null;
            if (!m.Held) { Launcher.OpenMini(m.Host); return; } // a click, not a drag
            m.Held = false;
            bool g = gravityItem.Checked; // without gravity it stays where you let go
            m.VX = g ? Clamp(m.VX * 0.7f, slamSpeed * 1.5f) : 0;
            m.VY = g ? Clamp(m.VY * 0.7f, slamSpeed * 1.5f) : 0;
            m.Thrown = Math.Abs(m.VX) + Math.Abs(m.VY) > 500 * s;
            return;
        }
        if (!m.Held && Math.Abs(c.X - miniPressAt.X) + Math.Abs(c.Y - miniPressAt.Y) > SystemInformation.DragSize.Width)
        {
            m.Held = m.Air = true;
            m.Carried = false;
            m.VX = m.VY = 0;
            miniLast = c;
        }
    }
}

// Gravity, Subagents and the last known usage survive restarts (HKCU\Software\claude_pet).
static class Settings
{
    const string Path = @"Software\claude_pet";

    public static bool Get(string name, bool fallback)
    {
        try { using (var k = Registry.CurrentUser.OpenSubKey(Path)) { var v = k == null ? null : k.GetValue(name); return v is int ? (int)v != 0 : fallback; } }
        catch { return fallback; }
    }

    public static void Set(string name, bool value)
    {
        try { using (var k = Registry.CurrentUser.CreateSubKey(Path)) k.SetValue(name, value ? 1 : 0, RegistryValueKind.DWord); }
        catch { } // a setting that can't be saved isn't worth crashing over
    }

    public static string GetText(string name)
    {
        try { using (var k = Registry.CurrentUser.OpenSubKey(Path)) return k == null ? null : k.GetValue(name) as string; }
        catch { return null; }
    }

    public static void SetText(string name, string value)
    {
        try { using (var k = Registry.CurrentUser.CreateSubKey(Path)) k.SetValue(name, value); }
        catch { }
    }
}

// Plan usage from the rate_limits block Claude Code gives its status line. A window is only present while
// the plan has it and it hasn't reset, so a plan with no 5-hour limit (Ultra) simply never reports one.
class Usage
{
    public double Five = -1, Week = -1; // % used; -1 when not reported
    public long FiveReset, WeekReset;   // unix seconds
    public bool SawFive;                // a 5-hour window has been reported at some point

    public static long Now() { return DateTimeOffset.UtcNow.ToUnixTimeSeconds(); }

    public static Usage FromStatus(Dictionary<string, object> d)
    {
        object o;
        var rl = d != null && d.TryGetValue("rate_limits", out o) ? o as Dictionary<string, object> : null;
        if (rl == null) return null; // API-key users, or before the first reply
        var u = new Usage();
        Window(rl, "five_hour", ref u.Five, ref u.FiveReset);
        Window(rl, "seven_day", ref u.Week, ref u.WeekReset);
        u.SawFive = u.Five >= 0;
        return u;
    }

    static void Window(Dictionary<string, object> rl, string name, ref double pct, ref long reset)
    {
        object o, r;
        var w = rl.TryGetValue(name, out o) ? o as Dictionary<string, object> : null;
        if (w == null || !w.TryGetValue("used_percentage", out o) || o == null) return;
        pct = Convert.ToDouble(o, CultureInfo.InvariantCulture);
        if (w.TryGetValue("resets_at", out r) && r != null) reset = Convert.ToInt64(r, CultureInfo.InvariantCulture);
    }

    // a window past its reset time is back to 0, even if no newer data has arrived
    static double Live(double pct, long reset, long now) { return pct < 0 ? -1 : reset > 0 && now >= reset ? 0 : Math.Min(100, pct); }

    public float Fatigue(long now) { return (float)Math.Max(0, Math.Max(Live(Five, FiveReset, now), Live(Week, WeekReset, now))) / 100f; }
    public bool Exhausted(long now) { return Live(Five, FiveReset, now) >= 100 || Live(Week, WeekReset, now) >= 100; }

    static string When(long reset, bool day)
    {
        if (reset <= 0) return "";
        return "  ·  resets " + DateTimeOffset.FromUnixTimeSeconds(reset).LocalDateTime.ToString(day ? "ddd h:mm tt" : "h:mm tt", CultureInfo.CurrentCulture);
    }

    // the two menu rows: 5-hour, then weekly
    public string[] Rows(long now)
    {
        double f = Live(Five, FiveReset, now), w = Live(Week, WeekReset, now);
        return new[]
        {
            f > 0 ? "5-hour: " + Math.Round(f) + "%" + When(FiveReset, false) : f == 0 || SawFive ? "5-hour: 0%" : "5-hour: no limit on your plan",
            w > 0 ? "Weekly: " + Math.Round(w) + "%" + When(WeekReset, true) : w == 0 ? "Weekly: 0%" : "Weekly: not reported",
        };
    }

    static readonly Regex UsageLine = new Regex(@"^\s*Current (session|week \(all models\)):\s*(\d+(?:\.\d+)?)% used(?:\s*\S\s*resets\s+([^(\r\n]+?))?\s*(?:\([^)]*\))?\s*$",
                                                RegexOptions.Multiline);
    static readonly Regex ResetText = new Regex(@"^(?:([A-Za-z]{3}) (\d{1,2}),?\s*)?(\d{1,2})(?::(\d{2}))?\s*(am|pm)$", RegexOptions.IgnoreCase);

    // Parses Claude Code's own /usage report ("Current session: 10% used · resets Nov 30, 5:50am (...)").
    // The session line is the 5-hour window; a plan without one (Ultra) has no such line.
    public static Usage FromUsageText(string text, DateTime now)
    {
        var u = new Usage();
        bool any = false;
        foreach (Match m in UsageLine.Matches(text ?? ""))
        {
            double pct = double.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture);
            long reset = ResetAt(m.Groups[3].Value.Trim(), now);
            if (m.Groups[1].Value == "session") { u.Five = pct; u.FiveReset = reset; }
            else { u.Week = pct; u.WeekReset = reset; }
            any = true;
        }
        u.SawFive = u.Five >= 0;
        return any ? u : null;
    }

    // "Nov 30, 5:50am", "Dec 2, 7pm" or "5:50am"; shortcut: read as this PC's local time, which is the zone
    // the CLI prints for (it names the zone, but .NET Framework can't map those names)
    static long ResetAt(string text, DateTime now)
    {
        var m = ResetText.Match(text);
        if (!m.Success) return 0;
        int hour = int.Parse(m.Groups[3].Value) % 12 + (m.Groups[5].Value.ToLowerInvariant() == "pm" ? 12 : 0);
        int minute = m.Groups[4].Success ? int.Parse(m.Groups[4].Value) : 0;
        DateTime at;
        if (m.Groups[1].Success)
        {
            int month = DateTime.ParseExact(m.Groups[1].Value, "MMM", CultureInfo.InvariantCulture).Month;
            at = new DateTime(now.Year, month, int.Parse(m.Groups[2].Value), hour, minute, 0, DateTimeKind.Local);
            if (at < now.AddDays(-2)) at = at.AddYears(1); // "Jan 2" seen on Dec 31
        }
        else
        {
            at = new DateTime(now.Year, now.Month, now.Day, hour, minute, 0, DateTimeKind.Local);
            if (at < now) at = at.AddDays(1);
        }
        return new DateTimeOffset(at).ToUnixTimeSeconds();
    }

    // the status line text
    public string Short(long now)
    {
        double f = Live(Five, FiveReset, now), w = Live(Week, WeekReset, now);
        var parts = new List<string>();
        if (f >= 0) parts.Add("5h " + Math.Round(f) + "%");
        if (w >= 0) parts.Add("7d " + Math.Round(w) + "%");
        return string.Join(" | ", parts);
    }

    public string Serialize()
    {
        return string.Join("|", Five.ToString(CultureInfo.InvariantCulture), FiveReset, Week.ToString(CultureInfo.InvariantCulture), WeekReset, SawFive ? 1 : 0);
    }

    public static Usage Parse(string text)
    {
        try
        {
            var f = text.Split('|');
            return new Usage
            {
                Five = double.Parse(f[0], CultureInfo.InvariantCulture), FiveReset = long.Parse(f[1]),
                Week = double.Parse(f[2], CultureInfo.InvariantCulture), WeekReset = long.Parse(f[3]), SawFive = f[4] == "1",
            };
        }
        catch { return null; } // nothing saved yet
    }
}

// What Clawd heard and what he made of it, so "why is he doing that?" has an answer.
// %LOCALAPPDATA%\claude_pet\events.log, rolled over to events.old.log past 100 KB.
static class EventLog
{
    static readonly string File1 = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "claude_pet", "events.log");

    public static void Write(string line)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(File1));
            var info = new FileInfo(File1);
            if (info.Exists && info.Length > 100 * 1024)
            {
                string old = Path.ChangeExtension(File1, ".old.log");
                if (File.Exists(old)) File.Delete(old);
                File.Move(File1, old);
            }
            File.AppendAllText(File1, DateTime.Now.ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture) + "  " + line + Environment.NewLine);
        }
        catch { } // logging must never break the pet
    }
}

// Asks Claude Code for its own /usage report. This works whether you use the terminal or Claude Desktop (whose
// sessions don't run status lines), needs no credentials of ours, and doesn't call the model.
static class UsageProbe
{
    public static Usage Run()
    {
        try
        {
            // no hooks (Clawd would react to his own question) and no saved session per check
            var psi = new ProcessStartInfo("claude", "-p /usage --no-session-persistence --settings \"{\\\"disableAllHooks\\\":true}\"")
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8, WorkingDirectory = Path.GetTempPath(),
            };
            using (var p = Process.Start(psi))
            {
                var output = p.StandardOutput.ReadToEndAsync();
                p.StandardError.ReadToEndAsync(); // drained so a chatty stderr can't stall it
                if (!p.WaitForExit(30000)) { p.Kill(); return null; }
                return Usage.FromUsageText(output.Result, DateTime.Now);
            }
        }
        catch { return null; } // no CLI on PATH: the status line route still works
    }
}

// Pure geometry so it can be self-tested without real monitors.
static class Physics
{
    static bool On(Rectangle[] screens, int x, int y) { foreach (var r in screens) if (r.Contains(x, y)) return true; return false; }

    // Keeps a box (feet at x,y; halfW to each side, h tall) on the monitors. Crossing into a neighbouring
    // monitor is allowed; an outer edge clamps it. Returns how fast it was moving into an outer edge.
    public static float Walls(Rectangle[] screens, ref float x, ref float y, ref float vx, ref float vy, float halfW, float h, bool bounce)
    {
        int mx = (int)x, my = (int)(y - h / 2);
        Rectangle sb = screens[0];
        long best = long.MaxValue;
        foreach (var r in screens) // the monitor his middle is on, or the nearest one
        {
            long dx = Math.Max(0, Math.Max(r.Left - mx, mx - (r.Right - 1))), dy = Math.Max(0, Math.Max(r.Top - my, my - (r.Bottom - 1)));
            if (dx * dx + dy * dy < best) { best = dx * dx + dy * dy; sb = r; }
        }
        float hit = 0;
        if (x - halfW <= sb.Left && !On(screens, sb.Left - 1, my)) { x = sb.Left + halfW; hit = Math.Max(hit, -vx); if (bounce && vx < 0) vx = -vx * 0.35f; }
        if (x + halfW >= sb.Right && !On(screens, sb.Right, my)) { x = sb.Right - halfW; hit = Math.Max(hit, vx); if (bounce && vx > 0) vx = -vx * 0.35f; }
        if (y - h <= sb.Top && !On(screens, mx, sb.Top - 1)) { y = sb.Top + h; hit = Math.Max(hit, -vy); if (bounce && vy < 0) vy = -vy * 0.35f; }
        if (y >= sb.Bottom && !On(screens, mx, sb.Bottom)) { y = sb.Bottom; hit = Math.Max(hit, vy); if (bounce && vy > 0) vy = -vy * 0.35f; }
        return hit;
    }
}

static class Launcher
{
    public static readonly Regex LocalId = new Regex("^local_[A-Za-z0-9-]{1,64}$"); // the shape Claude Desktop accepts

    public static bool DesktopInstalled()
    {
        using (var k = Registry.ClassesRoot.OpenSubKey(@"claude\shell\open\command")) return k != null;
    }

    // Claude Desktop has no deep link into the Tasks pane; this one opens the owning Code session.
    public static string SessionLink(string host)
    {
        return "claude://code/continue?session=" + (host != null && LocalId.IsMatch(host) ? host : "last");
    }

    public static void OpenMain(string host, string cwd)
    {
        if (DesktopInstalled()) { Shell(SessionLink(host), null); return; }
        string dir = Directory.Exists(cwd) ? cwd : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (dir.EndsWith("\\")) dir += "."; // keep the closing quote from being escaped
        if (!Shell("wt.exe", "-d \"" + dir + "\" claude")) Shell("cmd.exe", "/k claude", dir);
    }

    public static void OpenMini(string host)
    {
        if (DesktopInstalled() && host != null && LocalId.IsMatch(host)) Shell(SessionLink(host), null); // CLI only: do nothing
    }

    static bool Shell(string file, string args, string cwd = null)
    {
        try
        {
            var psi = new ProcessStartInfo(file) { UseShellExecute = true };
            if (args != null) psi.Arguments = args;
            if (cwd != null) psi.WorkingDirectory = cwd;
            Process.Start(psi);
            return true;
        }
        catch { return false; }
    }
}

static class Sound
{
    // A short "bwip... bweee?" that rises at the end, like a question it really wants answered.
    public static byte[] PleadingBeep()
    {
        const int rate = 22050;
        var pcm = new List<short>();
        Tone(pcm, rate, 760, 980, 0.11, 0, 0);
        pcm.AddRange(new short[(int)(rate * 0.06)]);
        Tone(pcm, rate, 640, 1320, 0.30, 0, 0);
        return Wav(pcm, rate);
    }

    // A sharp, shaky "eek!" that drops off into a little whimper.
    public static byte[] HurtYelp()
    {
        const int rate = 22050;
        var pcm = new List<short>();
        Tone(pcm, rate, 1500, 520, 0.16, 38, 0.08);
        pcm.AddRange(new short[(int)(rate * 0.05)]);
        Tone(pcm, rate, 560, 330, 0.30, 9, 0.05);
        return Wav(pcm, rate);
    }

    // A quick, curious "hm?": he needs you to allow something or answer a question.
    public static byte[] AskChirp()
    {
        const int rate = 22050;
        var pcm = new List<short>();
        Tone(pcm, rate, 560, 620, 0.08, 0, 0);
        pcm.AddRange(new short[(int)(rate * 0.04)]);
        Tone(pcm, rate, 620, 1040, 0.14, 0, 0);
        return Wav(pcm, rate);
    }

    // A deflated "bwomp" sliding down: the turn failed.
    public static byte[] SadBwomp()
    {
        const int rate = 22050;
        var pcm = new List<short>();
        Tone(pcm, rate, 420, 380, 0.14, 0, 0);
        pcm.AddRange(new short[(int)(rate * 0.05)]);
        Tone(pcm, rate, 380, 190, 0.42, 6, 0.03);
        return Wav(pcm, rate);
    }

    static byte[] Wav(List<short> pcm, int rate)
    {
        var ms = new MemoryStream();
        var w = new BinaryWriter(ms);
        w.Write(Encoding.ASCII.GetBytes("RIFF")); w.Write(36 + pcm.Count * 2); w.Write(Encoding.ASCII.GetBytes("WAVEfmt "));
        w.Write(16); w.Write((short)1); w.Write((short)1); w.Write(rate); w.Write(rate * 2); w.Write((short)2); w.Write((short)16);
        w.Write(Encoding.ASCII.GetBytes("data")); w.Write(pcm.Count * 2);
        foreach (var v in pcm) w.Write(v);
        w.Flush();
        return ms.ToArray();
    }

    // a pitch sweep from f0 to f1; vibrato (vibHz, vibDepth as a fraction of pitch) makes it sound shaky
    static void Tone(List<short> pcm, int rate, double f0, double f1, double dur, double vibHz, double vibDepth)
    {
        int n = (int)(rate * dur);
        double ph = 0;
        for (int i = 0; i < n; i++)
        {
            double u = (double)i / n, env = Math.Min(1, Math.Min(u * 25, (1 - u) * 6));
            double f = (f0 + (f1 - f0) * u * u) * (1 + vibDepth * Math.Sin(2 * Math.PI * vibHz * i / rate));
            ph += 2 * Math.PI * f / rate;
            pcm.Add((short)((Math.Sin(ph) + 0.3 * Math.Sin(2 * ph)) * env * 0.15 * short.MaxValue)); // ~6 dB under the first version, which was too loud
        }
    }
}

static class Installer
{
    public static readonly string[] Events = { "UserPromptSubmit", "PreToolUse", "PostToolUse", "PostToolUseFailure", "PermissionRequest",
        "PermissionDenied", "Notification", "PreCompact", "PostCompact", "SubagentStop", "Stop", "StopFailure", "SessionEnd" };
    const string Marker = "claude_pet.exe\" hook", StatusMarker = "claude_pet.exe\" statusline";

    public static int Run(bool add)
    {
        string path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude", "settings.json");
        try
        {
            var js = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
            var root = File.Exists(path) ? js.DeserializeObject(File.ReadAllText(path)) as Dictionary<string, object> : new Dictionary<string, object>();
            if (root == null) throw new InvalidDataException("settings.json is not a JSON object");
            string note = Apply(root, "\"" + Application.ExecutablePath.Replace('\\', '/') + "\"", add);
            if (File.Exists(path)) File.Copy(path, path + ".claude_pet.bak", true);
            else Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllText(path, Pretty(js.Serialize(root)) + "\n", new UTF8Encoding(false));
            Report((add ? "Hooks and status line installed in " : "Hooks and status line removed from ") + path +
                   "\nBackup of the previous file: settings.json.claude_pet.bak" + note, false);
            return 0;
        }
        catch (Exception ex)
        {
            Report("Could not update " + path + ":\n" + ex.Message, true);
            return 1;
        }
    }

    // a script reading our output gets text; a double-click from Explorer gets a dialog
    static void Report(string msg, bool error)
    {
        if (Console.IsOutputRedirected) Console.WriteLine(msg);
        else MessageBox.Show(msg, Program.Title, MessageBoxButtons.OK, error ? MessageBoxIcon.Error : MessageBoxIcon.Information);
    }

    static bool IsList(object o) { return o is IEnumerable && !(o is string); }

    // Adds (or removes) one claude_pet hook per event, plus the status line that carries plan usage.
    // Every other hook is left as it was, and a status line the user set up themselves is never replaced.
    public static string Apply(Dictionary<string, object> root, string exe, bool add)
    {
        object s0;
        root.TryGetValue("statusLine", out s0);
        var sl = s0 as Dictionary<string, object>;
        bool ours = sl != null && sl.ContainsKey("command") && Convert.ToString(sl["command"]).Contains(StatusMarker);
        string note = "";
        if (add && (s0 == null || ours)) root["statusLine"] = new Dictionary<string, object> { { "type", "command" }, { "command", exe + " statusline" } };
        else if (add) note = "\nYou already have a status line, so it was kept; Clawd's usage row needs claude_pet's status line.";
        else if (ours) root.Remove("statusLine");

        string command = exe + " hook";
        object h0;
        var hooks = (root.TryGetValue("hooks", out h0) ? h0 : null) as Dictionary<string, object>;
        if (hooks == null) { if (!add) return note; hooks = new Dictionary<string, object>(); root["hooks"] = hooks; }
        foreach (var ev in Events)
        {
            var groups = new List<object>();
            object existing;
            if (hooks.TryGetValue(ev, out existing) && IsList(existing))
                foreach (var g in (IEnumerable)existing) { var kept = WithoutPet(g); if (kept != null) groups.Add(kept); }
            else if (existing != null) continue; // not a list: not ours to touch
            if (add)
            {
                var grp = new Dictionary<string, object>();
                if (ev.Contains("ToolUse") || ev.StartsWith("Permission")) grp["matcher"] = "*"; // every tool
                grp["hooks"] = new object[] { new Dictionary<string, object> { { "type", "command" }, { "command", command }, { "timeout", 5 } } };
                groups.Add(grp);
            }
            if (groups.Count > 0) hooks[ev] = groups.ToArray(); else hooks.Remove(ev);
        }
        if (hooks.Count == 0) root.Remove("hooks");
        return note;
    }

    static object WithoutPet(object group)
    {
        var g = group as Dictionary<string, object>;
        if (g == null || !g.ContainsKey("hooks") || !IsList(g["hooks"])) return group;
        var all = ((IEnumerable)g["hooks"]).Cast<object>().ToList();
        var kept = all.Where(h =>
        {
            var d = h as Dictionary<string, object>;
            return d == null || !d.ContainsKey("command") || !Convert.ToString(d["command"]).Contains(Marker);
        }).ToList();
        if (kept.Count == all.Count) return group;
        if (kept.Count == 0) return null;
        g["hooks"] = kept.ToArray();
        return g;
    }

    public static string Pretty(string json)
    {
        var sb = new StringBuilder();
        int ind = 0;
        Action nl = () => sb.Append('\n').Append(' ', ind * 2);
        for (int i = 0; i < json.Length; i++)
        {
            char c = json[i];
            if (c == '"')
            {
                int j = i + 1;
                while (json[j] != '"') j += json[j] == '\\' ? 2 : 1;
                sb.Append(json, i, j - i + 1);
                i = j;
                continue;
            }
            switch (c)
            {
                case '{': case '[':
                    if (i + 1 < json.Length && (json[i + 1] == '}' || json[i + 1] == ']')) { sb.Append(c).Append(json[++i]); break; }
                    sb.Append(c); ind++; nl(); break;
                case '}': case ']': ind--; nl(); sb.Append(c); break;
                case ',': sb.Append(c); nl(); break;
                case ':': sb.Append(": "); break;
                default: sb.Append(c); break;
            }
        }
        return sb.ToString();
    }
}

static class Native
{
    public const int WM_COPYDATA = 0x4A;
    static readonly IntPtr Tag = (IntPtr)0x434C4157; // "CLAW"

    [StructLayout(LayoutKind.Sequential)] public struct RECT { public int L, T, R, B; }
    [StructLayout(LayoutKind.Sequential)] public struct COPYDATASTRUCT { public IntPtr dwData; public int cbData; public IntPtr lpData; }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr FindWindow(string cls, string title);
    [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
    [DllImport("dwmapi.dll")] public static extern int DwmFlush(); // blocks until the next display refresh
    [DllImport("user32.dll")] static extern short GetAsyncKeyState(int vk);
    public static bool Pressed(int vk) { return (GetAsyncKeyState(vk) & 0x8000) != 0; } // 1 left, 2 right, 4 middle button
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr h, StringBuilder sb, int n);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("shell32.dll")] static extern int SHQueryUserNotificationState(out int state);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] static extern IntPtr SendMessageTimeout(IntPtr h, uint msg, IntPtr w, ref COPYDATASTRUCT l, uint flags, uint timeout, out IntPtr result);

    // returns the pet's reply (1 ok, 2 stop the turn), or 0 if it didn't answer
    public static IntPtr SendString(IntPtr hwnd, string s)
    {
        var cds = new COPYDATASTRUCT { dwData = Tag, cbData = (s.Length + 1) * 2, lpData = Marshal.StringToHGlobalUni(s) };
        try
        {
            IntPtr r;
            return SendMessageTimeout(hwnd, WM_COPYDATA, IntPtr.Zero, ref cds, 0x2 /*ABORTIFHUNG*/, 2000, out r) == IntPtr.Zero ? IntPtr.Zero : r;
        }
        finally { Marshal.FreeHGlobal(cds.lpData); }
    }

    public static string ReadString(IntPtr lParam)
    {
        var cds = (COPYDATASTRUCT)Marshal.PtrToStructure(lParam, typeof(COPYDATASTRUCT));
        if (cds.dwData != Tag || cds.lpData == IntPtr.Zero || cds.cbData < 2) return null;
        return Marshal.PtrToStringUni(cds.lpData, cds.cbData / 2).TrimEnd('\0'); // bounded by the sender's size
    }

    // true when the app in front is fullscreen on the given monitor (a game on another monitor doesn't count)
    public static bool FullscreenForeground(Screen monitor)
    {
        IntPtr fg = GetForegroundWindow();
        if (fg == IntPtr.Zero || !Screen.FromHandle(fg).Equals(monitor)) return false;
        int st;
        if (SHQueryUserNotificationState(out st) == 0 && (st == 2 || st == 3 || st == 4)) return true; // busy, D3D fullscreen, presenting
        var sb = new StringBuilder(64);
        GetClassName(fg, sb, 64);
        string c = sb.ToString();
        if (c == "Progman" || c == "WorkerW" || c == "Shell_TrayWnd") return false; // the desktop itself covers the screen
        RECT r;
        return GetWindowRect(fg, out r) && Covers(Rectangle.FromLTRB(r.L, r.T, r.R, r.B), Screen.FromHandle(fg).Bounds);
    }

    public static bool Covers(Rectangle w, Rectangle m) { return w.Left <= m.Left && w.Top <= m.Top && w.Right >= m.Right && w.Bottom >= m.Bottom; }

    public static void KeepTopmost(IntPtr h) { SetWindowPos(h, new IntPtr(-1), 0, 0, 0, 0, 0x1 | 0x2 | 0x10); } // NOSIZE|NOMOVE|NOACTIVATE
}

static class SelfTest
{
    static int fails;
    static void Check(bool ok, string what) { Console.WriteLine((ok ? "ok   " : "FAIL ") + what); if (!ok) fails++; }

    public static int Run()
    {
        Func<string, PetEvent> P = j => PetEvent.Parse("local_abc-123\n" + j);
        Check(P("{\"hook_event_name\":\"UserPromptSubmit\"}").Kind == "think", "prompt -> thinking");
        Check(P("{\"hook_event_name\":\"PreToolUse\",\"tool_name\":\"Write\",\"tool_input\":{\"content\":\"x\"}}").Kind == "write", "Write -> book and quill");
        Check(P("{\"hook_event_name\":\"PreToolUse\",\"tool_name\":\"Bash\"}").Kind == "exec" && P("{\"hook_event_name\":\"PreToolUse\",\"tool_name\":\"PowerShell\"}").Kind == "exec", "Bash/PowerShell -> typing on the keyboard");
        Check(P("{\"hook_event_name\":\"PreToolUse\",\"tool_name\":\"Read\"}").Kind == "read" && P("{\"hook_event_name\":\"PreToolUse\",\"tool_name\":\"WebFetch\"}").Kind == "read", "Read/WebFetch -> reading");
        Check(P("{\"hook_event_name\":\"PreToolUse\",\"tool_name\":\"Grep\"}").Kind == "search" && P("{\"hook_event_name\":\"PreToolUse\",\"tool_name\":\"WebSearch\"}").Kind == "search", "Grep/WebSearch -> searching");
        Check(P("{\"hook_event_name\":\"PreToolUse\",\"tool_name\":\"TodoWrite\"}").Kind == "plan" && P("{\"hook_event_name\":\"PreToolUse\",\"tool_name\":\"mcp__ccd_turn__update_plan\"}").Kind == "plan", "task lists -> planning");
        Check(P("{\"hook_event_name\":\"PermissionRequest\",\"tool_name\":\"Bash\"}").Kind == "ask" && P("{\"hook_event_name\":\"PreToolUse\",\"tool_name\":\"AskUserQuestion\"}").Kind == "ask" &&
              P("{\"hook_event_name\":\"Notification\",\"notification_type\":\"permission_prompt\"}").Kind == "ask" && P("{\"hook_event_name\":\"Notification\",\"notification_type\":\"idle_prompt\"}").Kind == "" &&
              P("{\"hook_event_name\":\"PermissionRequest\",\"tool_name\":\"Bash\",\"agent_id\":\"a1\"}").Kind == "ask", "permission prompts and questions (a subagent's too) -> asking you");
        Check(P("{\"hook_event_name\":\"PostToolUseFailure\",\"tool_name\":\"Bash\",\"error\":\"x\"}").Kind == "oops" && P("{\"hook_event_name\":\"PostToolUseFailure\",\"is_interrupt\":true}").Kind == "toolDone",
              "a failed tool -> oops, but not when you pressed Esc");
        Check(P("{\"hook_event_name\":\"PreCompact\",\"trigger\":\"auto\"}").Kind == "compact" && P("{\"hook_event_name\":\"PostCompact\",\"trigger\":\"manual\"}").Topic == "manual" &&
              P("{\"hook_event_name\":\"StopFailure\",\"error\":\"rate_limit\"}").Kind == "failed" && P("{\"hook_event_name\":\"SessionEnd\",\"reason\":\"other\"}").Kind == "sessionEnd",
              "compacting, a failed turn and a session ending");
        Check(P("{\"hook_event_name\":\"PreToolUse\",\"tool_name\":\"mcp__x__y\"}").Kind == "think", "other tools -> thinking");
        var sp = P("{\"hook_event_name\":\"PreToolUse\",\"tool_name\":\"Agent\",\"tool_input\":{\"subagent_type\":\"Explore\",\"description\":\"find hooks\"}}");
        Check(sp.Kind == "spawn" && sp.Tier == Tier.Haiku && sp.Topic == "find hooks" && sp.Host == "local_abc-123", "Explore agent -> Haiku mini");
        Check(P("{\"hook_event_name\":\"PreToolUse\",\"tool_name\":\"Task\",\"tool_input\":{\"model\":\"fable\"}}").Tier == Tier.Fable, "model override -> Fable");
        Check(PetEvent.TierOf("claude-sonnet-5-5", "x") == Tier.Sonnet && PetEvent.TierOf("", "general-purpose") == null, "model tiers");
        Check(P("{\"hook_event_name\":\"PreToolUse\",\"tool_name\":\"Agent\",\"tool_input\":{\"subagent_type\":\"general-purpose\"}}").Inherit, "no model of its own -> inherits the main agent's");
        Check(Sprite.FableScale > 2 / 3f && Sprite.FableScale < 1, "Fable: bigger than the other subagents, smaller than the main agent");
        Func<string, bool[]> arms = a => { var b = Sprite.Body(new Pose { Arms = a, Sit = true }, Sprite.Clawd); return new[] { b.Any(k => k.X <= 1), b.Any(k => k.X >= 15) }; };
        Check(!arms("none")[0] && !arms("none")[1] && arms("back")[0] && !arms("back")[1] && !arms("front")[0] && arms("front")[1] && arms("out")[0] && arms("out")[1],
              "fidget arms: none, back only, front only, both");
        Func<List<Cell>, int, int> redAt = (b, row) => b.Where(k => !k.Flat && k.Y == row && k.X >= 2 && k.X <= 14).Select(k => k.C.R - k.C.G).Max(); // how red that row is
        var fresh = Sprite.Body(new Pose(), Sprite.Clawd);
        var some = Sprite.Body(new Pose { Fatigue = 0.3f }, Sprite.Clawd);
        var most = Sprite.Body(new Pose { Fatigue = 0.9f }, Sprite.Clawd);
        Check(fresh.Where(k => !k.Flat).All(k => k.C == Sprite.Clawd) &&
              redAt(some, 0) > redAt(fresh, 0) && redAt(some, 6) == redAt(fresh, 6) &&            // a blush on top only
              redAt(most, 0) > redAt(some, 0) && redAt(most, 5) > redAt(fresh, 5) &&              // deeper, and further down
              most.Where(k => !k.Flat && k.Y >= 8).All(k => k.C == Sprite.Clawd),                // legs untouched
              "usage: red builds up on his head, deeper and further down as the limit nears");
        Check(PetForm.SweatRate(0.2f, false) == 0 && PetForm.SweatRate(0.6f, false) > 0 && PetForm.SweatRate(0.95f, false) > PetForm.SweatRate(0.6f, false) &&
              PetForm.SweatRate(0, true) > 0, "sweat: none early, more drops as the limit nears, and always while flailing");
        string tr = Path.Combine(Path.GetTempPath(), "claude_pet_selftest.jsonl");
        File.WriteAllText(tr, "{\"type\":\"assistant\",\"message\":{\"model\":\"claude-opus-5-5\"}}\n" +
            "{\"type\":\"user\",\"message\":{\"content\":\"quoted: \\\"model\\\":\\\"claude-haiku-5-5\\\"\"}}\n" +
            "{\"type\":\"assistant\",\"message\":{\"model\":\"claude-sonnet-5-5\"}}\n");
        Check(PetEvent.MainTierFromTranscript(tr) == Tier.Sonnet, "main model = newest assistant message in the transcript");
        File.WriteAllText(tr, "{\"type\":\"assistant\",\"message\":{\"model\":\"claude-opus-5-5\"}}\n{\"type\":\"user\",\"message\":{\"content\":\"\\\"model\\\":\\\"claude-haiku-5-5\\\"\"}}\n");
        Check(PetEvent.MainTierFromTranscript(tr) == Tier.Opus, "a model name quoted inside a message isn't mistaken for the model");
        File.Delete(tr);
        Check(PetEvent.MainTierFromTranscript(tr) == null, "a missing transcript leaves the main model alone");
        string data = Path.Combine(Path.GetTempPath(), "claude_pet_selftest_desktop"), sess = Path.Combine(data, "claude_x", "claude-code-sessions", "acct", "org");
        Directory.CreateDirectory(sess);
        File.WriteAllText(Path.Combine(sess, "local_abc-1.json"), "{\"model\":\"claude-opus-5-5\",\"effort\":\"high\",\"sessionSettings\":{\"ultracode\":true},\"title\":\"t\"}");
        File.WriteAllText(Path.Combine(sess, "local_abc-2.json"), "{\"model\":\"claude-opus-5-5\",\"effort\":\"high\",\"sessionSettings\":{}}");
        Check(PetEvent.UltracodeFromDesktop(data, "local_abc-1") == true && PetEvent.UltracodeFromDesktop(data, "local_abc-2") == false,
              "ultracode: read from Claude Desktop's settings for that session");
        Check(PetEvent.UltracodeFromDesktop(data, "local_nope") == null && PetEvent.UltracodeFromDesktop(data, "") == null && PetEvent.UltracodeFromDesktop(data, "..\\x") == null,
              "ultracode: no file, a terminal session, or an odd id leaves it alone");
        Directory.Delete(data, true);
        Check(Sprite.Sparkle(new Pose { Sparkle = 1 }).Any(k => k.X == 19 && k.Y == 0) && Sprite.Sparkle(new Pose { Sparkle = -1, Arms = "write" }).Any(k => k.X == -3 && k.Y == 0) &&
              !Sprite.Sparkle(new Pose()).Any() && Sprite.Body(new Pose { Sparkle = 1 }, Sprite.Clawd).SequenceEqual(Sprite.Body(new Pose(), Sprite.Clawd)),
              "ultracode: a sparkle on the side asked for, in every pose, and his arm stays as it is");
        Check(Sprite.Bubble(new Pose { Bubble = "brain", Facing = -1, BubbleSide = 1 }).All(k => k.X >= 8), "the thought bubble stays on the side it started on");
        Func<Pose, int> wide = q => { var b = Sprite.Body(q, Sprite.Clawd).Where(k => k.C == Color.FromArgb(244, 239, 228)).Select(k => k.X).ToList(); return b.Max() - b.Min() + 1; };
        Check(wide(new Pose { Reading = true }) == wide(new Pose { Book = true }), "the reading book is as wide as the writing book");
        Check(Sprite.Bubble(new Pose { Bubble = "talk", Facing = 1, Say = 99 }).Any() && Sprite.Bubble(new Pose { Bubble = "talk", Facing = -1 }).All(k => k.X <= 8),
              "a speech bubble for chatting, on the side he faces");
        Func<Color, float> lum = k => k.GetBrightness();
        var blue = Sprite.WithHue(Sprite.Clawd, 210);
        Check(blue.B > blue.R && Math.Abs(lum(blue) - lum(Sprite.Clawd)) < 0.01f && Sprite.WithHue(Sprite.Clawd, Sprite.Clawd.GetHue()).ToArgb() == Sprite.Clawd.ToArgb() &&
              lum(Sprite.WithHue(Sprite.TierColor(Tier.Haiku), 125)) < lum(Sprite.WithHue(Sprite.TierColor(Tier.Fable), 125)),
              "extra Clawds: a new color, same lightness, still lighter for a higher model");
        Check(P("{\"hook_event_name\":\"PreToolUse\",\"tool_name\":\"Edit\",\"agent_id\":\"a1\"}").Kind == "", "subagent tool calls leave the main pet alone");
        Check(P("{\"hook_event_name\":\"SubagentStop\",\"agent_id\":\"a1\",\"agent_type\":\"Explore\"}").AgentType == "Explore", "SubagentStop names the mini");
        Check(P("{\"hook_event_name\":\"Stop\"}").Kind == "turnEnd", "Stop -> attention");
        Func<Tier, int> L = k => Sprite.TierColor(k).R + Sprite.TierColor(k).G + Sprite.TierColor(k).B;
        Check(L(Tier.Haiku) < L(Tier.Sonnet) && L(Tier.Sonnet) < L(Tier.Opus) && L(Tier.Opus) < L(Tier.Fable), "lighter shade = higher model");
        Check(Launcher.SessionLink("local_abc-123") == "claude://code/continue?session=local_abc-123" && Launcher.SessionLink("local_x&evil=1").EndsWith("=last"), "session links are validated");
        Check(Native.Covers(new Rectangle(0, 0, 1920, 1080), new Rectangle(0, 0, 1920, 1080)) && !Native.Covers(new Rectangle(0, 0, 1920, 1032), new Rectangle(0, 0, 1920, 1080)), "fullscreen vs maximized");
        Check(Sound.PleadingBeep().Length > 10000 && Sound.HurtYelp().Length > 10000, "beep and yelp are real wavs");

        string pending = "s1";
        Check(!PetEvent.TakeStop(ref pending, P("{\"hook_event_name\":\"PreToolUse\",\"tool_name\":\"Bash\",\"session_id\":\"s2\"}")) && pending == "s1", "stop waits for its own session");
        Check(!PetEvent.TakeStop(ref pending, P("{\"hook_event_name\":\"PreToolUse\",\"tool_name\":\"Bash\",\"session_id\":\"s1\",\"agent_id\":\"a\"}")) && pending == "s1", "stop skips subagent hooks");
        Check(PetEvent.TakeStop(ref pending, P("{\"hook_event_name\":\"PostToolUse\",\"tool_name\":\"Bash\",\"session_id\":\"s1\"}")) && pending == null, "stop is delivered once on the next tool hook");
        pending = "s1";
        Check(!PetEvent.TakeStop(ref pending, P("{\"hook_event_name\":\"Stop\",\"session_id\":\"s1\"}")) && pending == null, "a finished turn cancels a pending stop");
        pending = "s1";
        Check(!PetEvent.TakeStop(ref pending, P("{\"hook_event_name\":\"UserPromptSubmit\",\"session_id\":\"s1\"}")) && pending == null,
              "a new prompt cancels a stop left over from the last turn");

        string turn = Path.Combine(Path.GetTempPath(), "claude_pet_turn.jsonl");
        File.WriteAllText(turn, "{\"type\":\"user\",\"message\":{\"content\":\"hi\"}}\n{\"type\":\"assistant\",\"message\":{\"stop_reason\":\"tool_use\"}}\n" +
                                "{\"type\":\"user\",\"message\":{\"content\":[{\"type\":\"tool_result\"}]}}\n");
        Check(!PetEvent.TurnFinished(turn), "turn: a tool result last means still working");
        File.AppendAllText(turn, "{\"type\":\"assistant\",\"message\":{\"stop_reason\":\"end_turn\"}}\n{\"type\":\"attachment\",\"attachment\":{\"type\":\"hook_success\"}}\n");
        Check(PetEvent.TurnFinished(turn), "turn: an end_turn reply (then only bookkeeping) means the turn is over");
        File.AppendAllText(turn, "{\"type\":\"user\",\"message\":{\"content\":\"next\"}}\n");
        Check(!PetEvent.TurnFinished(turn), "turn: a new prompt after it means working again");
        File.Delete(turn);

        var two = new[] { new Rectangle(0, 0, 1920, 1080), new Rectangle(1920, 0, 2560, 1440) };
        float x = 1925, y = 600, vx = 3000, vy = 0;
        Check(Physics.Walls(two, ref x, ref y, ref vx, ref vy, 25, 30, false) == 0 && x == 1925, "he can cross between monitors");
        x = 10; vx = -3000;
        Check(Physics.Walls(two, ref x, ref y, ref vx, ref vy, 25, 30, true) == 3000 && x == 25 && vx > 0, "an outer edge stops him, reports the hit and bounces");
        x = 1000; y = 1300; vx = 0; vy = 500;
        Physics.Walls(two, ref x, ref y, ref vx, ref vy, 25, 30, false);
        Check(y == 1080, "the bottom edge of a shorter monitor holds him");

        var js = new JavaScriptSerializer();
        const string user = "{\"model\":\"opus\",\"hooks\":{\"Stop\":[{\"hooks\":[{\"type\":\"command\",\"command\":\"mine.cmd\"}]}]}}";
        var root = (Dictionary<string, object>)js.DeserializeObject(user);
        string exe = "\"C:/pets/claude_pet.exe\"";
        Installer.Apply(root, exe, true);
        Installer.Apply(root, exe, true);
        string twice = js.Serialize(root);
        Check(Regex.Matches(twice, "claude_pet.exe").Count == Installer.Events.Length + 1 &&twice.Contains("mine.cmd") && twice.Contains("claude_pet.exe\\\" statusline"),
              "install adds one hook per event + status line once, keeps the user's hooks");
        Installer.Apply(root, exe, false);
        Check(js.Serialize(root) == user, "uninstall restores the original settings");
        string dir = Path.GetDirectoryName(Application.ExecutablePath); // in the project, or plugin\bin
        string plugHooks = new[] { Path.Combine(dir, "plugin", "hooks", "hooks.json"), Path.Combine(dir, "..", "hooks", "hooks.json") }.FirstOrDefault(File.Exists);
        if (plugHooks != null)
        {
            var ph = (js.DeserializeObject(File.ReadAllText(plugHooks)) as Dictionary<string, object>)["hooks"] as Dictionary<string, object>;
            Check(Installer.Events.All(ph.ContainsKey) && ph.ContainsKey("SessionStart") && File.ReadAllText(plugHooks).Contains("\"${CLAUDE_PLUGIN_ROOT}/bin/clawd-hook\""),
                  "the plugin hooks every event Clawd understands, plus SessionStart to bring him out");
        }
        string pretty = Installer.Pretty(twice);
        Check(js.Serialize(js.DeserializeObject(pretty)) == twice && pretty.Contains("\n"), "pretty-printed settings round-trip");
        var own = (Dictionary<string, object>)js.DeserializeObject("{\"statusLine\":{\"type\":\"command\",\"command\":\"my-line.sh\"}}");
        Check(Installer.Apply(own, exe, true) != "" && js.Serialize(own).Contains("my-line.sh"), "a status line of the user's own is never replaced");

        long now = Usage.Now();
        Func<string, Usage> U = j => Usage.FromStatus((Dictionary<string, object>)js.DeserializeObject(j));
        var pro = U("{\"rate_limits\":{\"five_hour\":{\"used_percentage\":80,\"resets_at\":" + (now + 600) + "},\"seven_day\":{\"used_percentage\":30.4,\"resets_at\":" + (now + 90000) + "}}}");
        Check(Math.Abs(pro.Fatigue(now) - 0.8f) < 0.001 && !pro.Exhausted(now) && pro.Short(now) == "5h 80% | 7d 30%", "usage: the fuller window sets how tired he is");
        Check(pro.Exhausted(now) == false && U("{\"rate_limits\":{\"seven_day\":{\"used_percentage\":100,\"resets_at\":" + (now + 60) + "}}}").Exhausted(now), "usage: a full window means asleep");
        Check(pro.Fatigue(now + 700) < 0.31f, "usage: a window past its reset counts as 0 again");
        var ultra = U("{\"rate_limits\":{\"seven_day\":{\"used_percentage\":42,\"resets_at\":" + (now + 90000) + "}}}");
        Check(ultra.Rows(now)[0] == "5-hour: no limit on your plan" && ultra.Rows(now)[1].StartsWith("Weekly: 42%") && ultra.Short(now) == "7d 42%", "usage: a plan with no 5-hour window (Ultra) shows only weekly");
        Check(U("{\"model\":{}}") == null, "usage: no rate_limits leaves the last known usage alone");
        var back = Usage.Parse(pro.Serialize());
        Check(back != null && back.Five == 80 && back.WeekReset == pro.WeekReset && back.SawFive && Usage.Parse(null) == null, "usage survives a restart");
        Check(P("{\"session_id\":\"x\",\"rate_limits\":{\"seven_day\":{\"used_percentage\":5,\"resets_at\":1}}}").Usage != null, "status line payloads carry usage to the pet");

        var at = new DateTime(2026, 11, 30, 1, 20, 0, DateTimeKind.Local);
        const string report = "You are currently using your subscription to power your Claude Code usage\r\n\r\n" +
            "Current session: 10% used · resets Nov 30, 5:50am (America/New_York)\r\n" +
            "Current week (all models): 72% used · resets Nov 30, 7pm (America/New_York)\r\n\r\nWhat's contributing to your usage?\r\n";
        var cli = Usage.FromUsageText(report, at);
        Func<int, int, int, int, long> Local = (mo, d, h, mi) => new DateTimeOffset(new DateTime(2026, mo, d, h, mi, 0, DateTimeKind.Local)).ToUnixTimeSeconds();
        Check(cli != null && cli.Five == 10 && cli.Week == 72 && cli.FiveReset == Local(11, 30, 5, 50) && cli.WeekReset == Local(11, 30, 19, 0) && cli.SawFive,
              "/usage report: exact percentages and reset times");
        var cliUltra = Usage.FromUsageText("Current week (all models): 40% used · resets Dec 3, 9am (UTC)\n", at);
        Check(cliUltra != null && cliUltra.Five < 0 && !cliUltra.SawFive && cliUltra.WeekReset == Local(12, 3, 9, 0), "/usage report without a session line (Ultra)");
        Check(Usage.FromUsageText("Current week (all models): 5% used · resets Jan 2, 12am (UTC)", new DateTime(2026, 12, 31, 9, 0, 0)).WeekReset
              == new DateTimeOffset(new DateTime(2027, 1, 2, 0, 0, 0, DateTimeKind.Local)).ToUnixTimeSeconds(), "/usage reset dates roll into the next year");
        Check(Usage.FromUsageText("Error: not logged in", at) == null, "/usage errors leave the last known usage alone");

        Console.WriteLine(fails == 0 ? "selftest ok" : fails + " check(s) failed");
        return fails == 0 ? 0 : 1;
    }
}
