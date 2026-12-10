using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Newtonsoft.Json;
using Vintagestory.API.Common;
using Vintagestory.API.Config;
using Vintagestory.API.Server;

namespace FoundriesFrontiers
{
    /// <summary>
    /// The mod's own log file, for troubleshooting a world by opening it and letting it run.
    ///
    /// Everything lands in <c>Logs/foundriesfrontiers.log</c> beside the game's own logs,
    /// one line per event, each stamped with the real time, the in-game day and hour and a
    /// category. The previous session's file is kept as <c>foundriesfrontiers.prev.log</c>.
    ///
    /// Three ways in:
    /// - **Every existing "[F&amp;F]" line.** The game's logger raises <c>EntryAdded</c> for
    ///   every entry at every level, so the file picks up all the mod's messages, the debug
    ///   ones included that the game keeps out of server-main.log, without each call site
    ///   knowing about this class.
    /// - <see cref="Village"/> for a village's own decisions. Those also go into the
    ///   village's day log (<c>/ff village log</c>), which is saved with the village.
    /// - <see cref="Info"/>, <see cref="Verbose"/> and <see cref="Warn"/> for everything else.
    ///
    /// The same line arriving again within <c>RepeatWindowSeconds</c> is counted rather than
    /// written, and the count is written when the window closes. A villager looping between
    /// two tasks therefore shows as one line and "repeated 340 times", which is the shape of
    /// bug class 2 in CLAUDE.md, instead of a file that fills a disk.
    ///
    /// Server side only. Safe from any thread: writes are under a lock, and the in-game time
    /// is copied on the main thread so a pathfinder thread never reads the calendar.
    /// </summary>
    public static class FFLog
    {
        public enum Cat
        {
            General, Day, Plan, Build, Plot, People, Labour, Tier, Ledger,
            Ai, Path, Work, Claims, Perf, Heartbeat, Mark, Trade
        }

        public enum Level { Off = 0, Info = 1, Verbose = 2 }

        private static readonly object gate = new object();
        private static ICoreServerAPI sapi;
        private static StreamWriter writer;
        private static string path;
        private static long bytesWritten;
        private static bool capped;
        private static Level[] levels = DefaultLevels();
        private static long flushListener, heartbeatListener;

        // In-game time as last seen on the main thread.
        private static double gameDays;

        // Set while this class is itself writing to the game's logger, so the copy of that
        // line coming back through EntryAdded is not written twice.
        [ThreadStatic] private static bool forwarding;

        private sealed class Repeat { public DateTime First; public int Count; public Cat Cat; public bool Forced; }
        private static readonly Dictionary<string, Repeat> repeats = new Dictionary<string, Repeat>();

        /// <summary>Where the file is, for /ff log. Null until started.</summary>
        public static string FilePath => path;

        public static bool Running => writer != null;

        // --- lifecycle ---------------------------------------------------------------

        public static void Start(ICoreServerAPI api, string modVersion)
        {
            Stop();
            var cfg = FFConfig.Current.Logging;
            levels = ReadLevels(api, cfg);
            sapi = api;
            gameDays = api.World?.Calendar?.TotalDays ?? 0;
            if (!cfg.Enabled) return;

            try
            {
                string dir = GamePaths.Logs;
                Directory.CreateDirectory(dir);
                string name = string.IsNullOrWhiteSpace(cfg.FileName) ? "foundriesfrontiers.log" : cfg.FileName;
                path = Path.Combine(dir, name);
                if (File.Exists(path))
                {
                    string prev = Path.Combine(dir, Path.GetFileNameWithoutExtension(name) + ".prev" + Path.GetExtension(name));
                    // Losing last session's copy is no reason to lose this session's log.
                    try { File.Copy(path, prev, true); } catch (Exception) { }
                }
                writer = new StreamWriter(new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.ReadWrite), new UTF8Encoding(false));
                bytesWritten = 0;
                capped = false;
            }
            catch (Exception e)
            {
                writer = null;
                path = null;
                api.Logger.Warning("[F&F] Could not open the mod's log file, so it is off this session: {0}", e.Message);
                return;
            }

