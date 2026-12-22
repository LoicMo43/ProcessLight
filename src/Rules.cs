using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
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
        /// <summary>Nombre de threads du processeur au moment du choix ; 0 si inconnu.</summary>
        public int Threads { get; set; }
        /// <summary>Date du dernier choix : départage deux jeux qui partagent un launcher.</summary>
        public long Updated { get; set; }

        /// <summary>Ce que ProcessLight doit régler pour que le jeu hérite de ses cœurs ; null si rien (appli, Steam, Riot).</summary>
        [ScriptIgnore]
        public string LauncherKey
        {
            get
            {
                if (!Protected) return null;
                if (!string.IsNullOrEmpty(LauncherPath)) return KeyForFile(Path.GetFileName(LauncherPath));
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

        public static string KeyFor(string exe) { LauncherFamily family = Catalog.FamilyOf(exe); return family == null ? KeyForFile(exe) : "famille:" + family.Id; }
        public static string KeyForFile(string exe) { return "fichier:" + exe; }

        [ScriptIgnore]
        public bool UsesSteam { get { return Protected && string.IsNullOrEmpty(Launcher) && string.IsNullOrEmpty(LauncherPath); } }

        [ScriptIgnore]
        public ulong MaskValue
        {
            get
            {
                ulong value;
                return ulong.TryParse(Mask, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out value) ? value : 0;
            }
            set { Mask = value.ToString("X", CultureInfo.InvariantCulture); }
        }
    }

    /// <summary>Ce que le fichier .cmd a constaté au dernier lancement du jeu.</summary>
    public sealed class LaunchTrace
    {
        public DateTime When;
        /// <summary>Cœurs refusés ou périmés : le jeu a démarré sans restriction.</summary>
        public bool Refused;
        /// <summary>Cœurs donnés au lancement ; 0 si inconnu (ancienne version).</summary>
        public ulong Mask;
    }

    /// <summary>
    /// Règles sauvegardées. Pour un jeu protégé, chaque règle a aussi un petit fichier .cmd
    /// que Steam (ou un raccourci) appelle pour démarrer le jeu avec les bons cœurs.
    /// </summary>
    public sealed class RuleStore
    {
        private readonly object gate = new object();
        private readonly Topology topology;
        private readonly string file;
        private readonly string launchDir;
        private readonly Dictionary<string, Rule> rules = new Dictionary<string, Rule>(StringComparer.OrdinalIgnoreCase);

        /// <summary>Renseigné si le fichier de règles était illisible et a été mis de côté.</summary>
        public string RecoveredFrom { get; private set; }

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

        public Rule Get(string exe) { lock (gate) { Rule r; return rules.TryGetValue(exe, out r) ? r : null; } }
        public List<Rule> All() { lock (gate) return rules.Values.OrderBy(r => r.Title, StringComparer.CurrentCultureIgnoreCase).ToList(); }
        /// <summary>Des applis ou des launchers sont à surveiller en permanence.</summary>
        public bool NeedsWatching { get { lock (gate) return rules.Values.Any(r => !r.Protected || r.LauncherKey != null); } }

        private int ThreadsNow { get { return Topology.CountBits(topology.All); } }

        /// <summary>Le processeur a changé (SMT coupé dans le BIOS, par exemple) : les numéros de cœurs ne veulent plus dire la même chose.</summary>
        public bool Outdated(Rule rule) { return rule.Threads != 0 && rule.Threads != ThreadsNow; }

        public void Save(Rule rule)
        {
            if (rule.MaskValue == 0) throw new ArgumentException("Il faut au moins un cœur.");
            lock (gate)
            {
                rule.Threads = ThreadsNow;
                Put(rule);
                Persist();
            }
        }

        /// <summary>
        /// Ajoute ou remplace les règles vérifiées par RuleFile.Plan, sans toucher aux autres.
        /// Contrairement à Save, une règle faite pour un autre processeur reste suspendue.
        /// </summary>
        public void Import(IEnumerable<Rule> added)
        {
            lock (gate)
            {
                // Dans l'ordre d'origine : le dernier jeu choisi garde le launcher partagé.
                try { foreach (Rule rule in added.OrderBy(r => r.Updated).ToList()) Put(rule); }
                finally { Persist(); } // ce qui est déjà en place reste en accord avec le fichier
            }
        }

        private void Put(Rule rule)
        {
            Rule old;
            rules.TryGetValue(rule.Exe, out old);
            // Règle suspendue : Steam appellera quand même ce fichier, le jeu doit démarrer.
            if (rule.Protected) WriteLaunchFile(rule.Exe, Outdated(rule) ? (ulong?)null : rule.MaskValue);
            else if (old != null && old.Protected) WriteLaunchFile(rule.Exe, null);
            if (old == null || old.LauncherKey != rule.LauncherKey) File.Delete(HeritageFile(rule.Exe)); // noté pour un autre launcher
            rule.Updated = Math.Max(DateTime.UtcNow.Ticks, rules.Values.Select(r => r.Updated + 1).DefaultIfEmpty(0).Max());
            rules[rule.Exe] = rule;
        }

        public void Delete(string exe)
        {
            lock (gate)
            {
                Rule old;
                if (!rules.TryGetValue(exe, out old)) return;
                // Steam appelle peut-être encore ce fichier : on le garde, sans restriction, pour que le jeu démarre toujours.
                if (old.Protected) WriteLaunchFile(exe, null);
                rules.Remove(exe);
                Persist();
            }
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
            if (!File.Exists(done)) return null;
            ulong mask;
            try { ulong.TryParse(File.ReadAllText(done).Trim(), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out mask); }
            catch (IOException) { mask = 0; }
            return new LaunchTrace { When = ok, Mask = mask };
        }

        private string HeritageFile(string exe) { return Path.ChangeExtension(LaunchFile(exe), ".herite"); }

        /// <summary>Note les cœurs qu'un jeu a reçus de son launcher, à la date de démarrage du jeu.</summary>
        public void NoteHeritage(string exe, ulong mask, DateTime started)
        {
            lock (gate)
            {
                WriteAtomic(HeritageFile(exe), mask.ToString("X", CultureInfo.InvariantCulture), Encoding.ASCII);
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
                ulong mask;
                if (!File.Exists(path) || !ulong.TryParse(File.ReadAllText(path), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out mask)) return null;
                return new LaunchTrace { When = File.GetLastWriteTime(path), Mask = mask };
            }
        }

        public static string LaunchScript(ulong? mask, int threads)
        {
            const string free = "start \"\" /b %*\r\n";
            if (!mask.HasValue) return "@echo off\r\n" + free;
            string hex = mask.Value.ToString("X", CultureInfo.InvariantCulture);
            // « start » ne signale pas des cœurs inexistants : on compare d'abord le nombre de threads.
            // En cas de refus, le jeu démarre quand même, sans restriction, et la trace le dit.
            return "@echo off\r\n"
                 + "if not \"%NUMBER_OF_PROCESSORS%\"==\"" + threads + "\" goto refus\r\n"
                 + "start \"\" /b /affinity " + hex + " %* || goto refus\r\n"
                 + ">\"%~dpn0.lance\" echo " + hex + "\r\n"
                 + "exit /b 0\r\n"
                 + ":refus\r\n"
                 + ">\"%~dpn0.refus\" echo " + hex + "\r\n"
                 + free;
        }
        private void WriteLaunchFile(string exe, ulong? mask)
        {
            string script = LaunchScript(mask.HasValue ? (ulong?)topology.Clamp(mask.Value) : null, ThreadsNow);
            string path = LaunchFile(exe);
            if (File.Exists(path) && File.ReadAllText(path, Encoding.ASCII) == script) return;
            WriteAtomic(path, script, Encoding.ASCII);
        }

        /// <summary>Nom de fichier sans caractère que l'invite de commandes interpréterait.</summary>
        private static string SafeName(string exe)
        {
            string name = Catalog.BaseName(exe).ToLowerInvariant();
            var safe = new StringBuilder();
            foreach (char c in name) safe.Append((c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '-' || c == '_' ? c : '_');
            if (safe.ToString() == name) return name;
            uint hash = 2166136261;
            foreach (char c in name) hash = unchecked((hash ^ c) * 16777619);
            return safe + "-" + hash.ToString("x8");
        }

        // ---- Sauvegarde ----

        private void Load()
        {
            if (!File.Exists(file)) return;
            List<Rule> loaded;
            try { loaded = new JavaScriptSerializer().Deserialize<List<Rule>>(File.ReadAllText(file, Encoding.UTF8)) ?? new List<Rule>(); }
            catch (Exception e)
            {
                if (!(e is ArgumentException || e is InvalidOperationException)) throw;
                RecoveredFrom = file + "." + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".illisible";
                File.Move(file, RecoveredFrom);
                return;
            }
            foreach (Rule rule in loaded)
            {
                if (string.IsNullOrEmpty(rule.Exe) || rule.MaskValue == 0) continue;
                if (string.IsNullOrEmpty(rule.Title)) rule.Title = Catalog.TitleFor(rule.Exe);
                if (Catalog.FindGame(rule.Exe) != null) rule.Protected = true;
                rules[rule.Exe] = rule;
                // Règle périmée : l'ancien fichier la refusera de lui-même au lancement.
                if (rule.Protected && !Outdated(rule)) WriteLaunchFile(rule.Exe, rule.MaskValue);
            }
        }

        private void Persist()
        {
            Revision++;
            var json = new JavaScriptSerializer();
            string[] lines = rules.Values.OrderBy(r => r.Exe, StringComparer.OrdinalIgnoreCase).Select(r => json.Serialize(r)).ToArray();
            WriteAtomic(file, "[" + string.Join(",\r\n", lines) + "]", new UTF8Encoding(false));
        }

        internal static void WriteAtomic(string path, string content, Encoding encoding)
        {
            string temp = path + ".tmp";
            File.WriteAllText(temp, content, encoding);
            if (File.Exists(path)) File.Replace(temp, path, null); else File.Move(temp, path);
        }
    }
}
