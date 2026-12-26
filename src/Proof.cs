using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;

namespace ProcessLight
{
    public enum Verdict
    {
        /// <summary>Rien à comparer pour l'instant.</summary>
        Waiting,
        /// <summary>Les cœurs constatés sont ceux qui sont demandés.</summary>
        Same,
        /// <summary>Cœurs différents, refusés, ou règle sans effet.</summary>
        Problem
    }

    /// <summary>
    /// Compare les cœurs demandés aux cœurs constatés. Seul endroit qui décide d'un verdict :
    /// « Identique » exige un constat, jamais une supposition.
    /// </summary>
    public sealed class Proof
    {
        public readonly Verdict Verdict;
        /// <summary>Le verdict en quelques mots.</summary>
        public readonly string Word;
        /// <summary>Cœurs constatés, ou « Rien ».</summary>
        public readonly string Seen;
        /// <summary>D'où vient le constat, et quand.</summary>
        public readonly string How;
        /// <summary>Ce qu'il reste à faire, ou null.</summary>
        public readonly string Next;
        /// <summary>Le constat et la suite, quand il n'y a pas la place de les présenter autrement.</summary>
        public string Sentence { get { return string.Join(". ", new[] { Seen == Nothing ? null : "Constaté : " + Seen, How, Next }.Where(s => s != null).Select(s => s.TrimEnd('.'))) + "."; } }

        private Proof(Verdict verdict, string word, string seen, string how, string next) { Verdict = verdict; Word = word; Seen = seen; How = how; Next = next; }

        private const string Nothing = "Rien";
        private const string OtherTool = "Remis trois fois, rechangé à chaque fois. Si Process Lasso ou un outil semblable est ouvert, fermez-le.";
        private const string SeeLaunch = "consultez « Lancement du jeu ».";
        private const string NoProof = "Pas de preuve", LookAtLoad = "Observez la charge ci-dessous pendant que le jeu tourne : les threads décochés doivent rester calmes.";
        /// <summary>Un jeu protégé peut changer ses cœurs lui-même : ce qui a été noté au départ ne dit rien de la suite.</summary>
        private const string NotReread = ", pas relu pendant la partie";

        /// <summary>Ajouté par src\verrou aux numéros d'erreur de Windows.</summary>
        private const int FromLock = 100000;
        /// <summary>LaunchTrace.LockRefusal d'un programme qui réclame les droits administrateur : aucun essai de plus n'y changera rien.</summary>
        internal const int NeedsAdmin = FromLock + 740;

        /// <summary>Le bouton de la page, repris dans le menu de l'icône près de l'horloge.</summary>
        public static string OpenLocked(Rule rule) { return "Ouvrir " + rule.LauncherName + " avec le verrou"; }
        /// <summary>Le verrou se pose à l'ouverture du launcher, et seulement si c'est ProcessLight qui l'ouvre.</summary>
        private static string Reopen(Rule rule) { return "Fermez complètement " + rule.LauncherName + ", puis cliquez sur " + Quote(OpenLocked(rule)) + "."; }

        private static Proof Wait(string seen, string how, string next) { return new Proof(Verdict.Waiting, "En attente", seen, how, next); }
        private static Proof Same(string seen, string how, string next = null) { return new Proof(Verdict.Same, "Identique", seen, how, next); }
        /// <summary>Jeu protégé : ses cœurs étaient les bons au départ, et personne ne les a relus ensuite.</summary>
        private static Proof SameAtLaunch(string seen, string how, string next = null) { return new Proof(Verdict.Same, "Identique au lancement", seen, how, next); }
        private static Proof Problem(string word, string seen, string how, string next) { return new Proof(Verdict.Problem, word, seen, how, next); }

