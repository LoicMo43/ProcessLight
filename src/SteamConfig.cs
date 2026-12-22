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

        public SteamConfigText(string text) { this.text = text; Parse(); }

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
                    if (appsBody < 0) throw new FormatException("Section des jeux introuvable dans la configuration de Steam.");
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
                if (!check.Has(id) || check.Get(id) != expected) throw new FormatException("La configuration de Steam n'a pas pu être modifiée sans risque.");
            }
            return updated;
        }

        private void Parse()
        {
            var path = new List<string>();
            string key = null;
            int i = 0;
            while (i < text.Length)
            {
                char c = text[i];
                if (char.IsWhiteSpace(c) || c == '\uFEFF') { i++; continue; }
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

        private string Token(ref int i, out int start, out int end)
        {
            var value = new StringBuilder();
            if (text[i] != '"')
            {
                start = i;
                while (i < text.Length && !char.IsWhiteSpace(text[i]) && text[i] != '{' && text[i] != '}' && text[i] != '"') value.Append(text[i++]);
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

        private static FormatException Broken() { return new FormatException("La configuration de Steam est incomplète ou illisible."); }
    }

    public enum SteamLinkState
    {
        /// <summary>Jeu inconnu de Steam sur ce PC, ou lancement sur mesure : à faire à la main.</summary>
        Manual,
        /// <summary>Sera réglé dès que Steam sera fermé.</summary>
        Waiting,
        Ready
    }

    /// <summary>Garde les options de lancement Steam en accord avec les règles, uniquement quand Steam est fermé.</summary>
    public sealed class SteamLink
    {
        private const int BackupsPerAccount = 5;
        private readonly object gate = new object();
        private readonly RuleStore store;
        private readonly string steamRoot, backupDir;
        private readonly Func<bool> steamRunning;
        private readonly Func<int, bool> steamKnows;

        private string cacheKey, failedKey;
        private Dictionary<string, Dictionary<int, string>> work = new Dictionary<string, Dictionary<int, string>>();
        private Dictionary<string, SteamLinkState> states = new Dictionary<string, SteamLinkState>();

        /// <summary>Dernier problème rencontré, à montrer à l'utilisateur ; null si tout va bien.</summary>
        public string LastError { get; private set; }

        public SteamLink(RuleStore store, string dataDir, string steamRoot, Func<bool> steamRunning, Func<int, bool> steamKnows)
        {
            this.store = store;
            this.steamRoot = steamRoot;
            this.steamRunning = steamRunning;
            this.steamKnows = steamKnows;
            backupDir = Path.Combine(dataDir, "sauvegarde-steam");
        }

        public bool HasWork { get { lock (gate) { Plan(); return work.Count > 0; } } }

        public SteamLinkState StateOf(Rule rule)
        {
            lock (gate)
            {
                Plan();
                SteamLinkState state;
                return rule != null && Wanted(rule) && states.TryGetValue(rule.Exe, out state) ? state : SteamLinkState.Manual;
            }
        }

        /// <summary>Écrit ce qui est en attente si Steam est fermé.</summary>
        /// <returns>Vrai si Steam est maintenant en accord avec les règles.</returns>
        public bool Sync()
        {
            lock (gate)
            {
                Plan();
                if (work.Count == 0) return true;
                if (cacheKey == failedKey || steamRunning()) return false; // après un échec, on attend qu'un fichier ou une règle change
                try
                {
                    foreach (var file in work)
                    {
                        string text = File.ReadAllText(file.Key, Encoding.UTF8);
                        string updated = new SteamConfigText(text).With(file.Value);
                        Backup(file.Key);
                        RuleStore.WriteAtomic(file.Key, updated, new UTF8Encoding(false));
                    }
                    LastError = null;
                }
                catch (Exception e)
                {
                    if (!(e is IOException || e is UnauthorizedAccessException || e is FormatException)) throw;
                    LastError = e.Message;
                    failedKey = cacheKey;
                    return false;
                }
                cacheKey = null;
                Plan();
                return work.Count == 0;
            }
        }

        private static bool Wanted(Rule rule) { return rule.UsesSteam && rule.AppId > 0; }

        /// <summary>Compare les fichiers de Steam aux règles. Ne relit que si quelque chose a changé.</summary>
        private void Plan()
        {
            List<FileInfo> files = Accounts();
            string key = store.Revision + "|" + string.Join("|", files.Select(f => f.FullName + f.LastWriteTimeUtc.Ticks + ":" + f.Length));
            if (key == cacheKey) return;

            var newWork = new Dictionary<string, Dictionary<int, string>>();
            var newStates = new Dictionary<string, SteamLinkState>(StringComparer.OrdinalIgnoreCase);
            var configs = new List<KeyValuePair<string, SteamConfigText>>();
            foreach (FileInfo f in files)
            {
                try { configs.Add(new KeyValuePair<string, SteamConfigText>(f.FullName, new SteamConfigText(File.ReadAllText(f.FullName, Encoding.UTF8)))); }
                catch (FormatException e) { LastError = e.Message; }
                catch (IOException) { return; } // Steam est en train d'écrire : on réessaiera
            }

            // Un jeu Steam n'a qu'une ligne de lancement : une seule règle peut l'utiliser.
            List<Rule> wanted = store.All().Where(Wanted).GroupBy(r => r.AppId).Select(g => g.First()).ToList();
            foreach (Rule rule in wanted)
            {
                // Tous les comptes qui ont déjà ce jeu ; sinon le compte utilisé en dernier.
                var targets = configs.Where(c => c.Value.Has(rule.AppId)).ToList();
                if (targets.Count == 0 && steamKnows(rule.AppId)) targets = configs.Take(1).ToList();
                if (targets.Count == 0) continue;
                SteamLinkState state = SteamLinkState.Ready;
                foreach (var target in targets)
                {
                    string now = target.Value.Get(rule.AppId), then = LaunchOptions.Merge(now, store.LaunchFile(rule.Exe));
                    if (then == null) { state = SteamLinkState.Manual; break; }
                    if (then == now) continue;
                    state = SteamLinkState.Waiting;
                    Add(newWork, target.Key, rule.AppId, then);
                }
                newStates[rule.Exe] = state;
            }

            // Règle supprimée : on retire notre ligne et on laisse les autres options.
            var keep = new HashSet<int>(wanted.Select(r => r.AppId));
            foreach (var config in configs)
                foreach (int id in config.Value.AppIds)
                    if (!keep.Contains(id) && (Calls(config.Value.Get(id), store.LaunchDirectory) || Calls(config.Value.Get(id), "\\" + FormerName.Name + "\\lancement")))
                        Add(newWork, config.Key, id, LaunchOptions.Remove(config.Value.Get(id)));

            work = newWork;
            states = newStates;
            cacheKey = key;
        }

        private static bool Calls(string options, string launchDir) { return options.IndexOf(launchDir + "\\", StringComparison.OrdinalIgnoreCase) >= 0; }

        private static void Add(Dictionary<string, Dictionary<int, string>> work, string file, int appId, string value)
        {
            Dictionary<int, string> changes;
            if (!work.TryGetValue(file, out changes)) work[file] = changes = new Dictionary<int, string>();
            changes[appId] = value;
        }

        private List<FileInfo> Accounts()
        {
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
