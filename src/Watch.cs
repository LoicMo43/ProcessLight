using System;
using System.Collections.Generic;
using System.Linq;

namespace ProcessLight
{
    public sealed class LockedLauncher
    {
        /// <summary>Le jeu dont la règle verrouille ce launcher.</summary>
        public string Exe;
        public string Text;
        /// <summary>Il est fermé, et rien ne dit que Windows refusera le verrou.</summary>
        public bool Ready;
    }

    /// <summary>
    /// Un passage de surveillance, fenêtre ouverte ou fermée : Steam, les programmes ouverts, puis ce qu'il faut signaler.
    /// Une étape qui échoue est notée dans le journal et n'empêche pas les suivantes.
    /// </summary>
    public sealed class Watch
    {
        private static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(30);

        public readonly RuleStore Store;
        public readonly Engine Engine;
        public readonly SteamLink Link;
        public readonly Topology Topology;
        public readonly Journal Journal;
        /// <summary>Ce que consomme chaque programme, pour la page « Processus ».</summary>
        public readonly Usage Usage = new Usage();

        private readonly Alerts alerts;
        private readonly Dictionary<string, string> signaled = new Dictionary<string, string>();
        private readonly HashSet<string> told = new HashSet<string>();
        private readonly Func<DateTime> clock;
        private DateTime retryFiles, retryLaunchers;

        /// <summary>Problèmes à annoncer, trouvés au dernier passage.</summary>
        public List<Alert> News { get; private set; }
        /// <summary>Tous les problèmes du dernier passage.</summary>
        public List<Alert> Current { get { return alerts.Current; } }

        /// <param name="clock">Heure qu'il est, en temps universel ; remplacée dans les tests.</param>
        public Watch(RuleStore store, Engine engine, SteamLink link, Topology topology, Journal journal, Func<DateTime> clock = null)
        {
            this.clock = clock ?? (() => DateTime.UtcNow);
            Store = store;
            Engine = engine;
            Link = link;
            Topology = topology;
            Journal = journal;
            alerts = new Alerts(store.DataDirectory);
            News = new List<Alert>();
            TellAside();
        }

        /// <returns>Les programmes ouverts ; null s'il n'y avait pas besoin de les lire, ou si leur lecture a échoué.</returns>
        public List<ProgramEntry> Pass(bool windowVisible)
        {
            List<ProgramEntry> programs = null;
            Journal.Guard("le réglage de Steam", delegate { Link.Sync(); });
            if (Store.LaunchErrors.Count > 0 && clock() >= retryFiles)
            {
                retryFiles = clock() + RetryDelay;
                Journal.Guard("l'écriture des fichiers de lancement", Store.RetryLaunchFiles);
            }
            if (clock() >= retryLaunchers)
                Journal.Guard("la note de l'emplacement des launchers", delegate
                {
                    List<string> wanted = Store.All().Where(r => r.LauncherKey != null && string.IsNullOrEmpty(r.LauncherPath)).Select(r => r.Launcher).ToList();
                    if (Engine.Files.LastError == null && !Engine.Files.HasLeftovers(wanted)) return;
                    retryLaunchers = clock() + RetryDelay;
                    Engine.Files.Retry(wanted);
                });
            // Fenêtre fermée, ni appli ni launcher à régler, et rien à rendre : on ne regarde même pas la liste des programmes.
            if (windowVisible || Store.NeedsWatching || Engine.HasOriginals || Engine.OriginalsError != null || Engine.Folders.LastError != null)
                Journal.Guard("la lecture des programmes ouverts", delegate { programs = Engine.Tick(); });
            if (!Usage.Wanted) Usage.Stop();
            else if (programs != null) Journal.Guard("la mesure des processus", delegate { long at; List<ProcInfo> open = Engine.Open(out at); Usage.Measure(open, at); });

            TellAside();
            News = new List<Alert>();
            Journal.Guard("la recherche de problèmes", delegate
            {
                // Les règles sont jugées même sans cette liste : une règle Steam suspendue ou refusée se voit sans elle.
                var undecided = new HashSet<string>();
                List<Alert> found = Failing(programs ?? new List<ProgramEntry>(), undecided);
                alerts.Forget(RuleSubject, Store.All().Select(SubjectOf).ToList());
                News = alerts.Look(found.Concat(Troubles).Concat(Errors).ToList(), undecided, clock());
            });
            return programs;
        }

        // ---- Règles ----

        /// <summary>Le verdict d'une règle. La liste, la page du programme et l'icône près de l'horloge passent toutes par ici.</summary>
        public Proof ProofOf(Rule rule, ProgramEntry program)
        {
            return Proof.Of(rule, program, Engine.TraceOf(rule), Engine.LauncherOf(rule.Exe), rule.UsesSteam ? Link.StateOf(rule) : SteamLinkState.Manual, Topology);
        }

        /// <summary>Le programme de cette règle s'il est ouvert, sinon le même, fermé.</summary>
        public static ProgramEntry EntryOf(Rule rule, IEnumerable<ProgramEntry> open)
        {
            return open.FirstOrDefault(e => e.Exe.Equals(rule.Exe, StringComparison.OrdinalIgnoreCase))
                ?? new ProgramEntry { Exe = rule.Exe, Title = rule.Title, AppId = rule.AppId, Kind = rule.Protected ? Kind.Protected : Kind.Normal, Locked = Catalog.FindGame(rule.Exe) != null };
        }

