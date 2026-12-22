using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Ellipse = System.Windows.Shapes.Ellipse;

namespace ProcessLight
{
    /// <summary>Ligne affichée dans la liste.</summary>
    public sealed class Row : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler PropertyChanged;

        public string Exe { get; private set; }
        public string Group { get; private set; }
        public ProgramEntry Entry;

        private string title, sub, cpu;
        private bool hasRule;
        public string Title { get { return title; } set { if (Set(ref title, value, "Title")) Raise("Initial"); } }
        public string Sub { get { return sub; } set { Set(ref sub, value, "Sub"); } }
        public string Cpu { get { return cpu; } set { Set(ref cpu, value, "Cpu"); } }
        public bool HasRule { get { return hasRule; } set { if (hasRule != value) { hasRule = value; Raise("HasRule"); } } }
        public string Initial { get { return string.IsNullOrEmpty(title) ? "?" : title.Substring(0, 1).ToUpper(); } }
        public string Key { get { return Group + "|" + Exe.ToLowerInvariant(); } }

        public Row(string exe, string group) { Exe = exe; Group = group; }

        private bool Set(ref string field, string value, string name)
        {
            if (field == value) return false;
            field = value;
            Raise(name);
            return true;
        }

        private void Raise(string name)
        {
            PropertyChangedEventHandler handler = PropertyChanged;
            if (handler != null) handler(this, new PropertyChangedEventArgs(name));
        }
    }

    public sealed class MainWindow
    {
        public readonly Window Window;

        private readonly RuleStore store;
        private readonly Engine engine;
        private readonly Topology topology;
        private readonly SteamLink link;
        private bool restarting;
        private readonly ObservableCollection<Row> rows = new ObservableCollection<Row>();
        private readonly Dictionary<ulong, ToggleButton> threads = new Dictionary<ulong, ToggleButton>();
        private readonly Dictionary<int, TextBlock> loads = new Dictionary<int, TextBlock>();
        private readonly List<KeyValuePair<Button, ulong>> presets = new List<KeyValuePair<Button, ulong>>();
        private List<ProgramEntry> entries = new List<ProgramEntry>();

        // Programme affiché à droite et réglages pas encore enregistrés.
        private string selected;
        private ProgramEntry current;
        private ulong pendingMask;
        private bool pendingProtected;
        private string pendingFamily, pendingLauncher;
        private readonly Dictionary<string, Button> launcherChoices = new Dictionary<string, Button>();
        private const string OtherLauncher = "autre";
        private bool filling;
        private bool syncing;
        private string statusOverride;
        /// <summary>Contenu du fichier affiché à droite, en attente d'une décision.</summary>
        private List<ImportItem> importing = new List<ImportItem>();

        private T Find<T>(string name) where T : class
        {
            var found = Window.FindName(name) as T;
            if (found == null) throw new InvalidOperationException("Élément absent de l'interface : " + name);
            return found;
        }

        private readonly ListBox list;
        private readonly TextBox search, steamLine;
        private readonly TextBlock searchHint, listEmpty, dTitle, dExe, blockedText, coresCount, modeNote, launchWait, launcherText, launcherNote, status, steamState;
        private readonly ProofView proofView, shortProof;
        private readonly RadioButton tabRules, modeNormal, modeProtected, viaSteam, viaLauncher;
        private readonly CheckBox showAll, autoStart;
        // Une page par bouton de la barre de gauche. Changer de page ne perd ni le programme choisi, ni ses cœurs pas encore enregistrés.
        private readonly Dictionary<RadioButton, FrameworkElement> pages = new Dictionary<RadioButton, FrameworkElement>();
        private readonly RadioButton navShort, navSettings, navUpdate;
        private readonly FrameworkElement emptyPane, detailPane, blockedCard, proofCard, coresCard, launchCard, steamPane, manualPane, launcherPane, modeBox, actionBar;
        private readonly Button save, delete, openSteam, makeShortcut, useLauncher, copyLine, restartSteam;
        private readonly FrameworkElement transferPane, importPane;
        private readonly TextBlock transferNote, importSource, importStatus;
        private readonly ItemsControl importList;
        private readonly Button importRules, exportRules, importConfirm;

        // Threads courts : réglage de tout le PC, sans lien avec le programme sélectionné.
        private readonly ShortThreads shortThreads;
        private readonly Hotkeys hotkeys;
        private readonly FrameworkElement shortPane, shortAlert;
        private readonly TextBlock shortPlan, shortStatus, shortKeysProblem;
        private readonly Button shortApply, shortRestore;
        private readonly CheckBox shortKeys;
        private readonly List<RadioButton> shortChoices = new List<RadioButton>();
        /// <summary>Valeur choisie dans la liste et pas encore appliquée.</summary>
        private int? shortPicked;
        private string shortMessage;

        private readonly Updater updater;
        private readonly FrameworkElement updatePane;
        private readonly TextBlock versionName, versionState, updateVersions, updateNotes, updateStatus;
        private readonly Button checkUpdate, installUpdate;
        private bool checkingUpdate, installingUpdate;
        /// <summary>La nouvelle version est en place : il reste à fermer celle-ci.</summary>
        public event Action UpdateInstalled;

        public MainWindow(RuleStore store, Engine engine, Topology topology, SteamLink link, ShortThreads shortThreads, Hotkeys hotkeys, Updater updater)
        {
            this.updater = updater;
            this.shortThreads = shortThreads;
            this.hotkeys = hotkeys;
            this.link = link;
            this.store = store;
            this.engine = engine;
            this.topology = topology;

            using (Stream xaml = Assembly.GetExecutingAssembly().GetManifestResourceStream("MainWindow.xaml"))
                Window = (Window)XamlReader.Load(xaml);
            using (Stream icon = Assembly.GetExecutingAssembly().GetManifestResourceStream("processlight.ico"))
                if (icon != null) Window.Icon = BitmapFrame.Create(icon, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);

            list = Find<ListBox>("List");
            search = Find<TextBox>("Search");
            searchHint = Find<TextBlock>("SearchHint");
            listEmpty = Find<TextBlock>("ListEmpty");
            tabRules = Find<RadioButton>("TabRules");
            showAll = Find<CheckBox>("ShowAll");
            autoStart = Find<CheckBox>("AutoStart");
            emptyPane = Find<FrameworkElement>("EmptyPane");
            detailPane = Find<FrameworkElement>("DetailPane");
            dTitle = Find<TextBlock>("DTitle");
            dExe = Find<TextBlock>("DExe");
            modeBox = Find<FrameworkElement>("ModeBox");
            modeNormal = Find<RadioButton>("ModeNormal");
            modeProtected = Find<RadioButton>("ModeProtected");
            blockedCard = Find<FrameworkElement>("BlockedCard");
            blockedText = Find<TextBlock>("BlockedText");
            coresCard = Find<FrameworkElement>("CoresCard");
            coresCount = Find<TextBlock>("CoresCount");
            modeNote = Find<TextBlock>("ModeNote");
            launchCard = Find<FrameworkElement>("LaunchCard");
            launchWait = Find<TextBlock>("LaunchWait");
            viaSteam = Find<RadioButton>("ViaSteam");
            viaLauncher = Find<RadioButton>("ViaLauncher");
            steamPane = Find<FrameworkElement>("SteamPane");
            steamState = Find<TextBlock>("SteamState");
            restartSteam = Find<Button>("RestartSteam");
            manualPane = Find<FrameworkElement>("ManualPane");
            steamLine = Find<TextBox>("SteamLine");
            copyLine = Find<Button>("CopyLine");
            openSteam = Find<Button>("OpenSteam");
            launcherPane = Find<FrameworkElement>("LauncherPane");
            launcherText = Find<TextBlock>("LauncherText");
            launcherNote = Find<TextBlock>("LauncherNote");
            useLauncher = Find<Button>("UseLauncher");
            makeShortcut = Find<Button>("MakeShortcut");
            proofCard = Find<FrameworkElement>("ProofCard");
            proofView = new ProofView(this, "Proof");
            shortProof = new ProofView(this, "Short");
            actionBar = Find<FrameworkElement>("ActionBar");
            status = Find<TextBlock>("Status");
            save = Find<Button>("Save");
            delete = Find<Button>("Delete");
            transferPane = Find<FrameworkElement>("TransferPane");
            transferNote = Find<TextBlock>("TransferNote");
            importRules = Find<Button>("ImportRules");
            exportRules = Find<Button>("ExportRules");
            importPane = Find<FrameworkElement>("ImportPane");
            importSource = Find<TextBlock>("ImportSource");
            importList = Find<ItemsControl>("ImportList");
            importStatus = Find<TextBlock>("ImportStatus");
            importConfirm = Find<Button>("ImportConfirm");
            shortPane = Find<FrameworkElement>("ShortPane");
            shortAlert = Find<FrameworkElement>("ShortAlert");
            shortPlan = Find<TextBlock>("ShortPlan");
            shortStatus = Find<TextBlock>("ShortStatus");
            shortKeys = Find<CheckBox>("ShortKeys");
            shortKeysProblem = Find<TextBlock>("ShortKeysProblem");
            shortApply = Find<Button>("ShortApply");
            shortRestore = Find<Button>("ShortRestore");
            updatePane = Find<FrameworkElement>("UpdatePane");
            versionName = Find<TextBlock>("VersionName");
            versionState = Find<TextBlock>("VersionState");
            updateVersions = Find<TextBlock>("UpdateVersions");
            updateNotes = Find<TextBlock>("UpdateNotes");
            updateStatus = Find<TextBlock>("UpdateStatus");
            checkUpdate = Find<Button>("CheckUpdate");
            installUpdate = Find<Button>("InstallUpdate");
            navShort = Find<RadioButton>("NavShort");
            navSettings = Find<RadioButton>("NavSettings");
            navUpdate = Find<RadioButton>("NavUpdate");
            pages[Find<RadioButton>("NavCores")] = Find<FrameworkElement>("CoresPage");
            pages[navShort] = shortPane;
            pages[navSettings] = Find<FrameworkElement>("SettingsPane");
            pages[navUpdate] = updatePane;

            var view = new ListCollectionView(rows);
            view.GroupDescriptions.Add(new PropertyGroupDescription("Group"));
            list.ItemsSource = view;

            BuildCores();
            BuildLaunchers();
            BuildShortChoices();
            Wire();
            if (store.RecoveredFrom != null)
            {
                listEmpty.Text = "Le fichier de règles était illisible. Il a été mis de côté ici : " + store.RecoveredFrom;
                tabRules.IsChecked = true;
            }
            RefreshList();
            ShowShortThreads();
            ShowUpdate();
        }

        public bool IsVisible { get { return Window.IsVisible; } }

        // ---- Construction ----

        private void BuildCores()
        {
            var presetPanel = Find<WrapPanel>("Presets");
            AddPreset(presetPanel, "Tous", topology.All);
            if (topology.Cores.Count > 1) AddPreset(presetPanel, "Sans cœur 0", topology.WithoutCore0);
            if (topology.HasSmt)
            {
                AddPreset(presetPanel, "Sans SMT", topology.WithoutSmt);
                if (topology.Cores.Count > 1) AddPreset(presetPanel, "Sans SMT ni cœur 0", topology.WithoutSmtNorCore0);
            }

            var grid = Find<UniformGrid>("CoreGrid");
            for (int i = 0; i < topology.Cores.Count; i++)
            {
                ulong core = topology.Cores[i];
                var line = new UniformGrid { Rows = 1 };
                for (ulong left = core; left != 0; left &= left - 1)
                {
                    ulong bit = Topology.LowestBit(left);
                    int index = Topology.BitIndex(bit);
                    var load = new TextBlock { FontSize = 10.5, Opacity = 0.8, HorizontalAlignment = HorizontalAlignment.Center };
                    loads[index] = load;
                    var inside = new StackPanel();
                    inside.Children.Add(new TextBlock { Text = index.ToString(), HorizontalAlignment = HorizontalAlignment.Center });
                    inside.Children.Add(load);
                    var toggle = new ToggleButton { Content = inside, Style = (Style)Window.FindResource("Thread"), ToolTip = "Charge actuelle, tous programmes confondus" };
                    AutomationProperties.SetName(toggle, "Cœur " + i + ", CPU " + index);
                    OnToggled(toggle, delegate { SetMask(toggle.IsChecked == true ? pendingMask | bit : pendingMask & ~bit); });
                    threads[bit] = toggle;
                    line.Children.Add(toggle);
                }
                var label = new TextBlock { Text = "Cœur " + i, FontSize = 12, Foreground = (Brush)Window.FindResource("Muted"), Margin = new Thickness(3, 0, 0, 3) };
                var box = new StackPanel { Margin = new Thickness(4, 4, 4, 6) };
                box.Children.Add(label);
                box.Children.Add(line);
                grid.Children.Add(box);
            }
        }

        /// <summary>Réagit à la souris, au clavier et aux outils d'accessibilité, mais pas quand ProcessLight remplit l'écran lui-même.</summary>
        private void OnToggled(ToggleButton button, Action action)
        {
            RoutedEventHandler handler = delegate { if (!filling) action(); };
            button.Checked += handler;
            button.Unchecked += handler;
        }

        private void SetChecked(ToggleButton button, bool value)
        {
            bool before = filling;
            filling = true;
            button.IsChecked = value;
            filling = before;
        }

        private void AddPreset(Panel panel, string text, ulong mask)
        {
            var button = new Button { Content = text, Margin = new Thickness(0, 0, 8, 6), Padding = new Thickness(12, 6, 12, 6), FontSize = 13 };
            button.Click += delegate { SetMask(mask); };
            presets.Add(new KeyValuePair<Button, ulong>(button, mask));
            panel.Children.Add(button);
        }

        private void BuildLaunchers()
        {
            var panel = Find<WrapPanel>("LauncherChoices");
            foreach (LauncherFamily family in Catalog.Families.Where(f => f.Adjustable))
            {
                string id = family.Id;
                AddLauncher(panel, id, family.Name, delegate { pendingFamily = id; pendingLauncher = null; statusOverride = null; RefreshDetail(); });
            }
            AddLauncher(panel, OtherLauncher, "Autre…", PickLauncher);
        }

        private void AddLauncher(Panel panel, string id, string text, Action choose)
        {
            var button = new Button { Content = text, Margin = new Thickness(0, 0, 8, 6), Padding = new Thickness(12, 6, 12, 6), FontSize = 13 };
            button.Click += delegate { Guard(choose); };
            launcherChoices[id] = button;
            panel.Children.Add(button);
        }

        private void Wire()
        {
            Window.SourceInitialized += delegate { DarkTitleBar(); };
            foreach (var page in pages)
            {
                RadioButton nav = page.Key;
                nav.Checked += delegate { foreach (var p in pages) p.Value.Visibility = Show(p.Key == nav); };
            }
            navShort.Checked += delegate { SayShort(null, false); };
            navUpdate.Checked += delegate { if (!installingUpdate) SayUpdate("", false); };
            search.TextChanged += delegate { searchHint.Visibility = Show(search.Text.Length == 0); RefreshList(); };
            Find<RadioButton>("TabOpen").Checked += delegate { RefreshList(); };
            tabRules.Checked += delegate { SayTransfer(null); RefreshList(); };
            OnToggled(showAll, RefreshList);
            list.SelectionChanged += delegate
            {
                if (syncing) return;
                var row = list.SelectedItem as Row;
                if (row != null) Select(row.Exe);
            };

            autoStart.IsChecked = AutoStart.Enabled;
            OnToggled(autoStart, delegate
            {
                AutoStart.Enabled = autoStart.IsChecked == true;
                SetChecked(autoStart, AutoStart.Enabled); // montre ce que Windows a vraiment retenu
            });

            RoutedEventHandler mode = delegate
            {
                if (filling) return;
                pendingProtected = modeProtected.IsChecked == true;
                statusOverride = null;
                RefreshDetail();
            };
            modeNormal.Checked += mode;
            modeProtected.Checked += mode;
            RoutedEventHandler via = delegate { if (!filling) RefreshDetail(); };
            viaSteam.Checked += via;
            viaLauncher.Checked += via;

            save.Click += delegate { Guard(SaveRule); };
            delete.Click += delegate { Guard(DeleteRule); };
            copyLine.Click += delegate { Guard(delegate { Clipboard.SetText(steamLine.Text); Say("Ligne copiée. Colle-la dans les options de lancement du jeu."); }); };
            openSteam.Click += delegate { Guard(delegate { Process.Start("steam://gameproperties/" + current.AppId); }); };
            restartSteam.Click += delegate { RestartSteam(); };
            useLauncher.Click += delegate { Guard(SaveRule); };
            makeShortcut.Click += delegate { Guard(MakeShortcut); };

            exportRules.Click += delegate { Guard(ExportRules, SayTransfer); };
            importRules.Click += delegate { Guard(PickImport, SayTransfer); };
            importConfirm.Click += delegate { Guard(ConfirmImport, SayImport); };
            Find<Button>("ImportCancel").Click += delegate { CloseImport(); };
            RoutedEventHandler picked = delegate { ShowImportCount(); };
            importList.AddHandler(ToggleButton.CheckedEvent, picked);
            importList.AddHandler(ToggleButton.UncheckedEvent, picked);

            shortApply.Click += delegate { Guard(delegate { shortThreads.Apply(ShortShown); shortPicked = null; SayShort(null, false); }, SayShort); };
            shortRestore.Click += delegate { Guard(RestoreShortThreads, SayShort); };
            OnToggled(shortKeys, delegate { Guard(delegate { hotkeys.Enabled = shortKeys.IsChecked == true; }, SayShort); ShowShortThreads(); });
            // Annoncé par Windows depuis un autre thread, ou changé par un raccourci.
            shortThreads.Changed += delegate { Window.Dispatcher.BeginInvoke(new Action(ShowShortThreads)); };
            hotkeys.Used += delegate { shortPicked = null; SayShort(null, false); };

            checkUpdate.Click += delegate { CheckUpdate(); };
            installUpdate.Click += delegate { InstallUpdate(); };
        }

        // ---- Liste ----

        public void Update(List<ProgramEntry> latest)
        {
            entries = latest;
            ShowLoads(engine.CoreLoad);
            RefreshList();
            if (shortPane.IsVisible) ShowShortThreads(); // le mode d'alimentation a pu changer sans que la valeur change
            if (selected != null)
            {
                ProgramEntry live = entries.FirstOrDefault(e => Same(e.Exe, selected));
                if (live != null) current = live; else if (current != null) current.Count = 0;
                RefreshDetail();
            }
        }

        public void ShowLoads(double[] load)
        {
            foreach (var l in loads) l.Value.Text = load != null && l.Key < load.Length ? Math.Round(load[l.Key]) + " %" : "–";
        }

        private void RefreshList()
        {
            bool rulesTab = tabRules.IsChecked == true;
            string filter = search.Text.Trim();
            var wanted = new List<Row>();
            transferPane.Visibility = Show(rulesTab);
            showAll.Visibility = Show(!rulesTab); // sans effet sur les règles
            exportRules.IsEnabled = store.All().Count > 0;

            if (rulesTab)
            {
                foreach (Rule rule in store.All())
                {
                    ProgramEntry live = entries.FirstOrDefault(e => Same(e.Exe, rule.Exe));
                    var entry = live ?? new ProgramEntry { Exe = rule.Exe, Title = rule.Title, AppId = rule.AppId, Kind = rule.Protected ? Kind.Protected : Kind.Normal, Locked = Catalog.FindGame(rule.Exe) != null };
                    wanted.Add(MakeRow(entry, rule));
                }
            }
            else
            {
                foreach (ProgramEntry e in entries)
                {
                    Rule rule = store.Get(e.Exe);
                    if (showAll.IsChecked == true || e.HasWindow || rule != null) wanted.Add(MakeRow(e, rule));
                }
            }
            wanted = wanted.Where(r => filter.Length == 0 || Contains(r.Title, filter) || Contains(r.Exe, filter))
                           .OrderBy(r => r.Entry.Kind == Kind.Protected ? 0 : 1)
                           .ThenBy(r => r.Title, StringComparer.CurrentCultureIgnoreCase)
                           .ThenBy(r => r.Exe, StringComparer.OrdinalIgnoreCase).ToList();

            syncing = true;
            try
            {
                Sync(wanted);
                list.SelectedItem = selected == null ? null : rows.FirstOrDefault(r => Same(r.Exe, selected));
            }
            finally { syncing = false; }

            listEmpty.Visibility = Show(rows.Count == 0);
            if (rows.Count == 0 && !(rulesTab && store.RecoveredFrom != null))
                listEmpty.Text = filter.Length > 0 ? "Aucun programme ne correspond à « " + filter + " »."
                               : rulesTab ? "Aucune règle pour l'instant. Choisis un programme dans « Ouverts » et enregistre ses cœurs, ou importe un fichier de règles."
                               : "Lecture des programmes ouverts…";
        }

        private Row MakeRow(ProgramEntry e, Rule rule)
        {
            var row = new Row(e.Exe, e.Kind == Kind.Protected ? "Jeux" : "Programmes") { Entry = e, HasRule = rule != null };
            row.Title = e.Title;
            row.Sub = rule != null ? topology.Describe(rule.MaskValue) : e.Exe + (e.Count > 1 ? "  ×" + e.Count : "");
            row.Cpu = e.Count == 0 ? "Fermé" : e.Cpu >= 0.5 ? Math.Round(e.Cpu) + " %" : "";
            return row;
        }

        /// <summary>Met la liste à jour sur place, pour garder le défilement et la sélection.</summary>
        private void Sync(List<Row> wanted)
        {
            var keep = new HashSet<string>(wanted.Select(r => r.Key));
            for (int i = rows.Count - 1; i >= 0; i--) if (!keep.Contains(rows[i].Key)) rows.RemoveAt(i);
            for (int i = 0; i < wanted.Count; i++)
            {
                Row fresh = wanted[i];
                int at = -1;
                for (int j = i; j < rows.Count; j++) if (rows[j].Key == fresh.Key) { at = j; break; }
                if (at < 0) { rows.Insert(i, fresh); continue; }
                if (at != i) rows.Move(at, i);
                Row row = rows[i];
                row.Entry = fresh.Entry;
                row.Title = fresh.Title;
                row.Sub = fresh.Sub;
                row.Cpu = fresh.Cpu;
                row.HasRule = fresh.HasRule;
            }
        }

        // ---- Détail ----

        public void Select(string exe)
        {
            Rule rule = store.Get(exe);
            Row row = rows.FirstOrDefault(r => Same(r.Exe, exe));
            current = entries.FirstOrDefault(e => Same(e.Exe, exe)) ?? (row == null ? null : row.Entry);
            if (current == null) return;
            selected = exe;
            statusOverride = null;
            pendingMask = rule == null ? topology.All : topology.Clamp(rule.MaskValue);
            pendingProtected = rule != null ? rule.Protected : current.Kind == Kind.Protected;
            pendingLauncher = rule == null ? null : rule.LauncherPath;
            pendingFamily = rule == null ? null : rule.Launcher;

            filling = true;
            modeProtected.IsChecked = pendingProtected;
            modeNormal.IsChecked = !pendingProtected;
            // Règle existante : on garde son choix. Sinon, le launcher vu à l'œuvre, puis Steam s'il connaît le jeu, puis le launcher habituel.
            KnownGame known = Catalog.FindGame(exe);
            string seen = current.Family == "steam" ? null : current.Family;
            bool launcher = rule != null && rule.Protected ? !rule.UsesSteam
                          : seen != null || (current.Family != "steam" && Steam.NameOf(current.AppId) == null);
            if (launcher && pendingFamily == null && pendingLauncher == null) pendingFamily = seen ?? (known == null ? null : known.Family);
            viaLauncher.IsChecked = launcher;
            viaSteam.IsChecked = !launcher;
            filling = false;
            RefreshDetail();
        }

        private bool ByLauncher { get { return pendingProtected && viaSteam.IsChecked != true; } }
        private void SetMask(ulong mask)
        {
            if (mask == 0) { Say("Garde au moins un thread, sinon le programme ne peut pas tourner.", true); RefreshDetail(); return; }
            pendingMask = mask;
            statusOverride = null;
            RefreshDetail();
        }

        private bool Dirty(Rule rule)
        {
            return rule == null || store.Outdated(rule) || topology.Clamp(rule.MaskValue) != pendingMask || rule.Protected != pendingProtected
                || !Same(rule.Launcher ?? "", (ByLauncher ? pendingFamily : null) ?? "")
                || !Same(rule.LauncherPath ?? "", (ByLauncher ? pendingLauncher : null) ?? "");
        }

        private void RefreshDetail()
        {
            if (selected == null) return; // un import a pris la place du détail
            Rule rule = store.Get(selected);
            bool blocked = current.Kind == Kind.Launcher;
            bool saved = rule != null && rule.Protected && pendingProtected;

            ShowPane(detailPane);
            dTitle.Text = current.Title;
            dExe.Text = current.Exe + (current.Count == 0 ? "  ·  Fermé" : current.Count > 1 ? "  ·  " + current.Count + " processus" : "");

            modeBox.Visibility = Show(!blocked);
            modeNormal.IsEnabled = !current.Locked;
            modeBox.ToolTip = current.Locked ? "ProcessLight connaît ce jeu et ne le modifiera jamais directement." : null;
            blockedCard.Visibility = Show(blocked);
            proofCard.Visibility = Show(!blocked && rule != null);
            coresCard.Visibility = Show(!blocked);
            actionBar.Visibility = Show(!blocked);
            launchCard.Visibility = Show(!blocked && pendingProtected);
            if (blocked)
            {
                blockedText.Text = "Ce programme en démarre d'autres, qui récupéreraient tous ses cœurs. Règle plutôt le jeu ou l'appli directement : lance-le, puis choisis-le dans la liste.";
                return;
            }

            foreach (var t in threads) SetChecked(t.Value, (pendingMask & t.Key) != 0);
            foreach (var p in presets)
            {
                bool active = p.Value == pendingMask;
                p.Key.BorderBrush = (Brush)Window.FindResource(active ? "Accent" : "Line");
                p.Key.Foreground = (Brush)Window.FindResource(active ? "Accent" : "Text");
            }
            coresCount.Text = Topology.CountBits(pendingMask) + " threads sur " + Topology.CountBits(topology.All);
            modeNote.Text = pendingProtected
                ? "Le réglage s'applique au prochain lancement. ProcessLight ne touche pas au jeu : il note les cœurs donnés au lancement, sans relire le jeu ensuite."
                : "Le réglage s'applique tout de suite, puis à chaque ouverture tant que ProcessLight tourne. Si c'est un jeu avec anticheat, choisis « Jeu protégé ».";

            if (pendingProtected)
            {
                bool steam = viaSteam.IsChecked == true;
                launchWait.Visibility = Show(!saved && steam);
                steamPane.Visibility = Show(saved && steam);
                launcherPane.Visibility = Show(!steam);
                steamLine.Text = saved ? store.SteamLine(selected) : "";
                openSteam.Visibility = Show(current.AppId > 0 && Steam.Folder != null);
                if (saved && steam) ShowSteamState(rule);
                if (!steam) ShowLauncherState(rule);
            }
            if (rule != null) ShowProof(rule);

            bool dirty = Dirty(rule);
            save.IsEnabled = dirty;
            delete.Visibility = Show(rule != null);
            if (statusOverride != null) return;
            status.Text = rule == null ? "Aucune règle enregistrée" : store.Outdated(rule) ? "Enregistre à nouveau pour réactiver la règle" : dirty ? "Modifications non enregistrées" : "Règle enregistrée";
            status.Foreground = (Brush)Window.FindResource("Muted");
        }

        /// <summary>Le seul statut du programme : ce que la règle enregistrée demande, et ce qui a été constaté.</summary>
        private void ShowProof(Rule rule)
        {
            SteamLinkState steam = rule.UsesSteam ? link.StateOf(rule) : SteamLinkState.Manual;
            Proof proof = Proof.Of(rule, current, store.LastTrace(rule), engine.LauncherOf(selected), steam, topology);
            ulong wanted = store.Outdated(rule) ? rule.MaskValue : topology.Clamp(rule.MaskValue);
            string preset = topology.Describe(wanted);
            proofView.Show(Topology.List(wanted), presets.Any(p => p.Value == wanted) ? preset : "", proof);
        }

        /// <summary>Les lignes « Demandé » et « Constaté », communes aux programmes et aux threads courts.</summary>
        private sealed class ProofView
        {
            private readonly Window window;
            private readonly Run wanted, preset, seen, how;
            private readonly Ellipse dot;
            private readonly TextBlock word, next;

            public ProofView(MainWindow ui, string prefix)
            {
                window = ui.Window;
                wanted = ui.Find<Run>(prefix + "Wanted");
                preset = ui.Find<Run>(prefix + "Preset");
                seen = ui.Find<Run>(prefix + "Seen");
                how = ui.Find<Run>(prefix + "How");
                dot = ui.Find<Ellipse>(prefix + "Dot");
                word = ui.Find<TextBlock>(prefix + "Word");
                next = ui.Find<TextBlock>(prefix + "Next");
            }

            public void Show(string asked, string detail, Proof proof)
            {
                wanted.Text = asked;
                preset.Text = detail;
                seen.Text = proof.Seen;
                how.Text = proof.How;
                word.Text = proof.Word;
                word.Foreground = dot.Fill = (Brush)window.FindResource(proof.Verdict == Verdict.Same ? "Good" : proof.Verdict == Verdict.Problem ? "Bad" : "Muted");
                next.Text = proof.Next ?? "";
                next.Visibility = MainWindow.Show(proof.Next != null);
            }
        }

        private void ShowLauncherState(Rule rule)
        {
            LauncherFamily family = Catalog.Family(pendingFamily);
            string name = !string.IsNullOrEmpty(pendingLauncher) ? Path.GetFileNameWithoutExtension(pendingLauncher) : family == null ? null : family.Name;
            foreach (var c in launcherChoices)
            {
                bool active = c.Key == (string.IsNullOrEmpty(pendingLauncher) ? pendingFamily : OtherLauncher);
                c.Value.BorderBrush = (Brush)Window.FindResource(active ? "Accent" : "Line");
                c.Value.Foreground = (Brush)Window.FindResource(active ? "Accent" : "Text");
            }
            launcherChoices[OtherLauncher].Content = string.IsNullOrEmpty(pendingLauncher) ? "Autre…" : "Autre : " + name;

            bool dirty = Dirty(rule), refused = family != null && !family.Adjustable;
            LauncherStatus state = dirty || name == null || refused ? null : engine.LauncherOf(selected);
            useLauncher.Visibility = Show(state != null && state.State == LauncherState.UsedByOtherGame);
            makeShortcut.Visibility = Show(state != null && state.State == LauncherState.Denied && !string.IsNullOrEmpty(pendingLauncher));

            // Ici, seulement la marche à suivre : le résultat est dans « Constaté ».
            if (refused) launcherText.Text = family.Id == "riot"
                ? "ProcessLight ne touche pas au client Riot : son anticheat, Vanguard, surveille de trop près ce qui se passe autour."
                : "Les jeux " + family.Name + " ne sont pas démarrés par leur launcher : ils ne peuvent pas hériter de ses cœurs.";
            else if (name == null) launcherText.Text = "D'où lances-tu ce jeu ?";
            else if (dirty) launcherText.Text = "Enregistre : ProcessLight réglera " + name + " à ta place, et le jeu héritera de ses cœurs.";
            else if (state == null || state.State == LauncherState.Closed) launcherText.Text = "ProcessLight réglera " + name + " tout seul, dès qu'il s'ouvrira. Attends trois secondes avant de lancer le jeu.";
            else if (state.State == LauncherState.UsedByOtherGame) launcherText.Text = "Un launcher ne garde qu'un réglage à la fois. Change-le avant de lancer ce jeu :";
            else if (state.State == LauncherState.Denied) launcherText.Text = string.IsNullOrEmpty(pendingLauncher)
                ? "Choisis « Autre… » et sélectionne le fichier .exe de " + name + " : ProcessLight te proposera un raccourci."
                : "Ferme complètement " + name + ", puis ouvre-le avec un raccourci ProcessLight.";
            else launcherText.Text = "Lance le jeu depuis " + name + ", comme d'habitude.";

            launcherNote.Visibility = Show(name != null && !refused);
            launcherNote.Text = "ProcessLight doit tourner près de l'horloge quand tu ouvres le launcher et que tu lances le jeu. Ensuite, " + name + " peut se fermer : le jeu garde ses cœurs. Les autres jeux lancés depuis " + name + " auront aussi ces cœurs.";
        }

        private void ShowSteamState(Rule rule)
        {
            SteamLinkState state = link.StateOf(rule);
            manualPane.Visibility = Show(state == SteamLinkState.Manual);
            restartSteam.Visibility = Show(state == SteamLinkState.Waiting);
            restartSteam.IsEnabled = !restarting;
            if (state == SteamLinkState.Ready) steamState.Text = "Lance le jeu depuis Steam, comme d'habitude.";
            else if (state == SteamLinkState.Waiting)
                steamState.Text = link.LastError == null
                    ? "Steam doit être fermé pour que ProcessLight le règle. Il le fera tout seul dès que tu fermeras Steam, ou tout de suite si tu le redémarres. C'est à faire une seule fois."
                    : "ProcessLight n'a pas pu régler Steam : " + link.LastError;
            else steamState.Text = "ProcessLight ne peut pas régler ce jeu tout seul : Steam ne le connaît pas ici, ou il a déjà un lancement sur mesure.";
        }

        private async void RestartSteam()
        {
            restarting = true;
            RefreshDetail();
            Say("Steam se ferme, puis se rouvrira tout seul…");
            string problem = null;
            try { await Task.Run(() => Steam.RestartAround(() => link.Sync())); }
            catch (IOException e) { problem = e.Message; }
            catch (Win32Exception e) { problem = e.Message; }
            restarting = false;
            if (problem == null) problem = link.HasWork ? link.LastError ?? "Steam s'est rouvert trop vite. Réessaie." : null;
            if (problem == null) Say("Steam est réglé et se rouvre."); else Say("Impossible : " + problem, true);
            RefreshDetail();
        }

        /// <summary>Réponse à un clic. Jamais en vert : cette couleur est réservée aux cœurs constatés.</summary>
        private void Say(string text, bool bad = false)
        {
            statusOverride = text;
            status.Text = text;
            status.Foreground = (Brush)Window.FindResource(bad ? "Bad" : "Text");
        }

        // ---- Actions ----

        private void SaveRule()
        {
            Rule old = store.Get(selected);
            store.Save(new Rule
            {
                Exe = current.Exe,
                Title = current.Title,
                Protected = pendingProtected,
                MaskValue = pendingMask,
                AppId = current.AppId,
                Launcher = ByLauncher ? pendingFamily : null,
                LauncherPath = ByLauncher ? pendingLauncher : null
            });
            link.Sync();
            bool leavingGame = old != null && old.Protected && !pendingProtected;
            statusOverride = null;
            Update(engine.Tick());
            if (leavingGame && link.HasWork) Say("Enregistré. ProcessLight nettoiera Steam dès qu'il sera fermé.");
        }

        private void DeleteRule()
        {
            Rule rule = store.Get(selected);
            if (rule == null) return;
            store.Delete(selected);
            if (rule.Protected) link.Sync();
            pendingMask = topology.All;
            Update(engine.Tick());
            Say(!rule.Protected ? "Règle supprimée, cœurs d'origine rendus."
                : link.HasWork ? "Règle supprimée. ProcessLight nettoiera Steam dès qu'il sera fermé." : "Règle supprimée.");
        }

        private void PickLauncher()
        {
            var dialog = new Microsoft.Win32.OpenFileDialog { Title = "Choisir le launcher du jeu", Filter = "Programmes (*.exe)|*.exe", CheckFileExists = true };
            if (!string.IsNullOrEmpty(pendingLauncher) && Directory.Exists(Path.GetDirectoryName(pendingLauncher)))
                dialog.InitialDirectory = Path.GetDirectoryName(pendingLauncher);
            if (dialog.ShowDialog(Window) != true) return;
            string exe = Path.GetFileName(dialog.FileName);
            LauncherFamily family = Catalog.FamilyOf(exe);
            LauncherStatus state = engine.LauncherOf(selected);
            bool denied = state != null && state.State == LauncherState.Denied;
            if (!Rule.AcceptsLauncher(current.Exe, exe))
            {
                Say("Ce fichier n'est pas un launcher que ProcessLight peut régler.", true);
                return;
            }
            // Launcher déjà connu : pas besoin de son chemin, sauf s'il faut un raccourci.
            pendingFamily = family != null && !denied ? family.Id : null;
            pendingLauncher = family != null && !denied ? null : dialog.FileName;
            statusOverride = null;
            RefreshDetail();
        }
        private void MakeShortcut()
        {
            // Règle importée d'un autre PC, ou launcher déplacé : le raccourci ne mènerait nulle part.
            if (!File.Exists(pendingLauncher)) { Say("Launcher introuvable ici : " + pendingLauncher + ". Choisis-le avec « Autre… ».", true); return; }
            string link = Shortcut.Create(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), current.Title, store.LaunchFile(selected), pendingLauncher);
            Say("Raccourci créé sur le Bureau : " + Path.GetFileNameWithoutExtension(link));
        }

        private void Guard(Action action) { Guard(action, Say); }

        private static void Guard(Action action, Action<string, bool> say)
        {
            try { action(); }
            catch (Exception e)
            {
                if (!(e is IOException || e is UnauthorizedAccessException || e is ExternalException || e is ArgumentException || e is FormatException)) throw;
                say("Impossible : " + e.Message, true);
            }
        }

        // ---- Import et export ----

        private const string RuleFilter = "Règles ProcessLight (*.json)|*.json";

        private void ExportRules()
        {
            var dialog = new Microsoft.Win32.SaveFileDialog { Title = "Exporter les règles", Filter = RuleFilter, FileName = "Règles ProcessLight " + DateTime.Now.ToString("yyyy-MM-dd") + ".json" };
            if (dialog.ShowDialog(Window) != true) return;
            List<Rule> rules = store.All();
            RuleFile.Export(dialog.FileName, rules, topology);
            SayTransfer(Count(rules.Count, "règle exportée", "règles exportées") + " dans « " + Path.GetFileName(dialog.FileName) + " ».");
        }

        private void PickImport()
        {
            var dialog = new Microsoft.Win32.OpenFileDialog { Title = "Importer des règles", Filter = RuleFilter, CheckFileExists = true };
            if (dialog.ShowDialog(Window) == true) ShowImport(dialog.FileName);
        }

        /// <summary>Montre ce que contient le fichier. Rien n'est enregistré avant ConfirmImport.</summary>
        public void ShowImport(string path)
        {
            RuleFile file = RuleFile.Read(path);
            importing = file.Plan(store, topology, exe => entries.Any(e => e.Kind == Kind.Protected && Same(e.Exe, exe)));
            Topology origin = file.Origin;
            int there = origin == null ? 0 : Topology.CountBits(origin.All), here = Topology.CountBits(topology.All);
            importSource.Text = Path.GetFileName(path) + (there == 0 || there == here ? "" : "  ·  Fait sur un processeur à " + there + " threads, celui-ci en a " + here);
            importList.ItemsSource = importing;
            SayTransfer(null);

            selected = null;
            RefreshList();
            ShowPane(importPane);
            ShowImportCount();
        }

        private void ShowImportCount()
        {
            int chosen = importing.Count(i => i.Chosen), refused = importing.Count(i => i.Rule == null), kept = importing.Count(i => i.Rule != null && !i.Selectable);
            importConfirm.IsEnabled = chosen > 0;
            importConfirm.Content = chosen == 0 ? "Importer" : "Importer " + Count(chosen, "règle", "règles");
            var parts = new List<string> { Count(importing.Count, "règle dans le fichier", "règles dans le fichier") };
            if (kept > 0) parts.Add(Count(kept, "déjà enregistrée", "déjà enregistrées"));
            if (refused > 0) parts.Add(Count(refused, "refusée", "refusées"));
            SayImport(string.Join(", ", parts), false);
        }

        private void ConfirmImport()
        {
            List<Rule> chosen = importing.Where(i => i.Chosen).Select(i => i.Rule).ToList();
            store.Import(chosen);
            link.Sync();
            CloseImport();
            tabRules.IsChecked = true;
            Update(engine.Tick());
            SayTransfer(Count(chosen.Count, "règle importée.", "règles importées.") + (link.HasWork ? " ProcessLight réglera Steam dès qu'il sera fermé." : ""));
        }

        private void CloseImport()
        {
            importing = new List<ImportItem>();
            importList.ItemsSource = null;
            ShowPane(emptyPane);
        }

        private void SayTransfer(string text, bool bad = false)
        {
            transferNote.Visibility = Show(text != null);
            transferNote.Text = text ?? "";
            transferNote.Foreground = (Brush)Window.FindResource(bad ? "Bad" : "Text");
        }

        private void SayImport(string text, bool bad)
        {
            importStatus.Text = text;
            importStatus.Foreground = (Brush)Window.FindResource(bad ? "Bad" : "Muted");
        }

        private static string Count(int n, string one, string many) { return n + " " + (n < 2 ? one : many); }

        // ---- Threads courts ----

        private void BuildShortChoices()
        {
            var panel = Find<StackPanel>("ShortChoices");
            for (int i = 0; i < ShortThreads.Policies.Count; i++)
            {
                int value = i;
                ShortThreadPolicy policy = ShortThreads.Policies[i];
                var text = new StackPanel();
                text.Children.Add(new TextBlock { Text = policy.Name });
                text.Children.Add(new TextBlock { Text = policy.Effect, FontSize = 13, Foreground = (Brush)Window.FindResource("Muted"), TextWrapping = TextWrapping.Wrap });
                var choice = new RadioButton { Content = text, Tag = (i + 1).ToString(), GroupName = "short", Style = (Style)Window.FindResource("Choice") };
                AutomationProperties.SetName(choice, (i + 1) + ", " + policy.Name + ". " + policy.Effect);
                choice.Checked += delegate { if (!filling) { shortPicked = value == (shortThreads.Asked ?? shortThreads.InForce) ? (int?)null : value; SayShort(null, false); } };
                shortChoices.Add(choice);
                panel.Children.Add(choice);
            }
        }

        public void OpenShortThreads() { navShort.IsChecked = true; }

        /// <summary>Valeur cochée dans la liste : le choix en cours, sinon ce qui est demandé, sinon ce que Windows utilise.</summary>
        private int ShortShown { get { return shortPicked ?? shortThreads.Asked ?? shortThreads.InForce ?? ShortThreads.Policies.Count - 1; } }

        private void RestoreShortThreads()
        {
            shortThreads.Restore();
            shortPicked = null;
            SayShort("Valeur d'origine remise.", false);
        }

        private void ShowShortThreads()
        {
            int? asked = shortThreads.Asked, inForce = shortThreads.InForce;
            Proof proof = Proof.OfShortThreads(shortThreads);
            string now = !shortThreads.Supported ? "Absent de ce Windows" : inForce.HasValue ? ShortThreads.NameOf(inForce.Value) : null;
            bool alert = shortThreads.Supported && proof.Verdict == Verdict.Problem;
            shortAlert.Visibility = Show(alert); // visible depuis toutes les pages
            navShort.ToolTip = now == null ? null : alert ? now + "  ·  " + proof.Word : now;
            AutomationProperties.SetHelpText(navShort, navShort.ToolTip as string ?? "");
            if (shortPane.Visibility != Visibility.Visible) return;

            shortPlan.Text = "Tout le PC  ·  Mode d'alimentation « " + shortThreads.PlanName + " »";
            shortProof.Show(asked.HasValue ? ShortThreads.NameOf(asked.Value) : "Rien", "", proof);
            int shown = ShortShown;
            for (int i = 0; i < shortChoices.Count; i++) { SetChecked(shortChoices[i], i == shown); shortChoices[i].IsEnabled = shortThreads.Supported; }

            shortKeys.IsEnabled = shortThreads.Supported;
            SetChecked(shortKeys, hotkeys.Enabled);
            string problem = hotkeys.Taken.Count > 0 ? string.Join(" et ", hotkeys.Taken) + (hotkeys.Taken.Count > 1 ? " sont déjà pris" : " est déjà pris") + " par un autre programme."
                           : hotkeys.LastError != null ? "Dernier raccourci refusé par Windows : " + hotkeys.LastError : null;
            shortKeysProblem.Text = problem ?? "";
            shortKeysProblem.Visibility = Show(problem != null);

            bool dirty = shown != inForce || (asked.HasValue && shown != asked);
            shortApply.IsEnabled = shortThreads.Supported && dirty;
            shortRestore.Visibility = Show(shortThreads.CanRestore);
            if (shortMessage != null) return;
            ShortThreads.Backup original = shortThreads.Original;
            shortStatus.Text = shortThreads.RecoveredFrom != null ? "Réglages illisibles, mis de côté ici : " + shortThreads.RecoveredFrom
                             : dirty ? "Choix non appliqué"
                             : original != null ? "Valeur d'origine : " + original.Text : "ProcessLight n'a rien changé";
            shortStatus.Foreground = (Brush)Window.FindResource("Muted");
        }

        /// <summary>Réponse à un clic, ou null pour revenir à l'état courant.</summary>
        private void SayShort(string text, bool bad)
        {
            shortMessage = text;
            shortStatus.Text = text ?? "";
            shortStatus.Foreground = (Brush)Window.FindResource(bad ? "Bad" : "Text");
            ShowShortThreads();
        }

        // ---- Mise à jour ----

        public async void CheckUpdate()
        {
            if (checkingUpdate || installingUpdate) return;
            checkingUpdate = true;
            ShowUpdate();
            await Task.Run(() => updater.Check());
            checkingUpdate = false;
            ShowUpdate();
        }

        public void OpenUpdate()
        {
            if (updater.Available != null) navUpdate.IsChecked = true;
        }

        private void ShowUpdate()
        {
            Release release = updater.Available;
            navUpdate.Visibility = Show(release != null);
            checkUpdate.Visibility = Show(updater.Enabled);
            checkUpdate.IsEnabled = !checkingUpdate && !installingUpdate;
            versionName.Text = "Version " + updater.Current;
            versionState.Visibility = Show(updater.Enabled);
            versionState.Text = checkingUpdate ? "Recherche…" : updater.LastError ?? (release != null ? "Version " + release.Name + " disponible" : "À jour");
            if (release == null)
            {
                if (navUpdate.IsChecked == true) navSettings.IsChecked = true; // version retirée entre-temps
                return;
            }
            navUpdate.ToolTip = "Version " + release.Name;
            updateVersions.Text = "Version " + release.Name + "  ·  Tu as la " + updater.Current;
            updateNotes.Text = release.Notes.Length > 0 ? release.Notes : "Rien n'est précisé pour cette version.";
            installUpdate.IsEnabled = !installingUpdate;
        }

        private async void InstallUpdate()
        {
            Release release = updater.Available;
            installingUpdate = true;
            ShowUpdate();
            SayUpdate("Téléchargement…", false);
            string problem = null;
            try { await Task.Run(() => updater.Install(release)); }
            catch (System.Net.WebException) { problem = "GitHub est injoignable. Réessaie."; }
            catch (IOException e) { problem = e.Message; }
            catch (UnauthorizedAccessException) { problem = "Windows refuse de modifier le dossier de ProcessLight. Déplace le programme ailleurs, par exemple sur le Bureau."; }
            installingUpdate = false;
            ShowUpdate();
            if (problem != null) { SayUpdate("Impossible : " + problem, true); return; }
            Action installed = UpdateInstalled;
            if (installed != null) installed();
        }

        private void SayUpdate(string text, bool bad)
        {
            updateStatus.Text = text;
            updateStatus.Foreground = (Brush)Window.FindResource(bad ? "Bad" : "Text");
        }

        // ---- Divers ----

        /// <summary>Partie droite de la page « Cœurs ».</summary>
        private void ShowPane(FrameworkElement pane)
        {
            foreach (FrameworkElement p in new[] { emptyPane, detailPane, importPane }) p.Visibility = Show(p == pane);
        }

        private static bool Same(string a, string b) { return string.Equals(a, b, StringComparison.OrdinalIgnoreCase); }
        private static bool Contains(string text, string part) { return text.IndexOf(part, StringComparison.CurrentCultureIgnoreCase) >= 0; }
        private static Visibility Show(bool visible) { return visible ? Visibility.Visible : Visibility.Collapsed; }

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

        private void DarkTitleBar()
        {
            int on = 1;
            DwmSetWindowAttribute(new WindowInteropHelper(Window).Handle, 20, ref on, 4);
        }
    }
}
