using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Web.Script.Serialization;

namespace ProcessLight
{
    /// <summary>Une des six valeurs prévues par Windows. Son rang dans la liste est sa valeur.</summary>
    public sealed class ShortThreadPolicy
    {
        public readonly string Name, Effect;
        public ShortThreadPolicy(string name, string effect) { Name = name; Effect = effect; }
    }

    /// <summary>
    /// Où Windows place les threads qui ne tournent que très peu de temps (SHORTSCHEDPOLICY). Un seul réglage pour tout le PC,
    /// rangé dans le mode d'alimentation actif. Idée reprise de hsrtsp_power_plan_policy_switcher, sans son code.
    /// S'utilise depuis le thread de l'interface.
    /// </summary>
    public sealed class ShortThreads
    {
        public static readonly IList<ShortThreadPolicy> Policies = new[]
        {
            new ShortThreadPolicy("Tous les processeurs", "Sur n'importe quel cœur."),
            new ShortThreadPolicy("Processeurs performants", "Seulement sur les cœurs que Windows classe comme les plus rapides."),
            new ShortThreadPolicy("Préférer les processeurs performants", "De préférence sur les plus rapides, sinon ailleurs."),
            new ShortThreadPolicy("Processeurs efficaces", "Seulement sur les cœurs que Windows classe comme les plus économes."),
            new ShortThreadPolicy("Préférer les processeurs efficaces", "De préférence sur les plus économes, sinon ailleurs."),
            new ShortThreadPolicy("Automatique", "Windows choisit.")
        }.ToList().AsReadOnly();

        /// <summary>Les valeurs à comparer en jeu.</summary>
        public static readonly IList<int> Fast = new[] { 0, 1, 2 }.ToList().AsReadOnly();
        public static readonly IList<int> Every = Enumerable.Range(0, Policies.Count).ToList().AsReadOnly();

        public static string NameOf(int value) { return value >= 0 && value < Policies.Count ? Policies[value].Name : "Valeur " + value; }

        /// <summary>Valeurs d'un mode d'alimentation avant que ProcessLight y touche.</summary>
        public sealed class Backup
        {
            public string Plan { get; set; }
            public int Ac { get; set; }
            public int Dc { get; set; }
            [ScriptIgnore]
            public string Text { get { return Ac == Dc ? NameOf(Ac) : NameOf(Ac) + " sur secteur, " + NameOf(Dc) + " sur batterie"; } }
        }

        private sealed class Saved
        {
            public int? Asked { get; set; }
            /// <summary>Mode d'alimentation actif au moment du choix.</summary>
            public string Plan { get; set; }
            public bool Hotkeys { get; set; }
            public List<Backup> Originals { get; set; }
        }

        private readonly IPowerPlan power;
        private readonly string file;
        private Saved saved = new Saved();

        /// <summary>Quelque chose a changé, ici ou dans Windows. Parfois appelé depuis un autre thread.</summary>
        public event Action Changed;
        /// <summary>Renseigné si le fichier de réglages était illisible et a été mis de côté.</summary>
        public string RecoveredFrom { get; private set; }
        /// <summary>Pourquoi le fichier de réglages n'a pas pu être ouvert, ou null. Il contient les valeurs d'origine : on ne l'écrase pas.</summary>
        public string FileRefusal { get; private set; }

        public ShortThreads(string dataDir, IPowerPlan power)
        {
            this.power = power;
            file = Path.Combine(dataDir, "threads-courts.json");
            try { Load(); }
            catch (Exception e)
            {
                if (!Disk.Refused(e)) throw;
                FileRefusal = e.Message;
                saved.Originals = new List<Backup>();
            }
            power.Announced += Raise;
        }