            api.Logger.EntryAdded += OnEntry;
            flushListener = api.Event.RegisterGameTickListener(OnFlushTick, 2000);
            if (cfg.HeartbeatSeconds > 0)
            {
                heartbeatListener = api.Event.RegisterGameTickListener(_ => Heartbeat?.Invoke(), Math.Max(10, Math.Min(86400, cfg.HeartbeatSeconds)) * 1000);
            }

            WriteHeader(api, modVersion);
            api.Event.SaveGameLoaded += OnSaveGameLoaded;
        }

        // The world is not loaded yet when the mod starts, so its line waits for it.
        private static void OnSaveGameLoaded()
        {
            if (sapi == null) return;
            gameDays = sapi.World?.Calendar?.TotalDays ?? gameDays;
            var sg = sapi.WorldManager?.SaveGame;
            Info(Cat.General, "World loaded: {0}, seed {1}, day {2:0.00}, playstyle {3}",
                sg?.WorldName ?? "?", sg?.Seed.ToString() ?? "?", gameDays, sg?.PlayStyle ?? "?");
        }

        public static void Stop()
        {
            if (sapi != null)
            {
                sapi.Logger.EntryAdded -= OnEntry;
                sapi.Event.SaveGameLoaded -= OnSaveGameLoaded;
                if (flushListener != 0) sapi.Event.UnregisterGameTickListener(flushListener);
                if (heartbeatListener != 0) sapi.Event.UnregisterGameTickListener(heartbeatListener);
            }
            flushListener = heartbeatListener = 0;
            lock (gate)
            {
                // Its own try, so a failing disk cannot skip the cleanup after it.
                try { FlushRepeats(true); } catch (Exception) { }
                try { writer?.Flush(); writer?.Dispose(); } catch (Exception) { }
                writer = null;
                repeats.Clear();
                lastState.Clear();
                auditOpen.Clear();
            }
            sapi = null;
            path = null;
            gameDays = 0;
        }

        /// <summary>Raised every <c>Logging.HeartbeatSeconds</c> on the main thread.</summary>
        public static event Action Heartbeat;

        private static void OnFlushTick(float dt)
        {
            gameDays = sapi?.World?.Calendar?.TotalDays ?? gameDays;
            lock (gate)
            {
                try { FlushRepeats(false); writer?.Flush(); }
                catch (Exception) { DropWriter(); }
            }
        }

        private static void WriteHeader(ICoreServerAPI api, string modVersion)
        {
            var sb = new StringBuilder();
            sb.AppendLine("=== Foundries & Frontiers " + modVersion + " on Vintage Story " + GameVersion.ShortGameVersion
                          + ", session started " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " ===");
            var mods = new List<string>();
            foreach (Mod m in api.ModLoader.Mods) mods.Add(m.Info.ModID + " " + m.Info.Version);
            sb.AppendLine("Mods (" + mods.Count + "): " + string.Join(", ", mods));
            var lv = new List<string>();
            foreach (Cat c in Enum.GetValues(typeof(Cat))) lv.Add(c + "=" + levels[(int)c]);
            sb.AppendLine("Levels: " + string.Join(" ", lv));
            sb.AppendLine("Config:");
            try { sb.AppendLine(JsonConvert.SerializeObject(FFConfig.Current, Formatting.Indented)); }
            catch (Exception e) { sb.AppendLine("(could not write the config: " + e.Message + ")"); }
            sb.AppendLine("=== log ===");
            lock (gate)
            {
                try { Raw(sb.ToString()); }
                catch (Exception) { DropWriter(); }
            }
        }

        // --- levels ------------------------------------------------------------------

