using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Web.Script.Serialization;

namespace ProcessLight
{
    public sealed class Rule
    {
        public string Exe { get; set; }
        public string Title { get; set; }
        public bool Protected { get; set; }
        /// <summary>Masque des threads autorisés, en hexadécimal.</summary>
        public string Mask { get; set; }
        /// <summary>Numéro Steam du jeu, 0 si inconnu.</summary>
        public int AppId { get; set; }
        /// <summary>Launcher connu (Catalog.Families) qui démarre ce jeu, ou null pour Steam.</summary>
        public string Launcher { get; set; }
        /// <summary>Launcher choisi à la main quand il n'est pas dans la liste.</summary>
        public string LauncherPath { get; set; }
        /// <summary>Où se trouve ce programme quand son nom ne suffit pas à le désigner, comme « Launcher.exe » ; sinon null.</summary>
        public string File { get; set; }
        /// <summary>Nombre de threads du processeur au moment du choix ; 0 si inconnu.</summary>
        public int Threads { get; set; }
        /// <summary>Date du dernier choix : départage deux jeux qui partagent un launcher.</summary>
        public long Updated { get; set; }
        /// <summary>L'utilisateur veut que Windows empêche ce jeu de reprendre les cœurs décochés. À lire par Locks.</summary>
        public bool CoreLock { get; set; }
        /// <summary>L'utilisateur veut que cette appli ne soit limitée que pendant une partie, aux cœurs que le jeu laisse libres. À lire par Yields.</summary>
        public bool OnlyInGame { get; set; }

        /// <summary>Ce que ProcessLight doit régler pour que le jeu hérite de ses cœurs ; null si rien (appli, Steam, Riot).</summary>
        [ScriptIgnore]
        public string LauncherKey
        {
            get
            {
                if (!Protected) return null;
                // « Launcher.exe » ne désigne aucun programme en particulier : c'est alors le fichier choisi qui compte.
                if (!string.IsNullOrEmpty(LauncherPath)) return KeyForFile(Catalog.IsVague(Path.GetFileName(LauncherPath)) ? LauncherPath : Path.GetFileName(LauncherPath));
                LauncherFamily family = Catalog.Family(Launcher);
                return family != null && family.Adjustable ? "famille:" + family.Id : null;
            }
        }

        /// <summary>Nom du launcher à montrer, ou null pour Steam et les applis.</summary>
        [ScriptIgnore]
        public string LauncherName
        {
            get
            {
                if (!string.IsNullOrEmpty(LauncherPath)) return Path.GetFileNameWithoutExtension(LauncherPath);
                LauncherFamily family = Catalog.Family(Launcher);
                return family == null ? Launcher : family.Name;
            }
        }

        /// <summary>ProcessLight a le droit de régler ce fichier comme launcher de ce jeu.</summary>
        public static bool AcceptsLauncher(string game, string launcher)
        {
            LauncherFamily family = Catalog.FamilyOf(launcher);
            return launcher.Length > 0 && !launcher.Equals(game, StringComparison.OrdinalIgnoreCase) && !Catalog.IsUntouchable(launcher)
                && Catalog.FindGame(launcher) == null && (family == null || family.Adjustable);
        }

        public Rule Copy() { return (Rule)MemberwiseClone(); }

        private static string KeyForFile(string file) { return "fichier:" + file; }

        /// <summary>Ce programme ouvert, qui a le même nom, est bien celui de cette règle.</summary>
        public bool Covers(ProcInfo p)
        {
            if (p.Path == null || !Catalog.IsVague(p.Name)) return true;
            return string.IsNullOrEmpty(File) ? Catalog.FamilyOf(p.Name, p.Path) == null : NtPath.Same(p.Path, File);
        }

        /// <summary>Ce programme ouvert est le launcher que cette règle fait régler.</summary>
        public bool Launches(ProcInfo p)
        {
            if (!Protected) return false;
            if (string.IsNullOrEmpty(LauncherPath))
            {
                LauncherFamily family = Catalog.FamilyOf(p.Name, p.Path);
                return family != null && family.Adjustable && family.Id == Launcher;
            }
            return p.Name.Equals(Path.GetFileName(LauncherPath), StringComparison.OrdinalIgnoreCase) && (p.Path == null || !Catalog.IsVague(p.Name) || NtPath.Same(p.Path, LauncherPath));
        }

