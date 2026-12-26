using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Web.Script.Serialization;

namespace ProcessLight
{
    /// <summary>Une règle du fichier, comparée à celles de ce PC, avant de décider de l'importer.</summary>
    public sealed class ImportItem
    {
        /// <summary>Règle prête à enregistrer ; null si elle est refusée.</summary>
        public Rule Rule { get; internal set; }
        public string Title { get; internal set; }
        public string Sub { get; internal set; }
        public string Note { get; internal set; }
        /// <summary>À lire avant d'importer, en rouge : règle refusée, suspendue ou à vérifier ; null si tout va bien.</summary>
        public string Warning { get; internal set; }
        /// <summary>Faux si la règle est refusée ou déjà enregistrée à l'identique.</summary>
        public bool Selectable { get; internal set; }
        public bool Chosen { get; set; }
    }

    /// <summary>
    /// Fichier d'échange : des règles, et les cœurs du processeur pour lequel elles ont été faites.
    /// Il peut venir de quelqu'un d'autre : rien n'y est cru sur parole.
    /// </summary>
    public sealed class RuleFile
    {
        private const string Signature = "ProcessLight";
        private const int CurrentVersion = 1;
        private const int MaxBytes = 1 << 20;
        private const string HomeToken = "%USERPROFILE%";

        public string App { get; set; }
        public int Version { get; set; }
        /// <summary>Un masque hexadécimal par cœur physique.</summary>
        public List<string> Cores { get; set; }
        public List<Rule> Rules { get; set; }

        private static string Home { get { return Environment.GetFolderPath(Environment.SpecialFolder.UserProfile); } }

        public static void Export(string path, IEnumerable<Rule> rules, Topology topology)
        {
            var json = new JavaScriptSerializer();
            string cores = json.Serialize(topology.Cores.Select(c => c.ToString("X", CultureInfo.InvariantCulture)).ToList());
            IEnumerable<string> lines = rules.OrderBy(r => r.Exe, StringComparer.OrdinalIgnoreCase).Select(r =>
            {
                Rule copy = r.Copy();
                // Le nom de session Windows n'a rien à faire dans un fichier qu'on partage.
                copy.LauncherPath = Swap(copy.LauncherPath, Home, HomeToken);
                copy.File = Swap(copy.File, Home, HomeToken);
                return json.Serialize(copy);
            });
            File.WriteAllText(path, "{\"App\":\"" + Signature + "\",\"Version\":" + CurrentVersion + ",\"Cores\":" + cores + ",\"Rules\":[\r\n"
                + string.Join(",\r\n", lines) + "\r\n]}\r\n", new UTF8Encoding(false));
        }

        private static string Swap(string path, string from, string to) { return path != null && path.StartsWith(from + "\\", StringComparison.OrdinalIgnoreCase) ? to + path.Substring(from.Length) : path; }

        /// <exception cref="FormatException">Ce n'est pas un export que cette version sait lire.</exception>
        public static RuleFile Read(string path)
        {
            const string unknown = "ce fichier n'est pas un export de règles ProcessLight.";
            if (new FileInfo(path).Length > MaxBytes) throw new FormatException(unknown);
            string text = File.ReadAllText(path, Encoding.UTF8);
            RuleFile file;
            // Selon ce qui cloche, le lecteur JSON de .NET lève toutes sortes d'exceptions, dont Exception elle-même.
            try { file = new JavaScriptSerializer().Deserialize<RuleFile>(text); }
            catch (Exception e) { throw new FormatException(unknown, e); }
            if (file == null || file.App != Signature || file.Rules == null) throw new FormatException(unknown);
            if (file.Version > CurrentVersion) throw new FormatException("ce fichier vient d'une version plus récente de ProcessLight.");
            return file;
        }

        /// <summary>Processeur du PC d'origine, ou null si le fichier ne le dit pas.</summary>
        public Topology Origin
        {
            get
            {
                var cores = new List<ulong>();
                foreach (string hex in Cores ?? new List<string>())
                {
                    ulong core;
                    if (!ulong.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out core) || core == 0) return null;
                    cores.Add(core);
                }
                return cores.Count == 0 ? null : new Topology(cores);
            }
        }

