using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Web.Script.Serialization;

namespace ProcessLight
{
    public enum ResetState
    {
        /// <summary>ProcessLight n'a rien réglé ici.</summary>
        Nothing,
        /// <summary>Changera si l'utilisateur confirme.</summary>
        Planned,
        Done,
        /// <summary>Attend quelque chose : un programme à fermer, un geste de l'utilisateur, ou les autres étapes.</summary>
        Left,
        /// <summary>Windows ou le disque a refusé.</summary>
        Failed,
        /// <summary>ProcessLight ne pourra pas le faire : il ne sait plus ce qu'il fallait remettre.</summary>
        Lost
    }

    /// <summary>Une ligne de la page « Tout remettre comme avant ».</summary>
    public sealed class ResetStep
    {
        internal string Key;
        public string Title { get; internal set; }
        /// <summary>Ce qui va changer, ce qui a été fait, ou ce qui reste.</summary>
        public string Text { get; internal set; }
        public ResetState State { get; internal set; }
        public string Word { get { return new[] { "Rien à changer", "", "Fait", "Reste", "Bloqué", "Perdu" }[(int)State]; } }
        /// <summary>Plus rien à attendre de ProcessLight pour cette ligne.</summary>
        public bool Settled { get { return State == ResetState.Nothing || State == ResetState.Done || State == ResetState.Lost; } }
    }

    /// <summary>
    /// « Tout remettre comme avant » : défait ce que ProcessLight a réglé dans Windows et dans Steam.
    /// La demande reste sur le disque jusqu'au bout, car Steam peut n'être fermé que demain, après un redémarrage du PC.
    /// L'état affiché est relu dans Windows, dans Steam et dans les règles, jamais supposé. S'utilise depuis le thread de l'interface.
    /// </summary>
    public sealed class Reset
    {
        /// <summary>Ce que l'utilisateur a confirmé.</summary>
        private sealed class Request
        {
            /// <summary>Une règle plus récente a été créée depuis : elle n'est pas visée.</summary>
            public long Asked { get; set; }
            /// <summary>Phrase à montrer une fois l'étape constatée terminée ; vide s'il n'y avait rien à y faire.</summary>
            public Dictionary<string, string> Facts { get; set; }
            /// <summary>Jeux protégés ouverts à ce moment-là, par nom de fichier : ils gardent leurs cœurs jusqu'à leur fermeture.</summary>
            public Dictionary<string, string> OpenGames { get; set; }
            /// <summary>Noms des jeux Steam, par numéro : une fois les règles supprimées, Steam ne les connaît pas forcément.</summary>
            public Dictionary<string, string> SteamGames { get; set; }
        }

        private const string Rules = "regles", Launch = "steam", Threads = "threads", Power = "alimentation", Links = "raccourcis", Startup = "demarrage", Note = "demande";
        private const string Trouble = "ProcessLight n'arrive pas à tout remettre comme avant", Ongoing = "En cours.";
        private static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(30);

        private readonly Watch watch;
        private readonly RuleStore store;
        private readonly Engine engine;
        private readonly SteamLink link;
        private readonly ShortThreads shortThreads;
        private readonly PowerModes powerModes;
        private readonly Hotkeys hotkeys;
        private readonly AutoStart startup;
        /// <summary>Où ProcessLight crée ses raccourcis.</summary>
        public readonly string Desktop;
        private readonly string file;
        private readonly Func<DateTime> clock;

        private Request request;
        private bool loaded, unsaved;
        private readonly Dictionary<string, string> errors = new Dictionary<string, string>();
        private readonly Dictionary<string, DateTime> retries = new Dictionary<string, DateTime>();
        private List<string> links = new List<string>();
        private DateTime linksSeen;

        /// <summary>L'utilisateur a confirmé, et il reste quelque chose à faire.</summary>
        public bool Asked { get { return request != null && !Finished; } }
        /// <summary>Tout a été fait depuis l'ouverture de ProcessLight.</summary>
        public bool Finished { get; private set; }

