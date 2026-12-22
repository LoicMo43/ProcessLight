using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Win32;
using Forms = System.Windows.Forms;

[assembly: AssemblyTitle("ProcessLight")]
[assembly: AssemblyProduct("ProcessLight")]
[assembly: AssemblyDescription("Affinité des cœurs par programme")]
[assembly: AssemblyVersion("1.1.0.0")]
[assembly: AssemblyFileVersion("1.1.0.0")]

namespace ProcessLight
{
    /// <summary>Démarrage avec Windows, pour l'utilisateur en cours uniquement et sans droits administrateur.</summary>
    public static class AutoStart
    {
        private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private static string Command { get { return "\"" + Assembly.GetExecutingAssembly().Location + "\" --fond"; } }

        public static bool Enabled
        {
            get
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(RunKey))
                    return key != null && string.Equals(key.GetValue("ProcessLight") as string, Command, StringComparison.OrdinalIgnoreCase);
            }
            set
            {
                using (RegistryKey key = Registry.CurrentUser.CreateSubKey(RunKey))
                    if (value) key.SetValue("ProcessLight", Command); else key.DeleteValue("ProcessLight", false);
            }
        }

        /// <summary>Remplace l'inscription faite sous l'ancien nom, sinon Windows ouvrirait toujours l'ancienne version.</summary>
        public static void TakeOver(string formerName)
        {
            using (RegistryKey key = Registry.CurrentUser.CreateSubKey(RunKey))
            {
                if (key.GetValue(formerName) == null) return;
                key.DeleteValue(formerName, false);
            }
            Enabled = true;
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

    /// <summary>Raccourci qui ouvre un launcher hors Steam avec les cœurs de la règle.</summary>
    public static class Shortcut
    {
        public static string Create(string folder, string title, string launchFile, string launcher)
        {
            foreach (char c in Path.GetInvalidFileNameChars()) title = title.Replace(c, ' ');
            string link = Path.Combine(folder, title + " (ProcessLight).lnk");
            dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"));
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
        private static readonly TimeSpan WhenVisible = TimeSpan.FromSeconds(1.5);
        private static readonly TimeSpan WhenHidden = TimeSpan.FromSeconds(3);
        /// <summary>Entre l'ouverture du launcher et celle du jeu : certains launchers se ferment aussitôt.</summary>
        private static readonly TimeSpan WhenAwaiting = TimeSpan.FromSeconds(1);

        [STAThread]
        public static int Main(string[] args)
        {
            // --fond : démarre près de l'horloge, sans fenêtre. --donnees <dossier> : range les règles ailleurs.
            // --steam <dossier> : règle ce dossier Steam au lieu du vrai (essais). --maj <adresse> : cherche les mises à jour ailleurs que sur GitHub (essais).
            bool background = Array.IndexOf(args, "--fond") >= 0;
            string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            string dataDir = FolderArg(args, "--donnees") ?? Path.Combine(appData, "ProcessLight");
            string steamDir = FolderArg(args, "--steam") ?? Steam.Folder;
            bool usual = Array.IndexOf(args, "--donnees") < 0;

            if (usual && FormerName.IsRunning)
            {
                if (!background) MessageBox.Show("L'ancienne version, Winlight, est encore ouverte.\n\nQuitte-la depuis son icône près de l'horloge, puis rouvre ProcessLight. Tes règles seront reprises.", "ProcessLight", MessageBoxButton.OK, MessageBoxImage.Information);
                return 0;
            }

            Assembly self = Assembly.GetExecutingAssembly();
            var updater = new Updater(self.Location, self.GetName().Version, TextArg(args, "--maj") ?? Updater.GitHub);

            // Une seule fenêtre par dossier de règles.
            string instance = usual ? "" : "." + dataDir.ToLowerInvariant().Replace('\\', '/');
            bool first;
            using (var mutex = new Mutex(true, @"Local\ProcessLight.Instance" + instance, out first))
            using (var wake = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\ProcessLight.Ouvrir" + instance))
            {
                if (!first) { if (!background) wake.Set(); return 0; }
                if (usual)
                {
                    FormerName.ImportRules(Path.Combine(appData, FormerName.Name), dataDir);
                    AutoStart.TakeOver(FormerName.Name);
                }
                Run(dataDir, steamDir, background, wake, updater);
                GC.KeepAlive(mutex);
            }
            if (updater.Installed)
            {
                string refusal = updater.Restart(Array.FindAll(args, a => a != "--fond"));
                if (refusal != null) MessageBox.Show("Windows a refusé d'ouvrir la nouvelle version : " + refusal + "\n\nL'ancienne a repris sa place.", "ProcessLight", MessageBoxButton.OK, MessageBoxImage.Warning);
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

        private static void Run(string dataDir, string steamDir, bool background, EventWaitHandle wake, Updater updater)
        {
            var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            Topology topology = Topology.Detect();
            var store = new RuleStore(dataDir, topology);
            var engine = new Engine(store, topology);
            var link = new SteamLink(store, dataDir, steamDir, Steam.IsRunning, id => Steam.NameOf(id) != null);
            var power = new WindowsPowerPlan();
            var shortThreads = new ShortThreads(dataDir, power);
            var hotkeys = new Hotkeys(shortThreads);
            var main = new MainWindow(store, engine, topology, link, shortThreads, hotkeys, updater);
            Window window = main.Window;

            Action open = delegate
            {
                window.Show();
                if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
                window.Activate();
            };
            bool quitting = false;
            window.Closing += delegate(object sender, CancelEventArgs e) { if (!quitting) { e.Cancel = true; window.Hide(); } };
            main.UpdateInstalled += delegate { quitting = true; app.Shutdown(); }; // Main ouvre ensuite la nouvelle version

            using (var icon = new Forms.NotifyIcon())
            using (Stream stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("processlight.ico"))
            {
                icon.Icon = new Icon(stream, Forms.SystemInformation.SmallIconSize);
                icon.Text = "ProcessLight";
                icon.MouseClick += delegate(object sender, Forms.MouseEventArgs e) { if (e.Button == Forms.MouseButtons.Left) open(); };
                var menu = new Forms.ContextMenuStrip();
                menu.Items.Add("Ouvrir ProcessLight", null, delegate { open(); });
                Forms.ToolStripItem update = menu.Items.Add("Mise à jour disponible", null, delegate { open(); main.OpenUpdate(); });
                menu.Opening += delegate { update.Visible = updater.Available != null; };
                menu.Items.Add("Quitter", null, delegate { quitting = true; app.Shutdown(); });
                icon.ContextMenuStrip = menu;
                icon.Visible = true;

                bool busy = false;
                var timer = new DispatcherTimer(DispatcherPriority.Background);
                Action refresh = async delegate
                {
                    if (updater.Due(window.IsVisible)) main.CheckUpdate();
                    timer.Interval = engine.AwaitingGame ? WhenAwaiting : window.IsVisible ? WhenVisible : WhenHidden;
                    // Fenêtre fermée, ni appli ni launcher à régler et Steam déjà réglé : il n'y a rien à faire, on ne regarde même pas la liste.
                    if (busy || (!window.IsVisible && !store.NeedsWatching && !link.HasWork)) return;
                    busy = true;
                    try
                    {
                        List<ProgramEntry> latest = await Task.Run(() => { link.Sync(); return engine.Tick(); });
                        if (window.IsVisible) main.Update(latest);
                    }
                    finally { busy = false; }
                };
                timer.Tick += delegate { refresh(); };
                window.IsVisibleChanged += delegate { if (window.IsVisible) refresh(); };
                timer.Start();

                RegisteredWaitHandle waiting = ThreadPool.RegisterWaitForSingleObject(wake, delegate { app.Dispatcher.BeginInvoke(open); }, null, Timeout.Infinite, false);
                app.Exit += delegate { timer.Stop(); waiting.Unregister(null); hotkeys.Dispose(); power.Dispose(); icon.Visible = false; };

                if (!background) open();
                refresh();
                app.Run();
            }
        }
    }
}