        private static Level[] DefaultLevels()
        {
            var a = new Level[Enum.GetValues(typeof(Cat)).Length];
            for (int i = 0; i < a.Length; i++) a[i] = Level.Info;
            return a;
        }

        private static Level[] ReadLevels(ICoreServerAPI api, FFConfig.LoggingConfig cfg)
        {
            var a = DefaultLevels();
            // The test build: the decisions and the books in full, unless Levels says otherwise below.
            if (cfg != null && cfg.TestBuild)
                foreach (Cat c in new[] { Cat.Work, Cat.Ledger, Cat.Labour, Cat.Plan, Cat.Build, Cat.Trade, Cat.People })
                    a[(int)c] = Level.Verbose;
            if (cfg?.Levels == null) return a;
            foreach (var kv in cfg.Levels)
            {
                if (kv.Key == null) continue;
                if (!TryCat(kv.Key, out Cat c))
                {
                    api.Logger.Warning("[F&F] Logging.Levels names a category that does not exist: '{0}'. Ignored.", kv.Key);
                    continue;
                }
                if (!TryLevel(kv.Value, out Level l))
                {
                    api.Logger.Warning("[F&F] Logging.Levels.{0} is '{1}', not Off, Info or Verbose. Left at Info.", kv.Key, kv.Value);
                    continue;
                }
                a[(int)c] = l;
            }
            return a;
        }

        /// <summary>
        /// A category by name only. Enum.TryParse takes any number as well, and an
        /// undefined one indexed straight off the end of the levels array.
        /// </summary>
        public static bool TryCat(string word, out Cat c)
        {
            c = Cat.General;
            // Names only: TryParse also takes numbers and ORs comma lists together.
            if (string.IsNullOrWhiteSpace(word) || !char.IsLetter(word.Trim()[0]) || word.IndexOf(',') >= 0) return false;
            return Enum.TryParse(word.Trim(), true, out c) && Enum.IsDefined(typeof(Cat), c);
        }

        public static bool TryLevel(string word, out Level l)
        {
            l = Level.Info;
            // Names only: TryParse also takes numbers and ORs comma lists together.
            if (string.IsNullOrWhiteSpace(word) || !char.IsLetter(word.Trim()[0]) || word.IndexOf(',') >= 0) return false;
            return Enum.TryParse(word.Trim(), true, out l) && Enum.IsDefined(typeof(Level), l);
        }

        public static bool On(Cat c, Level l = Level.Info) => writer != null && levels[(int)c] >= l;

        /// <summary>Changes one category's level for the rest of the session (/ff log level).</summary>
        public static void SetLevel(Cat c, Level l) => levels[(int)c] = l;

        public static Level LevelOf(Cat c) => levels[(int)c];

        // --- writing -----------------------------------------------------------------

        public static void Info(Cat c, string format, params object[] args) => Write(c, Level.Info, Format(format, args));

        public static void Verbose(Cat c, string format, params object[] args)
        {
            if (!On(c, Level.Verbose)) return;
            Write(c, Level.Verbose, Format(format, args));
        }

        /// <summary>Always written, whatever the level, and to the game's log as a warning too.</summary>
        public static void Warn(Cat c, string format, params object[] args)
        {
            string msg = Format(format, args);
            ToGameLog(EnumLogType.Warning, msg);
            Write(c, Level.Info, "WARNING " + msg, force: true);
        }

        /// <summary>
        /// A village's own event: to the file, to the village's day log, and to the game's
        /// log as a notification (verbose ones as a verbose debug line), as before.
        /// </summary>
        public static void Village(Village v, Cat c, string format, params object[] args)
            => VillageAt(v, c, Level.Info, format, args);

        public static void VillageVerbose(Village v, Cat c, string format, params object[] args)
            => VillageAt(v, c, Level.Verbose, format, args);