        /// <param name="desktop">Où ProcessLight crée ses raccourcis.</param>
        /// <param name="clock">Heure qu'il est, en temps universel ; remplacée dans les tests.</param>
        public Reset(Watch watch, ShortThreads shortThreads, PowerModes powerModes, Hotkeys hotkeys, AutoStart startup, string desktop, Func<DateTime> clock = null)
        {
            this.watch = watch;
            this.shortThreads = shortThreads;
            this.powerModes = powerModes;
            this.hotkeys = hotkeys;
            this.startup = startup;
            Desktop = desktop;
            this.clock = clock ?? (() => DateTime.UtcNow);
            store = watch.Store;
            engine = watch.Engine;
            link = watch.Link;
            file = Path.Combine(store.DataDirectory, "tout-remettre.json");
            Load();
        }

        // ---- Déroulement ----

        /// <summary>L'utilisateur a confirmé. La demande est notée avant de toucher à quoi que ce soit : coupé au milieu, ProcessLight saura finir.</summary>
        /// <param name="open">Programmes ouverts.</param>
        /// <exception cref="IOException">La demande n'a pas pu être notée : rien n'a été changé.</exception>
        public void Start(IEnumerable<ProgramEntry> open)
        {
            Forget();
            List<Rule> rules = store.All();
            Dictionary<string, ResetStep> plan = Steps(open).ToDictionary(s => s.Key);
            Func<string, string, string> once = (key, fact) => plan.ContainsKey(key) && plan[key].State != ResetState.Nothing ? fact ?? plan[key].Text : "";
            List<int> callers = link.Callers;
            var asked = new Request
            {
                Asked = rules.Select(r => r.Updated).Concat(new[] { DateTime.UtcNow.Ticks }).Max(),
                Facts = new Dictionary<string, string> { { Launch, once(Launch, SteamText(callers.Select(GameName).ToList())) }, { Links, once(Links, null) }, { Startup, once(Startup, "Désactivé.") } },
                OpenGames = open.Where(e => e.Count > 0 && rules.Any(r => r.Protected && Same(r.Exe, e.Exe))).ToDictionary(e => e.Exe, e => e.Title),
                SteamGames = callers.ToDictionary(id => id.ToString(), GameName)
            };
            Write(asked);
            request = asked;
            Continue();
        }

        /// <summary>Avance autant que possible. À appeler à chaque passage, fenêtre ouverte ou fermée.</summary>
        /// <returns>Vrai une seule fois, quand tout vient d'être constaté terminé.</returns>
        public bool Continue()
        {
            if (!loaded) Load();
            if (Asked && ChangedSince) Forget();
            if (!Asked) return false;

            if (!request.Facts.ContainsKey(Rules)) Do(Rules, DeleteRules);
            if (!request.Facts.ContainsKey(Threads)) Do(Threads, RestoreThreads);
            if (!request.Facts.ContainsKey(Power)) Do(Power, RestorePower);
            Do(Links, delegate { foreach (string shortcut in OurLinks()) File.Delete(shortcut); });
            Do(Launch, delegate { link.Sync(); });
            // En dernier : si le PC s'éteint avant la fin, Windows rouvrira ProcessLight et il terminera.
            if (Steps(null).Where(s => s.Key != Startup).All(s => s.Settled)) Do(Startup, delegate { if (startup.Registered) startup.Enabled = false; });
            if (unsaved) Do(Note, delegate { Write(request); unsaved = false; });
            watch.Signal(Trouble, errors.Values.FirstOrDefault());

            if (!Steps(null).All(s => s.Settled)) return false;
            Finished = true;
            Erase();
            return true;
        }

        /// <summary>L'utilisateur a de nouveau réglé quelque chose : il continue avec ProcessLight, on ne défait pas ce choix-là.</summary>
        private bool ChangedSince
        {
            get
            {
                return store.All().Any(r => request.Facts.ContainsKey(Rules) || r.Updated > request.Asked)
                    || (request.Facts.ContainsKey(Threads) && ThreadsPlan() != null)
                    || (request.Facts.ContainsKey(Power) && PowerPlan() != null);
            }
        }