        /// <summary>Ce que l'import ferait, règle par règle. Ne modifie rien.</summary>
        /// <param name="seenAsGame">Ce programme est ouvert et classé « jeu protégé » sur ce PC.</param>
        /// <param name="isGame">C'est en plus un jeu à coup sûr (ProgramEntry.Game) : une règle d'appli est refusée.</param>
        public List<ImportItem> Plan(RuleStore store, Topology topology, Func<string, bool> seenAsGame, Func<string, bool> isGame = null)
        {
            Topology origin = Origin;
            // Un programme n'a qu'une règle : en cas de doublon, la plus récente.
            return Rules.Where(r => r != null).OrderByDescending(r => r.Updated).GroupBy(r => r.Exe ?? "", StringComparer.OrdinalIgnoreCase)
                .Select(g => Compare(g.First().Copy(), origin, store, topology, seenAsGame, isGame ?? (exe => false)))
                .OrderBy(i => i.Title, StringComparer.CurrentCultureIgnoreCase).ToList();
        }

        private static ImportItem Compare(Rule rule, Topology origin, RuleStore store, Topology topology, Func<string, bool> seenAsGame, Func<string, bool> isGame)
        {
            rule.LauncherPath = Swap(rule.LauncherPath, HomeToken, Home);
            rule.File = Swap(rule.File, HomeToken, Home);
            string refusal = Refusal(rule) ?? (!rule.Protected && Catalog.FindGame(rule.Exe) == null && isGame(rule.Exe) ? "c'est un jeu sur ce PC, et ce fichier le règle comme une appli" : null);
            if (refusal != null)
            {
                string name = string.IsNullOrWhiteSpace(rule.Exe) ? "Programme sans nom" : rule.Exe;
                return new ImportItem { Title = string.IsNullOrWhiteSpace(rule.Title) ? name : rule.Title, Sub = name, Warning = "Refusée : " + refusal };
            }

            Rule current = store.Get(rule.Exe);
            KnownGame known = Catalog.FindGame(rule.Exe);
            rule.Title = Catalog.TitleFor(rule.Exe, rule.Title);
            if (known != null) { rule.Protected = true; rule.AppId = known.AppId; }
            else if (rule.AppId <= 0) rule.AppId = current == null ? 0 : current.AppId;

            var facts = new List<string>();
            var warnings = new List<string>();
            bool check = false;
            rule.OnlyInGame = rule.Yields;
            if (rule.Yields) rule.MaskValue = topology.All; // ses cœurs dépendent du jeu ouvert, pas de ce fichier

            // Autre processeur : on reprend le choix (« Sans cœur 0 »), pas les numéros de threads.
            int here = Topology.CountBits(topology.All);
            if (origin != null && !rule.Yields && (rule.Threads == 0 || rule.Threads == Topology.CountBits(origin.All)))
            {
                rule.Threads = Topology.CountBits(origin.All);
                ulong before = rule.MaskValue;
                ulong? same = topology.Translate(before, origin);
                if (same.HasValue)
                {
                    rule.MaskValue = same.Value;
                    rule.Threads = here;
                    if (same.Value != before) facts.Add("Adaptée à ce processeur : c'était " + Topology.List(before) + " sur l'autre");
                }
                else if (rule.Threads == here) { check = true; warnings.Add("Les cœurs de l'autre processeur sont numérotés autrement : vérifiez ceux-ci"); }
            }
            bool suspended = store.Outdated(rule);
            if (suspended) warnings.Add("Suspendue tant que ses cœurs ne sont pas choisis : faite pour " + rule.Threads + " threads, il y en a " + here);
            else rule.MaskValue = topology.Clamp(rule.MaskValue);
            rule.CoreLock = rule.Locks && (suspended || rule.MaskValue != topology.All); // gardé seulement là où il a un effet

            // Ne jamais faire ouvrir un jeu protégé par surprise.
            bool unprotects = !rule.Protected && ((current != null && current.Protected) || seenAsGame(rule.Exe));
            if (unprotects) warnings.Add("Jeu protégé sur ce PC, mais simple appli dans ce fichier : ProcessLight l'ouvrirait");

            bool identical = current != null && store.Outdated(current) == suspended && current.MaskValue == rule.MaskValue && current.Protected == rule.Protected && current.Locks == rule.Locks && current.Yields == rule.Yields
                && (current.AppId == rule.AppId || !rule.UsesSteam) && Same(current.Launcher, rule.Launcher) && Same(current.LauncherPath, rule.LauncherPath) && Same(current.File, rule.File);
            string now = Summary(rule, store, topology), replaced = current == null ? null : Summary(current, store, topology);
            facts.Insert(0, identical ? "Déjà enregistrée" : current == null ? "Nouvelle" : "Remplace : " + (replaced == now ? "mêmes cœurs, autre chemin du launcher ou autre numéro Steam" : replaced));
            return new ImportItem
            {
                Rule = rule,
                Title = rule.Title,
                Sub = now,
                Note = string.Join("\n", identical ? facts.Take(1) : facts),
                Warning = identical || warnings.Count == 0 ? null : string.Join("\n", warnings),
                Selectable = !identical,
                // Coché d'office, sauf ce qui demande une décision ou remplacerait une règle qui marche par une règle suspendue.
                Chosen = !identical && !check && !unprotects && !(suspended && current != null && !store.Outdated(current))
            };
        }