        public bool Supported { get { return power.Supported; } }
        /// <summary>Pourquoi Windows ne donne pas ce réglage qu'il connaît pourtant, ou null.</summary>
        public string Refusal
        {
            get
            {
                if (power.Refusal != null) return power.Refusal;
                try { power.Active(); return null; }
                catch (Win32Exception e) { return e.Message; }
            }
        }
        public int? InForce { get { return power.InForce; } }
        public DateTime AnnouncedAt { get { return power.AnnouncedAt; } }
        public int? Asked { get { return saved.Asked; } }
        public string PlanName { get { return NameOfPlan(power.Active()); } }
        /// <summary>Mode dans lequel le choix a été fait, s'il n'est plus actif ; sinon null.</summary>
        public string FormerPlanName { get { return saved.Asked.HasValue && !SamePlan(saved.Plan, power.Active()) ? NameOfPlan(new Guid(saved.Plan)) : null; } }
        public bool CanRestore { get { return saved.Originals.Count > 0; } }
        /// <summary>Ce que Restore va remettre : le nom de chaque mode d'alimentation, et ses valeurs d'origine.</summary>
        public List<KeyValuePair<string, string>> ToRestore
        {
            get
            {
                return saved.Originals.Select(b => new KeyValuePair<string, string>(power.NameOf(new Guid(b.Plan)), b.Text)).Where(o => o.Key != null).ToList();
            }
        }
        /// <summary>Des valeurs d'origine ont été perdues, cette fois-ci ou avant : leur fichier était illisible et a été mis de côté.</summary>
        public bool Lost { get { return RecoveredFrom != null || Directory.EnumerateFiles(Path.GetDirectoryName(file), Path.GetFileName(file) + ".*.illisible").Any(); } }
        /// <summary>Valeurs d'origine du mode actif, ou null si ProcessLight n'y a pas touché.</summary>
        public Backup Original { get { Guid active = power.Active(); return saved.Originals.FirstOrDefault(b => SamePlan(b.Plan, active)); } }

        /// <summary>Raccourcis clavier voulus par l'utilisateur, au prochain démarrage compris.</summary>
        public bool WantsHotkeys { get { return saved.Hotkeys; } set { Reload(); saved.Hotkeys = value; Persist(); } }

        public void Apply(int value)
        {
            if (value < 0 || value >= Policies.Count) throw new ArgumentOutOfRangeException("value");
            Reload();
            Guid plan = power.Active();
            if (!saved.Originals.Any(b => SamePlan(b.Plan, plan)))
            {
                // Noté avant d'écrire : même coupé au milieu, on sait revenir en arrière.
                int ac, dc;
                power.Read(plan, out ac, out dc);
                saved.Originals.Add(new Backup { Plan = plan.ToString(), Ac = ac, Dc = dc });
                Persist();
            }
            power.Write(plan, value, value);
            saved.Asked = value;
            saved.Plan = plan.ToString();
            Persist();
            Raise();
        }

        /// <summary>Passe à la valeur suivante de la liste, en partant de celle qui est en vigueur ; la première si elle n'y est pas.</summary>
        public int Cycle(IList<int> values)
        {
            int next = values[(values.IndexOf(InForce ?? -1) + 1) % values.Count];
            Apply(next);
            return next;
        }

        /// <summary>Remet les valeurs d'origine dans tous les modes que ProcessLight a modifiés.</summary>
        public void Restore()
        {
            Reload();
            foreach (Backup b in saved.Originals.ToList())
            {
                Guid plan = new Guid(b.Plan);
                string name = power.NameOf(plan);
                if (name != null) // sinon, mode supprimé depuis
                {
                    int ac, dc;
                    power.Write(plan, b.Ac, b.Dc);
                    power.Read(plan, out ac, out dc);
                    if (ac != b.Ac || dc != b.Dc) throw new IOException("Windows a gardé une autre valeur dans le mode « " + name + " ».");
                }
                saved.Originals.Remove(b);
                Persist();
            }
            saved.Asked = null;
            saved.Plan = null;
            Persist();
            Raise();
        }

        private string NameOfPlan(Guid plan) { return power.NameOf(plan) ?? "Supprimé"; }
        private static bool SamePlan(string a, Guid b) { return string.Equals(a, b.ToString(), StringComparison.OrdinalIgnoreCase); }
        private void Raise() { Action handler = Changed; if (handler != null) handler(); }

        // ---- Sauvegarde ----

        /// <summary>Le fichier n'avait pas pu être ouvert : réessaie avant tout changement, et laisse l'erreur à l'appelant.</summary>
        private void Reload() { if (FileRefusal != null) Load(); }

        private void Load()
        {
            string aside;
            saved = Disk.Load<Saved>(file, out aside) ?? new Saved();
            RecoveredFrom = aside;
            FileRefusal = null;
            Guid ignored;
            saved.Originals = (saved.Originals ?? new List<Backup>()).Where(b => b != null && Guid.TryParse(b.Plan, out ignored) && Known(b.Ac) && Known(b.Dc)).ToList();
            if (saved.Asked.HasValue && (!Known(saved.Asked.Value) || !Guid.TryParse(saved.Plan, out ignored))) saved.Asked = null;
        }

        private static bool Known(int value) { return value >= 0 && value < Policies.Count; }

        private void Persist()
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file));
            Disk.Write(file, new JavaScriptSerializer().Serialize(saved));
        }
    }
}