        private void Forget()
        {
            if (request != null) Erase();
            request = null;
            Finished = unsaved = false;
            errors.Clear();
            retries.Clear();
            if (loaded) watch.Signal(Trouble, null);
        }

        /// <summary>Exécute une étape. Refusée, elle sera retentée plus tard et n'empêche pas les autres.</summary>
        private void Do(string key, Action action)
        {
            DateTime next;
            if (retries.TryGetValue(key, out next) && clock() < next) return;
            try { action(); errors.Remove(key); retries.Remove(key); }
            catch (Exception e)
            {
                errors[key] = Explain(e);
                retries[key] = clock() + RetryDelay;
            }
        }

        private string Explain(Exception e)
        {
            if (!(Disk.Refused(e) || e is ExternalException)) watch.Journal.Add("le retour en arrière", e);
            return e.Message;
        }

        // ---- Ce qui est constaté ----

        /// <summary>Chaque étape, telle qu'elle est en ce moment. Sans demande en cours : ce qui changera si l'utilisateur confirme.</summary>
        /// <param name="open">Programmes ouverts, pour citer les jeux qui gardent leurs cœurs.</param>
        public List<ResetStep> Look(IEnumerable<ProgramEntry> open)
        {
            List<ResetStep> steps = Steps(open);
            if (!Finished || steps.All(s => s.Settled)) return steps;
            Forget(); // quelque chose a été réglé depuis : ce n'est plus terminé
            return Steps(open);
        }

        private List<ResetStep> Steps(IEnumerable<ProgramEntry> open)
        {
            ResetStep rules = Step(Rules, "Règles et cœurs", RulesPlan, RulesLeft), threads = Step(Threads, "Threads courts", ThreadsPlan, ThreadsLeft), power = Step(Power, "Mode d'alimentation", PowerPlan, PowerLeft), shortcuts = Step(Links, "Raccourcis du Bureau", LinksPlan, LinksPlan);
            List<string> games = StillOpen(open ?? new ProgramEntry[0]);
            if (games.Count > 0) rules.Text += (rules.Text.Length > 0 ? " " : "") + Names(games) + (games.Count == 1 ? " est ouvert : il garde ses cœurs jusqu'à sa fermeture" : " sont ouverts : ils gardent leurs cœurs jusqu'à leur fermeture") + ", car ProcessLight n'ouvre pas un jeu protégé.";
            if (threads.State == ResetState.Nothing && shortThreads.Lost)
            {
                threads.State = ResetState.Lost;
                threads.Text = "Les valeurs d'origine notées étaient illisibles : ProcessLight ne sait plus quoi remettre." + (shortThreads.InForce.HasValue ? " Windows utilise " + Proof.Quote(ShortThreads.NameOf(shortThreads.InForce.Value)) + "." : "");
            }
            if (power.State == ResetState.Nothing && powerModes.Lost)
            {
                power.State = ResetState.Lost;
                power.Text = "Le mode d'origine noté était illisible : ProcessLight ne sait plus lequel remettre. Choisissez-le dans « Ce PC ».";
            }
            var steps = new List<ResetStep> { rules, Step(Launch, "Steam", SteamPlan, SteamLeft), threads };
            if (power.State != ResetState.Nothing) steps.Add(power); // seulement si ProcessLight l'a changé
            if (shortcuts.State != ResetState.Nothing) steps.Add(shortcuts); // la plupart des gens n'en ont jamais créé
            steps.Add(Step(Startup, "Démarrage avec Windows", () => startup.Registered ? "Désactivé en dernier, une fois le reste terminé." : null,
                () => startup.Registered ? "Désactivé une fois le reste terminé. Si le PC s'éteint avant, ProcessLight pourra finir au prochain démarrage." : null));
            return steps;
        }