        /// <param name="last">Dernier démarrage noté (Engine.TraceOf), ou null.</param>
        /// <param name="launcher">État du launcher réglé pour ce jeu, ou null.</param>
        public static Proof Of(Rule rule, ProgramEntry entry, LaunchTrace last, LauncherStatus launcher, SteamLinkState steam, Topology topology)
        {
            int threads = Topology.CountBits(topology.All);
            if (rule.Threads != 0 && rule.Threads != threads && !rule.Yields)
                return Problem("Suspendue", Nothing, "Règle faite pour " + rule.Threads + " threads, il y en a " + threads, "Vérifiez les cœurs et enregistrez à nouveau.");
            ulong wanted = topology.Clamp(rule.MaskValue);
            if (last != null && last.Unreadable != null)
            {
                // Une trace qu'on n'arrive pas à lire ne veut pas dire qu'il n'y en a pas. Un launcher mal réglé, lui, se voit quand même.
                Proof seen = rule.UsesSteam ? null : OfLauncher(rule, entry, null, launcher, wanted);
                return seen != null && seen.Verdict == Verdict.Problem ? seen : Wait("Inconnu", "Trace du dernier lancement illisible", last.Unreadable);
            }
            if (!rule.Protected && entry.Game) return Problem("Sans effet", Nothing, "C'est un jeu : ProcessLight ne l'ouvre pas pour régler ses cœurs", "Enregistrez sa règle en " + Quote("Jeu protégé") + ", ou supprimez-la.");
            return rule.Yields ? OfYielding(entry) : !rule.Protected ? OfApp(entry, wanted) : rule.UsesSteam ? OfSteam(rule, entry, last, steam, wanted, topology.All) : OfLauncher(rule, entry, last, launcher, wanted);
        }

        /// <summary>Appli limitée seulement quand un jeu est ouvert. Sans partie, il n'y a rien à comparer : ses cœurs sont montrés, sans verdict.</summary>
        private static Proof OfYielding(ProgramEntry app)
        {
            Playing playing = app.Playing;
            if (app.Count == 0) return Wait(Nothing, app.Title + " est fermé", "Pendant vos parties, il aura seulement les cœurs que le jeu n'utilise pas, si ProcessLight est ouvert.");
            if (app.Masks.Count == 0) return Wait(Nothing, "Pas encore relu", null);
            if (playing != null && playing.Free != 0) return OfApp(app, playing.Free);
            if (app.Applied == ApplyResult.Denied) return Problem("Refusé", Cores(app.Masks), Reread(app), "Windows refuse de lui rendre ses cœurs. Fermez-le, puis rouvrez-le.");
            return playing == null
                ? Wait(Cores(app.Masks), Reread(app) + ", aucun jeu réglé ouvert", "Dès qu'un jeu qui a une règle s'ouvrira, il passera sur les cœurs que ce jeu n'utilise pas.")
                : Wait(Cores(app.Masks), Reread(app) + ", " + playing.Games + " a tous les cœurs", "Ce programme n'est donc pas limité : décochez au moins un cœur dans la règle du jeu, par exemple avec " + Quote("Sans cœur 0") + ".");
        }

        private static string Reread(ProgramEntry app) { return "Relu " + At(app.ReadAt) + (app.Masks.Count > 1 && app.Masks.Distinct().Count() == 1 ? " sur " + app.Masks.Count + " processus" : ""); }

        private static Proof OfApp(ProgramEntry app, ulong wanted)
        {
            if (app.Count == 0) return Wait(Nothing, app.Title + " est fermé", "Ses cœurs seront réglés à l'ouverture, si ProcessLight est ouvert.");
            if (app.Masks.Count == 0) return Wait(Nothing, "Pas encore relu", null);
            string how = Reread(app);
            if (app.Masks.All(m => m == wanted)) return Same(Topology.List(wanted), how);
            return app.Applied == ApplyResult.Denied && app.Held
                ? Problem("Refusé", Cores(app.Masks), how, "Il a été ouvert par un launcher verrouillé, et garde ses cœurs jusqu'à sa fermeture. Fermez-le, puis ouvrez-le vous-même.")
                : app.Applied == ApplyResult.Denied
                ? Problem("Refusé", Cores(app.Masks), how, "Windows refuse ce réglage, sans doute parce que le programme s'exécute en administrateur.")
                : Problem("Différent", Cores(app.Masks), how, OtherTool);
        }

