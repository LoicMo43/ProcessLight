using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;

namespace ProcessLight
{
    /// <summary>Un programme de la liste, tous ses processus regroupés.</summary>
    public sealed class ProgramEntry
    {
        public string Exe;
        public string Title;
        public Kind Kind;
        public bool Locked;
        public int AppId;
        public int Count;
        public bool HasWindow;
        public double Cpu;
        /// <summary>Launcher qui a démarré ce programme, ou null.</summary>
        public string Family;
        /// <summary>Résultat de la règle sur une appli ordinaire ouverte ; null si rien n'a été tenté.</summary>
        public ApplyResult? Applied;
        /// <summary>Appli réglée : cœurs relus dans Windows, un par processus ; 0 si illisible.</summary>
        public List<ulong> Masks = new List<ulong>();
        public DateTime ReadAt;
        /// <summary>Démarrage du plus ancien processus du groupe.</summary>
        public DateTime Started;
    }

    public enum LauncherState { Closed, Applied, Denied, Overridden, UsedByOtherGame }

    public sealed class LauncherStatus
    {
        public LauncherState State;
        /// <summary>Jeu pour lequel le launcher est réglé, quand ce n'est pas celui-ci.</summary>
        public string OtherGame;
        /// <summary>Le jeu tournait déjà quand le launcher a été réglé : il faut le relancer.</summary>
        public bool GameIsOlder;
        /// <summary>Un processus du jeu a démarré sous nos yeux sans venir du launcher réglé.</summary>
        public bool GameFromElsewhere;
        /// <summary>Cœurs du launcher relus dans Windows, un par processus ; 0 si illisible, vide s'il est fermé.</summary>
        public List<ulong> Masks = new List<ulong>();
        public DateTime ReadAt;
    }

    /// <summary>Regarde ce qui est ouvert et applique les règles des applis ordinaires et des launchers.</summary>
    public sealed class Engine
    {
        private sealed class Tracked
        {
            /// <summary>Clé du launcher (Rule.LauncherKey), ou null pour une appli.</summary>
            public string Launcher;
            public ulong Mask;
            /// <summary>Cœurs relus au dernier passage ; 0 si illisible.</summary>
            public ulong Real;
            public ulong Original;
            public long AppliedAt;
            public ApplyResult Result;
            public int Drifts;
            public DateTime RetryAt;
        }

        /// <summary>Processus qui transmet les cœurs d'un launcher réglé : le launcher lui-même, puis tout ce qu'il démarre.</summary>
        private sealed class Heir
        {
            public int Pid;
            public long Created;
            public string Launcher;
            public bool IsLauncher;
            public ulong Mask;
            /// <summary>Ce qu'il a démarré avant cette date n'a pas reçu ces cœurs.</summary>
            public long Since;
        }

        private const int MaxDrifts = 3;
        private static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(30);
        private long[] lastBusy, lastTotal;

        /// <summary>Charge de chaque thread du processeur en %, tous programmes confondus ; null au premier passage.</summary>
        public double[] CoreLoad { get; private set; }

        private readonly object gate = new object();
        private readonly RuleStore store;
        private readonly Topology topology;
        private readonly int session;
        private readonly int self;
        /// <summary>Avant cette date, on n'a pas pu voir qui démarrait quoi.</summary>
        private readonly long born = DateTime.UtcNow.ToFileTimeUtc();
        /// <summary>Programmes ouverts au passage précédent, reliés à leurs parents.</summary>
        private List<ProcInfo> last = new List<ProcInfo>();
        private Dictionary<string, long> lastCpu = new Dictionary<string, long>();
        private long lastTime;
        private readonly Dictionary<string, Tracked> tracked = new Dictionary<string, Tracked>();
        private readonly Dictionary<int, string> steamNames = new Dictionary<int, string>();
        private Dictionary<string, LauncherStatus> launchers = new Dictionary<string, LauncherStatus>();
        private Dictionary<string, Heir> heirs = new Dictionary<string, Heir>();
        /// <summary>Dernière partie notée pour chaque jeu.</summary>
        private readonly Dictionary<string, string> noted = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        /// <summary>Un launcher réglé est ouvert et son jeu pas encore : c'est le moment de regarder plus souvent.</summary>
        public bool AwaitingGame { get; private set; }

        public Engine(RuleStore store, Topology topology)
        {
            this.store = store;
            this.topology = topology;
            using (Process me = Process.GetCurrentProcess()) { session = me.SessionId; self = me.Id; }
        }

