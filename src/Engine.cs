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
        /// <summary>Launcher qui a démarré ce programme, sinon celui qui l'a installé, ou null.</summary>
        public string Family;
        /// <summary>Dossier de jeux où il est rangé, ou null.</summary>
        public GamePlace Place;
        /// <summary>Protégé seulement à cause de son dossier.</summary>
        public bool ByPlace;
        /// <summary>Au moins un de ses processus est un jeu, quoi que dise la règle : « Appli » ne peut pas être choisi.</summary>
        public bool Game;
        /// <summary>Où il se trouve, quand son nom ne suffit pas à le désigner (Catalog.IsVague) ; sinon null.</summary>
        public string File;
        /// <summary>Fichier d'une appli ou d'un launcher ouvert, tel que Windows le nomme : sert seulement à montrer son icône. Toujours null pour un jeu.</summary>
        public string Program;
        /// <summary>Résultat de la règle sur une appli ordinaire ouverte ; null si rien n'a été tenté.</summary>
        public ApplyResult? Applied;
        /// <summary>Appli ouverte par un launcher verrouillé : elle est tenue à ses cœurs.</summary>
        public bool Held;
        /// <summary>Appli réglée : cœurs relus dans Windows, un par processus ; 0 si illisible.</summary>
        public List<ulong> Masks = new List<ulong>();
        public DateTime ReadAt;
        /// <summary>Partie en cours quand Masks a été lu, ou null si aucun jeu réglé n'était ouvert.</summary>
        public Playing Playing;
        /// <summary>Démarrage du plus ancien processus du groupe.</summary>
        public DateTime Started;
    }

    public enum LauncherState
    {
        Closed, Applied, Denied, Overridden, UsedByOtherGame,
        /// <summary>Ouvert, mais c'est un jeu pour ProcessLight, qui ne l'ouvre donc pas pour le régler.</summary>
        IsGame
    }

    public sealed class LauncherStatus
    {
        public LauncherState State;
        /// <summary>Jeu pour lequel le launcher est réglé, quand ce n'est pas celui-ci ; null si ce jeu n'a plus de règle.</summary>
        public string OtherGame;
        /// <summary>Cœurs auxquels un verrou constaté tient tout ce launcher ; 0 sinon.</summary>
        public ulong Held;
        /// <summary>Le fichier de lancement a ouvert ce launcher sans obtenir le verrou : le numéro qu'il a noté (LaunchTrace.LockRefusal). Gardé après sa fermeture, tant que rien de plus récent n'est arrivé. Sinon null.</summary>
        public int? LockRefusal;
        /// <summary>Le verrou a été demandé alors que ce launcher était déjà ouvert : le verrou ne se pose qu'à l'ouverture.</summary>
        public bool OpenedBefore;
        /// <summary>Il est sûr que ce launcher n'a pas le verrou : ouvert sous les yeux de ProcessLight, et dans aucun groupe.</summary>
        public bool Unlocked;
        /// <summary>Le jeu tournait déjà quand le launcher a été réglé : il faut le relancer.</summary>
        public bool GameIsOlder;
        /// <summary>Un processus du jeu a démarré sous nos yeux sans venir du launcher réglé.</summary>
        public bool GameFromElsewhere;
        /// <summary>Cœurs du launcher relus dans Windows, un par processus ; 0 si illisible, vide s'il est fermé.</summary>
        public List<ulong> Masks = new List<ulong>();
        public DateTime ReadAt;
        /// <summary>Le verrou se pose à l'ouverture : il faut que le launcher soit fermé. S'il réclame les droits administrateur, il ne l'aura jamais.</summary>
        public bool CanOpen { get { return Masks.Count == 0 && LockRefusal != Proof.NeedsAdmin; } }
    }

    /// <summary>Les jeux réglés ouverts en ce moment, et ce qu'ils laissent aux applis qui leur cèdent la place (Rule.Yields).</summary>
    public sealed class Playing
    {
        /// <summary>« Counter-Strike 2 », ou « Counter-Strike 2 et Escape from Tarkov ».</summary>
        public string Games;
        /// <summary>Cœurs décochés dans la règle de chacun de ces jeux ; 0 s'il n'y en a pas.</summary>
        public ulong Free;
    }

    /// <summary>Un programme que plus aucune règle ne vise, et ce que Windows a répondu quand on lui a rendu ses cœurs.</summary>
    public sealed class Returned
    {
        public ProcInfo Program;
        /// <summary>Ses cœurs d'origine sont inconnus : tous lui ont été rendus.</summary>
        public bool Unknown;
        public ApplyResult Result;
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
            public long AppliedAt;
            public ApplyResult Result;
            public int Drifts;
            public DateTime RetryAt;
            /// <summary>Windows a refusé qu'on lui rende ses cœurs : prochain essai.</summary>
            public DateTime ReturnAt;
        }

        /// <summary>Un programme ouvert, et la règle qui le vise.</summary>
        private sealed class Target
        {
            public ProcInfo P;
            /// <summary>À quel titre on le règle : appli ou launcher.</summary>
            public Kind Kind;
            public ProgramEntry Entry;
            public Rule Rule;
            /// <summary>Clé du launcher (Rule.LauncherKey), ou null pour une appli.</summary>
            public string Launcher;
            public ulong Mask;
            /// <summary>Noté à ce passage : ses cœurs étaient ceux de Before.</summary>
            public bool Fresh;
            public ulong Before;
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
            /// <summary>Ouverture du launcher d'où tout est parti.</summary>
            public long Root;
        }

        private const int MaxDrifts = 3;
        private static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(30);
        private long[] lastBusy, lastTotal;

        /// <summary>Charge de chaque thread du processeur en %, tous programmes confondus ; null au premier passage.</summary>
        public double[] CoreLoad { get; private set; }

        public readonly Steam Steam;
        /// <summary>Dossiers où les launchers installent leurs jeux.</summary>
        public readonly GameFolders Folders;
        /// <summary>Groupes Windows où entrent les launchers verrouillés.</summary>
        public readonly LockGroups Locks;
        /// <summary>Où sont les launchers sur ce PC.</summary>
        public readonly LauncherFiles Files;

        private readonly object gate = new object();
        private readonly RuleStore store;
        private readonly Topology topology;
        private readonly int session;
        private readonly int self;
        private readonly Originals originals;
        /// <summary>Avant cette date, on n'a pas pu voir qui démarrait quoi.</summary>
        private readonly long born = DateTime.UtcNow.ToFileTimeUtc();
        /// <summary>Programmes ouverts au passage précédent, reliés à leurs parents.</summary>
        private List<ProcInfo> last = new List<ProcInfo>();
        private long lastAt;
        private Dictionary<string, long> lastCpu = new Dictionary<string, long>();
        private long lastTime;
        private readonly Dictionary<string, Tracked> tracked = new Dictionary<string, Tracked>();
        private readonly Dictionary<int, string> steamNames = new Dictionary<int, string>();
        /// <summary>Jeux vus sans leur verrou au passage d'avant. Il en faut deux pour le dire : un programme peut se fermer entre la liste des programmes et celle des groupes.</summary>
        private readonly Dictionary<string, string> doubted = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private Dictionary<string, LauncherStatus> launchers = new Dictionary<string, LauncherStatus>();
        private Dictionary<string, Heir> heirs = new Dictionary<string, Heir>();
        /// <summary>Dernière partie notée pour chaque jeu.</summary>
        private readonly Dictionary<string, string> noted = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private List<Returned> returned = new List<Returned>();
        /// <summary>Jeux Steam démarrés par autre chose que leur fichier de lancement : l'heure du lancement noté, et ce programme.</summary>
        private readonly Dictionary<string, KeyValuePair<DateTime, string>> elsewhere = new Dictionary<string, KeyValuePair<DateTime, string>>(StringComparer.OrdinalIgnoreCase);

        /// <summary>Un launcher réglé est ouvert et son jeu pas encore : c'est le moment de regarder plus souvent.</summary>
        public bool AwaitingGame { get; private set; }

        /// <summary>ProcessLight se ferme : plus personne ne rendrait leurs cœurs aux applis qui cèdent la place.</summary>
        private bool leaving;

        /// <summary>Des programmes ouverts ont encore les cœurs d'une règle : il faudra les leur rendre si elle disparaît.</summary>
        public bool HasOriginals { get { return originals.Any; } }
        /// <summary>Lesquels, par nom de fichier.</summary>
        public List<string> Held { get { lock (gate) return originals.Programs; } }
        /// <summary>Notes des cœurs d'origine illisibles et mises de côté ici, ou null.</summary>
        public string OriginalsAside { get { return originals.RecoveredFrom; } }
        /// <summary>Pourquoi les cœurs d'origine n'ont pas pu être notés sur le disque, ou null.</summary>
        public string OriginalsError { get { return originals.LastError; } }
        /// <summary>Ce qui empêche de noter les cœurs qu'un jeu a reçus de son launcher, ou null.</summary>
        public string HeritageError { get; private set; }
        public string HeritageGame { get; private set; }

        /// <param name="steam">Null : aucun Steam.</param>
        /// <param name="others">Jeux déclarés par les autres launchers, ou null.</param>
        /// <param name="files">Null : ne connaît que les launchers vus ouverts.</param>
        public Engine(RuleStore store, Topology topology, Steam steam = null, OtherLibraries others = null, LauncherFiles files = null)
        {
            this.store = store;
            this.topology = topology;
            Steam = steam ?? new Steam(null);
            Folders = new GameFolders(Steam, others);
            Locks = new LockGroups(store.LockGroup);
            Files = files ?? new LauncherFiles(store);
            originals = new Originals(store.DataDirectory);
            using (Process me = Process.GetCurrentProcess()) { session = me.SessionId; self = me.Id; }
        }

        /// <summary>État du launcher pour cette règle, au dernier passage.</summary>
        public LauncherStatus LauncherOf(string exe)
        {
            lock (gate) { LauncherStatus s; return launchers.TryGetValue(exe, out s) ? s : null; }
        }

        /// <summary>Fichier du launcher de cette règle : celui que l'utilisateur a choisi, sinon celui qui est ouvert, sinon celui que ProcessLight trouve sur ce PC ; null s'il est introuvable.</summary>
        public string LauncherFile(Rule rule)
        {
            if (!string.IsNullOrEmpty(rule.LauncherPath)) return rule.LauncherPath;
            string open;
            lock (gate) open = FirstOpen(rule, last.Where(p => Visible(p) && rule.Launches(p)));
            return open ?? Files.Find(rule.Launcher);
        }

        /// <summary>Ce fichier est rangé avec les jeux, et ce n'est pas un logiciel connu : ProcessLight ne l'ouvrirait pas.</summary>
        public bool IsGameFile(string file)
        {
            if (Catalog.IsSoftware(Path.GetFileName(file))) return false;
            string folder = NtPath.Of(Path.GetDirectoryName(file));
            lock (gate) return folder != null && Folders.Find(folder + Path.GetFileName(file), 0) != null;
        }

        /// <summary>Un launcher ouvre souvent d'autres programmes à lui : ses assistants connus ne comptent pas, et c'est le premier ouvert des autres qu'il faudra rouvrir.</summary>
        private static string FirstOpen(Rule rule, IEnumerable<ProcInfo> opened) { return opened.Where(p => p.Path != null && Catalog.Family(rule.Launcher).Opens(p.Name)).OrderBy(p => p.CreateTime).Select(p => NtPath.ToDos(p.Path)).FirstOrDefault(f => f != null); }

        /// <summary>Dernier démarrage noté pour cette règle (RuleStore.LastTrace), complété par ce qu'on a vu du jeu depuis.</summary>
        public LaunchTrace TraceOf(Rule rule)
        {
            LaunchTrace trace = store.LastTrace(rule);
            KeyValuePair<DateTime, string> seen;
            lock (gate) if (trace != null && rule.UsesSteam && elsewhere.TryGetValue(rule.Exe, out seen) && seen.Key == trace.When) trace.Elsewhere = seen.Value;
            return trace;
        }

        /// <summary>Tous les processus du dernier passage, Windows et anticheats compris.</summary>
        /// <param name="at">Quand Windows les a donnés (Stopwatch.GetTimestamp).</param>
        public List<ProcInfo> Open(out long at) { lock (gate) { at = lastAt; return last; } }

        public List<ProgramEntry> Tick()
        {
            lock (gate)
            {
                List<ProcInfo> all = ProcessScanner.Snapshot();
                lastAt = Stopwatch.GetTimestamp();
                ProcessScanner.Link(all, last);
                last = all;
                Dictionary<string, ProgramEntry> entries = Describe(all);
                ApplyRules(all, entries);
                MeasureCores();
                return entries.Values.ToList();
            }
        }

        /// <summary>
        /// Supprime ces règles et rend les cœurs dans le même passage, sans qu'un autre s'intercale :
        /// « back » est ce que Windows vient de répondre pour les applis et les launchers qu'elles visaient.
        /// </summary>
        public List<ProgramEntry> Delete(IEnumerable<string> exes, out List<Returned> back)
        {
            lock (gate)
            {
                List<Rule> gone = exes.Select(store.Get).Where(r => r != null).ToList();
                store.Delete(gone.Select(r => r.Exe));
                List<ProgramEntry> latest = Tick();
                originals.Rewrite();
                back = returned.Where(b => b.Result != ApplyResult.Gone && gone.Any(r => r.Protected ? r.Launches(b.Program) : r.Exe.Equals(b.Program.Name, StringComparison.OrdinalIgnoreCase) && r.Covers(b.Program))).ToList();
                return latest;
            }
        }

        /// <summary>
        /// À appeler avant de fermer ProcessLight : les applis qui cédaient la place à un jeu retrouvent leurs cœurs tout de suite.
        /// Les autres règles, elles, restent en place.
        /// </summary>
        public void Leave()
        {
            lock (gate)
            {
                leaving = true;
                if (originals.Any && store.All().Any(r => r.Yields)) Tick();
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

        /// <summary>Retrouve le dossier de chaque programme, une seule fois par programme ouvert. Rien n'est demandé sur Windows ni sur les anticheats.</summary>
        private void Locate(List<ProcInfo> all, int steamApp)
        {
            bool someNew = false;
            foreach (ProcInfo p in all.Where(p => Visible(p) && p.Path == null && !Catalog.IsUntouchable(p.Name)))
            {
                p.Path = ProcessScanner.PathOf(p);
                someNew |= p.Path != null;
            }
            Folders.Refresh(someNew);
            foreach (ProcInfo p in all) p.Place = Folders.Find(p.Path, steamApp);
        }

        private Dictionary<string, ProgramEntry> Describe(List<ProcInfo> all)
        {
            HashSet<int> windows = ProcessScanner.PidsWithWindow();
            int steamApp = Steam.RunningAppId();
            Locate(all, steamApp);

            long now = Stopwatch.GetTimestamp();
            double elapsed = lastTime == 0 ? 0 : (now - lastTime) * 1e7 / Stopwatch.Frequency; // en unités de 100 ns
            lastTime = now;
            var cpu = new Dictionary<string, long>();
            var entries = new Dictionary<string, ProgramEntry>(StringComparer.OrdinalIgnoreCase);

            foreach (ProcInfo p in all.Where(Visible))
            {
                Rule rule = store.Get(p.Name);
                bool homonym = rule != null && !rule.Covers(p);
                Classification c = Catalog.Classify(p, homonym ? null : rule, steamApp != 0);
                p.Kind = c.Kind;
                p.ByPlace = c.ByPlace;
                p.Game = c.Game;
                if (c.Kind == Kind.Untouchable || homonym) continue; // un autre « Launcher.exe » que celui de la règle : rien à montrer ici

                ProgramEntry e;
                bool first = !entries.TryGetValue(p.Name, out e);
                if (first) entries[p.Name] = e = new ProgramEntry { Exe = p.Name, Title = Catalog.TitleFor(p.Name), Kind = c.Kind, ByPlace = c.ByPlace };
                // Un seul processus douteux suffit à protéger le groupe.
                if (c.Kind == Kind.Protected) { e.ByPlace = c.ByPlace && (e.ByPlace || e.Kind != Kind.Protected); e.Kind = Kind.Protected; }
                else if (e.Kind == Kind.Launcher) e.Kind = c.Kind;
                e.Locked = c.Locked && (first || e.Locked);
                e.Game |= c.Game;
                e.Place = GamePlace.Common(e.Place, p.Place);
                if (e.File == null && p.Path != null && c.Kind != Kind.Launcher && Catalog.IsVague(p.Name)) e.File = NtPath.ToDos(p.Path);
                e.Program = e.Program ?? p.Path;
                DateTime started = DateTime.FromFileTime(p.CreateTime);
                if (e.Count == 0 || started < e.Started) e.Started = started;
                e.Count++;
                e.HasWindow |= windows.Contains(p.Pid);
                e.Family = e.Family ?? c.Family;

                long before;
                string id = Id(p);
                cpu[id] = p.CpuTime;
                if (elapsed > 0 && lastCpu.TryGetValue(id, out before))
                    e.Cpu += Math.Max(0, p.CpuTime - before) * 100.0 / elapsed / Environment.ProcessorCount;
            }
            lastCpu = cpu;
            foreach (ProgramEntry e in entries.Values)
            {
                Name(e, steamApp);
                if (e.Game || e.Kind == Kind.Protected) e.Program = null;
            }
            foreach (ProcInfo p in all.Where(p => Visible(p) && (p.Kind == Kind.Normal || p.Kind == Kind.Protected)))
            {
                ProgramEntry e;
                if (!entries.TryGetValue(p.Name, out e)) continue;
                p.Kind = e.Kind;
                p.ByPlace = e.ByPlace;
            }
            return entries;
        }

        /// <summary>Numéro Steam et nom : ceux du dossier d'abord, puis ceux qu'on connaît déjà, puis ceux du jeu que Steam dit ouvert.</summary>
        private void Name(ProgramEntry e, int steamApp)
        {
            Rule rule = store.Get(e.Exe);
            KnownGame known = Catalog.FindGame(e.Exe);
            bool running = e.Family == "steam" && steamApp != 0 && e.HasWindow;
            int placed = e.Place == null ? 0 : e.Place.AppId, ruled = rule == null ? 0 : rule.AppId;
            e.AppId = placed != 0 ? placed : known != null ? known.AppId : ruled != 0 ? ruled : running ? steamApp : 0;
            if (rule != null) e.Title = rule.Title;
            else if (known == null) e.Title = (e.Place == null ? null : e.Place.Title) ?? (running && placed == 0 ? SteamName(steamApp) : null) ?? e.Title;
            if (e.Place != null) e.Family = e.Family ?? e.Place.Family;
        }

        // ---- Application ----

        private void ApplyRules(List<ProcInfo> all, Dictionary<string, ProgramEntry> entries)
        {
            List<Rule> rules = store.All().Where(r => !store.Outdated(r)).ToList();
            // Un launcher n'a qu'un réglage à la fois : celui du jeu choisi en dernier.
            var owners = new Dictionary<string, Rule>(StringComparer.OrdinalIgnoreCase);
            foreach (Rule r in rules.Where(r => r.LauncherKey != null).OrderBy(r => r.Updated)) owners[r.LauncherKey] = r;
            // Sauf s'il est verrouillé : il garde alors jusqu'à sa fermeture les cœurs du jeu dont on a pris le raccourci.
            Locks.Refresh(rules.Where(r => r.Locks && r.LauncherKey != null).Select(r => topology.Clamp(r.MaskValue)).Distinct().ToList());
            var held = new Dictionary<string, ulong>(StringComparer.OrdinalIgnoreCase);
            foreach (string key in owners.Keys.ToList())
            {
                List<ulong> masks = all.Where(p => Visible(p) && owners[key].Launches(p)).Select(Locks.MaskOf).Distinct().ToList();
                held[key] = masks.Count == 1 ? masks[0] : 0; // un seul processus dehors, et le jeu pourrait venir de lui
                owners[key] = rules.Where(r => r.Locks && held[key] != 0 && key.Equals(r.LauncherKey, StringComparison.OrdinalIgnoreCase) && topology.Clamp(r.MaskValue) == held[key]).OrderBy(r => r.Updated).LastOrDefault() ?? owners[key];
            }

            bool yielding = rules.Any(r => r.Yields); // sinon, rien de tout ça n'est cherché
            Playing playing = yielding ? PlayingNow(all, rules) : null;
            foreach (ProgramEntry e in entries.Values) e.Playing = playing;
            ulong free = playing == null || leaving ? 0 : playing.Free;
            var targets = new List<Target>();
            var alive = new HashSet<string>();
            returned = new List<Returned>();
            foreach (ProcInfo p in all.Where(Visible).OrderBy(p => p.CreateTime)) // un programme passe avant ceux qu'il a démarrés
            {
                if (p.Kind == Kind.Untouchable) continue;
                alive.Add(Id(p));

                Rule own = store.Get(p.Name);
                if (own != null && !own.Covers(p)) own = null;
                Rule owner = owners.Values.Where(r => r.Launches(p)).OrderBy(r => string.IsNullOrEmpty(r.LauncherPath) ? 0 : 1).FirstOrDefault();
                Rule rule = owner ?? (own != null && !own.Protected && !store.Outdated(own) ? own : null);
                bool follows = yielding && rule == null && own == null && (rule = Leader(p)) != null;
                bool idle = rule != null && rule.Yields && free == 0;
                if (idle) rule = null;
                // Un launcher choisi par l'utilisateur, si c'est un logiciel connu rangé avec les jeux, est réglé quand même ; une règle d'appli ne vaut pas pour un launcher.
                Kind kind = owner != null && p.ByPlace && !p.Game ? Kind.Normal : p.Kind;
                ProgramEntry e;
                entries.TryGetValue(p.Name, out e);
                if (rule == null)
                {
                    GiveBack(p, own);
                    if (idle && !follows) ShowIdle(p, e);
                }
                else if (!p.Game && (owner != null || follows || kind == Kind.Normal) && Affinity.Allowed(p.Name, kind, p.Path))
                    targets.Add(new Target { P = p, Kind = kind, Entry = follows ? null : e, Rule = rule, Launcher = owner == null ? null : owner.LauncherKey, Mask = rule.Yields ? free : topology.Clamp(rule.MaskValue) });
                else tracked.Remove(Id(p));
            }
            NoteOriginals(targets);

            var results = new Dictionary<string, List<Tracked>>(StringComparer.OrdinalIgnoreCase);
            foreach (Target target in targets)
            {
                Tracked t = ApplyOnce(target);
                t.Launcher = target.Launcher;
                if (t.Result == ApplyResult.Gone) continue;
                if (target.Launcher != null)
                {
                    List<Tracked> list;
                    if (!results.TryGetValue(target.Launcher, out list)) results[target.Launcher] = list = new List<Tracked>();
                    list.Add(t);
                }
                else if (target.Entry != null)
                {
                    ProgramEntry e = target.Entry;
                    e.Masks.Add(t.Real);
                    e.ReadAt = DateTime.Now;
                    e.Held |= Locks.MaskOf(target.P) != 0;
                    if (!e.Applied.HasValue || t.Result != ApplyResult.Applied) e.Applied = t.Result;
                }
            }
            originals.Keep(all); // après NoteOriginals : un programme fermé entre-temps renseigne encore sur ceux qu'il a démarrés
            originals.Save();
            foreach (string gone in tracked.Keys.Where(k => !alive.Contains(k)).ToList()) tracked.Remove(gone);
            FollowHeirs(all);

            bool awaiting = false;
            HeritageError = null;
            launchers = new Dictionary<string, LauncherStatus>(StringComparer.OrdinalIgnoreCase);
            foreach (Rule r in rules.Where(r => r.LauncherKey != null))
            {
                var status = new LauncherStatus();
                List<ProcInfo> game = all.Where(p => Visible(p) && p.Name.Equals(r.Exe, StringComparison.OrdinalIgnoreCase)).ToList();
                Rule owner = owners[r.LauncherKey];
                List<Tracked> done;
                if (results.TryGetValue(r.LauncherKey, out done)) { status.Masks = done.Select(d => d.Real).ToList(); status.ReadAt = DateTime.Now; }
                ulong wanted = topology.Clamp(r.MaskValue), owned = topology.Clamp(owner.MaskValue);
                status.Held = held[r.LauncherKey];
                List<ProcInfo> opened = all.Where(p => Visible(p) && r.Launches(p)).ToList();
                if (string.IsNullOrEmpty(r.LauncherPath) && opened.Count > 0) Files.Note(r.Launcher, FirstOpen(r, opened)); // une fois fermé, on saura le rouvrir
                LaunchTrace shortcut = r.Locks ? store.LastLaunch(r.Exe) : null; // le raccourci pris en dernier
                if (shortcut != null && status.Held == 0)
                {
                    status.LockRefusal = done != null ? RefusalOf(shortcut, opened.Select(p => p.CreateTime)) : LastWord(r, shortcut) ? shortcut.LockRefusal : null;
                    status.OpenedBefore = opened.Any(p => Locks.MaskOf(p) == 0 && IsBefore(p.CreateTime, shortcut));
                    status.Unlocked = opened.Any(p => Locks.MaskOf(p) == 0 && p.CreateTime > Locks.Since(wanted));
                }
                if (status.Held != 0 && status.Held != wanted) { status.State = LauncherState.UsedByOtherGame; status.OtherGame = status.Held == owned && owner.Locks ? owner.Title : null; }
                else if (done == null && opened.Any(p => p.Game))
                {
                    status.State = status.Held == 0 ? LauncherState.IsGame : LauncherState.Applied;
                    if (status.Held != 0) { status.Masks.Add(status.Held); status.ReadAt = DateTime.Now; } // relu dans le groupe, sans l'ouvrir
                }
                else if (done == null && r.Locks) status.State = LauncherState.Closed; // son raccourci le prendra pour lui
                else if (owned != wanted) { status.State = LauncherState.UsedByOtherGame; status.OtherGame = owner.Title; }
                else if (done == null) status.State = LauncherState.Closed;
                else if (done.Any(d => d.Result == ApplyResult.Denied)) status.State = LauncherState.Denied;
                else if (done.Any(d => d.Result == ApplyResult.Overridden)) status.State = LauncherState.Overridden;
                else
                {
                    status.State = LauncherState.Applied;
                    long since = done.Max(d => d.AppliedAt);
                    status.GameIsOlder = game.Any(p => p.CreateTime < since);
                }
                status.GameFromElsewhere = game.Any(p => p.CreateTime > born && Locks.MaskOf(p) == 0 && HeirOf(p, r) == null);
                launchers[r.Exe] = status;
                NoteHeritage(r, game, shortcut, status.Held == wanted ? opened.Min(p => p.CreateTime) : 0);
                awaiting |= done != null && game.Count == 0;
            }
            AwaitingGame = awaiting;
            foreach (Rule r in rules.Where(r => r.UsesSteam)) FindStarter(r, all.Where(p => Visible(p) && p.Name.Equals(r.Exe, StringComparison.OrdinalIgnoreCase)).ToList());
        }

        /// <summary>
        /// Un jeu Steam ouvert juste après un lancement noté peut venir d'ailleurs. Retenu une fois vu : le jeu fermé, ce lancement ne prouve toujours rien.
        /// </summary>
        private void FindStarter(Rule rule, List<ProcInfo> game)
        {
            LaunchTrace trace = game.Count == 0 ? null : store.LastTrace(rule);
            if (trace == null) return;
            string starter = game.Where(p => trace.Covers(DateTime.FromFileTime(p.CreateTime))).Select(trace.StarterOf).FirstOrDefault(s => s != null);
            if (starter != null) elsewhere[rule.Exe] = new KeyValuePair<DateTime, string>(trace.When, starter);
        }

        // ---- Applis qui cèdent la place au jeu ----

        /// <summary>
        /// Les jeux ouverts, et les cœurs que leurs règles leur interdisent. Un jeu sans règle prend tous les cœurs et n'en laisse aucun :
        /// il ne compte pas, sinon le moindre logiciel rangé avec les jeux empêcherait de céder la place aux autres.
        /// </summary>
        private Playing PlayingNow(List<ProcInfo> all, List<Rule> rules)
        {
            List<Rule> open = rules.Where(r => r.Protected && all.Any(p => Visible(p) && p.Name.Equals(r.Exe, StringComparison.OrdinalIgnoreCase) && r.Covers(p))).ToList();
            if (open.Count == 0) return null;
            ulong taken = 0;
            foreach (Rule r in open) taken |= topology.Clamp(r.MaskValue);
            return new Playing { Games = string.Join(" et ", open.Select(r => r.Title)), Free = topology.All & ~taken };
        }

        /// <summary>
        /// Règle de l'appli qui a ouvert ce programme alors qu'elle cédait la place, ou null. Il est né avec les cœurs réduits de cette appli :
        /// sans ça, il les garderait après la partie.
        /// </summary>
        private Rule Leader(ProcInfo p)
        {
            ProcInfo ancestor = p.Parent;
            for (int depth = 0; depth < 32 && ancestor != null; depth++, ancestor = ancestor.Parent)
            {
                Rule rule = store.Get(ancestor.Name);
                if (rule == null || !rule.Covers(ancestor)) continue;
                Tracked t;
                return rule.Yields && (originals.Of(p) != null || (tracked.TryGetValue(Id(ancestor), out t) && t.AppliedAt != 0 && t.AppliedAt <= p.CreateTime)) ? rule : null;
            }
            return null;
        }

        /// <summary>Entre deux parties, relit les cœurs de cette appli : on voit qu'elle a bien retrouvé les siens.</summary>
        private void ShowIdle(ProcInfo p, ProgramEntry e)
        {
            ulong real;
            if (e == null || p.Game || p.Kind != Kind.Normal || !Affinity.Allowed(p.Name, p.Kind, p.Path) || Affinity.Read(p, p.Kind, out real) == ApplyResult.Gone) return;
            e.Masks.Add(real);
            e.ReadAt = DateTime.Now;
            if (originals.Of(p) != null) e.Applied = ApplyResult.Denied; // GiveBack n'y est pas arrivé
        }

        // ---- Cœurs d'origine ----

        /// <summary>
        /// Note les cœurs des programmes qu'on va régler pour la première fois. Écrit sur le disque avant le premier changement :
        /// même coupé juste après, ProcessLight saura les rendre.
        /// </summary>
        private void NoteOriginals(List<Target> targets)
        {
            foreach (Target t in targets)
            {
                Tracked tried;
                if (originals.Of(t.P) != null || (tracked.TryGetValue(Id(t.P), out tried) && tried.Mask == t.Mask)) continue; // déjà refusé avec ces cœurs : on ne réessaiera pas
                if (Affinity.Read(t.P, t.Kind, out t.Before) != ApplyResult.Applied) continue;
                originals.Add(t.P, OriginalOf(t), t.Mask);
                t.Fresh = true;
            }
            // Seulement maintenant : un programme qui vient de naître a les anciens cœurs de son parent, pas les nouveaux.
            foreach (Target t in targets)
            {
                Originals.Note note = originals.Of(t.P);
                if (note != null) originals.Aim(note, t.Mask);
            }
            originals.Save();
        }

        /// <summary>Cœurs que ce programme aurait sans ProcessLight ; 0 si on ne peut pas le savoir.</summary>
        private ulong OriginalOf(Target t)
        {
            if (Locks.MaskOf(t.P) != 0) return 0; // les cœurs du verrou : on ne pourra lui en rendre d'autres qu'une fois rouvert
            // Démarré par un programme déjà réglé : il est né avec les cœurs de la règle.
            ProcInfo ancestor = t.P.Parent;
            for (int depth = 0; depth < 32 && ancestor != null; depth++, ancestor = ancestor.Parent)
            {
                Originals.Note note = originals.Of(ancestor);
                if (note != null && note.AppliedMask == t.Before) return note.OriginalMask;
            }
            if (t.Before != t.Mask) return t.Before;
            // Il a déjà les cœurs demandés. Si la règle a été créée sous nos yeux alors qu'il était ouvert, ce sont les siens.
            // Sinon, une version qui ne notait rien a pu les mettre.
            bool openBefore = DateTime.FromFileTimeUtc(t.P.CreateTime).Ticks < t.Rule.Updated && DateTime.FromFileTimeUtc(born).Ticks < t.Rule.Updated;
            return openBefore ? t.Before : 0;
        }

        /// <summary>Plus aucune règle ne vise ce programme : s'il a été réglé par ProcessLight, il retrouve ses cœurs, ou tous s'ils sont inconnus.</summary>
        private void GiveBack(ProcInfo p, Rule own)
        {
            string id = Id(p);
            Originals.Note note = originals.Of(p);
            Tracked t;
            tracked.TryGetValue(id, out t);
            if (t != null && DateTime.UtcNow < t.ReturnAt) return;
            tracked.Remove(id);
            // Sans note, un programme qui a pourtant les cœurs de la règle les tient d'un raccourci, parce que Windows refusait.
            if (note == null && (t == null || t.Result != ApplyResult.Applied)) return;
            if (p.Game || (own != null && own.Protected))
            {
                // L'utilisateur dit maintenant que c'est un jeu protégé, ou une version d'avant l'a réglé comme une appli : on ne l'ouvre plus, même pour ça.
                if (note != null) originals.Protect(note);
                return;
            }
            if (note != null && note.Protected && p.Kind == Kind.Protected) return;

            // Sans sa règle, le programme peut être classé autrement : on le rend au titre auquel on l'a réglé.
            Kind kind = Catalog.FamilyOf(p.Name, p.Path) != null ? Kind.Launcher : Kind.Normal;
            if (!Affinity.Allowed(p.Name, kind, p.Path)) return;
            ulong ignored, original = note == null ? 0 : note.OriginalMask;
            ApplyResult result = Affinity.Apply(p, kind, topology.Clamp(original), out ignored);
            returned.Add(new Returned { Program = p, Unknown = original == 0, Result = result });
            if (result != ApplyResult.Denied) originals.Remove(p);
            else if (note != null) tracked[id] = new Tracked { Result = result, ReturnAt = DateTime.UtcNow + RetryDelay };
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
                    Heir opener = heir ?? ParentOf(p, byPid, next); // un launcher en ouvre souvent un autre : c'est l'ouverture du premier qui compte
                    if (t.Result == ApplyResult.Applied) heir = new Heir { Pid = p.Pid, Created = p.CreateTime, Launcher = t.Launcher, IsLauncher = true, Mask = t.Real, Since = t.AppliedAt, Root = opener == null ? p.CreateTime : opener.Root };
                    else if (t.Result != ApplyResult.Gone) heir = null;
                }
                else
                {
                    if (heir != null && heir.IsLauncher) heir = null; // plus réglé
                    Heir parent = heir != null ? null : ParentOf(p, byPid, next);
                    if (parent != null && p.CreateTime >= parent.Since) heir = new Heir { Pid = p.Pid, Created = p.CreateTime, Launcher = parent.Launcher, Mask = parent.Mask, Since = p.CreateTime, Root = parent.Root };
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

        /// <summary>Pourquoi ce raccourci, qui a ouvert ce launcher, n'a pas obtenu le verrou ; null s'il l'a obtenu, ou si le launcher a été ouvert autrement.</summary>
        private static int? RefusalOf(LaunchTrace shortcut, IEnumerable<long> opened) { return opened.Any(t => shortcut.Covers(DateTime.FromFileTime(t))) ? shortcut.LockRefusal : null; }

        /// <summary>Ce programme était déjà ouvert quand le raccourci a été pris. La marge est celle de LaunchTrace.Covers.</summary>
        private static bool IsBefore(long created, LaunchTrace shortcut) { return DateTime.FromFileTime(created) < shortcut.When.AddSeconds(-5); }

        /// <summary>Rien de plus récent que ce raccourci : ni changement de la règle, ni partie notée.</summary>
        private bool LastWord(Rule rule, LaunchTrace shortcut)
        {
            LaunchTrace game = store.LastTrace(rule);
            return shortcut.When.ToUniversalTime().Ticks > rule.Updated && (game == null || game.When < shortcut.When);
        }

        /// <summary>
        /// Note une seule fois par partie les cœurs que le jeu a reçus de son launcher. Dans un groupe verrouillé, c'est Windows qui le dit ;
        /// sinon, c'est le lien vu entre le launcher et lui. Né hors du groupe où il devait être, il n'a pas le verrou, et c'est noté aussi.
        /// </summary>
        /// <param name="shortcut">Le raccourci pris en dernier, si la règle verrouille ; sinon null.</param>
        /// <param name="held">Ouverture du launcher, s'il est verrouillé sur ces cœurs ; sinon 0.</param>
        private void NoteHeritage(Rule rule, List<ProcInfo> game, LaunchTrace shortcut, long held)
        {
            if (game.Count == 0) { doubted.Remove(rule.Exe); return; }
            ProcInfo first = game.OrderBy(p => p.CreateTime).First();
            string before;
            if (noted.TryGetValue(rule.Exe, out before) && before == Id(first)) return;

            ulong mask = 0;
            var free = new List<Heir>();
            string word = RuleStore.LockTaken;
            foreach (ProcInfo p in game)
            {
                Heir heir = HeirOf(p, rule);
                ulong locked = Locks.MaskOf(p), seen = locked != 0 ? locked : heir == null ? 0 : heir.Mask;
                if (seen == 0)
                {
                    word = rule.Locks ? WhyOutside(rule, p, shortcut, held) : null;
                    if (word == null) return;
                    mask = 0; free.Clear();
                    break;
                }
                if (mask != 0 && seen != mask) return;
                mask = seen;
                if (locked == 0) free.Add(heir);
            }
            if (free.Count > 0) word = rule.Locks ? WhyFree(rule, free, shortcut) : null;
            if (rule.Locks && word != RuleStore.LockTaken && !(doubted.TryGetValue(rule.Exe, out before) && before == Id(first))) { doubted[rule.Exe] = Id(first); return; }
            try { store.NoteHeritage(rule.Exe, mask, DateTime.FromFileTime(first.CreateTime), word); noted[rule.Exe] = Id(first); }
            catch (Exception e)
            {
                if (!Disk.Refused(e)) throw;
                HeritageGame = rule.Title;
                HeritageError = e.Message; // on réessaiera au prochain passage
            }
        }

        /// <summary>Ce qu'on sait du verrou d'un jeu venu de son launcher, mais qui n'est dans aucun groupe connu.</summary>
        /// <returns>Null s'il est sûr qu'il n'en a pas, et qu'il n'y a rien à expliquer : le launcher a été ouvert sans le raccourci.</returns>
        private string WhyFree(Rule rule, List<Heir> free, LaunchTrace shortcut)
        {
            int? refusal = shortcut == null ? null : RefusalOf(shortcut, free.Select(h => h.Root));
            if (refusal.HasValue) return RuleStore.LockMissed + " " + refusal;
            bool taken = shortcut != null && shortcut.Locked && free.Any(h => shortcut.Covers(DateTime.FromFileTime(h.Root)));
            if (taken || free.Any(h => h.Root < Locks.Since(topology.Clamp(rule.MaskValue)))) return RuleStore.LockUnseen;
            return shortcut != null && free.Any(h => IsBefore(h.Root, shortcut) && !IsBefore(h.Created, shortcut)) ? RuleStore.LockLate : null;
        }

        /// <summary>
        /// Pourquoi ce jeu, qui n'est dans aucun groupe et que son launcher n'a pas démarré sous nos yeux, n'a pas le verrou.
        /// Sûr seulement si son launcher a été verrouillé, ou refusé, depuis que ProcessLight lit les groupes : tout ce qu'un groupe démarre y reste.
        /// </summary>
        /// <returns>Null si on ne peut rien en dire.</returns>
        private string WhyOutside(Rule rule, ProcInfo game, LaunchTrace shortcut, long held)
        {
            if (Locks.LastError != null) return null;
            bool after = shortcut != null && shortcut.When.ToFileTime() > Locks.Since(topology.Clamp(rule.MaskValue)) && !IsBefore(game.CreateTime, shortcut);
            if (after && held == 0 && shortcut.LockRefusal.HasValue) return RuleStore.LockMissed + " " + shortcut.LockRefusal;
            if (!(after && shortcut.Locked) && (held == 0 || game.CreateTime < held)) return null;
            return RuleStore.LockOutside + (game.Parent == null ? "" : " " + game.Parent.Name);
        }

        /// <summary>
        /// Règle le programme, puis relit ses cœurs réels à chaque passage. S'ils ont changé, on les remet trois fois ;
        /// ensuite on le signale et on ne réessaie que de temps en temps. Si Windows refuse, on n'insiste pas.
        /// </summary>
        private Tracked ApplyOnce(Target target)
        {
            ProcInfo p = target.P;
            Kind kind = target.Kind;
            ulong mask = target.Mask;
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
            // Sans note, on ne saurait pas revenir en arrière : on ne change rien.
            ulong previous;
            ApplyResult result = originals.Of(p) != null ? Affinity.Apply(p, kind, mask, out previous) : ApplyResult.Denied;
            if (t == null) t = new Tracked();
            if (t.Mask != mask) t.Drifts = 0;
            t.ReturnAt = DateTime.MinValue;
            // Refusé, mais peut-être lisible : on montre ses vrais cœurs, et un raccourci a pu lui donner les bons.
            ApplyResult reread = Affinity.Read(p, kind, out t.Real);
            if (reread == ApplyResult.Gone) result = reread;
            if (target.Fresh && result == ApplyResult.Denied && t.Real == target.Before) originals.Remove(p); // rien n'a changé, rien à rendre
            if (result == ApplyResult.Denied && reread == ApplyResult.Applied && t.Real == mask) result = ApplyResult.Applied;
            t.Mask = mask;
            t.Result = result;
            t.AppliedAt = DateTime.UtcNow.ToFileTimeUtc();
            tracked[Id(p)] = t;
            return t;
        }
        private bool Visible(ProcInfo p) { return p.SessionId == session && p.Pid != self && p.Name.Length > 0; }
        private static string Id(ProcInfo p) { return p.Id; }

        private string SteamName(int appId)
        {
            string name;
            if (!steamNames.TryGetValue(appId, out name)) steamNames[appId] = name = Steam.NameOf(appId);
            return name;
        }
    }
}