        /// <summary>Le jeu n'est jamais relu : le constat est ce que le fichier de lancement a noté.</summary>
        private static Proof OfSteam(Rule rule, ProgramEntry game, LaunchTrace last, SteamLinkState steam, ulong wanted, ulong all)
        {
            bool open = game.Count > 0;
            // Ligne collée à la main, ou fichier de Steam illisible : une trace prouve quand même que la ligne est en place.
            bool ready = steam == SteamLinkState.Ready || (steam != SteamLinkState.Waiting && last != null);
            string start = !ready ? "Il reste à régler Steam : " + SeeLaunch : open ? "Relancez le jeu depuis Steam." : "Lancez le jeu depuis Steam, comme d'habitude.";
            if (steam == SteamLinkState.Failed && last == null) return Problem("Bloqué", Nothing, "ProcessLight n'arrive pas à régler Steam", "Pour voir la raison, " + SeeLaunch);

            if (open && (last == null || !last.Covers(game.Started))) return Wait(Nothing, "Aucune trace pour le jeu ouvert", start);
            if (last == null) return Wait(Nothing, "Jamais lancé avec cette règle", start);
            if (last.Elsewhere != null)
            {
                // Ouvert à la main ou par Steam sans la ligne : il suffit de le relancer. Un service ou un autre launcher, lui, recommencera.
                LauncherFamily family = Catalog.FamilyOf(last.Elsewhere);
                bool relaunch = Catalog.IsLauncher(last.Elsewhere) && (family == null || family.Id == "steam");
                return new Proof(Verdict.Waiting, NoProof, Nothing, "Démarré par " + last.Elsewhere + ", pas par le fichier de lancement", relaunch ? start : LookAtLoad);
            }

            string launched = "Lancé " + At(last.When), how = launched + NotReread;
            bool changedSince = ChangedSince(rule, last);
            if (last.Refused) return changedSince ? Wait(Topology.List(all), how, start)
                : Problem("Refusé", Topology.List(all), how, "Ces cœurs ont été refusés au lancement. Vérifiez-les et enregistrez à nouveau.");
            if (last.Mask == 0) return Wait("Inconnu", launched + " par une ancienne version", start);
            if (last.Mask != wanted) return changedSince ? Wait(Topology.List(last.Mask), how, "Vous avez changé les cœurs depuis. " + start)
                : Problem("Différent", Topology.List(last.Mask), how, start);
            if (rule.Locks && !last.Locked && !changedSince) return Problem("Sans verrou", Topology.List(wanted), launched + " sans le verrou" + NotReread, WithoutLock("Le jeu a démarré avec ces cœurs, mais il peut en reprendre d'autres. ", last.LockRefusal, start, "relancez le jeu."));
            if (rule.Locks != last.Locked) return Wait(Topology.List(wanted), launched + (last.Locked ? " avec" : " sans") + " le verrou" + NotReread, "Vous avez changé la règle depuis. " + start);
            return SameAtLaunch(Topology.List(wanted), last.Locked ? launched + " avec le verrou" + NotReread : how, ready ? null : start);
        }

        /// <summary>Les cœurs sont les bons, mais rien n'empêche le jeu d'en reprendre d'autres.</summary>
        /// <param name="start">Comment relancer le jeu.</param>
        /// <param name="again">La même chose en deux mots, une fois le programme du verrou remis en place.</param>
        private static string WithoutLock(string effect, int? refusal, string start, string again)
        {
            if (!refusal.HasValue) return effect + start;
            // Tout autre numéro : l'invite de commandes n'a pas pu l'ouvrir, ou sa taille n'est pas la bonne.
            if (refusal < FromLock) return effect + "Le programme du verrou est absent, abîmé ou bloqué, peut-être par un antivirus. Quittez ProcessLight et rouvrez-le pour le remettre, puis " + again;
            string reason = refusal == FromLock ? "il l'accepte, mais ne l'applique pas" : new Win32Exception(refusal.Value - FromLock).Message.TrimEnd('.');
            return effect + "Windows a refusé le verrou : " + reason + ". " + (refusal == NeedsAdmin ? "ProcessLight ne demande jamais ces droits : le verrou ne peut pas fonctionner ici." : start);
        }