        private static void VillageAt(Village v, Cat c, Level l, string format, object[] args)
        {
            // Main thread, so the calendar can be read here. The day log is kept even with
            // the file off, when nothing else would move the clock on.
            gameDays = sapi?.World?.Calendar?.TotalDays ?? gameDays;
            string msg = Format(format, args);
            ToGameLog(l == Level.Info ? EnumLogType.Notification : EnumLogType.VerboseDebug, msg);
            // A category turned off is off in the day log as well; Verbose lines are kept
            // there at Info, because the reasons are what the day log is for.
            if (v != null && levels[(int)c] != Level.Off) AppendDayLog(v, c, msg);
            Write(c, l, msg);
        }

        private static readonly Dictionary<string, (string key, string text)> auditOpen = new Dictionary<string, (string, string)>();

        /// <summary>
        /// A self-check result for a test build (VillageRegistry.Audit). A problem is written
        /// once when it appears or changes, always, as a warning starting AUDIT, and once more
        /// when it clears (pass null). The day log gets it too.
        /// </summary>
        /// <param name="key">
        /// What identifies the problem, compared instead of the text: which sites, which
        /// trades. Text with a day count or an amount in it changes every hour, and compared
        /// whole would be written every hour. Defaults to the text.
        /// </param>
        public static void Audit(Village v, string check, string problem, string key = null)
        {
            if (v == null || check == null) return;
            string k = v.Id + "|" + check;
            key = problem == null ? null : key ?? problem;
            string was;
            lock (gate)
            {
                bool open = auditOpen.TryGetValue(k, out var had);
                was = open ? had.text : null;
                if ((open ? had.key : null) == key) return;
                if (problem == null) auditOpen.Remove(k); else auditOpen[k] = (key, problem);
            }
            string msg = problem != null
                ? "AUDIT " + v.Name + " (#" + v.Id + ") " + check + ": " + problem
                : "AUDIT " + v.Name + " (#" + v.Id + ") " + check + " cleared (was: " + was + ")";
            gameDays = sapi?.World?.Calendar?.TotalDays ?? gameDays;
            if (problem != null) ToGameLog(EnumLogType.Warning, msg);
            AppendDayLog(v, Cat.General, msg);
            Write(Cat.General, Level.Info, problem != null ? "WARNING " + msg : msg, force: true);
        }

        /// <summary>Open audit problems for a village, for the heartbeat.</summary>
        public static int AuditOpenCount(Village v)
        {
            if (v == null) return 0;
            string pre = v.Id + "|";
            int n = 0;
            lock (gate) { foreach (string k in auditOpen.Keys) if (k.StartsWith(pre, StringComparison.Ordinal)) n++; }
            return n;
        }

        /// <summary>A note the player drops into the log, for "something odd happened here".</summary>
        /// <returns>Whether it reached the file.</returns>
        public static bool Mark(string who, string where, string text)
        {
            // Stamped to the millisecond, so two marks with the same note are two lines.
            bool wrote = Write(Cat.Mark, Level.Info, "----- MARK " + DateTime.Now.ToString("HH:mm:ss.fff") + " by " + who
                                                     + " at " + where + ": " + text + " -----", force: true);
            lock (gate) { try { writer?.Flush(); } catch (Exception) { } }
            return wrote;
        }

        // --- once per change ---------------------------------------------------------

        private static readonly Dictionary<string, string> lastState = new Dictionary<string, string>();

        /// <summary>
        /// A village line that is only written when <paramref name="state"/> differs from
        /// the last one under the same key, so a condition that holds for a fortnight is
        /// one line in the day log rather than fourteen. Pass null to forget the state.
        /// </summary>
        public static void VillageOnChange(Village v, Cat c, string key, string state, string format, params object[] args)
        {
            if (v == null) return;
            string k = v.Id + "|" + key;
            lock (gate)
            {
                if (state == null) { lastState.Remove(k); return; }
                if (lastState.TryGetValue(k, out string was) && was == state) return;
                lastState[k] = state;
            }
            VillageAt(v, c, Level.Info, format, args);
        }

