using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using Forms = System.Windows.Forms;

[assembly: AssemblyTitle("ProcessLight")]
[assembly: AssemblyProduct("ProcessLight")]
[assembly: AssemblyDescription("Affinité des cœurs par programme")]
[assembly: AssemblyVersion("1.10.1.0")]
[assembly: AssemblyFileVersion("1.10.1.0")]

namespace ProcessLight
{
    /// <summary>
    /// Démarrage avec Windows, pour l'utilisateur en cours uniquement et sans droits administrateur.
    /// Windows peut refuser : l'appelant montre alors sa raison.
    /// </summary>
    public sealed class AutoStart
    {
        private const string Run = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private readonly string path, name, command;

        /// <param name="name">Une copie d'essai a le sien : elle ne remplace pas l'inscription habituelle.</param>
        /// <param name="command">Ce que Windows ouvrira.</param>
        public AutoStart(string name, string command, string path = Run) { this.name = name; this.command = command; this.path = path; }

        /// <summary>Windows ouvre quelque chose sous ce nom, même si ProcessLight.exe a été déplacé depuis.</summary>
        public bool Registered { get { return Command != null; } }

        private object Command { get { using (RegistryKey key = Registry.CurrentUser.OpenSubKey(path)) return key == null ? null : key.GetValue(name); } }

        public bool Enabled
        {
            get { return string.Equals(Command as string, command, StringComparison.OrdinalIgnoreCase); }
            set
            {
                using (RegistryKey key = Registry.CurrentUser.CreateSubKey(path))
                    if (value) key.SetValue(name, command); else key.DeleteValue(name, false);
            }
        }

        /// <summary>Remplace l'inscription faite sous l'ancien nom, sinon Windows ouvrirait toujours l'ancienne version.</summary>
        public void TakeOver(string formerName)
        {
            using (RegistryKey key = Registry.CurrentUser.CreateSubKey(path))
            {
                if (key.GetValue(formerName) == null) return;
                Enabled = true; // d'abord la nouvelle : si Windows refuse, l'ancienne reste
                key.DeleteValue(formerName, false);
            }
        }
    }

    /// <summary>ProcessLight s'appelait Winlight : reprend ce qui a été réglé sous ce nom.</summary>
    public static class FormerName
    {
        public const string Name = "Winlight";

