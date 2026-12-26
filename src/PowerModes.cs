using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Web.Script.Serialization;

namespace ProcessLight
{
    /// <summary>Les modes d'alimentation de Windows ; remplacés par des faux dans les tests.</summary>
    public interface IPowerModes
    {
        /// <summary>Ce Windows a les trois modes de Windows 11 (efficacité, équilibré, performances).</summary>
        bool HasModes { get; }
        /// <summary>Ce PC a une batterie : Windows garde alors un mode pour le secteur et un autre pour la batterie.</summary>
        bool HasBattery { get; }
        bool OnBattery { get; }
        /// <summary>L'économiseur d'énergie de Windows est activé : Windows garde alors le mode choisi en mémoire, sans l'appliquer.</summary>
        bool SaverOn { get; }

        /// <summary>Les modes de gestion que Windows propose sur ce PC.</summary>
        List<Guid> Plans();
        /// <summary>Nom du mode de gestion, ou null s'il n'existe plus.</summary>
        string NameOf(Guid plan);
        Guid Active();
        void Activate(Guid plan);
        /// <summary>Ajoute à Windows le profil livré avec ProcessLight, sous ce numéro. Ne fait rien s'il y est déjà.</summary>
        void Import(Guid plan);
        /// <summary>Retire un mode de gestion de Windows. Il ne doit pas être actif.</summary>
        void Delete(Guid plan);
        /// <summary>Un des trois modes de Windows 11, choisi pour la batterie ou pour le secteur.</summary>
        Guid ModeOf(bool battery);
        void SetMode(bool battery, Guid mode);
    }

    /// <summary>Une ligne de la liste. Les trois modes de Windows 11 sont des variantes du mode de gestion « équilibré » : Windows les ignore dans les autres.</summary>
    public sealed class PowerChoice
    {
        public readonly Guid Plan;
        /// <summary>Null : ce mode de gestion n'a pas de variantes.</summary>
        public readonly Guid? Mode;
        public readonly string Name, Effect;
        public PowerChoice(Guid plan, Guid? mode, string name, string effect) { Plan = plan; Mode = mode; Name = name; Effect = effect; }
        /// <summary>Le profil livré avec ProcessLight, ajouté par lui ou par l'utilisateur.</summary>
        public bool IsOwn { get { return Mode == null && string.Equals(Name, PowerModes.OwnName, StringComparison.OrdinalIgnoreCase); } }
        public bool Is(PowerChoice other) { return other != null && Plan == other.Plan && Mode == other.Mode; }
    }

    /// <summary>
    /// Le mode d'alimentation de tout le PC. Il n'est changé que sur demande, et celui d'avant est noté pour pouvoir le remettre.
    /// Windows, ses Réglages ou un autre outil peuvent aussi le changer : ce n'est pas un défaut, l'état affiché est simplement relu.
    /// S'utilise depuis le thread de l'interface.
    /// </summary>
    public sealed class PowerModes
    {
        /// <summary>Le mode de gestion de base de Windows, le seul à avoir les trois modes de Windows 11.</summary>
        public static readonly Guid Balanced = new Guid("381b4222-f694-41f0-9685-ff5bb260df2e");
        /// <summary>Le profil livré avec ProcessLight (src\ProcessLight.pow). Il n'est ajouté à Windows que si l'utilisateur le choisit, toujours sous ce numéro : c'est ainsi que ProcessLight sait qu'il vient de lui.</summary>
        public static readonly Guid Own = new Guid("7f1c2b0e-5d3a-4c8e-9b64-0a9d5e3c7f21");
        /// <summary>Nom écrit dans le profil.</summary>
        public const string OwnName = "ProcessLight PowerPlan", Removed = "Profil «\u00A0" + OwnName + "\u00A0» retiré de Windows.";
        private const string OwnEffect = "Orienté performances : sur secteur, le processeur reste à pleine vitesse, et l'écran et l'USB ne se mettent plus en veille. Consomme et chauffe davantage.";
        // Les trois seules valeurs prévues par Microsoft (PowerSetUserConfiguredACPowerMode).
        public static readonly Guid Efficiency = new Guid("961cc777-2547-4f9d-8174-7d86181b8a7a"), Normal = Guid.Empty, Performance = new Guid("ded574b5-45a0-4f42-8737-46345c09c238");

        /// <summary>Leurs noms dans les Paramètres de Windows 11, dans le même ordre (24H2, textes 9107, 9108 et 9111 de SettingsHandlers_OneCore_BatterySaver.dll).</summary>
        private static readonly PowerChoice[] Variants =
        {
            new PowerChoice(Balanced, Efficiency, "Meilleure efficacité d'alimentation", "Consomme et chauffe moins, au prix des performances."),
            new PowerChoice(Balanced, Normal, "Équilibre", "Windows adapte la vitesse du processeur à la charge."),
            new PowerChoice(Balanced, Performance, "Performances élevées", "Fait passer la vitesse avant la consommation.")
        };