        /// <summary>État du launcher pour cette règle, au dernier passage.</summary>
        public LauncherStatus LauncherOf(string exe)
        {
            lock (gate) { LauncherStatus s; return launchers.TryGetValue(exe, out s) ? s : null; }
        }

        public List<ProgramEntry> Tick()
        {
            lock (gate)
            {
                List<ProcInfo> all = ProcessScanner.Snapshot();
                ProcessScanner.Link(all, last);
                last = all;
                Dictionary<string, ProgramEntry> entries = Describe(all);
                ApplyRules(all, entries);
                MeasureCores();
                return entries.Values.ToList();
            }
        }

        private void MeasureCores()
        {
            long[] busy, total;
            ProcessScanner.CpuTimes(out busy, out total);
            if (lastBusy != null)
            {
                var load = new double[busy.Length];
                for (int i = 0; i < load.Length; i++) load[i] = total[i] > lastTotal[i] ? Math.Max(0, 100.0 * (busy[i] - lastBusy[i]) / (total[i] - lastTotal[i])) : 0;
                CoreLoad = load;
            }
            lastBusy = busy; lastTotal = total;
        }

        // ---- Lecture ----

        private Dictionary<string, ProgramEntry> Describe(List<ProcInfo> all)
        {
            HashSet<int> windows = ProcessScanner.PidsWithWindow();
            int steamApp = Steam.RunningAppId();

            long now = Stopwatch.GetTimestamp();
            double elapsed = lastTime == 0 ? 0 : (now - lastTime) * 1e7 / Stopwatch.Frequency; // en unités de 100 ns
            lastTime = now;
            var cpu = new Dictionary<string, long>();
            var entries = new Dictionary<string, ProgramEntry>(StringComparer.OrdinalIgnoreCase);

            foreach (ProcInfo p in all.Where(Visible))
            {
                Rule rule = store.Get(p.Name);
                Classification c = Catalog.Classify(p, rule, steamApp != 0);
                if (c.Kind == Kind.Untouchable) continue;

                ProgramEntry e;
                if (!entries.TryGetValue(p.Name, out e))
                {
                    e = new ProgramEntry { Exe = p.Name, Title = Catalog.TitleFor(p.Name), Kind = c.Kind, Locked = c.Locked };
                    entries[p.Name] = e;
                }
                if (c.Kind == Kind.Protected) e.Kind = Kind.Protected; // un seul processus douteux suffit à protéger le groupe
                DateTime started = DateTime.FromFileTime(p.CreateTime);
                if (e.Count == 0 || started < e.Started) e.Started = started;
                e.Count++;
                e.HasWindow |= windows.Contains(p.Pid);
                e.Family = e.Family ?? c.Family;

                KnownGame known = Catalog.FindGame(p.Name);
                if (known != null) e.AppId = known.AppId;
                else if (rule != null && rule.AppId != 0) e.AppId = rule.AppId;
                else if (c.Family == "steam" && steamApp != 0 && e.HasWindow)
                {
                    e.AppId = steamApp;
                    e.Title = SteamName(steamApp) ?? e.Title;
                }
                if (rule != null) e.Title = rule.Title;

                long before;
                string id = Id(p);
                cpu[id] = p.CpuTime;
                if (elapsed > 0 && lastCpu.TryGetValue(id, out before))
                    e.Cpu += Math.Max(0, p.CpuTime - before) * 100.0 / elapsed / Environment.ProcessorCount;
            }
            lastCpu = cpu;
            return entries;
        }

        // ---- Application ----