        [ScriptIgnore]
        public bool UsesSteam { get { return Protected && string.IsNullOrEmpty(Launcher) && string.IsNullOrEmpty(LauncherPath); } }

        /// <summary>
        /// Le verrou des cœurs est posé par le fichier de lancement : celui que Steam appelle pour le jeu, ou celui que ProcessLight appelle pour ouvrir le launcher (LauncherFiles.Open).
        /// Ailleurs (appli, Riot, Xbox), il n'a pas d'effet.
        /// </summary>
        [ScriptIgnore]
        public bool Locks { get { return CoreLock && (UsesSteam || LauncherKey != null); } }

        /// <summary>
        /// Cette appli cède la place au jeu : Engine choisit ses cœurs à chaque partie (Playing.Free), puis lui rend les siens.
        /// Mask ne sert alors à rien ; il vaut « tous les cœurs », pour qu'une ancienne version de ProcessLight ne la bride pas en permanence.
        /// </summary>
        [ScriptIgnore]
        public bool Yields { get { return OnlyInGame && !Protected; } }

        [ScriptIgnore]
        public ulong MaskValue { get { return Topology.FromHex(Mask); } set { Mask = Topology.Hex(value); } }
    }

    /// <summary>Ce que le fichier .cmd a constaté au dernier lancement du jeu.</summary>
    public sealed class LaunchTrace
    {
        public DateTime When;
        /// <summary>Cœurs refusés ou périmés : le jeu a démarré sans restriction.</summary>
        public bool Refused;
        /// <summary>Cœurs donnés au lancement ; 0 si inconnu (ancienne version).</summary>
        public ulong Mask;
        /// <summary>Le jeu est né dans le groupe limité à ces cœurs (src\verrou).</summary>
        public bool Locked;
        /// <summary>Verrou demandé mais pas obtenu : le numéro rendu par le programme verrou ou par l'invite de commandes. Sinon null.</summary>
        public int? LockRefusal;
        /// <summary>Verrou pas constaté, sans qu'on puisse dire qu'il manque : le launcher a été ouvert avant que ProcessLight puisse le voir.</summary>
        public bool LockUnseen;
        /// <summary>Pas de verrou : le launcher était déjà ouvert quand il a été demandé.</summary>
        public bool LockLate;
        /// <summary>Pas de verrou : le jeu a été démarré hors du groupe de son launcher, par Elsewhere si on l'a vu. Ses cœurs sont inconnus.</summary>
        public bool Outside;
        /// <summary>Pourquoi le fichier n'a pas pu être lu, ou null.</summary>
        public string Unreadable;
        /// <summary>Programme qui a démarré le jeu à la place de ce lancement (StarterOf) ou de son launcher, ou null si rien de tel n'a été vu.</summary>
        public string Elsewhere;

        /// <summary>Un jeu démarré à cette heure peut venir de ce lancement : un lanceur d'anticheat prend parfois du temps.</summary>
        public bool Covers(DateTime started) { return started >= When.AddSeconds(-5) && started <= When.AddMinutes(3); }

        /// <summary>
        /// Programme déjà ouvert avant ce lancement et qui a pourtant démarré ce jeu : service, launcher, explorateur.
        /// Le jeu n'a alors pas reçu les cœurs du fichier. Null s'il vient du fichier, ou si on n'a pas pu voir d'où il vient.
        /// </summary>
        public string StarterOf(ProcInfo game)
        {
            long launch = When.AddSeconds(-5).ToFileTime();
            ProcInfo child = game;
            for (int depth = 0; depth < 32 && child.Parent != null; depth++, child = child.Parent)
            {
                if (Catalog.BaseName(child.Parent.Name).Equals("cmd", StringComparison.OrdinalIgnoreCase)) return null; // il exécute le fichier de lancement
                // Fermé, son numéro a pu servir depuis à un autre programme : on n'accuse que celui qu'on a vu ouvert en même temps.
                if (child.Parent.CreateTime < launch) return child.ParentOpen ? child.Parent.Name : null;
            }
            return null;
        }