        /// <param name="plan">Ce qui va changer, ou null s'il n'y a rien à changer.</param>
        /// <param name="left">Une fois confirmé, ce qui reste, ou null si c'est terminé.</param>
        private ResetStep Step(string key, string title, Func<string> plan, Func<string> left)
        {
            Func<ResetState, string, ResetStep> step = (state, text) => new ResetStep { Key = key, Title = title, State = state, Text = text };
            string refusal, fact;
            if (errors.TryGetValue(key, out refusal)) return step(ResetState.Failed, refusal);
            try
            {
                refusal = key == Rules ? engine.OriginalsError : key == Launch ? link.LastError ?? engine.Steam.RegistryError : key == Threads ? shortThreads.FileRefusal : key == Power ? powerModes.FileRefusal : null;
                if (refusal != null) return step(ResetState.Failed, refusal);
                if (request == null)
                {
                    string change = plan();
                    return step(change == null ? ResetState.Nothing : ResetState.Planned, change ?? "");
                }
                string rest = left();
                if (rest != null) return step(ResetState.Left, rest);
                bool changed = request.Facts.TryGetValue(key, out fact) && fact.Length > 0;
                return step(changed ? ResetState.Done : ResetState.Nothing, changed ? fact : "");
            }
            catch (Exception e) { return step(ResetState.Failed, Explain(e)); }
        }

        // ---- Règles et cœurs ----

        private string RulesPlan()
        {
            List<Rule> rules = store.All();
            List<string> held = Held;
            if (rules.Count == 0) return held.Count == 0 ? null : HeldText(held);
            return Count(rules.Count, "règle supprimée", "règles supprimées") + " : " + Names(rules.Select(r => r.Title)) + "."
                + (held.Count == 0 ? "" : " Cœurs rendus tout de suite à " + Names(held) + ".");
        }

        private string RulesLeft()
        {
            if (!request.Facts.ContainsKey(Rules) || store.All().Any()) return Ongoing;
            List<string> held = Held;
            return held.Count == 0 ? null : HeldText(held);
        }

        /// <summary>Programmes ouverts qui ont encore les cœurs d'une règle, tels que ProcessLight les a notés.</summary>
        private List<string> Held { get { return engine.Held.Select(e => TitleOf(e)).ToList(); } }

        private static string HeldText(List<string> held)
        {
            return Names(held) + (held.Count == 1 ? " garde encore les cœurs de sa règle. Fermez-le, puis rouvrez-le." : " gardent encore les cœurs de leur règle. Fermez-les, puis rouvrez-les.");
        }

        private void DeleteRules()
        {
            List<Rule> rules = store.All().Where(r => r.Updated <= request.Asked).ToList();
            var titles = rules.ToDictionary(r => r.Exe, r => r.Title, StringComparer.OrdinalIgnoreCase);
            List<Returned> back;
            engine.Delete(rules.Select(r => r.Exe), out back);
            // Un programme refusé n'est pas cité : il garde ses cœurs réduits, et la ligne le dira tant que c'est vrai.
            Func<bool, List<string>> given = unknown => back.GroupBy(b => b.Program.Name, StringComparer.OrdinalIgnoreCase)
                .Where(g => g.All(b => b.Result == ApplyResult.Applied) && g.Any(b => b.Unknown) == unknown)
                .Select(g => titles.ContainsKey(g.Key) ? titles[g.Key] : Catalog.TitleFor(g.Key)).ToList();
            List<string> known = given(false), all = given(true);
            Conclude(Rules, rules.Count == 0 ? "" : Count(rules.Count, "règle supprimée", "règles supprimées") + "."
                + (known.Count == 0 ? "" : " Cœurs d'origine rendus à " + Names(known) + ".")
                + (all.Count == 0 ? "" : " Tous les cœurs rendus à " + Names(all) + ", car ceux d'origine sont inconnus."));
        }

        private string TitleOf(string exe)
        {
            Rule rule = store.Get(exe);
            return rule == null ? Catalog.TitleFor(exe) : rule.Title;
        }