        private void ApplyRules(List<ProcInfo> all, Dictionary<string, ProgramEntry> entries)
        {
            List<Rule> rules = store.All().Where(r => !store.Outdated(r)).ToList();
            // Un launcher n'a qu'un réglage à la fois : celui du jeu choisi en dernier.
            var owners = new Dictionary<string, Rule>(StringComparer.OrdinalIgnoreCase);
            foreach (Rule r in rules.Where(r => r.LauncherKey != null).OrderBy(r => r.Updated)) owners[r.LauncherKey] = r;

            var results = new Dictionary<string, List<Tracked>>(StringComparer.OrdinalIgnoreCase);
            var alive = new HashSet<string>();
            foreach (ProcInfo p in all.Where(Visible))
            {
                ProgramEntry e;
                if (!entries.TryGetValue(p.Name, out e)) continue;
                string id = Id(p), key = Rule.KeyFor(p.Name);
                alive.Add(id);

                Rule own = store.Get(p.Name), owner;
                if (!owners.TryGetValue(key, out owner)) owners.TryGetValue(Rule.KeyForFile(p.Name), out owner);
                Rule rule = owner ?? (own != null && !own.Protected && !store.Outdated(own) ? own : null);

                Tracked t;
                if (!Affinity.Allowed(p.Name, e.Kind)) { tracked.Remove(id); continue; }
                if (rule == null)
                {
                    // Plus de règle : on rend les cœurs d'origine.
                    ulong ignored;
                    if (tracked.TryGetValue(id, out t) && (t.Result == ApplyResult.Applied || t.Result == ApplyResult.Overridden) && t.Original != 0) Affinity.Apply(p, e.Kind, t.Original, out ignored);
                    tracked.Remove(id);
                    continue;
                }
                t = ApplyOnce(p, e.Kind, topology.Clamp(rule.MaskValue));
                t.Launcher = owner == null ? null : owner.LauncherKey;
                if (t.Result == ApplyResult.Gone) continue;
                if (owner != null)
                {
                    List<Tracked> list;
                    if (!results.TryGetValue(owner.LauncherKey, out list)) results[owner.LauncherKey] = list = new List<Tracked>();
                    list.Add(t);
                }
                else
                {
                    e.Masks.Add(t.Real);
                    e.ReadAt = DateTime.Now;
                    if (!e.Applied.HasValue || t.Result != ApplyResult.Applied) e.Applied = t.Result;
                }
            }
            foreach (string gone in tracked.Keys.Where(k => !alive.Contains(k)).ToList()) tracked.Remove(gone);
            FollowHeirs(all);

            bool awaiting = false;
            launchers = new Dictionary<string, LauncherStatus>(StringComparer.OrdinalIgnoreCase);
            foreach (Rule r in rules.Where(r => r.LauncherKey != null))
            {
                var status = new LauncherStatus();
                List<ProcInfo> game = all.Where(p => Visible(p) && p.Name.Equals(r.Exe, StringComparison.OrdinalIgnoreCase)).ToList();
                Rule owner = owners[r.LauncherKey];
                List<Tracked> done;
                if (results.TryGetValue(r.LauncherKey, out done)) { status.Masks = done.Select(d => d.Real).ToList(); status.ReadAt = DateTime.Now; }
                if (owner != r && topology.Clamp(owner.MaskValue) != topology.Clamp(r.MaskValue)) { status.State = LauncherState.UsedByOtherGame; status.OtherGame = owner.Title; }
                else if (done == null) status.State = LauncherState.Closed;
                else if (done.Any(d => d.Result == ApplyResult.Denied)) status.State = LauncherState.Denied;
                else if (done.Any(d => d.Result == ApplyResult.Overridden)) status.State = LauncherState.Overridden;
                else
                {
                    status.State = LauncherState.Applied;
                    long since = done.Max(d => d.AppliedAt);
                    status.GameIsOlder = game.Any(p => p.CreateTime < since);
                }
                status.GameFromElsewhere = game.Any(p => p.CreateTime > born && HeirOf(p, r) == null);
                launchers[r.Exe] = status;
                NoteHeritage(r, game);
                awaiting |= done != null && game.Count == 0;
            }
            AwaitingGame = awaiting;
        }

        // ---- Héritage ----

        /// <summary>
        /// Suit ce que les launchers réglés démarrent, d'après la liste des processus uniquement. Un launcher peut se fermer
        /// dès que le jeu démarre : on se souvient de lui le temps de reconnaître ses enfants.
        /// </summary>
        private void FollowHeirs(List<ProcInfo> all)
        {
            if (heirs.Count == 0 && !tracked.Values.Any(k => k.Launcher != null)) return;
            var byPid = new Dictionary<int, ProcInfo>();
            foreach (ProcInfo p in all) byPid[p.Pid] = p;

            var next = new Dictionary<string, Heir>();
            foreach (ProcInfo p in all.Where(Visible).OrderBy(p => p.CreateTime))
            {
                string id = Id(p);
                Heir heir;
                Tracked t;
                heirs.TryGetValue(id, out heir);
                if (tracked.TryGetValue(id, out t) && t.Launcher != null)
                {
                    if (t.Result == ApplyResult.Applied) heir = new Heir { Pid = p.Pid, Created = p.CreateTime, Launcher = t.Launcher, IsLauncher = true, Mask = t.Real, Since = t.AppliedAt };
                    else if (t.Result != ApplyResult.Gone) heir = null;
                }
                else
                {
                    if (heir != null && heir.IsLauncher) heir = null; // plus réglé
                    Heir parent = heir != null ? null : ParentOf(p, byPid, next);
                    if (parent != null && p.CreateTime >= parent.Since) heir = new Heir { Pid = p.Pid, Created = p.CreateTime, Launcher = parent.Launcher, Mask = parent.Mask, Since = p.CreateTime };
                }
                if (heir != null) next[id] = heir;
            }
            heirs = next;
        }

