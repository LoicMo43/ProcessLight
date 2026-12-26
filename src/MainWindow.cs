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

        private string title, sub, cpu, problem;
        private bool hasRule;
        private ImageSource picture;
        public string Title { get { return title; } set { if (Set(ref title, value, "Title")) { Raise("Initial"); Raise("Spoken"); } } }
        public string Sub { get { return sub; } set { Set(ref sub, value, "Sub"); } }
        public string Cpu { get { return cpu; } set { Set(ref cpu, value, "Cpu"); } }
        public bool HasRule { get { return hasRule; } set { if (hasRule != value) { hasRule = value; Raise("HasRule"); } } }
        /// <summary>Le mot du verdict si la règle a un problème, sinon null.</summary>
        public string Problem { get { return problem; } set { if (Set(ref problem, value, "Problem")) { Raise("Failing"); Raise("Spoken"); } } }
        /// <summary>Son icône, ou null : sa première lettre la remplace.</summary>
        public ImageSource Picture { get { return picture; } set { if (picture != value) { picture = value; Raise("Picture"); Raise("HasPicture"); } } }
        public bool HasPicture { get { return picture != null; } }
        public bool Failing { get { return problem != null; } }
        public string Initial { get { return string.IsNullOrEmpty(title) ? "?" : title.Substring(0, 1).ToUpper(); } }
        /// <summary>Ce que lit un lecteur d'écran.</summary>
        public string Spoken { get { return problem == null ? title : title + ", " + problem; } }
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

        private readonly Watch watch;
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
        private bool pendingProtected, pendingLock, pendingYield;
        private string pendingFamily, pendingLauncher;
        private readonly Dictionary<string, Button> launcherChoices = new Dictionary<string, Button>();
        private const string OtherLauncher = "autre";
        private bool filling;
        private bool syncing;
        private string statusOverride;
        /// <summary>La règle que montre le message de confirmation ; null sans message.</summary>
        private Rule asking;
        /// <summary>Ce message demande de supprimer cette règle, pas de l'enregistrer.</summary>
        private bool askingDelete;
        /// <summary>Un launcher met quelques secondes à se montrer : d'ici là, un second clic l'ouvrirait deux fois.</summary>
        private DateTime openAgain;
        /// <summary>Contenu du fichier affiché à droite, en attente d'une décision.</summary>
        private List<ImportItem> importing = new List<ImportItem>();

        internal T Find<T>(string name) where T : class
        {
            var found = Window.FindName(name) as T;
            if (found == null) throw new InvalidOperationException("Élément absent de l'interface : " + name);
            return found;
        }

        private readonly Theme theme;
        private readonly RadioButton themeDark, themeLight;
        private readonly TextBlock themeProblem;
        private readonly Icons icons;
        private bool loadingIcons;
        private readonly Image dIcon;
        private readonly ListBox list;
        private readonly TextBox search, steamLine;
        private readonly TextBlock searchHint, listEmpty, dTitle, dExe, blockedText, coresCount, modeNote, launchWait, launcherText, launcherNote, lockNote, yieldNote, status, emptyNote, steamState;
        private readonly ProofView proofView, shortProof;
        private readonly RadioButton tabRules, modeNormal, modeProtected, viaSteam, viaLauncher;
        private readonly CheckBox showAll, autoStart, coreLock, onlyInGame;
        // Une page par bouton de la barre de gauche. Changer de page ne perd ni le programme choisi, ni ses cœurs pas encore enregistrés.
        private readonly Dictionary<RadioButton, FrameworkElement> pages = new Dictionary<RadioButton, FrameworkElement>();
        private readonly RadioButton navCores, navShort, navProcesses, navPc, navSettings, navUpdate;
        private readonly FrameworkElement coresAlert, rulesAlert;
        private readonly FrameworkElement emptyPane, detailPane, blockedCard, proofCard, coresCard, launchCard, steamPane, manualPane, launcherPane, lockPane, yieldPane, presetPane, coreGrid, modeBox, actionBar;
        private readonly Button save, delete, openSteam, makeShortcut, openLauncher, useLauncher, copyLine, restartSteam;
        private readonly FrameworkElement askPane;
        private readonly TextBlock askTitle, askExe, askBefore, askAfter, askNote;
        private readonly Button askCancel, askConfirm;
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

        // Ce PC : son processeur, et le mode d'alimentation de Windows.
        private readonly PowerModes powerModes;
        private readonly FrameworkElement pcPane;
        private readonly StackPanel powerChoices;
        private readonly TextBlock powerNow, powerNote, powerBlocked, powerStatus;
        private readonly Button powerApply, powerRestore;
        /// <summary>Mode choisi dans la liste et pas encore appliqué.</summary>
        private PowerChoice powerPicked;
        private string powerMessage;

        // Processus : ce que consomme chaque programme.
        private readonly FrameworkElement processPane;
        private readonly ProcessPage processes;
        /// <summary>Les lignes de l'onglet « Règles » au dernier passage.</summary>
        private List<Row> ruled = new List<Row>();
        /// <summary>La page des processus vient de s'ouvrir : il lui faut une mesure tout de suite.</summary>
        public event Action MeasureNow;

        private readonly Updater updater;
        private readonly FrameworkElement updatePane;
        private readonly TextBlock versionName, versionState, updateVersions, updateNotes, updateStatus;
        private readonly Button checkUpdate, installUpdate;
        private bool installingUpdate;
        /// <summary>La nouvelle version est en place : il reste à fermer celle-ci.</summary>
        public event Action UpdateInstalled;

        // Ce qui ne marche pas dans ProcessLight lui-même.
        private readonly AutoStart startup;
        private readonly FrameworkElement settingsAlert, problemCard, journalPane;
        private readonly ItemsControl problemList;
        private readonly TextBlock journalNote, autoStartProblem;

        // Tout remettre comme avant.
        private readonly Reset reset;
        private readonly FrameworkElement settingsPane, settingsList, resetPane, resetExportCard, resetSteamCard, resetDoneCard;
        private readonly TextBlock resetNote, resetLead, resetExportNote, resetDoneText, resetStatus;
        private readonly Button openReset, resetConfirm, resetBack, resetSteam;
        private readonly ItemsControl resetList;
        private bool resetAsked;
        /// <summary>L'utilisateur ferme ProcessLight pour de bon.</summary>
        public event Action Quit;

        /// <param name="theme">Null : relu sur le disque.</param>
        public MainWindow(Watch watch, ShortThreads shortThreads, PowerModes powerModes, Hotkeys hotkeys, Updater updater, AutoStart startup, Reset reset, Theme theme = null)
        {
            this.watch = watch;
            store = watch.Store;
            engine = watch.Engine;
            topology = watch.Topology;
            link = watch.Link;
            this.shortThreads = shortThreads;
            this.powerModes = powerModes;
            this.hotkeys = hotkeys;
            this.updater = updater;
            this.startup = startup;
            this.reset = reset;
            icons = new Icons(engine.Steam, store);

            using (Stream xaml = Assembly.GetExecutingAssembly().GetManifestResourceStream("MainWindow.xaml"))
                Window = (Window)XamlReader.Load(xaml);
            this.theme = theme ?? Theme.Load(store.DataDirectory, watch.Journal);
            this.theme.Paint(Window);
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
            dIcon = Find<Image>("DIcon");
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
            openLauncher = Find<Button>("OpenLauncher");
            lockPane = Find<FrameworkElement>("LockPane");
            coreLock = Find<CheckBox>("CoreLock");
            lockNote = Find<TextBlock>("LockNote");
            yieldPane = Find<FrameworkElement>("YieldPane");
            onlyInGame = Find<CheckBox>("OnlyInGame");
            yieldNote = Find<TextBlock>("YieldNote");
            presetPane = Find<FrameworkElement>("Presets");
            coreGrid = Find<FrameworkElement>("CoreGrid");
            proofCard = Find<FrameworkElement>("ProofCard");
            proofView = new ProofView(this, "Proof");
            shortProof = new ProofView(this, "Short");
            actionBar = Find<FrameworkElement>("ActionBar");
            status = Find<TextBlock>("Status");
            emptyNote = Find<TextBlock>("EmptyNote");
            save = Find<Button>("Save");
            delete = Find<Button>("Delete");
            askPane = Find<FrameworkElement>("AskPane");
            askTitle = Find<TextBlock>("AskTitle");
            askExe = Find<TextBlock>("AskExe");
            askBefore = Find<TextBlock>("AskBefore");
            askAfter = Find<TextBlock>("AskAfter");
            askNote = Find<TextBlock>("AskNote");
            askCancel = Find<Button>("AskCancel");
            askConfirm = Find<Button>("AskConfirm");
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
            pcPane = Find<FrameworkElement>("PcPane");
            powerChoices = Find<StackPanel>("PowerChoices");
            powerNow = Find<TextBlock>("PowerNow");
            powerNote = Find<TextBlock>("PowerNote");
            powerBlocked = Find<TextBlock>("PowerBlocked");
            powerStatus = Find<TextBlock>("PowerStatus");
            powerApply = Find<Button>("PowerApply");
            powerRestore = Find<Button>("PowerRestore");
            Find<TextBlock>("ProcessorName").Text = Processor.Name ?? "Modèle inconnu de Windows";
            Find<TextBlock>("ProcessorCores").Text = Processor.Describe(topology);
            updatePane = Find<FrameworkElement>("UpdatePane");
            versionName = Find<TextBlock>("VersionName");
            versionState = Find<TextBlock>("VersionState");
            updateVersions = Find<TextBlock>("UpdateVersions");
            updateNotes = Find<TextBlock>("UpdateNotes");
            updateStatus = Find<TextBlock>("UpdateStatus");
            checkUpdate = Find<Button>("CheckUpdate");
            installUpdate = Find<Button>("InstallUpdate");
            settingsAlert = Find<FrameworkElement>("SettingsAlert");
            problemCard = Find<FrameworkElement>("ProblemCard");
            problemList = Find<ItemsControl>("ProblemList");
            journalPane = Find<FrameworkElement>("JournalPane");
            journalNote = Find<TextBlock>("JournalNote");
            autoStartProblem = Find<TextBlock>("AutoStartProblem");
            themeDark = Find<RadioButton>("ThemeDark");
            themeLight = Find<RadioButton>("ThemeLight");
            themeProblem = Find<TextBlock>("ThemeProblem");
            (this.theme.Light ? themeLight : themeDark).IsChecked = true;
            settingsPane = Find<FrameworkElement>("SettingsPane");
            settingsList = Find<FrameworkElement>("SettingsList");
            openReset = Find<Button>("OpenReset");
            resetNote = Find<TextBlock>("ResetNote");
            resetPane = Find<FrameworkElement>("ResetPane");
            resetLead = Find<TextBlock>("ResetLead");
            resetExportCard = Find<FrameworkElement>("ResetExportCard");
            resetExportNote = Find<TextBlock>("ResetExportNote");
            resetSteamCard = Find<FrameworkElement>("ResetSteamCard");
            resetSteam = Find<Button>("ResetSteam");
            resetDoneCard = Find<FrameworkElement>("ResetDoneCard");
            resetDoneText = Find<TextBlock>("ResetDoneText");
            resetList = Find<ItemsControl>("ResetList");
            resetBack = Find<Button>("ResetBack");
            resetConfirm = Find<Button>("ResetConfirm");
            resetStatus = Find<TextBlock>("ResetStatus");
            coresAlert = Find<FrameworkElement>("CoresAlert");
            rulesAlert = Find<FrameworkElement>("RulesAlert");
            navCores = Find<RadioButton>("NavCores");
            navShort = Find<RadioButton>("NavShort");
            navProcesses = Find<RadioButton>("NavProcesses");
            navPc = Find<RadioButton>("NavPc");
            navSettings = Find<RadioButton>("NavSettings");
            navUpdate = Find<RadioButton>("NavUpdate");
            pages[navCores] = Find<FrameworkElement>("CoresPage");
            pages[navShort] = shortPane;
            pages[navProcesses] = processPane = Find<FrameworkElement>("ProcessPane");
            pages[navPc] = pcPane;
            pages[navSettings] = settingsPane;
            pages[navUpdate] = updatePane;

            var view = new ListCollectionView(rows);
            view.GroupDescriptions.Add(new PropertyGroupDescription("Group"));
            list.ItemsSource = view;

            BuildCores();
            BuildLaunchers();
            BuildShortChoices();
            processes = new ProcessPage(this, watch, exe => ruled.FirstOrDefault(r => Same(r.Exe, exe)), icons.Of, OpenProgram);
            Wire();
            if (store.RecoveredFrom != null)
            {
                listEmpty.Text = store.Loss;
                tabRules.IsChecked = true;
            }
            RefreshList();
            ShowShortThreads();
            ShowUpdate();
            ShowProblems();
            ShowAutoStart(null);
            ShowReset();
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
                var label = new TextBlock { Text = "Cœur " + i, FontSize = 12, Margin = new Thickness(3, 0, 0, 3) };
                Tint(label, "Muted");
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
            Window.SourceInitialized += delegate { PaintTitleBar(); };
            foreach (var page in pages)
            {
                RadioButton nav = page.Key;
                nav.Checked += delegate { foreach (var p in pages) p.Value.Visibility = Show(p.Key == nav); };
            }
            navCores.Unchecked += delegate { CloseAsk(); }; // l'icône près de l'horloge peut ouvrir une autre page
            navShort.Checked += delegate { SayShort(null, false); };
            navProcesses.Checked += delegate { processes.Update(entries); Action measure = MeasureNow; if (measure != null) measure(); };
            navPc.Checked += delegate { SayPower(null, false); };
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

            OnToggled(autoStart, delegate { ShowAutoStart(autoStart.IsChecked == true); });
            themeDark.Checked += delegate { ChooseTheme(false); };
            themeLight.Checked += delegate { ChooseTheme(true); };
            Find<Button>("OpenJournal").Click += delegate { Guard(delegate { Process.Start(watch.Journal.File); }, SayJournal); };
            Find<Button>("JournalSeen").Click += delegate { watch.Journal.Clear(); SayJournal(null, false); ShowProblems(); };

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
            OnToggled(coreLock, delegate { pendingLock = coreLock.IsChecked == true; statusOverride = null; RefreshDetail(); });
            OnToggled(onlyInGame, delegate { pendingYield = onlyInGame.IsChecked == true; statusOverride = null; RefreshDetail(); });

            save.Click += delegate { Guard(AskSave); };
            askCancel.Click += delegate { CloseAsk(); };
            askConfirm.Click += delegate { Guard(ConfirmAsk); };
            delete.Click += delegate { Guard(AskDelete); };
            copyLine.Click += delegate { Guard(delegate { Clipboard.SetText(steamLine.Text); Say("Ligne copiée. Collez-la dans les options de lancement du jeu."); }); };
            openSteam.Click += delegate { Guard(delegate { Process.Start("steam://gameproperties/" + current.AppId); }); };
            restartSteam.Click += delegate { RestartSteam(Say, RefreshDetail); };
            useLauncher.Click += delegate { Guard(delegate { SaveRule(Wanted()); }); }; // la même règle, remise en tête pour son launcher
            makeShortcut.Click += delegate { Guard(MakeShortcut); };
            openLauncher.Click += delegate { Guard(delegate { OpenLauncher(store.Get(selected), true); }); };

            exportRules.Click += delegate { Guard(delegate { ExportRules(text => SayTransfer(text)); }, SayTransfer); };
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

            powerApply.Click += delegate { Guard(delegate { powerModes.Apply(powerPicked); powerPicked = null; SayPower(null, false); }, SayPower); };
            powerRestore.Click += delegate { Guard(delegate { bool installed = powerModes.Installed; powerModes.Restore(); powerPicked = null; SayPower("Mode d'origine remis." + (installed ? " " + PowerModes.Removed : ""), false); }, SayPower); };

            checkUpdate.Click += delegate { CheckUpdate(); };
            updater.Changed += ShowUpdate;
            installUpdate.Click += delegate { InstallUpdate(); };

            openReset.Click += delegate { OpenReset(); };
            resetBack.Click += delegate { CloseReset(); };
            Find<Button>("ResetExport").Click += delegate { Guard(delegate { ExportRules(text => SayExport(text, false)); }, SayExport); };
            resetConfirm.Click += delegate { Guard(ConfirmReset, SayReset); };
            resetSteam.Click += delegate { RestartSteam(SayReset, ShowReset); }; // le prochain passage termine le reste
            Find<Button>("ResetQuit").Click += delegate { Action quit = Quit; if (quit != null) quit(); };
        }

        // ---- Liste ----

        /// <param name="latest">Programmes ouverts, ou null si leur lecture a échoué : les derniers connus restent affichés.</param>
        public void Update(List<ProgramEntry> latest)
        {
            ShowProblems(); // en premier : si la suite échoue, l'erreur se verra au prochain passage
            entries = latest ?? entries;
            ShowLoads(engine.CoreLoad);
            RefreshList();
            if (shortPane.IsVisible) ShowShortThreads(); // le mode d'alimentation a pu changer sans que la valeur change
            if (pcPane.IsVisible) ShowPower(); // changé dans Windows, ou passé du secteur à la batterie
            ShowProcesses();
            ShowReset();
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

            ruled = store.All().Select(r => MakeRow(Watch.EntryOf(r, entries), r)).ToList();
            exportRules.IsEnabled = ruled.Count > 0;
            // Le programme en échec n'est peut-être pas dans la liste affichée : un point le signale sur l'onglet, un autre depuis les autres pages.
            int failing = ruled.Count(r => r.Failing);
            coresAlert.Visibility = rulesAlert.Visibility = Show(failing > 0);
            navCores.ToolTip = failing == 0 ? null : Count(failing, "règle en échec", "règles en échec");
            AutomationProperties.SetHelpText(navCores, navCores.ToolTip as string ?? "");

            if (rulesTab) wanted.AddRange(ruled);
            else foreach (ProgramEntry e in entries)
            {
                Row row = ruled.FirstOrDefault(r => Same(r.Exe, e.Exe));
                if (row != null || showAll.IsChecked == true || e.HasWindow) wanted.Add(row ?? MakeRow(e, null));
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
                               : rulesTab ? "Aucune règle pour l'instant. Choisissez un programme dans « Ouverts » et enregistrez ses cœurs, ou importez un fichier de règles."
                               : "Lecture des programmes ouverts…";
            LoadIcons();
        }

        /// <summary>Lit les icônes qui manquent sans retenir la fenêtre, puis les montre.</summary>
        private void LoadIcons()
        {
            if (loadingIcons || !icons.Pending) return;
            loadingIcons = true;
            Task.Run(() => icons.Load()).ContinueWith(t => Window.Dispatcher.BeginInvoke(new Action(delegate
            {
                loadingIcons = false;
                if (t.IsFaulted) { watch.Journal.Add("la lecture des icônes", t.Exception.InnerException); return; }
                if (t.Result) { RefreshList(); ShowIcon(); ShowProcesses(); }
                if (icons.Missing) LoadIcons(); // demandées pendant cette lecture
            })));
        }

        private void ShowIcon()
        {
            if (current == null) return;
            dIcon.Source = icons.Of(current);
            dIcon.Visibility = Show(dIcon.Source != null);
            if (icons.Missing) LoadIcons();
        }

        private Row MakeRow(ProgramEntry e, Rule rule)
        {
            var row = new Row(e.Exe, e.Kind == Kind.Protected ? "Jeux" : "Programmes") { Entry = e, HasRule = rule != null };
            Proof proof = rule == null ? null : watch.ProofOf(rule, e);
            row.Problem = proof != null && proof.Verdict == Verdict.Problem ? proof.Word : null;
            row.Title = e.Title;
            row.Picture = icons.Of(e);
            row.Sub = rule != null ? rule.Yields ? "Pendant un jeu" : topology.Describe(rule.MaskValue) : e.Exe + (e.Count > 1 ? "  ×" + e.Count : "");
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
                row.Picture = fresh.Picture;
                row.Sub = fresh.Sub;
                row.Cpu = fresh.Cpu;
                row.HasRule = fresh.HasRule;
                row.Problem = fresh.Problem;
            }
        }

        // ---- Détail ----

        public void Select(string exe)
        {
            Rule rule = store.Get(exe);
            Row row = rows.FirstOrDefault(r => Same(r.Exe, exe));
            ProgramEntry found = entries.FirstOrDefault(e => Same(e.Exe, exe)) ?? (row == null ? null : row.Entry);
            if (found == null) return; // parti entre-temps : la page garde le programme déjà choisi
            current = found;
            selected = exe;
            statusOverride = null;
            pendingMask = rule == null ? topology.All : topology.Clamp(rule.MaskValue);
            pendingProtected = current.Game || (rule != null ? rule.Protected : current.Kind == Kind.Protected);
            pendingLock = rule != null && rule.Locks;
            pendingYield = rule != null && rule.Yields;
            pendingLauncher = rule == null ? null : rule.LauncherPath;
            pendingFamily = rule == null ? null : rule.Launcher;

            filling = true;
            modeProtected.IsChecked = pendingProtected;
            modeNormal.IsChecked = !pendingProtected;
            // Règle existante : on garde son choix. Sinon, le launcher vu à l'œuvre, puis Steam s'il connaît le jeu, puis le launcher habituel.
            KnownGame known = Catalog.FindGame(exe);
            string seen = current.Family == "steam" ? null : current.Family;
            bool launcher = rule != null && rule.Protected ? !rule.UsesSteam
                          : seen != null || (current.Family != "steam" && engine.Steam.NameOf(current.AppId) == null);
            if (launcher && pendingFamily == null && pendingLauncher == null) pendingFamily = seen ?? (known == null ? null : known.Family);
            viaLauncher.IsChecked = launcher;
            viaSteam.IsChecked = !launcher;
            filling = false;
            RefreshDetail();
        }

        private bool ByLauncher { get { return pendingProtected && viaSteam.IsChecked != true; } }
        /// <summary>Le verrou aurait un effet : un jeu lancé par Steam ou par un launcher que ProcessLight peut régler, et des cœurs à lui interdire.</summary>
        private bool CanLock { get { return pendingProtected && pendingMask != topology.All && (!ByLauncher || new Rule { Protected = true, Launcher = pendingFamily, LauncherPath = pendingLauncher }.LauncherKey != null); } }

        /// <summary>Cette appli ne sera limitée que pendant une partie : ses cœurs ne se choisissent pas ici.</summary>
        private bool Yields { get { return !pendingProtected && pendingYield; } }

        private void SetMask(ulong mask)
        {
            if (mask == 0) { Say("Conservez au moins un thread, sinon le programme ne peut pas s'exécuter.", true); RefreshDetail(); return; }
            pendingMask = mask;
            statusOverride = null;
            RefreshDetail();
        }

        private bool Dirty(Rule rule)
        {
            return rule == null || store.Outdated(rule) || rule.Yields != Yields || (!Yields && topology.Clamp(rule.MaskValue) != pendingMask) || rule.Protected != pendingProtected || rule.Locks != (CanLock && pendingLock)
                || !Same(rule.Launcher ?? "", (ByLauncher ? pendingFamily : null) ?? "")
                || !Same(rule.LauncherPath ?? "", (ByLauncher ? pendingLauncher : null) ?? "");
        }

        private void RefreshDetail()
        {
            if (selected == null) return; // un import a pris la place du détail
            Rule rule = store.Get(selected);
            if (current.Game && !pendingProtected) // reconnu pendant que sa page était ouverte
            {
                pendingProtected = filling = true;
                modeProtected.IsChecked = true;
                filling = false;
            }
            bool blocked = current.Kind == Kind.Launcher;
            // Un autre programme, ou d'autres choix : le message ne dit plus ce qui est à l'écran.
            if (asking != null && (blocked || !Same(asking.Exe, selected) || (askingDelete ? rule == null : Dirty(asking)))) CloseAsk();
            bool saved = rule != null && rule.Protected && pendingProtected;

            ShowPane(detailPane);
            dTitle.Text = current.Title;
            ShowIcon();
            string file = current.File ?? (rule == null ? null : rule.File); // plusieurs programmes portent ce nom : on dit lequel
            dExe.Text = current.Exe + (current.Count == 0 ? "  ·  Fermé" : current.Count > 1 ? "  ·  " + current.Count + " processus" : "") + (file == null ? "" : "  ·  " + Path.GetDirectoryName(file));
            dExe.ToolTip = file;

            modeBox.Visibility = Show(!blocked);
            modeNormal.IsEnabled = !current.Locked && !current.Game;
            modeBox.ToolTip = current.Locked ? "ProcessLight connaît ce jeu et ne le modifiera jamais directement."
                : current.Game ? "C'est un jeu : il est rangé avec vos jeux, ou un launcher l'a ouvert. ProcessLight ne le modifie jamais directement." : null;
            blockedCard.Visibility = Show(blocked);
            proofCard.Visibility = Show(!blocked && rule != null);
            coresCard.Visibility = Show(!blocked);
            actionBar.Visibility = Show(!blocked);
            launchCard.Visibility = Show(!blocked && pendingProtected);
            if (blocked)
            {
                blockedText.Text = "Ce programme en démarre d'autres, qui récupéreraient tous ses cœurs. Réglez plutôt le jeu ou l'appli directement : lancez-le, puis choisissez-le dans la liste.";
                return;
            }

            foreach (var t in threads) SetChecked(t.Value, (pendingMask & t.Key) != 0);
            foreach (var p in presets)
            {
                bool active = p.Value == pendingMask;
                Outline(p.Key, active);
            }
            bool yields = Yields;
            presetPane.Visibility = coreGrid.Visibility = Show(!yields);
            yieldPane.Visibility = Show(!pendingProtected);
            SetChecked(onlyInGame, pendingYield);
            yieldNote.Text = !yields ? "Pour un programme lourd : il garde tous ses cœurs, sauf pendant vos parties. ProcessLight le met alors sur les cœurs que le jeu n'utilise pas."
                : "Il sera plus lent pendant la partie, et les programmes qu'il ouvre pendant ce temps aussi. Ses cœurs lui sont rendus à la fermeture du jeu ou de ProcessLight."
                + (store.All().Any(r => r.Protected && !store.Outdated(r) && topology.Clamp(r.MaskValue) != topology.All) ? "" : "\nAucun de vos jeux n'a de cœur décoché pour l'instant : réglez d'abord votre jeu, par exemple avec « Sans cœur 0 », sinon l'option n'aura aucun effet.");
            coresCount.Text = yields ? "Selon le jeu ouvert" : Topology.CountBits(pendingMask) + " threads sur " + Topology.CountBits(topology.All);
            modeNote.Text = yields ? "Quand un jeu qui a une règle est ouvert, ProcessLight met ce programme sur les cœurs décochés dans la règle du jeu. ProcessLight doit rester ouvert dans la zone de notification. Pour un jeu doté d'un anticheat, choisissez « Jeu protégé »."
                : pendingProtected
                ? "Le réglage s'applique au prochain lancement. ProcessLight ne touche pas au jeu : il note les cœurs donnés au lancement, sans relire le jeu ensuite."
                : "Le réglage s'applique tout de suite, puis à chaque ouverture tant que ProcessLight est ouvert. Pour un jeu doté d'un anticheat, choisissez « Jeu protégé ».";
            if (pendingProtected && rule == null && current.ByPlace)
                modeNote.Text = "Il est rangé avec vos jeux" + (current.Place.Family == null ? "" : " " + Catalog.Family(current.Place.Family).Name) + " : ProcessLight le traite comme un jeu protégé" + (current.Game ? ", et ne l'ouvre jamais.\n" : ". Pour régler ce logiciel, choisissez « Appli ».\n") + modeNote.Text;

            if (pendingProtected)
            {
                bool steam = viaSteam.IsChecked == true;
                launchWait.Visibility = Show(!saved && steam);
                steamPane.Visibility = Show(saved && steam);
                launcherPane.Visibility = Show(!steam);
                lockPane.Visibility = Show(CanLock);
                SetChecked(coreLock, pendingLock);
                steamLine.Text = saved ? store.SteamLine(selected) : "";
                openSteam.Visibility = Show(current.AppId > 0 && engine.Steam.IsReal && engine.Steam.Folder != null);
                if (steam) lockNote.Text = "Un jeu peut reprendre lui-même les cœurs décochés. Avec le verrou, Windows le lui refuse jusqu'à sa fermeture, ainsi qu'à ce qu'il ouvre.";
                if (saved && steam) ShowSteamState(rule);
                if (!steam) ShowLauncherState(rule);
            }
            if (rule != null) ShowProof(rule);

            bool dirty = Dirty(rule);
            save.IsEnabled = dirty;
            delete.Visibility = Show(rule != null);
            if (statusOverride != null) return;
            status.Text = rule == null ? "Aucune règle enregistrée" : store.Outdated(rule) ? "Enregistrez à nouveau pour réactiver la règle" : dirty ? "Modifications non enregistrées" : "Règle enregistrée";
            Tint(status, "Muted");
        }

        /// <summary>Le seul statut du programme : ce que la règle enregistrée demande, et ce qui a été constaté.</summary>
        private void ShowProof(Rule rule)
        {
            Proof proof = watch.ProofOf(rule, current);
            if (rule.Yields)
            {
                Playing playing = current.Count == 0 ? null : current.Playing;
                bool now = playing != null && playing.Free != 0;
                proofView.Show(now ? Topology.List(playing.Free) : "Les cœurs que le jeu n'utilise pas", now ? "Laissés libres par " + playing.Games : "Seulement quand un jeu est ouvert", proof);
                return;
            }
            ulong wanted = store.Outdated(rule) ? rule.MaskValue : topology.Clamp(rule.MaskValue);
            string preset = presets.Any(p => p.Value == wanted) ? topology.Describe(wanted) : "";
            if (rule.Locks) preset += preset.Length == 0 ? "Avec verrou" : ", avec verrou";
            proofView.Show(Topology.List(wanted), preset, proof);
        }

        /// <summary>Les lignes « Demandé » et « Constaté », communes aux programmes et aux threads courts.</summary>
        private sealed class ProofView
        {
            private readonly Run wanted, preset, seen, how;
            private readonly Ellipse dot;
            private readonly TextBlock word, next;

            public ProofView(MainWindow ui, string prefix)
            {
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
                string color = proof.Verdict == Verdict.Same ? "Good" : proof.Verdict == Verdict.Problem ? "Bad" : "Muted";
                Tint(word, color);
                dot.SetResourceReference(Ellipse.FillProperty, color);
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
                Outline(c.Value, active);
            }
            launcherChoices[OtherLauncher].Content = string.IsNullOrEmpty(pendingLauncher) ? "Autre…" : "Autre : " + name;

            bool dirty = Dirty(rule), refused = family != null && !family.Adjustable;
            LauncherStatus state = dirty || name == null || refused ? null : engine.LauncherOf(selected);
            useLauncher.Visibility = Show(state != null && state.State == LauncherState.UsedByOtherGame);
            bool locks = !dirty && rule.Locks, held = state != null && state.Held != 0, taken = state != null && state.State == LauncherState.UsedByOtherGame;
            if (held || locks) useLauncher.Visibility = Visibility.Collapsed; // un launcher verrouillé ne change plus, et un verrou ne se pose qu'à l'ouverture
            bool never = locks && state != null && state.LockRefusal == Proof.NeedsAdmin;
            bool open = state != null && state.Masks.Count > 0;
            openLauncher.Visibility = Show(locks && !never && (!held || taken));
            openLauncher.IsEnabled = !open && DateTime.UtcNow >= openAgain;
            if (locks) openLauncher.Content = Proof.OpenLocked(rule);
            makeShortcut.Visibility = Show(!locks && state != null && state.State == LauncherState.Denied);
            lockNote.Text = "Un jeu peut reprendre lui-même les cœurs décochés. Avec le verrou, Windows le lui refuse. Il se pose sur " + name + ", et vaut donc pour tous les jeux lancés depuis " + name + " et pour tout ce qu'il ouvre, navigateur compris, jusqu'à la fermeture de chacun.";

            // Ici, seulement la marche à suivre : le résultat est dans « Constaté ».
            if (refused) launcherText.Text = family.Id == "riot"
                ? "Le client Riot n'est pas pris en charge : ProcessLight ne modifie pas ses réglages."
                : "Les jeux " + family.Name + " ne sont pas démarrés par leur launcher : ils ne peuvent pas hériter de ses cœurs.";
            else if (name == null) launcherText.Text = "D'où lancez-vous ce jeu ?";
            else if (dirty && CanLock && pendingLock) launcherText.Text = "Enregistrez, puis ouvrez " + name + " depuis cette page : ProcessLight posera le verrou à ce moment-là.";
            else if (held && taken) launcherText.Text = name + " est verrouillé " + (state.OtherGame == null ? "sur d'autres cœurs" : "pour " + state.OtherGame) + ". Fermez-le complètement, puis " + (locks ? "ouvrez-le avec ce bouton" : "rouvrez-le comme d'habitude") + ".";
            else if (never) launcherText.Text = name + " réclame les droits administrateur, que ProcessLight ne demande jamais : le verrou ne peut pas fonctionner ici. Désactivez « Verrouiller ces cœurs », puis enregistrez.";
            else if (locks && !held) launcherText.Text = open
                ? "Le verrou se pose à l'ouverture de " + name + ". Fermez-le complètement, y compris dans la zone de notification, puis ouvrez-le avec ce bouton."
                : "Ouvrez " + name + " avec ce bouton, ou avec un clic droit sur l'icône de ProcessLight dans la zone de notification. Ouvert autrement, il n'aurait pas le verrou.";
            else if (dirty) launcherText.Text = "Enregistrez : ProcessLight réglera " + name + " à votre place, et le jeu héritera de ses cœurs.";
            else if (state == null || state.State == LauncherState.Closed) launcherText.Text = "ProcessLight réglera " + name + " automatiquement, dès son ouverture. Attendez trois secondes avant de lancer le jeu.";
            else if (state.State == LauncherState.UsedByOtherGame) launcherText.Text = "Un launcher ne garde qu'un réglage à la fois. Changez-le avant de lancer ce jeu :";
            else if (state.State == LauncherState.IsGame) launcherText.Text = "ProcessLight ne règle pas " + name + ", qu'il traite comme un jeu. Choisissez plutôt Steam ou le launcher habituel de ce jeu.";
            else if (state.State == LauncherState.Denied) launcherText.Text = "Fermez complètement " + name + ", puis ouvrez-le avec un raccourci ProcessLight.";
            else launcherText.Text = "Lancez le jeu depuis " + name + ", comme d'habitude.";

            launcherNote.Visibility = Show(name != null && !refused);
            launcherNote.Text = "ProcessLight doit être ouvert dans la zone de notification à l'ouverture du launcher et au lancement du jeu. Ensuite, " + name + " peut se fermer : le jeu garde ses cœurs. Les autres jeux lancés depuis " + name + " auront aussi ces cœurs.";
        }

        private void ShowSteamState(Rule rule)
        {
            SteamLinkState state = link.StateOf(rule);
            manualPane.Visibility = Show(state == SteamLinkState.Manual || state == SteamLinkState.Failed);
            restartSteam.Visibility = Show(state == SteamLinkState.Waiting || (state == SteamLinkState.Failed && link.HasWork));
            restartSteam.IsEnabled = !restarting;
            if (state == SteamLinkState.Ready) steamState.Text = "Lancez le jeu depuis Steam, comme d'habitude.";
            else if (state == SteamLinkState.Waiting) steamState.Text = "Steam doit être fermé pour que ProcessLight le règle. Il le fera automatiquement à la prochaine fermeture de Steam, ou immédiatement si vous le redémarrez. Cette opération n'est nécessaire qu'une seule fois.";
            else if (state == SteamLinkState.Failed) steamState.Text = "ProcessLight n'arrive pas à régler Steam : " + link.LastError + "\nIl réessaie régulièrement. Vous pouvez aussi le faire manuellement.";
            else steamState.Text = "ProcessLight ne peut pas régler ce jeu automatiquement : Steam ne le connaît pas sur ce PC, ou il a déjà un lancement personnalisé.";
        }

        private async void RestartSteam(Action<string, bool> say, Action refresh)
        {
            restarting = true;
            refresh();
            say("Steam se ferme, puis se rouvrira automatiquement…", false);
            string problem = await TryLater("le redémarrage de Steam", () => engine.Steam.RestartAround(() => link.Sync()));
            restarting = false;
            if (problem == null && link.HasWork) problem = link.LastError ?? "Steam s'est rouvert trop vite. Réessayez.";
            if (problem == null) say("Steam est réglé et se rouvre.", false); else say("Impossible : " + problem, true);
            refresh();
        }

        /// <summary>Réponse à un clic. Jamais en vert : cette couleur est réservée aux cœurs constatés.</summary>
        private void Say(string text, bool bad = false)
        {
            statusOverride = text;
            status.Text = text;
            Tint(status, bad ? "Bad" : "Text");
        }

        /// <summary>Pareil quand plus aucun programme n'est choisi. Le message part dès que la partie droite montre autre chose.</summary>
        private void SayEmpty(string text, bool bad)
        {
            emptyNote.Text = text;
            Tint(emptyNote, bad ? "Bad" : "Text");
            emptyNote.Visibility = Visibility.Visible;
        }

        // ---- Actions ----

        /// <summary>La règle que donnent les choix à l'écran.</summary>
        private Rule Wanted()
        {
            Rule old = store.Get(selected);
            return new Rule
            {
                Exe = current.Exe,
                Title = current.Title,
                Protected = pendingProtected,
                MaskValue = Yields ? topology.All : pendingMask,
                CoreLock = CanLock && pendingLock,
                OnlyInGame = Yields,
                AppId = current.AppId,
                Launcher = ByLauncher ? pendingFamily : null,
                LauncherPath = ByLauncher ? pendingLauncher : null,
                File = current.File ?? (old == null ? null : old.File)
            };
        }

        /// <summary>Montre ce qui va changer. Rien n'est enregistré avant ConfirmAsk : un clic distrait ne doit pas régler un jeu.</summary>
        private void AskSave()
        {
            Rule old = store.Get(selected), rule = Wanted();
            string before = old == null ? NoRule : RuleFile.Summary(old, store, topology), after = RuleFile.Summary(rule, store, topology);
            askingDelete = false;
            Ask(rule, old == null ? "Ajouter une règle pour " : "Changer la règle de ", before, before != after ? after : "Mêmes cœurs, autre launcher : " + (rule.LauncherPath ?? rule.LauncherName),
                rule.Yields ? "Le réglage s'appliquera quand un jeu qui a une règle sera ouvert. À la fermeture du jeu, ce programme retrouvera ses cœurs."
                : !rule.Protected ? "Le réglage s'appliquera tout de suite."
                : "Le réglage s'appliquera au prochain lancement du jeu." + (ByLauncher && rule.UsesSteam ? " Vous n'avez pas choisi son launcher : ProcessLight le traitera comme un jeu lancé par Steam." : ""),
                old == null ? "Ajouter la règle" : "Changer la règle");
        }

        /// <summary>Montre la règle qui va disparaître. Rien n'est supprimé avant ConfirmAsk.</summary>
        private void AskDelete()
        {
            Rule rule = store.Get(selected);
            if (rule == null) return;
            askingDelete = true;
            Ask(rule, "Supprimer la règle de ", RuleFile.Summary(rule, store, topology), NoRule,
                rule.Protected ? "Ce jeu ne sera plus réglé à partir de son prochain lancement."
                : current.Count > 0 ? "Ce programme retrouvera tout de suite ses cœurs d'origine." : "Ce programme ne sera plus réglé à son ouverture.",
                "Supprimer la règle");
        }

        private const string NoRule = "Aucune règle";

        private void Ask(Rule rule, string title, string before, string after, string note, string confirm)
        {
            askTitle.Text = title + Proof.Quote(current.Title) + " ?";
            askExe.Text = current.Exe;
            askBefore.Text = before;
            askAfter.Text = after;
            askNote.Text = note;
            askConfirm.Content = confirm;
            AutomationProperties.SetHelpText(askCancel, askTitle.Text);
            asking = rule;
            askPane.Visibility = Visibility.Visible;
            askCancel.Focus(); // Entrée ou Espace par réflexe : rien ne change
        }

        private void ConfirmAsk()
        {
            if (asking == null) return;
            CloseAsk();
            if (askingDelete) DeleteRule();
            else SaveRule(Wanted()); // les mêmes choix, sinon RefreshDetail aurait fermé le message ; son numéro Steam a pu être trouvé entre-temps
        }

        private void CloseAsk()
        {
            if (asking == null) return;
            asking = null;
            askPane.Visibility = Visibility.Collapsed;
            (askingDelete ? delete : save).Focus();
        }

        private void SaveRule(Rule rule)
        {
            Rule old = store.Get(rule.Exe);
            store.Save(rule);
            link.Sync();
            bool leavingGame = old != null && old.Protected && !rule.Protected;
            statusOverride = null;
            Update(engine.Tick());
            if (leavingGame && link.HasWork) Say("Enregistré. ProcessLight nettoiera Steam dès qu'il sera fermé.");
        }

        private void DeleteRule()
        {
            Rule rule = store.Get(selected);
            if (rule == null) return;
            List<Returned> back;
            List<ProgramEntry> latest = engine.Delete(new[] { selected }, out back);
            if (rule.Protected) link.Sync();
            pendingMask = topology.All;
            pendingLock = pendingYield = false;
            Update(latest);
            Action<string, bool> say = Say;
            if (list.SelectedItem != null) Select(selected); // sans règle, il retrouve le classement constaté : « Appli » ne doit pas rester coché sur un jeu
            else // seule sa règle le montrait dans la colonne : il ne doit rien en rester à droite non plus
            {
                selected = null;
                ShowPane(emptyPane);
                say = SayEmpty;
            }
            string owner = rule.Protected ? rule.LauncherName : rule.Title;
            if (back.Any(b => b.Result == ApplyResult.Denied)) say("Règle supprimée, mais Windows refuse de rendre ses cœurs à " + owner + ". Fermez-le, puis rouvrez-le.", true);
            else if (back.Any(b => b.Unknown)) say("Règle supprimée. Cœurs d'origine inconnus : tous les cœurs sont rendus" + (rule.Protected ? " à " + owner : "") + ".", false);
            else if (back.Count > 0) say("Règle supprimée, cœurs d'origine rendus" + (rule.Protected ? " à " + owner : "") + ".", false);
            else say("Règle supprimée." + Rest(rule), false);
        }

        /// <summary>Pourquoi le fichier de lancement de cette règle supprimée est encore là, s'il l'est.</summary>
        private string Rest(Rule rule)
        {
            string file = store.LaunchFile(rule.Exe);
            if (!File.Exists(file)) return "";
            if (link.CalledByHand(file)) return " Il reste une ligne à effacer à la main dans Steam : clic droit sur le jeu, Propriétés, Options de lancement. ProcessLight effacera ensuite son dernier fichier.";
            return link.HasWork ? " ProcessLight nettoiera Steam dès qu'il sera fermé, puis effacera son dernier fichier." : link.SteamOpen ? " ProcessLight effacera son dernier fichier dès que Steam sera fermé." : "";
        }

        /// <returns>Le fichier choisi, ou null si l'utilisateur a renoncé.</returns>
        private string AskLauncher(string title)
        {
            var dialog = new Microsoft.Win32.OpenFileDialog { Title = title, Filter = "Programmes (*.exe)|*.exe", CheckFileExists = true };
            if (!string.IsNullOrEmpty(pendingLauncher) && Directory.Exists(Path.GetDirectoryName(pendingLauncher)))
                dialog.InitialDirectory = Path.GetDirectoryName(pendingLauncher);
            return dialog.ShowDialog(Window) == true ? dialog.FileName : null;
        }

        private void PickLauncher()
        {
            string file = AskLauncher("Choisir le launcher du jeu");
            if (file != null) ChooseLauncher(file);
        }

        /// <summary>L'utilisateur a montré ce fichier avec « Autre… ».</summary>
        internal void ChooseLauncher(string file)
        {
            string exe = Path.GetFileName(file);
            LauncherFamily family = Catalog.FamilyOf(exe, file);
            LauncherStatus state = engine.LauncherOf(selected);
            bool denied = state != null && state.State == LauncherState.Denied;
            if (!Rule.AcceptsLauncher(current.Exe, exe))
            {
                Say("Ce fichier n'est pas un launcher que ProcessLight peut régler.", true);
                return;
            }
            if (family == null && engine.IsGameFile(file))
            {
                Say("Ce fichier est rangé avec vos jeux : ProcessLight ne l'ouvre pas. Choisissez plutôt Steam ou le launcher habituel de ce jeu.", true);
                return;
            }
            // Launcher déjà connu : pas besoin de son chemin, sauf s'il faut un raccourci.
            pendingFamily = family != null && !denied ? family.Id : null;
            pendingLauncher = family != null && !denied ? null : file;
            statusOverride = null;
            RefreshDetail();
        }

        /// <summary>Le fichier du launcher de cette règle, prêt à être ouvert.</summary>
        /// <param name="ask">S'il est introuvable, l'utilisateur peut le montrer. ProcessLight le retient : c'est demandé une seule fois.</param>
        /// <returns>Null s'il n'y en a pas : la raison est alors affichée, sauf si l'utilisateur a renoncé.</returns>
        private string LauncherOf(Rule rule, bool ask)
        {
            string found = engine.LauncherFile(rule), launcher = found;
            if (found == null && !ask) Say("ProcessLight n'a pas trouvé " + rule.LauncherName + " sur ce PC. Cliquez sur " + Proof.Quote(Proof.OpenLocked(rule)) + " pour lui indiquer son emplacement, une seule fois.", true);
            if (found == null && ask) launcher = AskLauncher("ProcessLight n'a pas trouvé " + rule.LauncherName + " : où est-il ?");
            if (launcher == null) return null;
            // Règle importée d'un autre PC, ou launcher déplacé.
            if (!File.Exists(launcher)) { Say("Launcher introuvable ici : " + launcher + ". Choisissez-le avec « Autre… ».", true); return null; }
            if (!rule.Launches(new ProcInfo { Name = Path.GetFileName(launcher), Path = NtPath.Of(Path.GetDirectoryName(launcher)) + Path.GetFileName(launcher) })
                || (string.IsNullOrEmpty(rule.LauncherPath) && !Catalog.Family(rule.Launcher).Opens(Path.GetFileName(launcher)))) { Say("Ce fichier n'est pas " + rule.LauncherName + ".", true); return null; }
            if (found == null) engine.Files.Note(rule.Launcher, launcher);
            return launcher;
        }

        /// <returns>Faux si rien n'a été ouvert.</returns>
        private bool OpenLauncher(Rule rule, bool ask)
        {
            string launcher = LauncherOf(rule, ask);
            if (launcher == null) return false;
            LauncherFiles.Open(store.LaunchFile(rule.Exe), launcher);
            openAgain = DateTime.UtcNow.AddSeconds(5);
            openLauncher.IsEnabled = false;
            if (Same(selected, rule.Exe)) Say(rule.LauncherName + " s'ouvre. « Constaté » doit bientôt indiquer « avec le verrou ».");
            return true;
        }

        /// <summary>Demandé depuis l'icône près de l'horloge.</summary>
        /// <returns>Faux s'il faut montrer la fenêtre : la page du jeu dit pourquoi le launcher n'a pas été ouvert.</returns>
        public bool OpenLauncher(string exe)
        {
            Rule rule = store.Get(exe);
            if (rule == null || DateTime.UtcNow < openAgain) return true;
            // Seulement s'il manque quelque chose : changer de programme perdrait des réglages pas encore enregistrés.
            string found = null, problem = Try("la recherche du launcher", delegate { found = engine.LauncherFile(rule); });
            if (problem != null || found == null || !File.Exists(found)) ShowRule(exe);
            bool opened = false;
            problem = problem ?? Try("l'ouverture du launcher", delegate { opened = OpenLauncher(rule, false); });
            if (problem != null) { ShowRule(exe); Say("Impossible : " + problem, true); }
            return opened;
        }

        private void MakeShortcut()
        {
            Rule rule = store.Get(selected);
            string launcher = LauncherOf(rule, true);
            if (launcher == null) return;
            string link = Shortcut.Create(reset.Desktop, rule.Title, store.LaunchFile(selected), launcher);
            Say("Raccourci créé sur le Bureau : " + Path.GetFileNameWithoutExtension(link) + ". Il ouvre " + launcher);
        }

        private void Guard(Action action) { Guard(action, Say); }

        private void Guard(Action action, Action<string, bool> say)
        {
            string problem = Try("cette action", action);
            if (problem != null) say("Impossible : " + problem, true);
        }

        private string Try(string during, Action action) { return watch.Journal.Try(during, action); }

        /// <summary>Comme Try, sans bloquer la fenêtre.</summary>
        private Task<string> TryLater(string during, Action action) { return Task.Run(() => Try(during, action)); }

        // ---- Import et export ----

        private const string RuleFilter = "Règles ProcessLight (*.json)|*.json";

        private void ExportRules(Action<string> say)
        {
            var dialog = new Microsoft.Win32.SaveFileDialog { Title = "Exporter les règles", Filter = RuleFilter, FileName = "Règles ProcessLight " + DateTime.Now.ToString("yyyy-MM-dd") + ".json" };
            if (dialog.ShowDialog(Window) != true) return;
            List<Rule> rules = store.All();
            RuleFile.Export(dialog.FileName, rules, topology);
            say(Count(rules.Count, "règle exportée", "règles exportées") + " dans « " + Path.GetFileName(dialog.FileName) + " ».");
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
            importing = file.Plan(store, topology, exe => entries.Any(e => e.Kind == Kind.Protected && Same(e.Exe, exe)), exe => entries.Any(e => e.Game && Same(e.Exe, exe)));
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
            Tint(transferNote, bad ? "Bad" : "Text");
        }

        private void SayImport(string text, bool bad)
        {
            importStatus.Text = text;
            Tint(importStatus, bad ? "Bad" : "Muted");
        }

        private static string Count(int n, string one, string many) { return n + " " + (n < 2 ? one : many); }

        // ---- Threads courts ----

        private void BuildShortChoices()
        {
            var panel = Find<StackPanel>("ShortChoices");
            for (int i = 0; i < ShortThreads.Policies.Count; i++)
            {
                int value = i;
                RadioButton choice = MakeChoice(i + 1, ShortThreads.Policies[i].Name, ShortThreads.Policies[i].Effect, "short");
                choice.Checked += delegate { if (!filling) { shortPicked = value == (shortThreads.Asked ?? shortThreads.InForce) ? (int?)null : value; SayShort(null, false); } };
                shortChoices.Add(choice);
                panel.Children.Add(choice);
            }
        }

        /// <summary>Une ligne numérotée d'une liste où un seul choix est possible.</summary>
        private RadioButton MakeChoice(int number, string name, string effect, string group)
        {
            var text = new StackPanel();
            text.Children.Add(new TextBlock { Text = name });
            var note = new TextBlock { Text = effect, FontSize = 13, TextWrapping = TextWrapping.Wrap };
            Tint(note, "Muted");
            text.Children.Add(note);
            var choice = new RadioButton { Content = text, Tag = number.ToString(), GroupName = group, Style = (Style)Window.FindResource("Choice") };
            AutomationProperties.SetName(choice, number + ", " + name + ". " + effect);
            return choice;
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
            string refusal = shortThreads.Refusal;
            bool usable = shortThreads.Supported && refusal == null;
            string now = refusal != null ? "Illisible" : !shortThreads.Supported ? "Absent de ce Windows" : inForce.HasValue ? ShortThreads.NameOf(inForce.Value) : null;
            bool alert = (usable || refusal != null) && proof.Verdict == Verdict.Problem;
            shortAlert.Visibility = Show(alert); // visible depuis toutes les pages
            navShort.ToolTip = now == null ? null : alert ? now + "  ·  " + proof.Word : now;
            AutomationProperties.SetHelpText(navShort, navShort.ToolTip as string ?? "");
            if (shortPane.Visibility != Visibility.Visible) return;

            shortPlan.Text = "Tout le PC" + (refusal == null ? "  ·  Mode de gestion « " + shortThreads.PlanName + " »" : "");
            shortProof.Show(asked.HasValue ? ShortThreads.NameOf(asked.Value) : shortThreads.FileRefusal != null ? "Inconnu" : "Rien", "", proof);
            int shown = ShortShown;
            for (int i = 0; i < shortChoices.Count; i++) { SetChecked(shortChoices[i], i == shown); shortChoices[i].IsEnabled = usable; }

            shortKeys.IsEnabled = usable;
            SetChecked(shortKeys, hotkeys.Enabled);
            string problem = hotkeys.Taken.Count > 0 ? string.Join(" et ", hotkeys.Taken) + (hotkeys.Taken.Count > 1 ? " sont déjà pris" : " est déjà pris") + " par un autre programme."
                           : hotkeys.LastError != null ? "Dernier raccourci refusé par Windows : " + hotkeys.LastError : null;
            shortKeysProblem.Text = problem ?? "";
            shortKeysProblem.Visibility = Show(problem != null);

            bool dirty = shown != inForce || (asked.HasValue && shown != asked);
            shortApply.IsEnabled = usable && dirty;
            shortRestore.Visibility = Show(shortThreads.CanRestore);
            if (shortMessage != null) return;
            ShortThreads.Backup original = refusal == null ? shortThreads.Original : null;
            shortStatus.Text = shortThreads.RecoveredFrom != null ? "Réglages illisibles, mis de côté ici : " + shortThreads.RecoveredFrom
                             : !usable || shortThreads.FileRefusal != null ? ""
                             : dirty ? "Choix non appliqué"
                             : original != null ? "Valeur d'origine : " + original.Text : "ProcessLight n'a rien changé";
            Tint(shortStatus, "Muted");
        }

        /// <summary>Réponse à un clic, ou null pour revenir à l'état courant.</summary>
        private void SayShort(string text, bool bad)
        {
            shortMessage = text;
            shortStatus.Text = text ?? "";
            Tint(shortStatus, bad ? "Bad" : "Text");
            ShowShortThreads();
        }

        // ---- Ce PC ----

        private void ShowPower()
        {
            if (pcPane.Visibility != Visibility.Visible) return;
            List<PowerChoice> choices = null;
            PowerChoice now = null;
            string other = null, origin = null;
            // Windows peut refuser de répondre : sa raison est montrée, et rien ne peut être choisi.
            try { choices = powerModes.Choices; now = powerModes.Current; other = powerModes.OtherSource; origin = powerModes.ToRestore; }
            catch (Win32Exception e)
            {
                powerNow.Text = "Illisible : " + e.Message;
                Tint(powerNow, "Bad");
                powerChoices.Children.Clear();
                powerNote.Visibility = powerBlocked.Visibility = powerRestore.Visibility = Visibility.Collapsed;
                powerApply.IsEnabled = false;
                return;
            }
            powerNow.Text = "Choisi dans Windows" + (powerModes.HasBattery ? powerModes.OnBattery ? ", sur batterie" : ", sur secteur" : "") + " : " + (now == null ? "un autre mode" : now.Name);
            Tint(powerNow, "Muted");

            // Mode supprimé, ou choisi entre-temps ailleurs : il n'y a plus rien à appliquer.
            if (powerPicked != null && (powerPicked.Is(now) || !choices.Any(c => c.Is(powerPicked)))) powerPicked = null;
            PowerChoice shown = powerPicked ?? now;
            List<PowerChoice> listed = powerChoices.Children.Cast<RadioButton>().Select(b => (PowerChoice)b.DataContext).ToList();
            if (listed.Count != choices.Count || listed.Zip(choices, (a, b) => a.Is(b) && a.Name == b.Name).Contains(false)) BuildPowerChoices(choices);
            foreach (RadioButton choice in powerChoices.Children) SetChecked(choice, ((PowerChoice)choice.DataContext).Is(shown));

            bool everySource = shown != null && shown.Mode == null;
            powerNote.Text = !powerModes.HasBattery ? "" : shown.IsOwn ? "Profil prévu pour le secteur : sur batterie, Windows garde presque partout ses valeurs par défaut."
                           : everySource ? "Ce mode vaut sur secteur et sur batterie."
                           : other == null ? "" : "Vaut " + (powerModes.OnBattery ? "sur batterie. Sur secteur" : "sur secteur. Sur batterie") + ", Windows garde " + Proof.Quote(other) + ".";
            powerNote.Visibility = Show(powerNote.Text.Length > 0);
            powerBlocked.Visibility = Show(powerModes.SaverOn && !everySource); // constaté pour les trois modes de Windows 11, pas essayé avec les autres
            powerApply.IsEnabled = powerPicked != null;
            powerRestore.Visibility = Show(origin != null);
            if (powerMessage != null) return;
            powerStatus.Text = powerModes.FileRefusal != null ? "Le mode d'origine noté n'a pas pu être lu : " + powerModes.FileRefusal
                             : powerPicked != null ? "Choix non appliqué"
                             : origin != null ? "Mode d'origine : " + origin + (powerModes.Installed ? ". Le remettre retire aussi " + Proof.Quote(PowerModes.OwnName) + " de Windows." : "") : "ProcessLight n'a rien changé";
            Tint(powerStatus, powerModes.FileRefusal != null ? "Bad" : "Muted");
        }

        private void BuildPowerChoices(List<PowerChoice> choices)
        {
            powerChoices.Children.Clear();
            for (int i = 0; i < choices.Count; i++)
            {
                PowerChoice mode = choices[i];
                RadioButton choice = MakeChoice(i + 1, mode.Name, mode.Effect, "power");
                choice.DataContext = mode;
                choice.Checked += delegate { if (!filling) { powerPicked = mode; SayPower(null, false); } };
                powerChoices.Children.Add(choice);
            }
        }

        /// <summary>Réponse à un clic, ou null pour revenir à l'état courant.</summary>
        private void SayPower(string text, bool bad)
        {
            powerMessage = text;
            powerStatus.Text = text ?? "";
            Tint(powerStatus, bad ? "Bad" : "Text");
            ShowPower();
        }

        // ---- Processus ----

        /// <summary>Cette page est sous les yeux de l'utilisateur : sans ça, rien n'est mesuré.</summary>
        public bool ShowsProcesses { get { return processPane.Visibility == Visibility.Visible && Window.WindowState != WindowState.Minimized; } }

        private void ShowProcesses()
        {
            if (!ShowsProcesses) return;
            processes.Update(entries);
            if (icons.Missing) LoadIcons();
        }

        /// <summary>Montre ce programme dans la page « Cœurs », même s'il tourne en fond.</summary>
        private void OpenProgram(string exe)
        {
            if (!entries.Any(e => Same(e.Exe, exe) && e.HasWindow)) showAll.IsChecked = true;
            Reveal(exe, Find<RadioButton>("TabOpen"));
        }

        // ---- Mise à jour ----

        public void CheckUpdate()
        {
            if (!installingUpdate) updater.Search(watch.Journal);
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
            checkUpdate.IsEnabled = !updater.Searching && !installingUpdate;
            versionName.Text = "Version " + updater.Current;
            versionState.Visibility = Show(updater.Enabled);
            versionState.Text = updater.Searching ? "Recherche…" : updater.Problem ?? updater.LastError ?? (release != null ? "Version " + release.Name + " disponible" : "À jour");
            if (release == null)
            {
                if (navUpdate.IsChecked == true) navSettings.IsChecked = true; // version retirée entre-temps
                return;
            }
            navUpdate.ToolTip = "Version " + release.Name;
            updateVersions.Text = "Version " + release.Name + "  ·  Version installée : " + updater.Current;
            updateNotes.Text = release.Notes.Length > 0 ? release.Notes : "Rien n'est précisé pour cette version.";
            installUpdate.IsEnabled = !installingUpdate;
        }

        private async void InstallUpdate()
        {
            Release release = updater.Available;
            installingUpdate = true;
            ShowUpdate();
            SayUpdate("Téléchargement…", false);
            string problem = await TryLater("la mise à jour", delegate
            {
                try { updater.Install(release); }
                catch (System.Net.WebException) { throw new IOException("GitHub est injoignable. Réessayez."); }
                catch (UnauthorizedAccessException) { throw new IOException("Windows refuse de modifier le dossier de ProcessLight. Déplacez le programme ailleurs, par exemple sur le Bureau."); }
            });
            installingUpdate = false;
            ShowUpdate();
            if (problem != null) { SayUpdate("Impossible : " + problem, true); return; }
            Action installed = UpdateInstalled;
            if (installed != null) installed();
        }

        private void SayUpdate(string text, bool bad)
        {
            updateStatus.Text = text;
            Tint(updateStatus, bad ? "Bad" : "Text");
        }

        // ---- Réglages ----

        /// <summary>Montre ce dont parle une alerte : la règle du programme, ou ce qui ne marche pas dans ProcessLight lui-même.</summary>
        public void Open(Alert alert)
        {
            if (alert.Exe == null) { navSettings.IsChecked = true; CloseReset(); return; }
            ShowRule(alert.Exe);
        }

        /// <summary>Montre la règle de ce programme.</summary>
        private void ShowRule(string exe) { Reveal(exe, tabRules); }

        private void Reveal(string exe, RadioButton tab)
        {
            navCores.IsChecked = true;
            tab.IsChecked = true;
            search.Text = "";
            Select(exe);
            RefreshList();
            if (list.SelectedItem != null) list.ScrollIntoView(list.SelectedItem);
        }

        /// <summary>Ce qui ne marche pas dans ProcessLight lui-même. Le point rouge se voit depuis toutes les pages.</summary>
        private void ShowProblems()
        {
            List<Alert> errors = watch.Errors;
            List<string> lines = watch.Troubles.Concat(errors).Select(a => a.Text).ToList();
            problemCard.Visibility = settingsAlert.Visibility = Show(lines.Count > 0);
            navSettings.ToolTip = lines.Count == 0 ? null : Count(lines.Count, "problème", "problèmes");
            AutomationProperties.SetHelpText(navSettings, navSettings.ToolTip as string ?? "");
            var shown = problemList.ItemsSource as List<string>;
            if (shown == null || !shown.SequenceEqual(lines)) problemList.ItemsSource = lines;
            journalPane.Visibility = Show(errors.Count > 0);
        }

        private void SayJournal(string text, bool bad)
        {
            journalNote.Text = text ?? "";
            journalNote.Visibility = Show(text != null);
        }

        /// <param name="wanted">Ce que l'utilisateur vient de choisir, ou null pour seulement montrer l'état actuel.</param>
        private void ShowAutoStart(bool? wanted)
        {
            string problem = wanted.HasValue ? Try("le changement du démarrage avec Windows", delegate { startup.Enabled = wanted.Value; }) : null;
            bool on = false;
            problem = Try("la lecture du démarrage avec Windows", delegate { on = startup.Enabled; }) ?? problem;
            SetChecked(autoStart, on); // ce que Windows a vraiment retenu
            autoStartProblem.Text = "Windows refuse : " + problem;
            autoStartProblem.Visibility = Show(problem != null);
        }

        /// <summary>Change les couleurs tout de suite. Si le disque refuse de noter ce choix, elles changent quand même, et la raison est affichée.</summary>
        private void ChooseTheme(bool light)
        {
            string problem = Try("l'enregistrement de l'apparence", delegate { theme.Light = light; });
            theme.Paint(Window);
            PaintTitleBar();
            themeProblem.Text = "Ce choix ne sera pas gardé à la fermeture : " + problem;
            themeProblem.Visibility = Show(problem != null);
        }

        // ---- Tout remettre comme avant ----

        /// <summary>L'utilisateur a cette page sous les yeux.</summary>
        public bool ShowsReset { get { return resetPane.IsVisible; } }

        public void OpenReset()
        {
            navSettings.IsChecked = true;
            settingsList.Visibility = Visibility.Collapsed;
            resetPane.Visibility = Visibility.Visible;
            Find<ScrollViewer>("ResetScroll").ScrollToTop();
            resetConfirm.Visibility = Visibility.Collapsed;
            SayReset("", false);
            SayExport("Vous pourrez les remettre plus tard avec « Importer… ».", false);
            ShowReset();
        }

        private void CloseReset()
        {
            resetPane.Visibility = Visibility.Collapsed;
            settingsList.Visibility = Visibility.Visible;
            ShowAutoStart(null);
        }

        private void ConfirmReset()
        {
            reset.Start(entries);
            selected = null; // sa règle n'existe plus : l'ancien choix ne doit pas pouvoir être réenregistré par mégarde
            ShowPane(emptyPane);
            SayShort(null, false);
            powerPicked = null;
            SayPower(null, false);
            SayTransfer(null);
            ShowAutoStart(null);
            RefreshList();
            ShowReset();
        }

        private void ShowReset()
        {
            if (resetAsked != reset.Asked) ShowAutoStart(null); // terminé pendant qu'on regardait ailleurs : l'interrupteur a changé
            resetAsked = reset.Asked;
            openReset.Content = reset.Asked ? "Voir ce qui reste" : "Tout remettre comme avant…";
            resetNote.Text = reset.Asked ? "Commencé, mais pas encore terminé." : "Supprime vos règles et annule ce que ProcessLight a réglé dans Steam et dans Windows. À faire avant de supprimer ProcessLight.";
            if (resetPane.Visibility != Visibility.Visible || settingsPane.Visibility != Visibility.Visible) return;

            List<ResetStep> steps = reset.Look(entries);
            int left = steps.Count(s => !s.Settled);
            bool asked = reset.Asked;
            resetLead.Text = !asked && left > 0 ? "Voici ce qui va changer. Rien n'est fait avant votre confirmation."
                           : asked ? "Il reste " + Count(left, "étape", "étapes") + ". ProcessLight termine automatiquement tant qu'il est ouvert, et reprend là où il en était à sa réouverture."
                           : reset.Finished ? "C'est terminé." : "ProcessLight ne modifie rien en ce moment.";
            resetExportCard.Visibility = Show(!asked && left > 0 && store.All().Count > 0);
            resetSteamCard.Visibility = Show(reset.WaitsForSteam || (asked && restarting));
            resetSteam.IsEnabled = !restarting;
            // La seule condition : plus rien de ce que ProcessLight a réglé ne dépend de lui, d'après ce qui vient d'être relu.
            resetDoneCard.Visibility = Show(left == 0);
            if (left == 0) resetDoneText.Text = "Quittez-le d'abord, puis supprimez :\n" + string.Join("\n", OwnFiles());
            resetBack.Content = asked || left == 0 ? "Retour" : "Annuler";
            if (!asked && left > 0) resetConfirm.Visibility = Visibility.Visible;
            else if (resetConfirm.Visibility == Visibility.Visible) resetConfirm.Visibility = Visibility.Hidden; // sa place reste vide : un double-clic ne doit rien déclencher d'autre
            var shown = resetList.ItemsSource as List<ResetStep>;
            Func<ResetStep, string> content = s => s.Title + "|" + s.Word + "|" + s.Text;
            if (shown == null || !shown.Select(content).SequenceEqual(steps.Select(content))) resetList.ItemsSource = steps;
        }

        /// <summary>Tout ce que ProcessLight a sur ce PC.</summary>
        private List<string> OwnFiles()
        {
            var files = new List<string> { Assembly.GetExecutingAssembly().Location, store.DataDirectory };
            string former = Path.Combine(Path.GetDirectoryName(store.DataDirectory), FormerName.Name);
            if (Directory.Exists(former) && Path.GetFileName(store.DataDirectory) == "ProcessLight") files.Add(former);
            return files;
        }

        private void SayReset(string text, bool bad)
        {
            resetStatus.Text = text;
            Tint(resetStatus, bad ? "Bad" : "Text");
        }

        private void SayExport(string text, bool bad)
        {
            resetExportNote.Text = text;
            Tint(resetExportNote, bad ? "Bad" : "Muted");
        }

        // ---- Divers ----

        /// <summary>Partie droite de la page « Cœurs ».</summary>
        private void ShowPane(FrameworkElement pane)
        {
            if (pane != detailPane) CloseAsk();
            emptyNote.Visibility = Visibility.Collapsed;
            foreach (FrameworkElement p in new[] { emptyPane, detailPane, importPane }) p.Visibility = Show(p == pane);
        }

        /// <summary>Donne à ce texte une couleur de Theme.cs. Elle suivra un changement de mode.</summary>
        internal static void Tint(TextBlock text, string color) { text.SetResourceReference(TextBlock.ForegroundProperty, color); }

        /// <summary>Entoure le bouton du choix en cours.</summary>
        private static void Outline(Button button, bool active)
        {
            button.SetResourceReference(Control.BorderBrushProperty, active ? "AccentText" : "Line");
            button.SetResourceReference(Control.ForegroundProperty, active ? "AccentText" : "Text");
        }

        private static bool Same(string a, string b) { return string.Equals(a, b, StringComparison.OrdinalIgnoreCase); }
        internal static bool Contains(string text, string part) { return text.IndexOf(part, StringComparison.CurrentCultureIgnoreCase) >= 0; }
        internal static Visibility Show(bool visible) { return visible ? Visibility.Visible : Visibility.Collapsed; }

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

        /// <summary>Barre de titre sombre ou claire, comme le reste. Sans fenêtre encore créée, elle le sera à son ouverture.</summary>
        private void PaintTitleBar()
        {
            IntPtr handle = new WindowInteropHelper(Window).Handle;
            int dark = theme.Light ? 0 : 1;
            if (handle != IntPtr.Zero) DwmSetWindowAttribute(handle, 20, ref dark, 4);
        }
    }
}