        internal static LaunchTrace Read(string path)
        {
            var trace = new LaunchTrace { When = File.GetLastWriteTime(path) };
            try
            {
                // « FFC », « FFC verrou » ou « FFC echec 1 » : voir RuleStore.LaunchScript. « FFC inconnu », « FFC tard » ou « 0 dehors jeu.exe » : voir Engine.NoteHeritage.
                string[] words = Disk.ReadLive(path).Split(new[] { ' ', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
                trace.Mask = Topology.FromHex(words.FirstOrDefault());
                trace.Locked = words.Length > 1 && words[1] == RuleStore.LockTaken;
                trace.LockUnseen = words.Length > 1 && words[1] == RuleStore.LockUnseen;
                trace.LockLate = words.Length > 1 && words[1] == RuleStore.LockLate;
                trace.Outside = words.Length > 1 && words[1] == RuleStore.LockOutside;
                if (trace.Outside && words.Length > 2) trace.Elsewhere = string.Join(" ", words.Skip(2));
                int code;
                if (words.Length > 1 && words[1] == RuleStore.LockMissed) trace.LockRefusal = int.TryParse(words.Last(), out code) ? code : 0;
            }
            catch (Exception e)
            {
                if (!Disk.Refused(e)) throw;
                trace.Unreadable = e.Message;
            }
            return trace;
        }
    }

    /// <summary>
    /// Règles sauvegardées. Pour un jeu protégé, chaque règle a aussi un petit fichier .cmd
    /// que Steam (ou ProcessLight, pour un autre launcher) appelle pour démarrer le jeu avec les bons cœurs.
    /// </summary>
    public sealed class RuleStore
    {
        /// <summary>Le programme de src\verrou, que build.ps1 range dans ProcessLight.exe.</summary>
        public const string LockName = "ProcessLight.Verrou.exe";
        internal const string LockTaken = "verrou", LockMissed = "echec", LockUnseen = "inconnu", LockLate = "tard", LockOutside = "dehors";
        private static readonly byte[] LockProgram = ReadLockProgram();

        private readonly object gate = new object();
        private readonly Topology topology;
        private readonly string file;
        private readonly string launchDir;
        private readonly Dictionary<string, Rule> rules = new Dictionary<string, Rule>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, string> launchErrors = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        /// <summary>Fichiers de lancement, sans leur extension, que Steam a pu retenir : ceux de ses jeux, et ceux dont on ne sait plus d'où ils viennent.</summary>
        private readonly HashSet<string> viaSteam = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        /// <summary>Renseigné si le fichier de règles, ou une partie, était illisible : c'est là que l'ancien a été mis de côté.</summary>
        public string RecoveredFrom { get; private set; }
        /// <summary>Les règles perdues avec lui, à dire à l'utilisateur ; null si rien n'a été perdu.</summary>
        public string Loss { get; private set; }
        /// <summary>Fichiers de lancement que le disque a refusés, et pourquoi : le jeu partirait avec ses anciens cœurs, ou pas du tout.</summary>
        public List<KeyValuePair<string, string>> LaunchErrors { get { lock (gate) return launchErrors.ToList(); } }
        /// <summary>Pourquoi un fichier laissé par une règle supprimée n'a pas pu être effacé, ou null. On réessaie à chaque passage.</summary>
        public string SweepError { get; private set; }
        /// <summary>Où ProcessLight crée ses raccourcis. Null dans les tests, qui y mettent le leur.</summary>
        public string Desktop;

        public RuleStore(string dataDir, Topology topology)
        {
            this.topology = topology;
            file = Path.Combine(dataDir, "regles.json");
            launchDir = Path.Combine(dataDir, "lancement");
            Directory.CreateDirectory(launchDir);
            Load();
        }

        /// <summary>Change à chaque modification des règles.</summary>
        public int Revision { get; private set; }
        public string LaunchDirectory { get { return launchDir; } }
        /// <summary>Dossier où ProcessLight range tout ce qu'il retient.</summary>
        public string DataDirectory { get { return Path.GetDirectoryName(launchDir); } }

        public Rule Get(string exe) { lock (gate) { Rule r; return rules.TryGetValue(exe, out r) ? r : null; } }
        public List<Rule> All() { lock (gate) return rules.Values.OrderBy(r => r.Title, StringComparer.CurrentCultureIgnoreCase).ToList(); }
        /// <summary>Des applis ou des launchers sont à surveiller en permanence.</summary>
        public bool NeedsWatching { get { lock (gate) return rules.Values.Any(r => !r.Protected || r.LauncherKey != null); } }

        private int ThreadsNow { get { return Topology.CountBits(topology.All); } }

        /// <summary>Le processeur a changé (SMT coupé dans le BIOS, par exemple) : les numéros de cœurs ne veulent plus dire la même chose. Une appli qui cède la place n'en a pas.</summary>
        public bool Outdated(Rule rule) { return rule.Threads != 0 && rule.Threads != ThreadsNow && !rule.Yields; }

        public void Save(Rule rule)
        {
            if (rule.MaskValue == 0) throw new ArgumentException("il faut au moins un cœur.");
            rule.Threads = ThreadsNow;
            Change(delegate { Put(rule); });
        }

        /// <summary>
        /// Ajoute ou remplace les règles vérifiées par RuleFile.Plan, sans toucher aux autres.
        /// Contrairement à Save, une règle faite pour un autre processeur reste suspendue.
        /// </summary>
        public void Import(IEnumerable<Rule> added)
        {
            // Dans l'ordre d'origine : le dernier jeu choisi garde le launcher partagé.
            Change(delegate { foreach (Rule rule in added.OrderBy(r => r.Updated).ToList()) Put(rule); });
        }

        /// <summary>Tout ou rien : si le disque refuse, les règles restent celles d'avant, à l'écran comme dans le fichier.</summary>
        private void Change(Action change)
        {
            lock (gate)
            {
                var before = new Dictionary<string, Rule>(rules, StringComparer.OrdinalIgnoreCase);
                try { change(); Persist(); }
                catch
                {
                    List<string> touched = before.Keys.Union(rules.Keys, StringComparer.OrdinalIgnoreCase).Where(exe => !before.ContainsKey(exe) || !rules.ContainsKey(exe) || before[exe] != rules[exe]).ToList();
                    rules.Clear();
                    foreach (var r in before) rules[r.Key] = r.Value;
                    foreach (string exe in touched) TryWriteLaunchFile(exe);
                    throw;
                }
                finally { Sweep(null); }
            }
        }

        private void Put(Rule rule)
        {
            Rule old;
            rules.TryGetValue(rule.Exe, out old);
            // Règle suspendue : Steam appellera quand même ce fichier, le jeu doit démarrer.
            if (rule.UsesSteam) viaSteam.Add(NameOf(rule));
            if (rule.Protected) WriteLaunchFile(rule.Exe, Outdated(rule) ? (ulong?)null : rule.MaskValue, rule);
            else if (old != null && old.Protected) WriteLaunchFile(rule.Exe, null);
            if (old == null || old.LauncherKey != rule.LauncherKey) File.Delete(HeritageFile(rule.Exe)); // noté pour un autre launcher
            rule.Updated = Math.Max(DateTime.UtcNow.Ticks, rules.Values.Select(r => r.Updated + 1).DefaultIfEmpty(0).Max());
            rules[rule.Exe] = rule;
        }

        public void Delete(string exe) { Delete(new[] { exe }); }

        public void Delete(IEnumerable<string> exes)
        {
            List<Rule> gone = exes.Select(Get).Where(r => r != null).ToList();
            if (gone.Count == 0) return;
            Change(delegate
            {
                foreach (Rule old in gone)
                {
                    // Steam appelle peut-être encore ce fichier : sans restriction en attendant que Sweep puisse l'effacer, pour que le jeu démarre toujours.
                    if (old.Protected) WriteLaunchFile(old.Exe, null);
                    rules.Remove(old.Exe);
                }
            });
        }

        // ---- Fichiers de lancement ----

        public string LaunchFile(string exe) { return Path.Combine(launchDir, SafeName(exe) + ".cmd"); }

        /// <summary>Ligne à coller une seule fois dans les options de lancement Steam du jeu.</summary>
        public string SteamLine(string exe) { return "\"" + LaunchFile(exe) + "\" %command%"; }

        /// <summary>Résultat du dernier démarrage passé par la règle, ou null.</summary>
        public LaunchTrace LastLaunch(string exe)
        {
            string done = Path.ChangeExtension(LaunchFile(exe), ".lance"), refused = Path.ChangeExtension(LaunchFile(exe), ".refus");
            DateTime ok = File.GetLastWriteTime(done), ko = File.GetLastWriteTime(refused);
            if (File.Exists(refused) && (!File.Exists(done) || ko >= ok)) return new LaunchTrace { When = ko, Refused = true };
            return File.Exists(done) ? LaunchTrace.Read(done) : null;
        }

        private string HeritageFile(string exe) { return Path.ChangeExtension(LaunchFile(exe), ".herite"); }

        /// <summary>Note les cœurs qu'un jeu a reçus de son launcher, à la date de démarrage du jeu.</summary>
        /// <param name="mask">Zéro s'ils sont inconnus : le jeu n'est pas né de son launcher.</param>
        /// <param name="locked">Ce qu'on sait du verrou, dans les mots que LaunchTrace relit ; null s'il n'y en a pas.</param>
        public void NoteHeritage(string exe, ulong mask, DateTime started, string locked = null)
        {
            lock (gate)
            {
                Disk.Write(HeritageFile(exe), Topology.Hex(mask) + (locked == null ? "" : " " + locked));
                File.SetLastWriteTime(HeritageFile(exe), started);
            }
        }

        /// <summary>Ce qui a été noté au dernier démarrage du jeu, par Steam ou par son launcher ; null si rien.</summary>
        public LaunchTrace LastTrace(Rule rule)
        {
            if (!rule.Protected) return null;
            if (rule.UsesSteam) return LastLaunch(rule.Exe);
            lock (gate)
            {
                string path = HeritageFile(rule.Exe);
                LaunchTrace trace = File.Exists(path) ? LaunchTrace.Read(path) : null;
                return trace == null || (trace.Mask == 0 && trace.Unreadable == null && !trace.Outside && !trace.LockRefusal.HasValue) ? null : trace;
            }
        }

        /// <summary>Nom des groupes Windows où entrent les launchers verrouillés sur ces cœurs. Chaque dossier de règles a les siens : une copie d'essai ne se mêle pas de ceux de l'autre.</summary>
        public string LockGroup(ulong mask) { return "ProcessLight." + Hash(launchDir.ToLowerInvariant()) + "." + Topology.Hex(mask); }

        /// <param name="locked">Avec le verrou des cœurs. Sans lui, le fichier est le même qu'avant son arrivée.</param>
        /// <param name="group">Pour un launcher : les groupes que ProcessLight a préparés (LockGroup). Null pour un jeu Steam.</param>
        public static string LaunchScript(ulong? mask, int threads, bool locked = false, string group = null)
        {
            const string free = "start \"\" /b %*\r\n";
            if (!mask.HasValue) return "@echo off\r\n" + free;
            string hex = Topology.Hex(mask.Value);
            // « start » ne signale pas des cœurs inexistants : on compare d'abord le nombre de threads.
            // En cas de refus, le jeu démarre quand même, sans restriction, et la trace le dit.
            string check = "@echo off\r\nif not \"%NUMBER_OF_PROCESSORS%\"==\"" + threads + "\" goto refus\r\n";
            string launch = "start \"\" /b /affinity " + hex + " %* || goto refus\r\n", note = ">\"%~dpn0.lance\" echo " + hex, end = "exit /b 0\r\n";
            return check + (!locked ? launch + note + "\r\n" + end
                 // Un verrou abîmé ferait attendre le jeu derrière un message de Windows : sa taille est contrôlée avant de l'appeler.
                 : "for %%f in (\"%~dp0" + LockName + "\") do if not \"%%~zf\"==\"" + LockProgram.Length + "\" goto simple\r\n"
                 // Appelé sans « start », qui cacherait son résultat. Zéro : le jeu est démarré. Sinon il ne l'est pas, et il part comme sans verrou.
                 // Tout sur une ligne : l'invite de commandes relit son fichier entre deux lignes, et il a pu être réécrit entre-temps.
                 + "\"%~dp0" + LockName + "\" " + hex + (group == null ? "" : ":" + group) + " %* && (" + note + " " + LockTaken + "&exit /b 0)\r\n"
                 + ":simple\r\n"
                 + note + " " + LockMissed + " %errorlevel%\r\n" // avant « start », qui changerait ce numéro
                 + launch
                 + end)
                 + ":refus\r\n"
                 + ">\"%~dpn0.refus\" echo " + hex + "\r\n"
                 + free;
        }

        private static byte[] ReadLockProgram()
        {
            using (Stream program = Assembly.GetExecutingAssembly().GetManifestResourceStream(LockName))
            using (var copy = new MemoryStream()) { program.CopyTo(copy); return copy.ToArray(); }
        }

        /// <param name="rule">La règle de ce jeu, ou null quand il n'en a plus : il démarre alors avec tous ses cœurs.</param>
        private void WriteLaunchFile(string exe, ulong? mask, Rule rule = null)
        {
            bool locked = rule != null && rule.Locks;
            // À côté des fichiers de lancement : ProcessLight.exe peut être déplacé ou remplacé, Steam appellera toujours ceux-ci.
            string program = Path.Combine(launchDir, LockName);
            if (locked && mask.HasValue && !(File.Exists(program) && Disk.ReadBytes(program).SequenceEqual(LockProgram))) Disk.Write(program, LockProgram);
            if (mask.HasValue) mask = topology.Clamp(mask.Value);
            string script = LaunchScript(mask, ThreadsNow, locked, locked && mask.HasValue && !rule.UsesSteam ? LockGroup(mask.Value) : null);
            string path = LaunchFile(exe);
            if (!File.Exists(path) || Disk.Read(path, Encoding.ASCII) != script) Disk.Write(path, script, Encoding.ASCII);
            launchErrors.Remove(exe);
        }

        /// <summary>
        /// Efface ce qu'aucune règle n'utilise plus : traces, notes, programme du verrou, fichiers de lancement et raccourcis qui les ouvrent.
        /// À refaire à chaque passage : Steam peut n'être fermé que demain, et un fichier être tenu un instant par le jeu qui démarre.
        /// </summary>
        /// <param name="unused">Dit si plus rien n'appelle ce fichier de lancement, sans lequel le jeu ne démarrerait plus ; sa deuxième valeur dit si Steam a pu le retenir. Null : on ne le sait pas, ils restent.</param>
        public void Sweep(Func<string, bool, bool> unused)
        {
            lock (gate)
            {
                string refusal = null;
                Action<Action> attempt = delegate(Action action)
                {
                    try { action(); }
                    catch (Exception e)
                    {
                        if (!Disk.Refused(e) && !(e is ExternalException)) throw;
                        refusal = refusal ?? e.Message;
                    }
                };
                var used = new HashSet<string>(rules.Values.Where(r => r.Protected).Select(NameOf), StringComparer.OrdinalIgnoreCase);
                string[] files = new string[0];
                attempt(delegate { files = Directory.GetFiles(launchDir); });
                foreach (string file in files)
                    attempt(delegate
                    {
                        string name = Path.GetFileNameWithoutExtension(file), kind = Path.GetExtension(file).ToLowerInvariant();
                        if (Path.GetFileName(file).Equals(LockName, StringComparison.OrdinalIgnoreCase))
                        {
                            // Une règle suspendue compte : son fichier de lancement l'appelle encore.
                            if (!rules.Values.Any(r => r.Locks)) File.Delete(file);
                        }
                        else if (kind == ".tmp") File.Delete(file); // écriture coupée par un arrêt brutal
                        else if (used.Contains(name)) return;
                        else if (kind == ".lance" || kind == ".refus" || kind == ".herite") File.Delete(file);
                        else if (kind == ".cmd" && unused != null && unused(file, viaSteam.Contains(name)))
                        {
                            foreach (string link in Shortcut.To(Desktop, file)) File.Delete(link); // il n'ouvrirait plus rien
                            File.Delete(file);
                            viaSteam.Remove(name);
                        }
                    });
                SweepError = refusal;
            }
        }

        /// <summary>
        /// Remet les fichiers de lancement que Steam appelle et qui n'existent plus : sans eux, le jeu ne démarrerait pas. Une ancienne ligne peut revenir
        /// après la suppression de sa règle, avec une copie de la configuration de Steam par exemple : le jeu démarre alors avec tous ses cœurs, et Sweep efface le fichier une fois la ligne retirée.
        /// </summary>
        /// <param name="called">Leurs noms, sans extension.</param>
        public void Restore(IEnumerable<string> called)
        {
            lock (gate)
                foreach (string name in called.Where(n => !File.Exists(LaunchFile(n))))
                {
                    Rule rule = rules.Values.FirstOrDefault(r => r.Protected && NameOf(r).Equals(name, StringComparison.OrdinalIgnoreCase));
                    string exe = rule == null ? name : rule.Exe;
                    if (launchErrors.ContainsKey(exe)) continue; // refusé il y a peu : RetryLaunchFiles dira quand réessayer
                    try
                    {
                        WriteLaunchFile(exe, rule == null || Outdated(rule) ? (ulong?)null : rule.MaskValue, rule);
                        viaSteam.Add(name);
                    }
                    catch (Exception e)
                    {
                        if (!Disk.Refused(e)) throw;
                        launchErrors[exe] = e.Message;
                    }
                }
        }

        private string NameOf(Rule rule) { return Path.GetFileNameWithoutExtension(LaunchFile(rule.Exe)); }

        /// <summary>Met ce fichier en accord avec les règles sans arrêter l'appelant : un refus est retenu dans LaunchErrors.</summary>
        private void TryWriteLaunchFile(string exe)
        {
            Rule rule;
            bool game = rules.TryGetValue(exe, out rule) && rule.Protected;
            // Une appli n'a pas ce fichier. Règle périmée : l'ancien fichier la refusera de lui-même au lancement.
            if (game ? Outdated(rule) : !File.Exists(LaunchFile(exe))) { launchErrors.Remove(exe); return; }
            try { WriteLaunchFile(exe, game ? (ulong?)rule.MaskValue : null, game ? rule : null); }
            catch (Exception e)
            {
                if (!Disk.Refused(e)) throw;
                launchErrors[exe] = e.Message;
            }
        }

        /// <summary>Réessaie les fichiers de lancement refusés par le disque.</summary>
        public void RetryLaunchFiles() { lock (gate) foreach (string exe in launchErrors.Keys.ToList()) TryWriteLaunchFile(exe); }

        /// <summary>Nom de fichier sans caractère que l'invite de commandes interpréterait.</summary>
        internal static string SafeName(string exe)
        {
            string name = Catalog.BaseName(exe).ToLowerInvariant();
            var safe = new StringBuilder();
            foreach (char c in name) safe.Append((c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '-' || c == '_' ? c : '_');
            return safe.ToString() == name ? name : safe + "-" + Hash(name);
        }

        private static string Hash(string text)
        {
            uint hash = 2166136261;
            foreach (char c in text) hash = unchecked((hash ^ c) * 16777619);
            return hash.ToString("x8");
        }

        // ---- Sauvegarde ----

        private void Load()
        {
            string aside;
            List<Rule> loaded = Disk.Load<List<Rule>>(file, out aside) ?? new List<Rule>();
            RecoveredFrom = aside;
            if (aside != null) Loss = "Le fichier de règles était illisible. Il a été mis de côté ici : " + aside;
            var broken = new List<string>();
            foreach (Rule rule in loaded)
            {
                if (rule == null || string.IsNullOrEmpty(rule.Exe) || rule.MaskValue == 0)
                {
                    broken.Add(rule == null ? "sans nom" : new[] { rule.Title, rule.Exe, "sans nom" }.First(n => !string.IsNullOrEmpty(n)));
                    continue;
                }
                rule.Title = Catalog.TitleFor(rule.Exe, rule.Title);
                if (Catalog.FindGame(rule.Exe) != null) rule.Protected = true;
                rules[rule.Exe] = rule;
                if (rule.Protected) TryWriteLaunchFile(rule.Exe);
            }
            var others = new HashSet<string>(rules.Values.Where(r => r.Protected && !r.UsesSteam).Select(NameOf), StringComparer.OrdinalIgnoreCase);
            viaSteam.UnionWith(Directory.GetFiles(launchDir, "*.cmd").Select(Path.GetFileNameWithoutExtension).Where(n => !others.Contains(n)));
            if (broken.Count == 0) return;
            // La prochaine modification les effacerait : le fichier est copié avant.
            RecoveredFrom = Disk.KeepCopy(file);
            Loss = (broken.Count == 1 ? "Une règle était illisible, elle est à refaire : " : broken.Count + " règles étaient illisibles, elles sont à refaire : ") + string.Join(", ", broken) + ". Le fichier d'avant a été copié ici : " + RecoveredFrom;
            try { Persist(); } // pour ne le dire qu'une fois
            catch (Exception e) { if (!Disk.Refused(e)) throw; } // ce sera redit au prochain démarrage
        }

        private void Persist()
        {
            Revision++;
            var json = new JavaScriptSerializer();
            string[] lines = rules.Values.OrderBy(r => r.Exe, StringComparer.OrdinalIgnoreCase).Select(r => json.Serialize(r)).ToArray();
            Disk.Write(file, "[" + string.Join(",\r\n", lines) + "]");
        }
    }
}