        private Heir ParentOf(ProcInfo p, Dictionary<int, ProcInfo> byPid, Dictionary<string, Heir> current)
        {
            ProcInfo alive;
            Heir heir;
            // Un parent plus récent que l'enfant est un numéro de processus réutilisé, pas un vrai parent.
            if (byPid.TryGetValue(p.ParentPid, out alive) && alive.CreateTime <= p.CreateTime) return current.TryGetValue(Id(alive), out heir) ? heir : null;
            return heirs.Values.FirstOrDefault(h => h.Pid == p.ParentPid && h.Created <= p.CreateTime); // fermé depuis le passage précédent
        }

        private Heir HeirOf(ProcInfo p, Rule rule) { Heir heir; return heirs.TryGetValue(Id(p), out heir) && heir.Launcher == rule.LauncherKey ? heir : null; }

        /// <summary>Note une seule fois par partie les cœurs que le jeu a reçus de son launcher.</summary>
        private void NoteHeritage(Rule rule, List<ProcInfo> game)
        {
            if (game.Count == 0) return;
            ulong mask = 0;
            foreach (ProcInfo p in game)
            {
                Heir heir = HeirOf(p, rule);
                if (heir == null || (mask != 0 && heir.Mask != mask)) return;
                mask = heir.Mask;
            }
            ProcInfo first = game.OrderBy(p => p.CreateTime).First();
            string before;
            if (noted.TryGetValue(rule.Exe, out before) && before == Id(first)) return;
            try { store.NoteHeritage(rule.Exe, mask, DateTime.FromFileTime(first.CreateTime)); noted[rule.Exe] = Id(first); }
            catch (IOException) { } // on réessaiera au prochain passage
            catch (UnauthorizedAccessException) { }
        }

        /// <summary>
        /// Règle le programme, puis relit ses cœurs réels à chaque passage. S'ils ont changé, on les remet trois fois ;
        /// ensuite on le signale et on ne réessaie que de temps en temps. Si Windows refuse, on n'insiste pas.
        /// </summary>
        private Tracked ApplyOnce(ProcInfo p, Kind kind, ulong mask)
        {
            Tracked t;
            if (tracked.TryGetValue(Id(p), out t) && t.Mask == mask)
            {
                ApplyResult read = Affinity.Read(p, kind, out t.Real);
                if (read != ApplyResult.Applied) { t.Result = read; return t; }
                if (t.Real == mask) { t.Result = ApplyResult.Applied; return t; }
                if (t.Result == ApplyResult.Denied) return t;
                if (++t.Drifts > MaxDrifts)
                {
                    t.Result = ApplyResult.Overridden;
                    if (DateTime.UtcNow < t.RetryAt) return t;
                    t.RetryAt = DateTime.UtcNow + RetryDelay;
                    ulong unused;
                    Affinity.Apply(p, kind, mask, out unused); // jugé au prochain passage
                    return t;
                }
            }
            ulong previous;
            ApplyResult result = Affinity.Apply(p, kind, mask, out previous);
            if (t == null) t = new Tracked { Original = previous };
            if (t.Mask != mask) t.Drifts = 0;
            // Refusé, mais peut-être lisible : on montre ses vrais cœurs, et un raccourci a pu lui donner les bons.
            ApplyResult reread = Affinity.Read(p, kind, out t.Real);
            if (result == ApplyResult.Denied && reread == ApplyResult.Applied && t.Real == mask) result = ApplyResult.Applied;
            t.Mask = mask;
            t.Result = result;
            t.AppliedAt = DateTime.UtcNow.ToFileTimeUtc();
            tracked[Id(p)] = t;
            return t;
        }
        private bool Visible(ProcInfo p) { return p.SessionId == session && p.Pid != self && p.Name.Length > 0; }
        private static string Id(ProcInfo p) { return p.Pid + ":" + p.CreateTime; }

        private string SteamName(int appId)
        {
            string name;
            if (!steamNames.TryGetValue(appId, out name)) steamNames[appId] = name = Steam.NameOf(appId);
            return name;
        }
    }
}