        private static void ToGameLog(EnumLogType type, string msg)
        {
            ICoreServerAPI api = sapi;
            if (api == null) return;
            forwarding = true;
            // As an argument, not the format: a message with a brace in it must not be read
            // as a format string a second time.
            try { api.Logger.Log(type, "[F&F] {0}", msg); }
            finally { forwarding = false; }
        }

        // The game raises EntryAdded with no guard, so anything thrown here would come out
        // of every Logger call in the process, the engine's and other mods' included.
        private static void OnEntry(EnumLogType type, string format, object[] args)
        {
            try { OnEntryUnguarded(type, format, args); }
            catch (Exception) { }
        }

        private static void OnEntryUnguarded(EnumLogType type, string format, object[] args)
        {
            if (forwarding || writer == null || format == null) return;
            bool ours = format.Contains("[F&F]");
            bool isError = type == EnumLogType.Error || type == EnumLogType.Fatal;
            if (!ours)
            {
                // Someone else's error is ours too when it is our code on the stack.
                if (!isError) return;
                string full = Format(format, args);
                if (full.IndexOf("FoundriesFrontiers", StringComparison.OrdinalIgnoreCase) < 0
                    && full.IndexOf("foundriesfrontiers", StringComparison.OrdinalIgnoreCase) < 0) return;
                Write(Cat.General, Level.Info, type.ToString().ToUpperInvariant() + " " + full, force: true);
                return;
            }

            string msg = Format(format, args).Replace("[F&F] ", "").Replace("[F&F]", "");
            switch (type)
            {
                case EnumLogType.Warning:
                case EnumLogType.Error:
                case EnumLogType.Fatal:
                    Write(Cat.General, Level.Info, type.ToString().ToUpperInvariant() + " " + msg, force: true);
                    break;
                case EnumLogType.Debug:
                case EnumLogType.VerboseDebug:
                case EnumLogType.Audit:
                    Write(Cat.General, Level.Verbose, msg);
                    break;
                default:
                    Write(Cat.General, Level.Info, msg);
                    break;
            }
        }

        private static bool Write(Cat c, Level l, string msg, bool force = false)
        {
            if (writer == null) return false;
            if (!force && levels[(int)c] < l) return false;

            lock (gate)
            {
                try { return WriteLocked(c, msg, force); }
                catch (Exception)
                {
                    DropWriter();
                    return false;
                }
            }
        }

        /// <summary>
        /// A disk that will not take a line will not take the next one either, so the file
        /// is shut and logging to it stops for the session. Called under the lock.
        /// </summary>
        private static void DropWriter()
        {
            try { writer?.Dispose(); } catch (Exception) { }
            writer = null;
        }

        private static bool WriteLocked(Cat c, string msg, bool force)
        {
            {
                if (writer == null) return false;
                // Repeats are keyed on the text and category; the count goes out when the
                // window closes (OnFlushTick) so the first copy is never delayed.
                string key = (int)c + "|" + msg;
                DateTime now = DateTime.Now;
                if (repeats.TryGetValue(key, out Repeat r) && (now - r.First).TotalSeconds < FFConfig.Current.Logging.RepeatWindowSeconds)
                {
                    r.Count++;
                    return false;
                }
                if (r != null) WriteRepeat(key, r);
                repeats[key] = new Repeat { First = now, Count = 0, Cat = c, Forced = force };
                return Line(c, msg, now, force);
            }
        }

        private static void FlushRepeats(bool all)
        {
            if (repeats.Count == 0) return;
            DateTime now = DateTime.Now;
            double window = FFConfig.Current.Logging.RepeatWindowSeconds;
            List<string> done = null;
            foreach (var kv in repeats)
            {
                if (!all && (now - kv.Value.First).TotalSeconds < window) continue;
                (done ??= new List<string>()).Add(kv.Key);
            }
            if (done == null) return;
            foreach (string key in done)
            {
                WriteRepeat(key, repeats[key]);
                repeats.Remove(key);
            }
        }