        private const string RuleSubject = "regle|";
        private static string SubjectOf(Rule rule) { return RuleSubject + rule.Exe.ToLowerInvariant() + "|" + rule.Updated + "|"; } // enregistrée à nouveau, c'est une autre règle

        /// <param name="undecided">Reçoit les règles qui attendent : ni en échec, ni prouvées.</param>
        private List<Alert> Failing(List<ProgramEntry> open, HashSet<string> undecided)
        {
            var found = new List<Alert>();
            foreach (Rule rule in Store.All())
            {
                Proof proof = ProofOf(rule, EntryOf(rule, open));
                string subject = SubjectOf(rule);
                if (proof.Verdict == Verdict.Problem) found.Add(new Alert { Exe = rule.Exe, Title = rule.Title + " : " + proof.Word, Text = proof.Sentence, Key = subject + proof.Word });
                else if (proof.Verdict == Verdict.Waiting) undecided.Add(subject);
            }
            return found;
        }

        /// <summary>Launchers à ouvrir avec leur verrou, pour le menu de l'icône près de l'horloge.</summary>
        public List<LockedLauncher> Launchers
        {
            get
            {
                List<Rule> locked = Store.All().Where(r => r.Locks && !r.UsesSteam && !Store.Outdated(r)).ToList();
                return locked.Select(delegate(Rule r)
                {
                    LauncherStatus state = Engine.LauncherOf(r.Exe);
                    // Deux jeux du même launcher peuvent avoir des cœurs différents : on dit alors pour lequel on l'ouvre.
                    return new LockedLauncher { Exe = r.Exe, Text = Proof.OpenLocked(r) + (locked.Count(o => o.LauncherKey == r.LauncherKey) > 1 ? " (" + r.Title + ")" : ""), Ready = state != null && state.CanOpen };
                }).ToList();
            }
        }

        // ---- ProcessLight lui-même ----

        /// <summary>Un problème constaté en dehors d'un passage. Il est montré et annoncé comme les autres.</summary>
        /// <param name="reason">Null dès qu'il n'existe plus.</param>
        public void Signal(string what, string reason) { lock (signaled) { if (reason == null) signaled.Remove(what); else signaled[what] = reason; } }

        /// <summary>Ce qui ne marche pas en ce moment dans ProcessLight lui-même.</summary>
        public List<Alert> Troubles
        {
            get
            {
                var found = new List<Alert>();
                Action<string, string> add = delegate(string what, string reason) { if (reason != null) found.Add(new Alert { Title = "ProcessLight", Text = what + " : " + reason, Key = "etat|" + what }); };
                add("ProcessLight n'arrive pas à régler Steam", Link.LastError);
                add("Windows refuse de dire où est Steam", Engine.Steam.RegistryError);
                add("ProcessLight n'arrive pas à lire la liste des jeux installés", Engine.Folders.LastError);
                add("ProcessLight n'arrive pas à préparer ou à relire le verrou des launchers", Engine.Locks.LastError);
                add("ProcessLight n'arrive pas à retenir où sont tes launchers", Engine.Files.LastError);
                foreach (var refused in Store.LaunchErrors) add("Le fichier de lancement de " + refused.Key + " n'a pas pu être écrit", refused.Value);
                add("ProcessLight n'arrive pas à effacer ce qu'une règle supprimée a laissé", Store.SweepError);
                add("Les cœurs d'origine des applis réglées n'ont pas pu être notés", Engine.OriginalsError);
                add("Les cœurs reçus par " + Engine.HeritageGame + " n'ont pas pu être notés", Engine.HeritageError);
                lock (signaled) foreach (var s in signaled) add(s.Key, s.Value);
                add("La liste des problèmes déjà annoncés n'a pas pu être ouverte", alerts.LastError);
                add("Le journal n'a pas pu être écrit", Journal.WriteError);
                return found;
            }
        }

        /// <summary>Ce qui est arrivé et que l'utilisateur n'a pas encore marqué comme vu.</summary>
        public List<Alert> Errors
        {
            get
            {
                return Journal.Entries.Select(e => new Alert
                {
                    Title = "ProcessLight",
                    Text = e.Text + "  ·  " + (e.Count > 1 ? e.Count + " fois, la dernière " : "") + Proof.At(e.Last),
                    Key = "erreur|" + e.Key,
                    Certain = true
                }).ToList();
            }
        }

        /// <summary>Un fichier de ProcessLight était abîmé : son contenu est perdu pour lui, l'utilisateur doit le savoir.</summary>
        private void TellAside()
        {
            if (Store.RecoveredFrom != null && told.Add(Store.RecoveredFrom))
                Journal.Add(Store.Loss);
            if (Engine.OriginalsAside != null && told.Add(Engine.OriginalsAside))
                Journal.Add("Les cœurs d'origine notés étaient illisibles : les applis déjà réglées retrouveront tous les cœurs. Le fichier a été mis de côté ici : " + Engine.OriginalsAside);
        }
    }
}
