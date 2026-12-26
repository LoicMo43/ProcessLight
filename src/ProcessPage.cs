using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace ProcessLight
{
    /// <summary>Ce qu'affiche une ligne de la page « Processus ». Ne change jamais : une nouvelle mesure en donne une autre.</summary>
    public sealed class ProcessLine
    {
        public string Exe { get; set; }
        public string Title { get; set; }
        public string Initial { get { return Title.Substring(0, 1).ToUpper(); } }
        public ImageSource Picture { get; set; }
        public bool HasPicture { get { return Picture != null; } }
        /// <summary>Les cœurs que demande sa règle, ou le mot du verdict si elle ne marche pas ; vide sans règle.</summary>
        public string Rule { get; set; }
        public bool Failing { get; set; }
        public string Cpu { get; set; }
        public string Memory { get; set; }
        public string Transfer { get; set; }
        public string Gpu { get; set; }
        public string Engine { get; set; }
        // De « 0 » à « 4 » : la couleur de la case (Theme.cs, Heat0 à Heat4).
        public string CpuHeat { get; set; }
        public string MemoryHeat { get; set; }
        public string TransferHeat { get; set; }
        public string GpuHeat { get; set; }
        /// <summary>Ce que lit un lecteur d'écran.</summary>
        public string Spoken { get; set; }

        /// <summary>Rien ne change à l'écran. Initial, HasPicture et Spoken se déduisent du reste.</summary>
        public bool Same(ProcessLine other)
        {
            return other != null && Exe == other.Exe && Title == other.Title && Picture == other.Picture && Rule == other.Rule && Failing == other.Failing
                && Cpu == other.Cpu && Memory == other.Memory && Transfer == other.Transfer && Gpu == other.Gpu && Engine == other.Engine
                && CpuHeat == other.CpuHeat && MemoryHeat == other.MemoryHeat && TransferHeat == other.TransferHeat && GpuHeat == other.GpuHeat;
        }
    }

    /// <summary>Une ligne du tableau : un programme, ou un de ses processus quand il est déplié.</summary>
    public sealed class ProcessRow : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler PropertyChanged;

        public string Key { get; private set; }
        /// <summary>Le programme de ce processus ; null pour un programme.</summary>
        public string Parent { get; private set; }
        public bool IsChild { get { return Parent != null; } }

        private ProcessLine line;
        private bool expandable, expanded;
        /// <summary>La plupart des programmes ne font rien d'une mesure à l'autre : leur ligne n'est alors pas redessinée.</summary>
        public ProcessLine Line { get { return line; } set { if (value.Same(line)) return; line = value; Raise("Line"); } }
        public bool Expandable { get { return expandable; } set { if (expandable != value) { expandable = value; Raise("Expandable"); } } }
        public bool Expanded { get { return expanded; } set { if (expanded != value) { expanded = value; Raise("Expanded"); } } }

        public ProcessRow(string key, string parent) { Key = key; Parent = parent; }

        private void Raise(string name)
        {
            PropertyChangedEventHandler handler = PropertyChanged;
            if (handler != null) handler(this, new PropertyChangedEventArgs(name));
        }
    }

    /// <summary>La page « Processus » : un tableau trié de tout ce qui est ouvert, à la façon du gestionnaire des tâches de Windows.</summary>
    public sealed class ProcessPage
    {
        /// <summary>Une colonne : son titre sert de bouton de tri.</summary>
        private sealed class Column
        {
            public string Name;
            public bool Text;
            /// <summary>Ce qui sert à trier.</summary>
            public Func<Consumption, IComparable> Value;
            public Button Head;
            public TextBlock Total, Arrow;
        }

        private const string Unknown = "–";
        private static readonly CultureInfo French = CultureInfo.GetCultureInfo("fr-FR");
        private const double Mega = 1024 * 1024, NarrowWidth = 880;

        private readonly Watch watch;
        private readonly Func<string, Row> ruleOf;
        private readonly Func<ProgramEntry, ImageSource> pictureOf;
        private readonly ObservableCollection<ProcessRow> rows = new ObservableCollection<ProcessRow>();
        private readonly HashSet<string> expanded = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly List<Column> columns = new List<Column>();
        private readonly ListBox list;
        private readonly TextBox search;
        private readonly TextBlock searchHint, summary, empty, note;
        private readonly Button choose;
        private Dictionary<string, ProgramEntry> entries = new Dictionary<string, ProgramEntry>(StringComparer.OrdinalIgnoreCase);
        private Column sorted;
        private bool descending = true, syncing;

        /// <param name="ruleOf">La ligne de ce programme dans l'onglet « Règles », ou null.</param>
        /// <param name="pictureOf">Son icône, ou null.</param>
        /// <param name="open">Montre ce programme dans la page « Cœurs ».</param>
        public ProcessPage(MainWindow ui, Watch watch, Func<string, Row> ruleOf, Func<ProgramEntry, ImageSource> pictureOf, Action<string> open)
        {
            this.watch = watch;
            this.ruleOf = ruleOf;
            this.pictureOf = pictureOf;
            list = ui.Find<ListBox>("ProcessList");
            search = ui.Find<TextBox>("ProcessSearch");
            searchHint = ui.Find<TextBlock>("ProcessSearchHint");
            summary = ui.Find<TextBlock>("ProcessSummary");
            empty = ui.Find<TextBlock>("ProcessEmpty");
            note = ui.Find<TextBlock>("ProcessNote");
            choose = ui.Find<Button>("ProcessCores");

            var heads = ui.Find<Grid>("ProcessHeads");
            Add(heads, "Nom", null, c => TitleOf(c));
            Add(heads, "Cœurs", "Les cœurs que demande sa règle, s'il en a une.", c => RuleText(c));
            Add(heads, "Processeur", null, c => c.Cpu ?? 0);
            Add(heads, "Mémoire", "Mémoire que le programme est seul à utiliser.", c => c.Memory);
            Add(heads, "Lu et écrit", "Tout ce que le programme lit et écrit : ses fichiers, même ceux que Windows garde en mémoire, et ses échanges avec d'autres programmes. C'est donc souvent plus que l'activité du disque.", c => c.Transfer ?? 0);
            Add(heads, "GPU", "La partie de la carte graphique la plus occupée. Son nom est dans la colonne suivante.", c => c.Gpu ?? 0);
            Add(heads, "Moteur GPU", null, c => c.Engine ?? "");
            foreach (int i in new[] { 0, 1, 6 }) columns[i].Text = true;
            sorted = columns[3];

            list.ItemsSource = rows;
            list.SelectionChanged += delegate { if (!syncing) ShowChoice(); };
            list.AddHandler(ButtonBase.ClickEvent, new RoutedEventHandler(delegate(object sender, RoutedEventArgs e) { Toggle(RowUnder(e)); }));
            list.MouseDoubleClick += delegate(object sender, MouseButtonEventArgs e) { if (!InButton(e.OriginalSource as DependencyObject)) Toggle(RowUnder(e)); };
            list.PreviewKeyDown += OnKey;
            search.TextChanged += delegate { searchHint.Visibility = MainWindow.Show(search.Text.Length == 0); Refresh(); };
            // Fenêtre étroite : le nom du moteur laisse sa place à celui du programme.
            GridLength engine = (GridLength)ui.Window.Resources["WEngine"], none = new GridLength(0);
            list.SizeChanged += delegate
            {
                bool narrow = list.ActualWidth < NarrowWidth;
                ui.Window.Resources["WEngine"] = narrow ? none : engine;
                columns[6].Head.Visibility = MainWindow.Show(!narrow);
            };
            choose.Click += delegate { ProgramEntry entry = Chosen; if (entry != null) open(entry.Exe); };
            ShowSort();
            ShowChoice();
        }

        // ---- Colonnes ----

        private void Add(Grid heads, string name, string hint, Func<Consumption, IComparable> value)
        {
            var column = new Column { Name = name, Value = value, Total = new TextBlock { FontSize = 17 }, Arrow = new TextBlock { FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 9, Margin = new Thickness(0, 1, 5, 0), VerticalAlignment = VerticalAlignment.Center } };
            int at = columns.Count;
            bool number = at >= 2 && at <= 5;
            var label = new TextBlock { Text = name, FontSize = 12.5, TextTrimming = TextTrimming.CharacterEllipsis };
            MainWindow.Tint(label, "Muted");
            MainWindow.Tint(column.Arrow, "AccentText");
            var line = new StackPanel { Orientation = Orientation.Horizontal };
            line.Children.Add(column.Arrow);
            line.Children.Add(label);
            var content = new StackPanel();
            content.Children.Add(column.Total);
            content.Children.Add(line);
            if (number) foreach (FrameworkElement part in new FrameworkElement[] { column.Total, line }) part.HorizontalAlignment = HorizontalAlignment.Right;
            column.Head = new Button { Content = content, Style = (Style)heads.FindResource("ColumnHead"), HorizontalContentAlignment = number ? HorizontalAlignment.Right : HorizontalAlignment.Left, ToolTip = hint };
            column.Head.Click += delegate
            {
                descending = sorted == column ? !descending : !column.Text; // le plus gourmand d'abord, mais les noms de A à Z
                sorted = column;
                ShowSort();
                Refresh();
                if (rows.Count > 0) list.ScrollIntoView(rows[0]);
            };
            Grid.SetColumn(column.Head, at);
            heads.Children.Add(column.Head);
            columns.Add(column);
        }

        private void ShowSort()
        {
            foreach (Column c in columns)
            {
                c.Arrow.Visibility = MainWindow.Show(c == sorted);
                c.Arrow.Text = descending ? "\uE70D" : "\uE70E";
                AutomationProperties.SetHelpText(c.Head, c == sorted ? (descending ? "Trié, ordre décroissant" : "Trié, ordre croissant") : "Trier par cette colonne");
            }
        }

        private static void Total(Column column, string text)
        {
            column.Total.Text = text;
            AutomationProperties.SetName(column.Head, column.Name + (text.Length == 0 ? "" : ", " + text));
        }

        // ---- Contenu ----

        /// <param name="latest">Les programmes que ProcessLight a classés au dernier passage.</param>
        public void Update(List<ProgramEntry> latest)
        {
            entries = latest.ToDictionary(e => e.Exe, StringComparer.OrdinalIgnoreCase);
            Refresh();
        }

        /// <summary>Remet la dernière mesure à l'écran, avec le tri, la recherche et les lignes dépliées du moment.</summary>
        public void Refresh()
        {
            UsageReading reading = watch.Usage.Last;
            var wanted = new List<ProcessRow>();
            string filter = search.Text.Trim();
            if (reading != null)
            {
                // Le nom départage les égalités : une ligne au repos ne change pas de place à chaque mesure.
                foreach (Consumption program in Sort(reading.Programs.Where(p => Matches(p, filter))))
                {
                    string key = program.Exe.ToLowerInvariant();
                    bool several = program.Processes.Count > 1, unfolded = several && expanded.Contains(key);
                    wanted.Add(new ProcessRow(key, null) { Line = LineOf(program, reading), Expandable = several, Expanded = unfolded });
                    if (unfolded) wanted.AddRange(Sort(program.Processes).Select(p => new ProcessRow(key + "|" + p.Pid, key) { Line = LineOf(p, reading) }));
                }
            }
            var selected = list.SelectedItem as ProcessRow;
            syncing = true;
            try
            {
                Sync(wanted);
                list.SelectedItem = selected == null ? null : rows.FirstOrDefault(r => r.Key == selected.Key);
            }
            finally { syncing = false; }

            empty.Visibility = MainWindow.Show(rows.Count == 0);
            empty.Text = reading == null ? "Lecture des processus ouverts…" : "Aucun processus ne correspond à « " + filter + " ».";
            ShowTotals(reading);
            ShowChoice();
        }

        private void ShowTotals(UsageReading reading)
        {
            double[] load = watch.Engine.CoreLoad;
            summary.Text = reading == null ? "Tout le PC" : reading.Count + " processus  ·  Disque " + Percent(reading.Disk, 0) + "  ·  Réseau " + (reading.Network.HasValue ? (reading.Network.Value * 8 / 1e6).ToString("0.0", French) + " Mbit/s" : Unknown);
            Total(columns[0], "");
            Total(columns[1], "");
            Total(columns[2], Percent(load == null || load.Length == 0 ? (double?)null : load.Average(), 0));
            Total(columns[3], Percent(reading == null ? (double?)null : reading.Memory, 0));
            Total(columns[4], Speed(reading == null ? null : reading.Transfer));
            Total(columns[5], Percent(reading == null ? null : reading.Gpu, 0));
            Total(columns[6], "");
        }

        private IEnumerable<Consumption> Sort(IEnumerable<Consumption> all)
        {
            IOrderedEnumerable<Consumption> first = descending ? all.OrderByDescending(sorted.Value, Order.Instance) : all.OrderBy(sorted.Value, Order.Instance);
            return first.ThenBy(c => TitleOf(c), StringComparer.CurrentCultureIgnoreCase).ThenBy(c => c.Exe, StringComparer.OrdinalIgnoreCase).ThenBy(c => c.Pid);
        }

        private sealed class Order : IComparer<IComparable>
        {
            public static readonly Order Instance = new Order();
            public int Compare(IComparable a, IComparable b) { return a is string ? StringComparer.CurrentCultureIgnoreCase.Compare((string)a, (string)b) : a.CompareTo(b); }
        }

        private bool Matches(Consumption program, string filter)
        {
            return filter.Length == 0 || MainWindow.Contains(TitleOf(program), filter) || MainWindow.Contains(program.Exe, filter) || program.Processes.Any(p => p.Pid.ToString() == filter);
        }

        private string TitleOf(Consumption c)
        {
            ProgramEntry entry;
            return entries.TryGetValue(c.Exe, out entry) ? entry.Title : Catalog.TitleFor(c.Exe);
        }

        private string RuleText(Consumption c)
        {
            Row rule = ruleOf(c.Exe);
            return rule == null ? "" : rule.Problem ?? rule.Sub;
        }

        private ProcessLine LineOf(Consumption c, UsageReading reading)
        {
            bool program = c.Processes != null;
            ProgramEntry entry = null;
            Row rule = null;
            if (program) { entries.TryGetValue(c.Exe, out entry); rule = ruleOf(c.Exe); }
            string title = program ? TitleOf(c) + (c.Processes.Count > 1 ? " (" + c.Processes.Count + ")" : "") : "Processus " + c.Pid;
            var line = new ProcessLine
            {
                Exe = program && c.Processes.Count == 1 ? c.Exe + "  ·  processus " + c.Processes[0].Pid : c.Exe,
                Title = title,
                Picture = entry == null ? null : pictureOf(entry),
                Rule = program ? RuleText(c) : "",
                Failing = rule != null && rule.Failing,
                Cpu = Percent(c.Cpu, 1),
                Memory = (c.Memory / Mega).ToString("N1", French) + " Mo",
                Transfer = Speed(c.Transfer),
                Gpu = Percent(c.Gpu, 1),
                Engine = c.Engine ?? "",
                CpuHeat = Heat(c.Cpu, 1, 5, 20, 50),
                MemoryHeat = Heat(reading.Installed == 0 ? (double?)null : c.Memory * 100.0 / reading.Installed, 1, 3, 10, 25),
                TransferHeat = Heat(c.Transfer / Mega, 0.1, 1, 10, 50),
                GpuHeat = Heat(c.Gpu, 1, 5, 20, 50)
            };
            line.Spoken = title + (line.Rule.Length == 0 ? "" : ", " + line.Rule) + ", processeur " + line.Cpu + ", mémoire " + line.Memory + ", lu et écrit " + line.Transfer + ", GPU " + line.Gpu;
            return line;
        }

        /// <summary>Combien de ces seuils sont atteints.</summary>
        private static string Heat(double? value, double one, double two, double three, double four) { return value >= four ? "4" : value >= three ? "3" : value >= two ? "2" : value >= one ? "1" : "0"; }

        /// <summary>« 0 % » et non « 0,0 % » : ce qui ne fait rien se repère d'un coup d'œil.</summary>
        private static string Percent(double? value, int digits)
        {
            if (!value.HasValue) return Unknown;
            double shown = Math.Round(value.Value, digits);
            return shown.ToString(shown == 0 || digits == 0 ? "0" : "0.0", French) + " %";
        }

        private static string Speed(double? bytes)
        {
            if (!bytes.HasValue) return Unknown;
            double shown = Math.Round(bytes.Value / Mega, 1);
            return shown.ToString(shown == 0 ? "0" : "N1", French) + " Mo/s";
        }

        /// <summary>Met le tableau à jour sur place, pour garder le défilement et la sélection.</summary>
        private void Sync(List<ProcessRow> wanted)
        {
            var keep = new HashSet<string>(wanted.Select(r => r.Key));
            for (int i = rows.Count - 1; i >= 0; i--) if (!keep.Contains(rows[i].Key)) rows.RemoveAt(i);
            for (int i = 0; i < wanted.Count; i++)
            {
                ProcessRow fresh = wanted[i];
                int at = -1;
                for (int j = i; j < rows.Count; j++) if (rows[j].Key == fresh.Key) { at = j; break; }
                if (at < 0) { rows.Insert(i, fresh); continue; }
                if (at != i) rows.Move(at, i);
                rows[i].Line = fresh.Line;
                rows[i].Expandable = fresh.Expandable;
                rows[i].Expanded = fresh.Expanded;
            }
        }

        // ---- Déplier et replier ----

        private static ProcessRow RowUnder(RoutedEventArgs e)
        {
            var element = e.OriginalSource as FrameworkElement;
            return element == null ? null : element.DataContext as ProcessRow;
        }

        /// <summary>La flèche réagit déjà à chaque clic : un double-clic dessus ne doit pas compter une fois de plus.</summary>
        private static bool InButton(DependencyObject element)
        {
            for (; element is Visual; element = VisualTreeHelper.GetParent(element)) if (element is ButtonBase) return true;
            return false;
        }

        private void Toggle(ProcessRow row)
        {
            if (row == null || !row.Expandable) return;
            if (!expanded.Remove(row.Key)) expanded.Add(row.Key);
            Refresh();
        }

        /// <summary>Flèches droite et gauche, comme dans l'explorateur. À gauche depuis un processus, on remonte à son programme.</summary>
        private void OnKey(object sender, KeyEventArgs e)
        {
            var row = list.SelectedItem as ProcessRow;
            if (row == null || (e.Key != Key.Left && e.Key != Key.Right)) return;
            e.Handled = true;
            if (e.Key == Key.Left && row.IsChild)
            {
                ProcessRow parent = rows.FirstOrDefault(r => r.Key == row.Parent);
                if (parent == null) return;
                list.SelectedItem = parent;
                list.ScrollIntoView(parent);
                list.UpdateLayout();
                var container = list.ItemContainerGenerator.ContainerFromItem(parent) as ListBoxItem;
                if (container != null) container.Focus();
            }
            else if (row.Expanded == (e.Key == Key.Left)) Toggle(row);
        }

        // ---- Vers la page « Cœurs » ----

        /// <summary>Le programme choisi, si ProcessLight a une page pour lui ; sinon null.</summary>
        private ProgramEntry Chosen
        {
            get
            {
                var row = list.SelectedItem as ProcessRow;
                ProgramEntry entry;
                return row != null && entries.TryGetValue(row.Parent ?? row.Key, out entry) ? entry : null;
            }
        }

        private void ShowChoice()
        {
            choose.IsEnabled = Chosen != null;
            UsageReading reading = watch.Usage.Last;
            note.Text = list.SelectedItem != null && Chosen == null ? "ProcessLight ne règle pas ce programme : il fait partie de Windows ou d'un logiciel de protection, ou il s'exécute en dehors de votre session."
                      : "Le disque et le réseau sont ceux de tout le PC : Windows réserve le détail par programme aux administrateurs, et ProcessLight ne demande jamais ces droits."
                      + (reading == null || reading.GpuProblem == null ? "" : " " + reading.GpuProblem + ".");
        }
    }
}