        /// <summary>Le launcher est relu, pas le jeu : le constat est ce que le jeu a reçu de lui, noté quand on l'a vu démarrer.</summary>
        private static Proof OfLauncher(Rule rule, ProgramEntry game, LaunchTrace last, LauncherStatus launcher, ulong wanted)
        {
            string name = rule.LauncherName;
            if (rule.LauncherKey == null) return Problem("Sans effet", Nothing, name + " n'est pas réglé par ProcessLight", "Cette règle n'a aucun effet tant que le jeu passe par " + name + ".");

            bool open = game.Count > 0, taken = launcher != null && launcher.State == LauncherState.UsedByOtherGame;
            Proof played = last == null ? null : OfPlayed(rule, last, wanted, taken);

            // Le jeu garde les cœurs reçus à son démarrage, que le launcher soit encore ouvert ou non.
            // La note porte l'heure exacte de départ : à une milliseconde près, c'est une autre partie.
            if (open && last != null && Math.Abs((game.Started - last.When).TotalMilliseconds) < 1 && (launcher == null || !launcher.GameFromElsewhere || last.Mask == 0)) return played;
            bool lastWasRight = !open && last != null && played.Verdict == Verdict.Same;
            string late = name + " était déjà ouvert quand vous avez demandé le verrou, qui ne se pose qu'à l'ouverture. " + Reopen(rule);

            if (launcher != null && launcher.State == LauncherState.IsGame)
                return Problem("Sans effet", Nothing, name + " est rangé avec vos jeux, ou ouvert par un autre launcher : ProcessLight ne l'ouvre pas", rule.Locks ? Reopen(rule) : "Choisissez plutôt Steam ou le launcher habituel de ce jeu.");
            if (launcher == null || launcher.Masks.Count == 0)
            {
                if (open) return Wait(Nothing, "Aucune trace pour le jeu ouvert", rule.Locks ? Reopen(rule) : "Relancez-le depuis " + name + " pendant que ProcessLight est ouvert.");
                if (taken) return Wait(Nothing, name + " est fermé et réservé à " + launcher.OtherGame, "Pour ce jeu, " + SeeLaunch);
                if (launcher != null && launcher.LockRefusal.HasValue) return Wait(Nothing, name + " est fermé, et n'a pas eu le verrou la dernière fois", WithoutLock("", launcher.LockRefusal, Reopen(rule), "recommencez."));
                // La partie finie, on revient souvent ici pour savoir ce qu'elle a donné : un verrou manqué reste affiché jusqu'à la suivante.
                return lastWasRight || (last != null && rule.Locks && !ChangedSince(rule, last)) ? played : Wait(Nothing, name + " est fermé", rule.Locks ? "Cliquez sur " + Quote(OpenLocked(rule)) + ", puis lancez le jeu." : "Ouvrez " + name + " pendant que ProcessLight est ouvert, puis lancez le jeu.");
            }

            string seen = Cores(launcher.Masks), how = "Sur " + name + ", relu " + At(launcher.ReadAt);
            bool locked = launcher.Held != 0;
            if (taken) return Problem("Différent", seen, "Sur " + name + (locked ? ", verrouillé" : ", réglé") + (launcher.OtherGame == null ? " sur d'autres cœurs" : " pour " + launcher.OtherGame), "Pour ce jeu, " + SeeLaunch);
            if (launcher.LockRefusal.HasValue) return Problem("Sans verrou", seen, how, WithoutLock("Un jeu lancé depuis " + name + " peut reprendre d'autres cœurs. ", launcher.LockRefusal, Reopen(rule), "recommencez."));
            if (launcher.OpenedBefore) return launcher.Unlocked ? Problem("Sans verrou", seen, how, "Un jeu lancé depuis " + name + " peut reprendre d'autres cœurs. " + late) : Wait(seen, "Sur " + name + ", verrou pas constaté", late);
            if (launcher.State == LauncherState.Denied) return Problem("Refusé", seen, how, "Windows refuse de régler " + name + ", sans doute parce qu'il s'exécute en administrateur : " + SeeLaunch);
            if (launcher.State == LauncherState.Overridden) return Problem("Différent", seen, how, OtherTool);

            if (rule.Locks && !locked && !open) return Wait(seen, "Sur " + name + ", verrou pas constaté", Reopen(rule));
            if (lastWasRight) return played;
            if (!open) return Wait(seen, "Sur " + name + (locked ? " avec le verrou" : "") + ", jeu fermé", "Lancez le jeu depuis " + name + ".");
            if (launcher.GameIsOlder) return Wait(seen, "Sur " + name + ", mais le jeu était déjà ouvert", rule.Locks && !locked ? Reopen(rule) : "Relancez le jeu pour qu'il prenne ces cœurs.");
            return new Proof(Verdict.Waiting, NoProof, seen, "Sur " + name + ", mais son lien avec le jeu n'a pas été vu", LookAtLoad);
        }