        /// <summary>Pourquoi cette règle ne peut pas entrer, ou null. Mêmes interdits que dans l'interface.</summary>
        private static string Refusal(Rule rule)
        {
            if (string.IsNullOrWhiteSpace(rule.Exe) || rule.Exe.Length > 128 || rule.Exe.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) return "ce n'est pas un nom de programme";
            if (Catalog.IsUntouchable(rule.Exe)) return "les composants de Windows et les logiciels de protection ne peuvent pas être réglés";
            if (Catalog.IsLauncher(rule.Exe) && !Catalog.IsVague(rule.Exe)) return "un launcher se règle par ses jeux";
            if (rule.MaskValue == 0) return "aucun cœur choisi";
            if (!string.IsNullOrEmpty(rule.Launcher) && Catalog.Family(rule.Launcher) == null) return "launcher inconnu";
            if (!string.IsNullOrEmpty(rule.File) && !(Local(rule.File) && Same(Path.GetFileName(rule.File), rule.Exe))) return "l'emplacement de ce programme n'est pas valable";
            string path = rule.LauncherPath;
            return string.IsNullOrEmpty(path) || (Local(path) && Rule.AcceptsLauncher(rule.Exe, Path.GetFileName(path))) ? null : "ProcessLight ne peut pas régler son launcher";
        }

        /// <summary>Un chemin réseau ferait contacter un autre ordinateur.</summary>
        private static bool Local(string path) { return path.IndexOfAny(Path.GetInvalidPathChars()) < 0 && path.Length > 3 && char.IsLetter(path[0]) && path[1] == ':' && path[2] == '\\'; }

        /// <summary>Une règle en une ligne : ses cœurs, son verrou et ce qui lance le programme.</summary>
        internal static string Summary(Rule rule, RuleStore store, Topology topology)
        {
            if (rule.Yields) return "Seulement quand un jeu est ouvert : les cœurs que le jeu n'utilise pas, appli";
            string cores = Topology.List(rule.MaskValue);
            if (store.Outdated(rule)) cores = "Threads " + cores + " sur " + rule.Threads;
            else cores = topology.Describe(rule.MaskValue) + (topology.Clamp(rule.MaskValue) == topology.All ? "" : " (" + cores + ")");
            return cores + (rule.Locks ? ", avec verrou" : "") + (rule.Protected ? ", jeu lancé par " + (rule.LauncherName ?? "Steam") : ", appli");
        }

        private static bool Same(string a, string b) { return string.Equals(a ?? "", b ?? "", StringComparison.OrdinalIgnoreCase); }
    }
}