        private static readonly Dictionary<Guid, string> Effects = new Dictionary<Guid, string>
        {
            { Balanced, "Windows adapte la vitesse du processeur à la charge." },
            { new Guid("a1841308-3541-4fab-bc81-f71556f20b4a"), "Bride les performances pour économiser l'énergie." },
            { new Guid("8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c"), "Garde le processeur prêt, au prix d'une plus grande consommation." },
            { new Guid("e9a42b02-d5df-448d-aa00-03f14749eb61"), "Comme le mode de gestion « Performances élevées », avec encore moins d'économies d'énergie." }
        };

        /// <summary>Ce que Windows a en mémoire. Les deux modes sont vides sur un Windows qui ne les connaît pas.</summary>
        private sealed class State
        {
            public string Plan { get; set; }
            public string Mains { get; set; }
            public string Battery { get; set; }
            public bool Same(State other) { return SameId(Plan, other.Plan) && SameId(Mains, other.Mains) && SameId(Battery, other.Battery); }
        }

        private readonly IPowerModes power;
        private readonly string file;
        /// <summary>Avant le premier changement ; null si ProcessLight n'a rien changé.</summary>
        private State original;

        /// <summary>Renseigné si le fichier du mode d'origine était illisible et a été mis de côté.</summary>
        public string RecoveredFrom { get; private set; }
        /// <summary>Pourquoi le mode d'origine n'a pas pu être lu, ou null. On ne l'écrase pas.</summary>
        public string FileRefusal { get; private set; }

        public PowerModes(string dataDir, IPowerModes power)
        {
            this.power = power;
            file = Path.Combine(dataDir, "alimentation.json");
            try { Load(); }
            catch (Exception e)
            {
                if (!Disk.Refused(e)) throw;
                FileRefusal = e.Message;
            }
        }

        // ---- Ce que dit Windows ----

        public List<PowerChoice> Choices
        {
            get
            {
                var found = new List<PowerChoice>();
                List<Guid> plans = power.Plans();
                Guid active = power.Active();
                if (!plans.Contains(active)) plans.Add(active); // Windows cache parfois un mode encore actif
                foreach (Guid plan in plans.OrderBy(p => p == Balanced ? 0 : p == Own ? 2 : 1))
                {
                    if (plan == Balanced && power.HasModes) { found.AddRange(Variants); continue; }
                    string name = NameOfPlan(plan), effect;
                    if (name != null) found.Add(new PowerChoice(plan, null, name, name == OwnName ? OwnEffect : Effects.TryGetValue(plan, out effect) ? effect : "Mode ajouté à Windows par vous, un outil ou le fabricant du PC."));
                }
                // Proposé même s'il n'est pas encore dans Windows, sauf si l'utilisateur l'y a déjà ajouté lui-même.
                if (!found.Any(c => c.IsOwn)) found.Add(new PowerChoice(Own, null, OwnName, OwnEffect));
                return found;
            }
        }

        /// <summary>La ligne choisie dans Windows en ce moment ; null si c'est une valeur que Windows ne documente pas.</summary>
        public PowerChoice Current
        {
            get
            {
                Guid plan = power.Active();
                Guid? mode = plan == Balanced && power.HasModes ? power.ModeOf(power.OnBattery) : (Guid?)null;
                return Choices.FirstOrDefault(c => c.Plan == plan && c.Mode == mode);
            }
        }

        public bool HasBattery { get { return power.HasBattery; } }
        public bool OnBattery { get { return power.OnBattery; } }
        public bool SaverOn { get { return power.SaverOn; } }
        /// <summary>Le mode que Windows prendra quand le PC passera du secteur à la batterie, ou l'inverse ; null sans batterie.</summary>
        public string OtherSource { get { return power.HasBattery && power.HasModes ? NameOfMode(power.ModeOf(!power.OnBattery)) : null; } }

        // ---- Changements ----

        /// <summary>Choisit ce mode. Une variante de Windows 11 ne vaut que pour la source du moment, secteur ou batterie ; un mode de gestion vaut pour les deux.</summary>
        public void Apply(PowerChoice choice)
        {
            if (FileRefusal != null) Load(); // réessaie, et laisse l'erreur à l'appelant : le mode d'origine n'est pas écrasé
            State before = Read();
            if (original == null) { before = BeforeOwn(before); Persist(before); original = before; } // noté avant d'écrire : même coupé au milieu, on sait revenir en arrière
            bool battery = power.OnBattery;
            if (choice.Mode.HasValue && power.ModeOf(battery) != choice.Mode.Value) power.SetMode(battery, choice.Mode.Value);
            if (choice.Plan == Own) power.Import(Own);
            if (power.Active() != choice.Plan) power.Activate(choice.Plan);
            if (power.Active() != choice.Plan || (choice.Mode.HasValue && power.ModeOf(battery) != choice.Mode.Value)) throw new IOException("Windows a gardé un autre mode.");
            if (Read().Same(original)) Forget(); // revenu de lui-même au mode d'origine
        }

