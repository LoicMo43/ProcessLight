using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace ProcessLight
{
    /// <summary>Combine la ligne de ProcessLight avec les options de lancement déjà choisies par l'utilisateur.</summary>
    public static class LaunchOptions
    {
        private const string Command = "%command%";
        private static readonly Regex Ours = new Regex(@"""[^""]*\\lancement\\[^""\\]+\.cmd""\s*", RegexOptions.IgnoreCase);
        // La ligne « start /affinity » écrite à la main ferait double emploi.
        private static readonly Regex Handmade = new Regex(@"cmd(\.exe)?\s+/c\s+start\s+""""\s+(/b\s+)?/affinity\s+(0x)?[0-9a-f]+\s+(?=%command%)", RegexOptions.IgnoreCase);

        public static bool IsOurs(string value) { return Ours.IsMatch(value); }

        /// <returns>La nouvelle valeur, ou null si l'utilisateur a déjà un lancement sur mesure qu'on ne sait pas combiner.</returns>
        public static string Merge(string existing, string launchFile)
        {
            string rest = Handmade.Replace(Ours.Replace(existing, ""), "").Trim();
            string call = "\"" + launchFile + "\" ";
            int at = rest.IndexOf(Command, StringComparison.OrdinalIgnoreCase);
            if (at < 0) return (call + Command + " " + rest).Trim();
            if (Regex.IsMatch(rest.Substring(0, at), @"\bstart\b", RegexOptions.IgnoreCase)) return null;
            return rest.Substring(0, at) + call + rest.Substring(at);
        }

        /// <summary>Retire la ligne de ProcessLight et garde le reste.</summary>
        public static string Remove(string existing)
        {
            string rest = Ours.Replace(existing, "").Trim();
            return rest.StartsWith(Command, StringComparison.OrdinalIgnoreCase) ? rest.Substring(Command.Length).Trim() : rest;
        }
    }

    /// <summary>
    /// Options de lancement dans localconfig.vdf. Le texte n'est jamais régénéré :
    /// seules les valeurs demandées sont remplacées, tout le reste reste identique à l'octet près.
    /// </summary>
    public sealed class SteamConfigText
    {
        private sealed class App { public int BodyStart; public int ValueStart = -1; public int ValueEnd; public string Value = ""; }
        private static readonly string[] AppsPath = { "UserLocalConfigStore", "Software", "Valve", "Steam", "apps" };

        private readonly string text;
        private readonly Dictionary<int, App> apps = new Dictionary<int, App>();
        private int appsBody = -1;

        /// <summary>Un caractère par octet, dans les deux sens.</summary>
        private static readonly Encoding Bytes = Encoding.GetEncoding(28591);
        private static readonly string ByteOrderMark = Bytes.GetString(Encoding.UTF8.GetPreamble());

        public SteamConfigText(string text) { this.text = text; Parse(); }

        /// <summary>
        /// Modifie le fichier sans le décoder : tout ce qui entoure les valeurs demandées garde ses octets,
        /// même un nom de joueur mal encodé, que le passage par UTF-8 abîmerait.
        /// </summary>
        public static byte[] Edit(byte[] file, IDictionary<int, string> changes)
        {
            Dictionary<int, string> encoded = changes.ToDictionary(c => c.Key, c => Bytes.GetString(Encoding.UTF8.GetBytes(c.Value)));
            return Bytes.GetBytes(new SteamConfigText(Bytes.GetString(file)).With(encoded));
        }

        public bool Has(int appId) { return apps.ContainsKey(appId); }
        public string Get(int appId) { App a; return apps.TryGetValue(appId, out a) ? a.Value : ""; }
        public IEnumerable<int> AppIds { get { return apps.Keys; } }

        public string With(IDictionary<int, string> changes)
        {
            string newline = text.Contains("\r\n") ? "\r\n" : "\n";
            const string appTabs = "\t\t\t\t\t", keyTabs = "\t\t\t\t\t\t";
            var edits = new List<Tuple<int, int, string>>();
            foreach (var change in changes)
            {
                string value = change.Value.Replace("\\", "\\\\").Replace("\"", "\\\"");
                string entry = newline + keyTabs + "\"LaunchOptions\"\t\t\"" + value + "\"";
                App app;
                if (!apps.TryGetValue(change.Key, out app))
                {
                    if (appsBody < 0) throw new FormatException("section des jeux introuvable dans la configuration de Steam.");
                    edits.Add(Tuple.Create(appsBody, 0, newline + appTabs + "\"" + change.Key + "\"" + newline + appTabs + "{" + entry + newline + appTabs + "}"));
                }
                else if (app.ValueStart < 0) edits.Add(Tuple.Create(app.BodyStart, 0, entry));
                else edits.Add(Tuple.Create(app.ValueStart, app.ValueEnd - app.ValueStart, value));
            }
            var result = new StringBuilder(text);
            foreach (var e in edits.OrderByDescending(e => e.Item1)) result.Remove(e.Item1, e.Item2).Insert(e.Item1, e.Item3);
            string updated = result.ToString();

            // Relecture : on n'écrit que si chaque jeu a exactement la valeur attendue.
            var check = new SteamConfigText(updated);
            foreach (int id in apps.Keys.Union(changes.Keys))
            {
                string expected;
                if (!changes.TryGetValue(id, out expected)) expected = Get(id);
                if (!check.Has(id) || check.Get(id) != expected) throw new FormatException("la configuration de Steam n'a pas pu être modifiée sans risque.");
            }
            return updated;
        }

        private void Parse()
        {
            var path = new List<string>();
            string key = null;
            int i = text.StartsWith(ByteOrderMark, StringComparison.Ordinal) ? ByteOrderMark.Length : 0;
            while (i < text.Length)
            {
                char c = text[i];
                if (Blank(c) || c == '\uFEFF') { i++; continue; }
                if (c == '/' && i + 1 < text.Length && text[i + 1] == '/') { while (i < text.Length && text[i] != '\n') i++; continue; }
                if (c == '[') { while (i < text.Length && text[i] != ']') i++; i++; continue; }
                if (c == '{')
                {
                    if (key == null) throw Broken();
                    path.Add(key); key = null; i++;
                    if (InApps(path, 0)) appsBody = i;
                    int id;
                    if (InApps(path, 1) && int.TryParse(path[path.Count - 1], out id) && !apps.ContainsKey(id)) apps[id] = new App { BodyStart = i };
                    continue;
                }
                if (c == '}')
                {
                    if (path.Count == 0 || key != null) throw Broken();
                    path.RemoveAt(path.Count - 1); i++;
                    continue;
                }

                int start, end;
                string token = Token(ref i, out start, out end);
                if (key == null) { key = token; continue; }
                int app;
                if (InApps(path, 1) && key.Equals("LaunchOptions", StringComparison.OrdinalIgnoreCase) && int.TryParse(path[path.Count - 1], out app))
                {
                    apps[app].ValueStart = start; apps[app].ValueEnd = end; apps[app].Value = token;
                }
                key = null;
            }
            if (path.Count != 0 || key != null) throw Broken();
        }

        /// <summary>Seulement les blancs ASCII : le dernier octet de « à », lu seul, passerait sinon pour une espace.</summary>
        private static bool Blank(char c) { return c == ' ' || (c >= '\t' && c <= '\r'); }

        private string Token(ref int i, out int start, out int end)
        {
            var value = new StringBuilder();
            if (text[i] != '"')
            {
                start = i;
                while (i < text.Length && !Blank(text[i]) && text[i] != '{' && text[i] != '}' && text[i] != '"') value.Append(text[i++]);
                end = i;
                return value.ToString();
            }
            start = ++i;
            while (i < text.Length && text[i] != '"')
            {
                if (text[i] == '\\' && i + 1 < text.Length)
                {
                    char n = text[++i];
                    value.Append(n == 'n' ? '\n' : n == 't' ? '\t' : n);
                }
                else value.Append(text[i]);
                i++;
            }
            if (i >= text.Length) throw Broken();
            end = i++;
            return value.ToString();
        }

        private static bool InApps(List<string> path, int below)
        {
            if (path.Count != AppsPath.Length + below) return false;
            for (int i = 0; i < AppsPath.Length; i++) if (!path[i].Equals(AppsPath[i], StringComparison.OrdinalIgnoreCase)) return false;
            return true;
        }

        private static FormatException Broken() { return new FormatException("la configuration de Steam est incomplète ou illisible."); }
    }

    public enum SteamLinkState
    {
        /// <summary>Jeu inconnu de Steam sur ce PC, ou lancement sur mesure : à faire à la main.</summary>
        Manual,
        /// <summary>Sera réglé dès que Steam sera fermé.</summary>
        Waiting,
        Ready,
        /// <summary>Le fichier de Steam n'a pas pu être lu ou écrit : SteamLink.LastError dit pourquoi.</summary>
        Failed
    }

    /// <summary>Garde les options de lancement Steam en accord avec les règles, uniquement quand Steam est fermé.</summary>
    public sealed class SteamLink
    {
        private const int BackupsPerAccount = 5;
        /// <summary>Après un échec, on réessaie même si rien n'a changé dans les fichiers : la cause a pu disparaître.</summary>
        private static readonly TimeSpan RereadDelay = TimeSpan.FromSeconds(2), RewriteDelay = TimeSpan.FromSeconds(30);
        private readonly object gate = new object();
        private readonly RuleStore store;
        private readonly string backupDir;
        private readonly Func<string> findSteam, steamRefusal;
        private string steamRoot;
        private readonly Func<bool> steamRunning;
        private readonly Func<int, bool> steamKnows;

        private string cacheKey, failedKey;
        private string readError, writeError;
        /// <summary>Le compte utilisé en dernier est illisible : on ne peut rien dire des règles.</summary>
        private bool blind;
        private DateTime rereadAt, rewriteAt;
        private Dictionary<string, Dictionary<int, string>> work = new Dictionary<string, Dictionary<int, string>>();
        private Dictionary<string, SteamLinkState> states = new Dictionary<string, SteamLinkState>();
        private HashSet<int> callers = new HashSet<int>(), stuck = new HashSet<int>();
        /// <summary>Les options de lancement de « callers », et de « stuck ».</summary>
        private List<string> calls = new List<string>(), stuckCalls = new List<string>();

        /// <summary>Pourquoi un fichier de Steam ne peut pas être lu ou écrit en ce moment, à montrer à l'utilisateur ; null si tout va bien.</summary>
        public string LastError { get { lock (gate) return writeError ?? readError; } }

        /// <param name="steam">Son dossier est redemandé à chaque passage : Windows a pu refuser de le donner au démarrage.</param>
        public SteamLink(RuleStore store, string dataDir, Steam steam) : this(store, dataDir, () => steam.Folder, () => steam.RegistryError, steam.IsRunning, id => steam.NameOf(id) != null) { }

        public SteamLink(RuleStore store, string dataDir, string steamRoot, Func<bool> steamRunning, Func<int, bool> steamKnows) : this(store, dataDir, () => steamRoot, () => null, steamRunning, steamKnows) { }

        private SteamLink(RuleStore store, string dataDir, Func<string> findSteam, Func<string> steamRefusal, Func<bool> steamRunning, Func<int, bool> steamKnows)
        {
            this.store = store;
            this.findSteam = findSteam;
            this.steamRefusal = steamRefusal;
            this.steamRunning = steamRunning;
            this.steamKnows = steamKnows;
            backupDir = Path.Combine(dataDir, "sauvegarde-steam");
        }

        public bool HasWork { get { lock (gate) { Plan(false); return work.Count > 0; } } }
        public bool SteamOpen { get { return steamRunning(); } }
        /// <summary>Jeux dont les options de lancement appellent ProcessLight en ce moment, d'après les fichiers de Steam.</summary>
        public List<int> Callers { get { lock (gate) { Plan(false); return callers.ToList(); } } }
        /// <summary>Parmi eux, ceux dont la ligne a été écrite autrement : ProcessLight ne sait pas la retirer.</summary>
        public List<int> Stuck { get { lock (gate) { Plan(false); return stuck.ToList(); } } }

        /// <summary>Jeux ajoutés à la main dans Steam et qui appellent ProcessLight. Il sait les trouver, pas les modifier.</summary>
        /// <param name="refusal">Pourquoi un fichier n'a pas pu être lu, ou null.</param>
        public List<string> AddedByHand(out string refusal)
        {
            refusal = null;
            var names = new List<string>();
            try
            {
                foreach (string added in HandAdded())
                {
                    // Fichier binaire : un octet 1, la clé, un zéro, le texte, un zéro. Le nom de chaque jeu vient avant son programme et ses options.
                    foreach (Match m in Regex.Matches(added, "\u0001AppName\0([^\0]*)\0(.*?)(?=\u0001AppName\0|\\z)", RegexOptions.IgnoreCase | RegexOptions.Singleline))
                        if (CallsUs(m.Groups[2].Value)) names.Add(m.Groups[1].Value);
                }
            }
            catch (Exception e)
            {
                if (!Foreseen(e)) throw;
                refusal = e.Message;
            }
            return names;
        }

        /// <summary>Pour chaque compte qui en a, la liste des jeux ajoutés à la main, telle que Steam l'écrit.</summary>
        private List<string> HandAdded()
        {
            List<FileInfo> accounts;
            lock (gate) accounts = Accounts();
            return accounts.Select(a => Path.Combine(a.DirectoryName, "shortcuts.vdf")).Where(File.Exists).Select(f => Disk.Read(f)).ToList();
        }

        /// <summary>Ce fichier de lancement est appelé par une ligne que ProcessLight ne sait pas retirer : c'est à l'utilisateur de l'effacer.</summary>
        public bool CalledByHand(string launchFile)
        {
            lock (gate)
                try { Plan(false); return stuckCalls.Concat(HandAdded()).Any(c => Names(c, launchFile)); }
                catch (Exception e)
                {
                    if (!Foreseen(e)) throw;
                    return false; // le fichier de lancement reste, et RuleStore.SweepError dit pourquoi
                }
        }

        private static bool Names(string options, string launchFile) { return options.IndexOf(launchFile, StringComparison.OrdinalIgnoreCase) >= 0; }

        /// <summary>Plus rien dans Steam n'appelle ce fichier de lancement : l'effacer n'empêchera aucun jeu de démarrer.</summary>
        /// <param name="viaSteam">Il a servi à un jeu Steam. Ouvert, Steam garde ses options en mémoire et peut les réécrire : on attend qu'il se ferme.</param>
        private bool Unused(string launchFile, bool viaSteam)
        {
            if (readError != null || writeError != null || calls.Concat(HandAdded()).Any(c => Names(c, launchFile))) return false;
            // Steam introuvable parce que Windows le cache, ou que son disque est débranché : il appelle peut-être encore ce fichier.
            if (steamRoot == null ? steamRefusal() != null : !Directory.Exists(Path.GetPathRoot(steamRoot))) return false;
            return !viaSteam || !steamRunning();
        }

        public SteamLinkState StateOf(Rule rule)
        {
            lock (gate)
            {
                Plan(false);
                if (rule == null || !Wanted(rule)) return SteamLinkState.Manual;
                if (blind) return SteamLinkState.Failed;
                SteamLinkState state;
                if (!states.TryGetValue(rule.Exe, out state)) return SteamLinkState.Manual;
                return state == SteamLinkState.Waiting && writeError != null ? SteamLinkState.Failed : state;
            }
        }

        /// <summary>Écrit ce qui est en attente si Steam est fermé, remet les fichiers qu'il appelle encore, puis efface ce que les règles supprimées ont laissé.</summary>
        /// <returns>Vrai si Steam est maintenant en accord avec les règles.</returns>
        public bool Sync()
        {
            lock (gate)
            {
                bool agreed = Settle();
                store.Restore(calls.SelectMany(LaunchNames).Distinct(StringComparer.OrdinalIgnoreCase));
                store.Sweep(Unused);
                return agreed;
            }
        }

        private bool Settle()
        {
            Plan(true);
            if (work.Count == 0) { writeError = null; return readError == null; }
            if ((cacheKey == failedKey && DateTime.UtcNow < rewriteAt) || steamRunning()) return false;
            try
            {
                foreach (var file in work)
                {
                    byte[] updated = SteamConfigText.Edit(Disk.ReadBytes(file.Key), file.Value);
                    Backup(file.Key);
                    Disk.Write(file.Key, updated);
                }
                writeError = null;
            }
            catch (Exception e)
            {
                if (!Foreseen(e)) throw;
                writeError = e.Message;
                failedKey = cacheKey;
                rewriteAt = DateTime.UtcNow + RewriteDelay;
                return false;
            }
            cacheKey = null;
            Plan(true);
            return work.Count == 0 && readError == null;
        }

        /// <summary>Fichier de Steam absent, verrouillé, interdit ou abîmé.</summary>
        private static bool Foreseen(Exception e) { return Disk.Refused(e) || e is FormatException; }

        private static bool Wanted(Rule rule) { return rule.UsesSteam && rule.AppId > 0; }

        /// <summary>Compare les fichiers de Steam aux règles. Ne relit que si quelque chose a changé.</summary>
        /// <param name="retry">Relire aussi, de temps en temps, un fichier qui n'a pas pu l'être.</param>
        private void Plan(bool retry)
        {
            List<FileInfo> files;
            string key;
            try
            {
                files = Accounts();
                key = store.Revision + "|" + string.Join("|", files.Select(f => f.FullName + f.LastWriteTimeUtc.Ticks + ":" + f.Length));
            }
            catch (Exception e)
            {
                if (!Foreseen(e)) throw;
                readError = e.Message;
                blind = true;
                cacheKey = null;
                return;
            }
            if (key == cacheKey && !(retry && readError != null && DateTime.UtcNow >= rereadAt)) return;

            readError = null;
            blind = false;
            rereadAt = DateTime.MaxValue;
            var newWork = new Dictionary<string, Dictionary<int, string>>();
            var newStates = new Dictionary<string, SteamLinkState>(StringComparer.OrdinalIgnoreCase);
            var configs = new List<KeyValuePair<string, SteamConfigText>>();
            foreach (FileInfo f in files)
            {
                try { configs.Add(new KeyValuePair<string, SteamConfigText>(f.FullName, new SteamConfigText(Disk.Read(f.FullName)))); }
                catch (Exception e)
                {
                    if (!Foreseen(e)) throw;
                    readError = readError ?? e.Message;
                    blind |= f == files[0];
                    if (!(e is FormatException)) rereadAt = DateTime.UtcNow + RereadDelay; // abîmé, il le restera tant que Steam ne l'a pas réécrit
                }
            }

            // Un jeu Steam n'a qu'une ligne de lancement : une seule règle peut l'utiliser.
            List<Rule> wanted = store.All().Where(Wanted).GroupBy(r => r.AppId).Select(g => g.First()).ToList();
            foreach (Rule rule in wanted)
            {
                // Tous les comptes qui ont déjà ce jeu ; sinon le compte utilisé en dernier.
                var targets = configs.Where(c => c.Value.Has(rule.AppId)).ToList();
                if (targets.Count == 0 && !blind && steamKnows(rule.AppId)) targets = configs.Take(1).ToList();
                if (targets.Count == 0) continue;
                SteamLinkState state = SteamLinkState.Ready;
                foreach (var target in targets)
                {
                    string now = target.Value.Get(rule.AppId), then = LaunchOptions.Merge(now, store.LaunchFile(rule.Exe));
                    if (then == now) continue;
                    if (then == null || Damaged(now)) { state = SteamLinkState.Manual; break; }
                    state = SteamLinkState.Waiting;
                    Add(newWork, target.Key, rule.AppId, then);
                }
                newStates[rule.Exe] = state;
            }

            // Règle supprimée : on retire notre ligne et on laisse les autres options.
            var keep = new HashSet<int>(wanted.Select(r => r.AppId));
            callers = new HashSet<int>();
            stuck = new HashSet<int>();
            calls = new List<string>();
            stuckCalls = new List<string>();
            foreach (var config in configs)
                foreach (int id in config.Value.AppIds)
                {
                    string now = config.Value.Get(id), then = LaunchOptions.Remove(now);
                    if (!CallsUs(now)) continue;
                    callers.Add(id);
                    calls.Add(now);
                    if (CallsUs(then) || Damaged(now)) { stuck.Add(id); stuckCalls.Add(now); }
                    if (!keep.Contains(id) && then != now && !Damaged(now)) Add(newWork, config.Key, id, then);
                }

            work = newWork;
            states = newStates;
            cacheKey = key;
        }

        /// <summary>Ces options contiennent un octet que la lecture en UTF-8 a remplacé : les réécrire le perdrait.</summary>
        private static bool Damaged(string options) { return options.IndexOf('\uFFFD') >= 0; }

        /// <summary>Ce texte appelle un fichier de lancement de ProcessLight, ou de Winlight.</summary>
        private bool CallsUs(string options) { return Calls(options, store.LaunchDirectory) || Calls(options, "\\" + FormerName.Name + "\\lancement"); }
        private static bool Calls(string options, string launchDir) { return options.IndexOf(launchDir + "\\", StringComparison.OrdinalIgnoreCase) >= 0; }

        /// <summary>Noms, sans extension, des fichiers de lancement que ces options appellent. Seulement ceux que RuleStore a pu écrire.</summary>
        private IEnumerable<string> LaunchNames(string options) { return Regex.Matches(options, Regex.Escape(store.LaunchDirectory + "\\") + @"([a-z0-9_-]+)\.cmd", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant).Cast<Match>().Select(m => m.Groups[1].Value); }

        private static void Add(Dictionary<string, Dictionary<int, string>> work, string file, int appId, string value)
        {
            Dictionary<int, string> changes;
            if (!work.TryGetValue(file, out changes)) work[file] = changes = new Dictionary<int, string>();
            changes[appId] = value;
        }

        private List<FileInfo> Accounts()
        {
            // Aucune règle ne passe ni n'est passée par Steam : ses fichiers ne regardent pas ProcessLight.
            // Le dossier des copies dit qu'il les a déjà modifiés : une ancienne ligne peut y revenir, même une fois tout effacé ici.
            if (!store.All().Any(Wanted) && !Directory.Exists(backupDir) && !Directory.EnumerateFiles(store.LaunchDirectory, "*.cmd").Any()) return new List<FileInfo>();
            steamRoot = findSteam() ?? steamRoot;
            string users = steamRoot == null ? null : Path.Combine(steamRoot, "userdata");
            if (users == null || !Directory.Exists(users)) return new List<FileInfo>();
            return new DirectoryInfo(users).GetDirectories()
                .Select(d => new FileInfo(Path.Combine(d.FullName, @"config\localconfig.vdf")))
                .Where(f => f.Exists).OrderByDescending(f => f.LastWriteTimeUtc).ToList();
        }

        private void Backup(string file)
        {
            Directory.CreateDirectory(backupDir);
            string account = new DirectoryInfo(Path.GetDirectoryName(file)).Parent.Name;
            string copy = Path.Combine(backupDir, account + "-" + DateTime.Now.ToString("yyyyMMdd-HHmmss-fff") + ".vdf");
            File.Copy(file, copy, true);
            File.SetAttributes(copy, FileAttributes.Normal); // une copie en lecture seule bloquerait le ménage
            // Garde la toute première copie (avant ProcessLight) et les plus récentes.
            foreach (string old in Directory.GetFiles(backupDir, account + "-*.vdf").OrderBy(f => f, StringComparer.Ordinal).Skip(1).Reverse().Skip(BackupsPerAccount)) File.Delete(old);
        }
    }
}