        /// <summary>L'ancienne version est ouverte : les deux se disputeraient les cœurs et les options de Steam.</summary>
        public static bool IsRunning
        {
            get
            {
                Mutex former;
                if (!Mutex.TryOpenExisting(@"Local\" + Name + ".Instance", out former)) return false;
                former.Dispose();
                return true;
            }
        }

        /// <summary>
        /// Copie les règles une seule fois. L'ancien dossier reste en place :
        /// Steam appelle ses fichiers de lancement tant qu'il n'a pas été fermé.
        /// </summary>
        public static void ImportRules(string formerDir, string dataDir)
        {
            string from = Path.Combine(formerDir, "regles.json"), to = Path.Combine(dataDir, "regles.json");
            if (File.Exists(to) || !File.Exists(from)) return;
            Directory.CreateDirectory(dataDir);
            File.Copy(from, to);
        }
    }

    /// <summary>Raccourci qui ouvre un launcher hors Steam avec les cœurs de la règle, et avec son verrou si elle en a un.</summary>
    public static class Shortcut
    {
        /// <summary>Nom du raccourci de ce jeu sur le Bureau.</summary>
        public static string NameOf(string title)
        {
            foreach (char c in Path.GetInvalidFileNameChars()) title = title.Replace(c, ' ');
            return title + " (ProcessLight)";
        }

        private static object Shell() { return Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell")); }

        public sealed class Link { public string File, Target, Arguments; }

        /// <summary>Raccourcis de ce dossier qui passent par un fichier de lancement de ProcessLight, même renommés.</summary>
        public static List<string> Find(string folder, string launchDirectory)
        {
            return Read(Directory.Exists(folder) ? Directory.GetFiles(folder, "*.lnk") : new string[0]).Where(l => l.Target.StartsWith(launchDirectory + "\\", StringComparison.OrdinalIgnoreCase)).Select(l => l.File).ToList();
        }

        /// <summary>Raccourcis de ce dossier qui ouvrent ce fichier de lancement, même renommés.</summary>
        /// <param name="folder">Null : aucun.</param>
        public static List<string> To(string folder, string launchFile)
        {
            if (folder == null || !Directory.Exists(folder)) return new List<string>();
            // Son nom est écrit en clair dans le raccourci, un octet ou deux par lettre : ceux qui ne l'ont pas ne sont pas ouverts.
            string name = Path.GetFileName(launchFile);
            var candidates = Directory.GetFiles(folder, "*.lnk").Where(l => Disk.Read(l, Encoding.GetEncoding(28591)).Replace("\0", "").IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0).ToList();
            return Read(candidates).Where(l => l.Target.Equals(launchFile, StringComparison.OrdinalIgnoreCase)).Select(l => l.File).ToList();
        }

        /// <summary>Ce qu'ouvrent ces raccourcis. Ceux qui sont abîmés n'ouvrent déjà plus rien : ils sont laissés de côté.</summary>
        public static List<Link> Read(ICollection<string> links)
        {
            var found = new List<Link>();
            if (links.Count == 0) return found;
            dynamic shell = Shell();
            try
            {
                foreach (string link in links)
                    try
                    {
                        dynamic shortcut = shell.CreateShortcut(link);
                        found.Add(new Link { File = link, Target = (string)shortcut.TargetPath ?? "", Arguments = (string)shortcut.Arguments ?? "" });
                    }
                    catch (COMException) { }
            }
            finally { Marshal.FinalReleaseComObject(shell); }
            return found;
        }

        public static string Create(string folder, string title, string launchFile, string launcher)
        {
            string link = Path.Combine(folder, NameOf(title) + ".lnk");
            dynamic shell = Shell();
            try
            {
                dynamic shortcut = shell.CreateShortcut(link);
                shortcut.TargetPath = launchFile;
                shortcut.Arguments = "\"" + launcher + "\"";
                shortcut.WorkingDirectory = Path.GetDirectoryName(launcher);
                shortcut.IconLocation = launcher + ",0";
                shortcut.WindowStyle = 7; // console réduite, le temps du lancement
                shortcut.Save();
            }
            finally { Marshal.FinalReleaseComObject(shell); }
            return link;
        }
    }

    public static class Program
    {
        /// <summary>La page des processus est affichée : le même rythme que le gestionnaire des tâches.</summary>
        private static readonly TimeSpan WhenMeasuring = TimeSpan.FromSeconds(1);
        private static readonly TimeSpan WhenVisible = TimeSpan.FromSeconds(1.5);
        private static readonly TimeSpan WhenHidden = TimeSpan.FromSeconds(3);
        /// <summary>Entre l'ouverture du launcher et celle du jeu : certains launchers se ferment aussitôt.</summary>
        private static readonly TimeSpan WhenAwaiting = TimeSpan.FromSeconds(1);

        /// <summary>Passages sans personne devant avant de rendre la mémoire : la fenêtre peut être rouverte aussitôt. Puis une fois par heure.</summary>
        private const int PassesBeforeRest = 3, PassesAnHour = 1200;

        /// <summary>Message quand il n'y a pas de fenêtre pour l'afficher ; remplacé dans les tests.</summary>
        /// <returns>Vrai si l'utilisateur veut réessayer : le bouton n'est proposé que si on le demande.</returns>
        public static Func<string, bool, bool> Tell = delegate(string text, bool retry)
        {
            return Forms.MessageBox.Show(text, "ProcessLight", retry ? Forms.MessageBoxButtons.RetryCancel : Forms.MessageBoxButtons.OK, Forms.MessageBoxIcon.Warning) == Forms.DialogResult.Retry;
        };

        [STAThread]
        public static int Main(string[] args)
        {
            // --fond : démarre près de l'horloge, sans fenêtre. --donnees <dossier> : range les règles ailleurs.
            // --steam <dossier> : règle ce dossier Steam, et ne regarde jamais le vrai (essais). --maj <adresse> : cherche les mises à jour ailleurs que sur GitHub (essais).
            bool background = Array.IndexOf(args, "--fond") >= 0;
            string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            string dataDir = FolderArg(args, "--donnees") ?? Path.Combine(appData, "ProcessLight");
            string trial = FolderArg(args, "--steam");
            Steam steam = trial == null ? Steam.Installed() : new Steam(trial);
            bool usual = Array.IndexOf(args, "--donnees") < 0;

            var journal = new Journal(dataDir);
            // Dernier recours : on ne peut pas continuer, mais on ne disparaît pas sans rien dire.
            AppDomain.CurrentDomain.UnhandledException += delegate(object sender, UnhandledExceptionEventArgs e)
            {
                Tell("ProcessLight doit se fermer. " + journal.Add("l'exécution", (Exception)e.ExceptionObject) + "\n\n"
                    + (journal.WriteError == null ? "Les détails sont dans " + journal.File : "Le journal n'a pas pu être écrit : " + journal.WriteError), false);
                Environment.Exit(1);
            };

            if (usual && FormerName.IsRunning)
            {
                if (!background) Tell("L'ancienne version, Winlight, est encore ouverte.\n\nQuittez-la depuis son icône dans la zone de notification, puis rouvrez ProcessLight. Vos règles seront reprises.", false);
                return 0;
            }

            Assembly self = Assembly.GetExecutingAssembly();
            var updater = new Updater(self.Location, self.GetName().Version, TextArg(args, "--maj") ?? Updater.GitHub);
            string[] again = Array.FindAll(args, a => a != "--fond");

            // Une seule fenêtre par dossier de règles.
            string instance = usual ? "" : "." + dataDir.ToLowerInvariant().Replace('\\', '/');
            Mutex mutex;
            EventWaitHandle wake;
            bool first;
            try
            {
                mutex = new Mutex(true, @"Local\ProcessLight.Instance" + instance, out first);
                wake = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\ProcessLight.Ouvrir" + instance);
            }
            catch (UnauthorizedAccessException)
            {
                if (!background) Tell("ProcessLight est déjà ouvert avec d'autres droits, par exemple en administrateur.\n\nQuittez-le depuis son icône dans la zone de notification, puis rouvrez-le.", false);
                return 1;
            }
            using (mutex)
            using (wake)
            {
                if (!first) { if (!background) wake.Set(); return 0; }

                Topology topology = Topology.Detect();
                RuleStore store = null;
                while (store == null)
                {
                    try
                    {
                        if (usual) FormerName.ImportRules(Path.Combine(appData, FormerName.Name), dataDir);
                        store = new RuleStore(dataDir, topology);
                    }
                    catch (Exception e)
                    {
                        if (!Disk.Refused(e)) throw;
                        if (!Tell("ProcessLight ne peut pas démarrer sans vos règles, et Windows refuse de les ouvrir.\n\n" + e.Message, true)) return 1;
                    }
                }
                store.Desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
                var autoStart = new AutoStart("ProcessLight" + instance, "\"" + self.Location + "\" --fond" + (again.Length == 0 ? "" : " " + Updater.CommandLine(again)));
                if (usual)
                {
                    try { autoStart.TakeOver(FormerName.Name); }
                    catch (Exception e)
                    {
                        if (!Disk.Refused(e)) throw;
                        journal.Add("Le démarrage avec Windows n'a pas pu être repris de Winlight : " + e.Message);
                    }
                }
                var link = new SteamLink(store, dataDir, steam);
                Run(new Watch(store, new Engine(store, topology, steam, new OtherLibraries(), LauncherFiles.OfThisPc(store)), link, topology, journal), background, wake, updater, autoStart);
                GC.KeepAlive(mutex);
            }
            if (updater.Installed)
            {
                string refusal = updater.Restart(again);
                if (refusal != null) Tell(refusal, false);
            }
            return 0;
        }

        private static string TextArg(string[] args, string name)
        {
            int at = Array.IndexOf(args, name);
            return at >= 0 && at + 1 < args.Length ? args[at + 1] : null;
        }

        private static string FolderArg(string[] args, string name)
        {
            string folder = TextArg(args, name);
            return folder == null ? null : Path.GetFullPath(folder);
        }

        /// <summary>Rend à Windows la mémoire qui ne sert plus une fois la fenêtre fermée. Ce qui resservira reviendra tout seul.</summary>
        private static void Rest()
        {
            GC.Collect();
            SetProcessWorkingSetSize(new IntPtr(-1), new IntPtr(-1), new IntPtr(-1)); // -1 : ProcessLight lui-même, puis « le moins possible »
        }

        [DllImport("kernel32.dll")] private static extern bool SetProcessWorkingSetSize(IntPtr process, IntPtr min, IntPtr max);

        private static void Run(Watch watch, bool background, EventWaitHandle wake, Updater updater, AutoStart autoStart)
        {
            var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            // Dessinée par le processeur : charger le pilote de la carte graphique prendrait 40 Mo pour quelques textes, et la laisse entière aux jeux.
            RenderOptions.ProcessRenderMode = RenderMode.SoftwareOnly;
            // Une erreur imprévue ne ferme pas ProcessLight : elle est notée, puis annoncée au passage suivant.
            app.DispatcherUnhandledException += delegate(object sender, DispatcherUnhandledExceptionEventArgs e) { watch.Journal.Add("l'affichage", e.Exception); e.Handled = true; };
            Forms.Application.SetUnhandledExceptionMode(Forms.UnhandledExceptionMode.CatchException);
            Forms.Application.ThreadException += delegate(object sender, ThreadExceptionEventArgs e) { watch.Journal.Add("l'affichage de l'icône", e.Exception); };
            TaskScheduler.UnobservedTaskException += delegate(object sender, UnobservedTaskExceptionEventArgs e) { watch.Journal.Add("un travail de fond", e.Exception); e.SetObserved(); };

            var power = new WindowsPowerPlan();
            var shortThreads = new ShortThreads(watch.Store.DataDirectory, power);
            if (shortThreads.RecoveredFrom != null) watch.Journal.Add("Les réglages des threads courts étaient illisibles : les valeurs d'origine notées sont perdues pour ProcessLight. Le fichier a été mis de côté ici : " + shortThreads.RecoveredFrom);
            var powerModes = new PowerModes(watch.Store.DataDirectory, power);
            if (powerModes.RecoveredFrom != null) watch.Journal.Add("Le mode d'alimentation d'origine noté était illisible : ProcessLight ne sait plus lequel remettre. Le fichier a été mis de côté ici : " + powerModes.RecoveredFrom);
            var hotkeys = new Hotkeys(shortThreads);
            var reset = new Reset(watch, shortThreads, powerModes, hotkeys, autoStart, watch.Store.Desktop);
            Theme theme = Theme.Load(watch.Store.DataDirectory, watch.Journal);

            bool quitting = false;
            Action quit = delegate { quitting = true; app.Shutdown(); };
            Action refresh = null;
            // La fenêtre n'est créée qu'à sa première ouverture : d'ici là, elle prendrait de la mémoire pour rien.
            MainWindow main = null;
            Window window = null;
            // Réduite dans la barre des tâches, personne ne la regarde : comme si elle était fermée.
            Func<bool> seen = () => window != null && window.IsVisible && window.WindowState != WindowState.Minimized;
            Action create = delegate
            {
                if (main != null) return;
                var created = new MainWindow(watch, shortThreads, powerModes, hotkeys, updater, autoStart, reset, theme);
                window = created.Window;
                window.Closing += delegate(object sender, CancelEventArgs e) { if (!quitting) { e.Cancel = true; window.Hide(); } };
                window.IsVisibleChanged += delegate { if (seen()) refresh(); };
                window.StateChanged += delegate { if (seen()) refresh(); };
                created.UpdateInstalled += quit; // Main ouvre ensuite la nouvelle version
                created.Quit += quit;
                created.MeasureNow += refresh;
                main = created;
            };
            Action open = delegate
            {
                create();
                window.Show();
                if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
                window.Activate();
            };

            using (var tray = new Tray(open, alert => { open(); main.Open(alert); }, () => updater.Available != null, delegate { open(); main.OpenUpdate(); }, () => watch.Launchers, exe => { create(); if (!main.OpenLauncher(exe)) open(); }, quit))
            {
                bool busy = false, first = true;
                int unseen = 0;
                var timer = new DispatcherTimer(DispatcherPriority.Background);
                refresh = async delegate
                {
                    bool visible = seen();
                    if (visible) unseen = 0;
                    if (updater.Due(visible)) { if (main == null) updater.Search(watch.Journal); else main.CheckUpdate(); }
                    watch.Usage.Wanted = visible && main.ShowsProcesses;
                    timer.Interval = watch.Usage.Wanted ? WhenMeasuring : watch.Engine.AwaitingGame ? WhenAwaiting : visible ? WhenVisible : WhenHidden;
                    if (busy) return;
                    busy = true;
                    try
                    {
                        List<ProgramEntry> latest = await Task.Run(() => watch.Pass(visible));
                        tray.Show(watch.Current, watch.News);
                        bool finished = false;
                        watch.Journal.Guard("le retour en arrière", delegate { finished = reset.Continue(); });
                        // Demandé avant une fermeture de ProcessLight, ou terminé fenêtre fermée : l'état se voit dès qu'on ouvre la fenêtre.
                        if ((first && reset.Asked) || (finished && (window == null || !window.IsVisible))) { create(); main.OpenReset(); }
                        first = false;
                        if (finished && !main.ShowsReset) tray.Say("Tout est remis comme avant", "Vous pouvez supprimer ProcessLight. Cliquez ici pour voir comment.", delegate { open(); main.OpenReset(); });
                        if (seen()) main.Update(latest);
                        else if (++unseen % PassesAnHour == PassesBeforeRest) Rest();
                    }
                    finally { busy = false; }
                };
                timer.Tick += delegate { refresh(); };
                timer.Start();

                RegisteredWaitHandle waiting = ThreadPool.RegisterWaitForSingleObject(wake, delegate { app.Dispatcher.BeginInvoke(open); }, null, Timeout.Infinite, false);
                app.Exit += delegate { timer.Stop(); watch.Journal.Guard("la remise des cœurs avant la fermeture", watch.Engine.Leave); waiting.Unregister(null); hotkeys.Dispose(); power.Dispose(); };

                if (!background) open();
                refresh();
                app.Run();
            }
        }
    }
}