        /// <summary>Le profil ajouté par ProcessLight est dans Windows, choisi ou non.</summary>
        public bool Installed { get { return power.NameOf(Own) != null; } }
        /// <summary>Un autre mode que celui d'origine est en place, depuis un changement fait ici, ou le profil ajouté est encore dans Windows.</summary>
        public bool CanRestore { get { return Target != null; } }
        /// <summary>Ce que Restore va remettre, ou null s'il n'y a rien à remettre.</summary>
        public string ToRestore { get { State target = Target; return target == null ? null : Describe(target); } }
        /// <summary>Le mode d'origine a été perdu : son fichier était illisible et a été mis de côté.</summary>
        public bool Lost { get { return RecoveredFrom != null || (Directory.Exists(Path.GetDirectoryName(file)) && Directory.EnumerateFiles(Path.GetDirectoryName(file), Path.GetFileName(file) + ".*.illisible").Any()); } }

        public void Restore()
        {
            if (FileRefusal != null) Load();
            State target = Target;
            if (target != null)
            {
                if (target.Mains != null && !SameId(target.Mains, Read().Mains)) power.SetMode(false, new Guid(target.Mains));
                if (target.Battery != null && !SameId(target.Battery, Read().Battery)) power.SetMode(true, new Guid(target.Battery));
                Guid plan = new Guid(target.Plan);
                if (power.Active() != plan) power.Activate(plan);
                if (!Read().Same(target)) throw new IOException("Windows a gardé un autre mode.");
                if (Installed) power.Delete(Own);
            }
            Forget();
        }

        /// <summary>L'état d'origine tel qu'il peut encore être remis ; null s'il est déjà en place ou si rien n'a été changé.</summary>
        private State Target
        {
            get
            {
                bool installed = Installed;
                if (original == null && !installed) return null;
                State now = Read(), first = original ?? now;
                bool exists = power.NameOf(new Guid(first.Plan)) != null; // sinon, mode supprimé depuis
                var target = new State { Plan = BeforeOwn(exists ? first : now).Plan, Mains = power.HasModes ? first.Mains ?? now.Mains : null, Battery = power.HasModes ? first.Battery ?? now.Battery : null };
                return target.Same(now) && !installed ? null : target;
            }
        }

        /// <summary>Le profil de ProcessLight n'est jamais un mode d'origine : à sa place, celui de base de Windows.</summary>
        private static State BeforeOwn(State state) { return SameId(state.Plan, Own.ToString()) ? new State { Plan = Balanced.ToString(), Mains = state.Mains, Battery = state.Battery } : state; }

        private State Read()
        {
            return new State { Plan = power.Active().ToString(), Mains = power.HasModes ? power.ModeOf(false).ToString() : null, Battery = power.HasModes ? power.ModeOf(true).ToString() : null };
        }

        private string Describe(State state)
        {
            Guid plan = new Guid(state.Plan);
            if (plan != Balanced || state.Mains == null) return NameOfPlan(plan) ?? "Supprimé";
            string mains = NameOfMode(new Guid(state.Mains)), battery = NameOfMode(new Guid(state.Battery));
            return !power.HasBattery || mains == battery ? mains : mains + " sur secteur, " + battery + " sur batterie";
        }

        /// <summary>Windows a deux « Performances élevées » : un des trois modes de Windows 11, et un ancien mode de gestion. Le second est alors précisé.</summary>
        private string NameOfPlan(Guid plan)
        {
            string name = power.NameOf(plan);
            return power.HasModes && Variants.Any(v => v.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) ? name + " (mode de gestion)" : name;
        }

        private static string NameOfMode(Guid mode)
        {
            PowerChoice known = Variants.FirstOrDefault(c => c.Mode == mode);
            return known == null ? "Autre mode" : known.Name;
        }

        private static bool SameId(string a, string b) { return string.Equals(a, b, StringComparison.OrdinalIgnoreCase); }

        // ---- Sauvegarde ----

        private void Load()
        {
            string aside;
            State found = Disk.Load<State>(file, out aside);
            RecoveredFrom = aside;
            FileRefusal = null;
            Guid ignored;
            bool valid = found != null && Guid.TryParse(found.Plan, out ignored) && (found.Mains == null || Guid.TryParse(found.Mains, out ignored)) && (found.Battery == null || Guid.TryParse(found.Battery, out ignored));
            original = valid ? found : null;
            if (found == null || valid) return;
            RecoveredFrom = Disk.KeepCopy(file);
            File.Delete(file);
        }

        private void Persist(State state)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file));
            Disk.Write(file, new JavaScriptSerializer().Serialize(state));
        }

        private void Forget()
        {
            File.Delete(file);
            original = null;
        }
    }
}