        /// <summary>Ce qui a été noté au démarrage d'une partie, en cours ou finie.</summary>
        private static Proof OfPlayed(Rule rule, LaunchTrace last, ulong wanted, bool taken)
        {
            string name = rule.LauncherName, seen = last.Mask == 0 ? Nothing : Topology.List(last.Mask);
            string received = last.Outside ? "Démarré " + At(last.When) + (last.Elsewhere == null ? "" : " par " + last.Elsewhere + ",") + " hors du verrou de " + name
                : last.Mask == 0 ? "Démarré " + At(last.When) + " sans le verrou"
                : (last.Locked ? "Lancé " + At(last.When) + " avec le verrou" : "Hérité de " + name + " " + At(last.When) + (last.LockUnseen ? ", verrou pas constaté" : rule.Locks ? " sans le verrou" : "")) + NotReread;
            // Verrouillé sans l'avoir demandé, à cause de la règle d'un autre jeu : les cœurs sont bien ceux de la règle, et c'est dit.
            if (last.Mask == wanted && (last.Locked == rule.Locks || (last.Locked && !ChangedSince(rule, last)))) return SameAtLaunch(seen, received);

            string again = rule.Locks ? Reopen(rule) : taken ? "Pour ce jeu, " + SeeLaunch : "Relancez le jeu depuis " + name + ".";
            if (ChangedSince(rule, last)) return Wait(seen, received, "Vous avez changé " + (last.Mask == wanted || last.Mask == 0 ? "la règle" : "les cœurs") + " depuis. " + again);
            if (last.Outside)
            {
                string properly = "ancez-le depuis " + name + ", ouvert avec " + Quote(OpenLocked(rule)) + ".";
                return Problem("Sans verrou", seen, received, last.Elsewhere != null && Catalog.IsLauncher(last.Elsewhere) ? "L" + properly
                    : "Si vous l'avez lancé depuis " + name + ", un autre programme le démarre à sa place : le verrou ne peut pas fonctionner. Sinon, l" + properly);
            }
            if (last.Mask != wanted && last.Mask != 0) return Problem("Différent", seen, received, again);
            if (last.LockUnseen) return new Proof(Verdict.Waiting, NoProof, seen, received, again);
            if (last.LockLate) again = name + " était déjà ouvert quand vous avez demandé le verrou. " + again;
            return Problem("Sans verrou", seen, received, WithoutLock(last.Mask == 0 ? "" : "Le jeu a démarré avec ces cœurs, mais il peut en reprendre d'autres. ", last.LockRefusal, again, "recommencez."));
        }

        /// <summary>Threads courts : le constat est la valeur que Windows annonce en vigueur, pas celle qu'on vient d'écrire.</summary>
        public static Proof OfShortThreads(ShortThreads s)
        {
            if (s.Refusal != null) return Problem("Illisible", Nothing, "Windows refuse de donner ce réglage", s.Refusal);
            if (s.FileRefusal != null) return Problem("Illisible", Nothing, "Votre choix et la valeur d'origine n'ont pas pu être lus", s.FileRefusal);
            if (!s.Supported) return Problem("Absent", Nothing, "Ce Windows ne connaît pas ce réglage", null);
            if (!s.InForce.HasValue) return Wait(Nothing, "Windows n'a encore rien annoncé", null);
            string seen = ShortThreads.NameOf(s.InForce.Value), how = "Annoncé par Windows " + At(s.AnnouncedAt);
            if (!s.Asked.HasValue) return new Proof(Verdict.Waiting, "Rien demandé", seen, how, null);
            if (s.Asked == s.InForce) return Same(seen, how);
            string former = s.FormerPlanName;
            return Problem("Différent", seen, how, former == null
                ? "Changé depuis par Windows ou par un autre outil. Appliquez-le à nouveau."
                : "Choisi dans le mode de gestion " + Quote(former) + ", le mode actif est " + Quote(s.PlanName) + ". Chaque mode a sa valeur : appliquez-le à nouveau.");
        }

        /// <summary>Espaces insécables : un guillemet ne se retrouve jamais seul à la ligne.</summary>
        internal static string Quote(string name) { return "«\u00A0" + name + "\u00A0»"; }

        private static bool ChangedSince(Rule rule, LaunchTrace last) { return new DateTime(rule.Updated, DateTimeKind.Utc).ToLocalTime() > last.When; }

        /// <summary>« 2 à 15 », ou le détail quand les processus n'ont pas tous les mêmes cœurs.</summary>
        private static string Cores(List<ulong> masks)
        {
            var groups = masks.GroupBy(m => m).OrderByDescending(g => g.Count()).Select(g => new { Text = g.Key == 0 ? "illisible" : Topology.List(g.Key), Count = g.Count() }).ToList();
            return groups.Count == 1 ? (masks[0] == 0 ? "Illisible" : groups[0].Text) : string.Join(", ", groups.Select(g => g.Text + " (" + g.Count + " processus)"));
        }

        internal static string At(DateTime when) { return when.ToString(when.Date == DateTime.Today ? "'à' HH:mm" : "'le' dd/MM 'à' HH:mm"); }
    }
}