        /// <summary>Jeux ouverts qui ont reçu leurs cœurs à leur lancement : ProcessLight ne les ouvrira pas pour les leur rendre.</summary>
        private List<string> StillOpen(IEnumerable<ProgramEntry> open)
        {
            if (request == null) return open.Where(e => e.Count > 0 && store.All().Any(r => r.Protected && Same(r.Exe, e.Exe))).Select(e => e.Title).ToList();
            var asked = new DateTime(request.Asked, DateTimeKind.Utc);
            return request.OpenGames.Where(g => open.Any(e => e.Count > 0 && Same(e.Exe, g.Key) && e.Started.ToUniversalTime() < asked)).Select(g => g.Value).ToList();
        }

        // ---- Steam ----

        /// <summary>Il ne manque que la fermeture de Steam pour le nettoyer.</summary>
        public bool WaitsForSteam { get { return Asked && request.Facts.ContainsKey(Rules) && link.HasWork && link.SteamOpen; } }

        private string SteamPlan() { return SteamText(link.Callers.Where(id => !link.Stuck.Contains(id)).Select(GameName).ToList(), ByHand); }

        private string SteamLeft()
        {
            List<int> stuck = link.Stuck;
            List<string> games = link.Callers.Where(id => !stuck.Contains(id)).Select(GameName).ToList(), byHand = ByHand;
            if (games.Count + byHand.Count == 0) return null;
            if (!request.Facts.ContainsKey(Rules)) return "Une fois les règles supprimées.";
            return string.Join(" ", new[]
            {
                games.Count == 0 ? null : (link.SteamOpen ? "Steam est ouvert. Dès qu'il se fermera, la ligne de ProcessLight sera retirée" : "La ligne de ProcessLight va être retirée") + " des options de lancement pour " + Names(games)
                    + ". D'ici là, " + (games.Count == 1 ? "ce jeu démarre avec tous ses cœurs." : "ces jeux démarrent avec tous leurs cœurs."),
                ByHandText(byHand)
            }.Where(s => s != null));
        }

        private static string SteamText(List<string> games, List<string> byHand = null)
        {
            string cleaned = games.Count == 0 ? null : "Ligne de ProcessLight retirée des options de lancement pour " + Names(games) + ". Vos autres options sont conservées.", rest = ByHandText(byHand ?? new List<string>());
            return cleaned != null && rest != null ? cleaned + " " + rest : cleaned ?? rest;
        }

        private static string ByHandText(List<string> games)
        {
            return games.Count == 0 ? null : "À faire manuellement dans Steam pour " + Names(games) + " : clic droit, Propriétés, Options de lancement, puis effacez la ligne de ProcessLight.";
        }

        /// <summary>Jeux dont ProcessLight ne sait pas retirer la ligne lui-même.</summary>
        private List<string> ByHand
        {
            get
            {
                string refusal;
                List<string> names = link.Stuck.Select(GameName).Concat(link.AddedByHand(out refusal)).ToList();
                if (refusal != null) throw new IOException(refusal);
                return names;
            }
        }

        private string GameName(int appId)
        {
            Rule rule = store.All().FirstOrDefault(r => r.AppId == appId);
            string noted;
            if (rule != null) return rule.Title;
            return request != null && request.SteamGames.TryGetValue(appId.ToString(), out noted) ? noted : engine.Steam.NameOf(appId) ?? "le jeu n° " + appId;
        }

        // ---- Threads courts et raccourcis clavier ----

        private string ThreadsPlan()
        {
            List<KeyValuePair<string, string>> modes = shortThreads.ToRestore;
            string values = modes.Count == 0 ? null : (modes.Count == 1 ? "Valeur d'origine remise : " : "Valeurs d'origine remises : ") + string.Join(", ", modes.Select(m => m.Value + " (mode " + Proof.Quote(m.Key) + ")")) + ".";
            string keys = shortThreads.WantsHotkeys || hotkeys.Enabled ? "Raccourcis Alt+V et Alt+X coupés." : null;
            return values != null && keys != null ? values + " " + keys : values ?? keys;
        }