        private static void WriteRepeat(string key, Repeat r)
        {
            if (r.Count <= 0) return;
            string msg = key.Substring(key.IndexOf('|') + 1);
            Line(r.Cat, "(repeated " + r.Count + " more time(s) in "
                        + FFConfig.Current.Logging.RepeatWindowSeconds + "s) " + msg, DateTime.Now, r.Forced);
        }

        private static bool Line(Cat c, string msg, DateTime now, bool force = false)
        {
            double d = gameDays;
            int day = (int)d;
            double hours = (d - day) * 24.0;
            int hh = (int)hours, mm = (int)((hours - hh) * 60);
            return Raw(now.ToString("HH:mm:ss") + " d" + day + " " + hh.ToString("00") + ":" + mm.ToString("00")
                + " [" + c + "] " + msg + "\n", force);
        }

        /// <summary>Room kept past the cap for warnings, errors and marks.</summary>
        private const long ForcedReserve = 2L * 1024 * 1024;

        private static bool Raw(string text, bool force = false)
        {
            if (writer == null) return false;
            long max = (long)Math.Max(1, FFConfig.Current.Logging.MaxFileMB) * 1024 * 1024;
            if (bytesWritten + text.Length > max && !capped)
            {
                capped = true;
                writer.Write("=== the log reached Logging.MaxFileMB (" + FFConfig.Current.Logging.MaxFileMB
                             + " MB). Only warnings, errors and marks from here on this session ===\n");
                writer.Flush();
            }
            if (capped && (!force || bytesWritten + text.Length > max + ForcedReserve)) return false;
            writer.Write(text);
            bytesWritten += text.Length;
            return true;
        }

        private static string Format(string format, object[] args)
        {
            if (format == null) return "";
            if (args == null || args.Length == 0) return format;
            try { return string.Format(format, args); }
            catch (FormatException) { return format + " | " + string.Join(", ", args); }
        }

        // --- the day log -------------------------------------------------------------

        private static void AppendDayLog(Village v, Cat c, string msg)
        {
            int cap = Math.Max(20, FFConfig.Current.Logging.DayLogLines);
            double d = gameDays;
            int day = (int)d;
            double hours = (d - day) * 24.0;
            int hh = (int)hours, mm = (int)((hours - hh) * 60);
            string line = "d" + day + " " + hh.ToString("00") + ":" + mm.ToString("00") + " [" + c + "] " + msg;
            lock (gate)
            {
                v.DayLog ??= new List<string>();
                v.DayLog.Add(line);
                if (v.DayLog.Count > cap) v.DayLog.RemoveRange(0, v.DayLog.Count - cap);
            }
        }

        /// <summary>
        /// The village's day log entries for the last <paramref name="days"/> in-game days,
        /// optionally only one category. A copy, so the caller can read it at leisure.
        /// </summary>
        public static List<string> DayLogOf(Village v, int days, Cat? only)
        {
            var result = new List<string>();
            if (v?.DayLog == null) return result;
            // The live calendar: the cached clock is only moved on while the file is open.
            double now = sapi?.World?.Calendar?.TotalDays ?? gameDays;
            int from = (int)now - Math.Max(0, days - 1);
            string tag = only.HasValue ? "[" + only.Value + "]" : null;
            lock (gate)
            {
                foreach (string line in v.DayLog)
                {
                    if (line == null || line.Length < 2 || line[0] != 'd') continue;
                    int sp = line.IndexOf(' ');
                    if (sp < 2 || !int.TryParse(line.Substring(1, sp - 1), out int day)) continue;
                    if (day < from) continue;
                    if (tag != null && line.IndexOf(tag, StringComparison.Ordinal) < 0) continue;
                    result.Add(line);
                }
            }
            return result;
        }
    }
}