        private string ThreadsLeft() { return request.Facts.ContainsKey(Threads) && ThreadsPlan() == null ? null : Ongoing; }

        private void RestoreThreads()
        {
            string fact = ThreadsPlan() ?? "";
            hotkeys.Enabled = false;
            if (shortThreads.WantsHotkeys) shortThreads.WantsHotkeys = false; // voulus, mais Windows ne connaît pas ce réglage
            if (shortThreads.CanRestore || shortThreads.Asked.HasValue) shortThreads.Restore();
            Conclude(Threads, fact);
        }

        // ---- Mode d'alimentation ----

        private string PowerPlan()
        {
            string mode = powerModes.ToRestore;
            return mode == null ? null : "Mode d'origine remis : " + mode + "." + (powerModes.Installed ? " " + PowerModes.Removed : "");
        }

        private string PowerLeft() { return request.Facts.ContainsKey(Power) && PowerPlan() == null ? null : Ongoing; }

        private void RestorePower()
        {
            string fact = PowerPlan() ?? "";
            powerModes.Restore();
            Conclude(Power, fact);
        }

        // ---- Raccourcis du Bureau ----

        private string LinksPlan()
        {
            List<string> ours = OurLinks();
            return ours.Count == 0 ? null : (ours.Count == 1 ? "Supprimé : " : "Supprimés : ") + Names(ours.Select(l => Proof.Quote(Path.GetFileNameWithoutExtension(l)))) + ".";
        }

        /// <summary>Raccourcis qui passent par un fichier de lancement : sans ProcessLight, ils n'ouvriraient plus rien.</summary>
        private List<string> OurLinks()
        {
            DateTime changed = Directory.GetLastWriteTimeUtc(Desktop);
            if (changed == linksSeen) return links;
            links = Shortcut.Find(Desktop, store.LaunchDirectory);
            linksSeen = changed;
            return links;
        }

        // ---- Sauvegarde ----

        /// <summary>L'étape est faite. La phrase est gardée : ProcessLight peut être relancé avant la fin.</summary>
        private void Conclude(string key, string fact)
        {
            request.Facts[key] = fact;
            unsaved = true;
        }

        private void Write(Request asked) { Disk.Write(file, new JavaScriptSerializer().Serialize(asked)); }

        private void Load()
        {
            try
            {
                string aside;
                Request found = Disk.Load<Request>(file, out aside);
                loaded = true;
                watch.Signal(Trouble, null);
                if (aside != null) watch.Journal.Add("La demande « Tout remettre comme avant » était illisible : elle est abandonnée. Refaites-la dans Réglages. Le fichier a été mis de côté ici : " + aside);
                if (found == null || found.Asked <= 0) return;
                found.Facts = found.Facts ?? new Dictionary<string, string>();
                found.OpenGames = found.OpenGames ?? new Dictionary<string, string>();
                found.SteamGames = found.SteamGames ?? new Dictionary<string, string>();
                request = found;
            }
            catch (Exception e)
            {
                if (!Disk.Refused(e)) throw;
                watch.Signal(Trouble, e.Message); // on réessaiera au prochain passage
            }
        }

        /// <summary>Un refus est sans conséquence : relue au prochain démarrage, la demande sera constatée terminée ou dépassée.</summary>
        private void Erase()
        {
            try { File.Delete(file); }
            catch (Exception e) { if (!Disk.Refused(e)) throw; }
        }

        // ---- Texte ----

        private static bool Same(string a, string b) { return string.Equals(a, b, StringComparison.OrdinalIgnoreCase); }
        private static string Count(int n, string one, string many) { return n + " " + (n < 2 ? one : many); }

        private static string Names(IEnumerable<string> names)
        {
            List<string> all = names.Distinct(StringComparer.CurrentCultureIgnoreCase).ToList();
            return all.Count < 2 ? string.Concat(all) : string.Join(", ", all.Take(all.Count - 1)) + " et " + all.Last();
        }
    }
}
