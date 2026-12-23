using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace ProcessLight
{
    /// <summary>
    /// Où se trouvent les launchers de la liste sur ce PC, et comment les ouvrir avec les cœurs d'une règle : l'utilisateur n'a ni fichier à montrer, ni raccourci à créer.
    /// Rien n'est modifié dans Windows : ses listes et ses icônes sont seulement lues.
    /// </summary>
    public sealed class LauncherFiles
    {
        /// <summary>Listes des programmes installés, et dossiers des icônes. Vides dans les tests, qui y mettent les leurs.</summary>
        public RegistryKey[] Hives = new RegistryKey[0];
        public string[] Installed = { @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall", @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall" };
        public string[] Icons = new string[0];

        private readonly object gate = new object();
        private readonly string file, launchDirectory;
        private readonly Dictionary<string, string> refused = new Dictionary<string, string>();
        private Dictionary<string, string> known;

        /// <summary>Pourquoi l'emplacement d'un launcher n'a pas pu être retenu, ou null.</summary>
        public string LastError { get; private set; }

        public LauncherFiles(RuleStore store)
        {
            file = Path.Combine(store.DataDirectory, "launchers.json");
            launchDirectory = store.LaunchDirectory;
        }

        public static LauncherFiles OfThisPc(RuleStore store)
        {
            return new LauncherFiles(store)
            {
                Hives = new[] { Registry.LocalMachine, Registry.CurrentUser },
                Icons = new[] { Environment.SpecialFolder.DesktopDirectory, Environment.SpecialFolder.CommonDesktopDirectory, Environment.SpecialFolder.Programs, Environment.SpecialFolder.CommonPrograms }.Select(Environment.GetFolderPath).ToArray()
            };
        }

        /// <summary>Retient où est ce launcher. L'emplacement déjà retenu reste tant qu'il existe.</summary>
        public void Note(string family, string path)
        {
            if (family == null || path == null) return;
            lock (gate)
                try
                {
                    if (Known(family) == null && IsLauncher(family, path))
                    {
                        var next = new Dictionary<string, string>(Notes);
                        next[family] = path;
                        Save(next);
                        known = next;
                    }
                    refused.Remove(family);
                    if (refused.Count == 0) LastError = null;
                }
                catch (Exception e)
                {
                    if (!Disk.Refused(e)) throw;
                    refused[family] = path;
                    LastError = e.Message; // on réessaiera
                }
        }

        /// <summary>Retient un launcher dont plus aucune règle n'a besoin : à oublier avec Retry.</summary>
        /// <param name="wanted">Launchers dont une règle a besoin.</param>
        public bool HasLeftovers(ICollection<string> wanted)
        {
            bool found = false;
            lock (gate) Try(delegate { found = Notes.Keys.Any(f => !wanted.Contains(f)); }); // illisible pour l'instant : on verra au prochain passage
            return found;
        }

        /// <summary>Réessaie ce que le disque a refusé : le launcher est peut-être fermé depuis, et rien d'autre ne le ferait.</summary>
        /// <param name="wanted">Launchers dont une règle a besoin. Les autres sont oubliés, sur le disque aussi.</param>
        public void Retry(ICollection<string> wanted)
        {
            lock (gate)
            {
                foreach (string family in refused.Keys.Where(f => !wanted.Contains(f)).ToList()) refused.Remove(family);
                foreach (var note in refused.ToList()) Note(note.Key, note.Value);
                string refusal = null;
                try { Forget(wanted); }
                catch (Exception e)
                {
                    if (!Disk.Refused(e)) throw;
                    refusal = e.Message;
                }
                if (refused.Count == 0) LastError = refusal;
            }
        }

        private void Forget(ICollection<string> wanted)
        {
            Dictionary<string, string> next = Notes.Where(n => wanted.Contains(n.Key)).ToDictionary(n => n.Key, n => n.Value);
            if (next.Count == Notes.Count) return;
            if (next.Count == 0) File.Delete(file); else Save(next);
            known = next;
        }

        private void Save(Dictionary<string, string> notes) { Disk.Write(file, new System.Web.Script.Serialization.JavaScriptSerializer().Serialize(notes)); }

        /// <summary>Le fichier de ce launcher : celui qu'on a déjà vu, sinon celui que Windows dit installé, sinon celui qu'ouvre une icône du Bureau ou du menu Démarrer.</summary>
        /// <returns>Null s'il est introuvable.</returns>
        public string Find(string family)
        {
            if (Catalog.Family(family) == null) return null;
            string seen = null;
            lock (gate) Try(delegate { seen = Known(family); });
            if (seen != null) return seen;
            string found = InstalledFiles(Catalog.Family(family)).FirstOrDefault(f => IsLauncher(family, f)) ?? IconTargets().FirstOrDefault(f => IsLauncher(family, f));
            Note(family, found);
            return found;
        }

        /// <summary>Ouvre ce launcher par le fichier de lancement d'une règle, qui lui donne ses cœurs et son verrou.</summary>
        public static void Open(string launchFile, string launcher)
        {
            // La fenêtre réduite est celle de l'invite de commandes, le temps du lancement. Celle du launcher s'ouvre normalement.
            using (Process.Start(new ProcessStartInfo(launchFile, "\"" + launcher + "\"") { WorkingDirectory = Path.GetDirectoryName(launcher), UseShellExecute = true, WindowStyle = ProcessWindowStyle.Minimized })) { }
        }

        private Dictionary<string, string> Notes
        {
            get
            {
                string aside;
                // Illisible, il est mis de côté et rien n'est perdu : les launchers seront retrouvés.
                return known = known ?? Disk.Load<Dictionary<string, string>>(file, out aside) ?? new Dictionary<string, string>();
            }
        }

        private string Known(string family)
        {
            string path;
            return Notes.TryGetValue(family, out path) && IsLauncher(family, path) ? path : null;
        }

        /// <summary>Ce fichier existe, et ouvre ce launcher.</summary>
        private static bool IsLauncher(string family, string path)
        {
            // Une lettre de disque : un dossier du réseau absent ferait attendre longtemps.
            if (path == null || path.IndexOfAny(Path.GetInvalidPathChars()) >= 0 || path.Length < 4 || path[1] != ':' || path[2] != '\\') return false;
            LauncherFamily found = Catalog.FamilyOf(Path.GetFileName(path), path);
            return found != null && found.Id == family && found.Opens(Path.GetFileName(path)) && File.Exists(path);
        }

        private List<string> InstalledFiles(LauncherFamily family)
        {
            var files = new List<string>();
            string[] names = family.Openers.Select(n => n + ".exe").ToArray();
            foreach (RegistryKey hive in Hives)
                foreach (string list in Installed)
                    Try(delegate
                    {
                        using (RegistryKey programs = hive.OpenSubKey(list))
                            foreach (string id in programs == null ? new string[0] : programs.GetSubKeyNames())
                                Try(delegate
                                {
                                    using (RegistryKey program = programs.OpenSubKey(id))
                                    {
                                        string folder = program == null ? null : program.GetValue("InstallLocation") as string, icon = program == null ? null : program.GetValue("DisplayIcon") as string;
                                        // « "C:\Jeux\Launcher.exe",0 »
                                        if (!string.IsNullOrWhiteSpace(icon)) files.Add(Regex.Replace(icon.Trim(), @",\s*-?\d+$", "").Trim('"'));
                                        if (!string.IsNullOrWhiteSpace(folder)) files.AddRange(names.Select(n => folder.Trim().Trim('"').Replace('/', '\\').TrimEnd('\\') + "\\" + n));
                                    }
                                });
                    });
            return files;
        }

        /// <summary>Ce qu'ouvrent les icônes, y compris les raccourcis que ProcessLight créait : le launcher y suit le fichier de lancement.</summary>
        private IEnumerable<string> IconTargets()
        {
            var links = new List<string>();
            foreach (string folder in Icons) AddLinks(links, folder);
            return Shortcut.Read(links).Select(l => l.Target.StartsWith(launchDirectory + "\\", StringComparison.OrdinalIgnoreCase) ? l.Arguments.Trim().Trim('"') : l.Target);
        }

        private static void AddLinks(List<string> links, string folder)
        {
            if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder)) return;
            Try(delegate
            {
                links.AddRange(Directory.GetFiles(folder, "*.lnk"));
                // Un sous-dossier interdit ne doit pas cacher les autres. Une jonction pourrait tourner en rond.
                foreach (DirectoryInfo inside in new DirectoryInfo(folder).GetDirectories()) if ((inside.Attributes & FileAttributes.ReparsePoint) == 0) AddLinks(links, inside.FullName);
            });
        }

        /// <summary>Une source refusée par Windows n'empêche pas de chercher dans les autres. Si aucune ne répond, l'utilisateur le voit : on lui demande le fichier.</summary>
        private static void Try(Action action)
        {
            try { action(); }
            catch (Exception e) { if (!Disk.Refused(e)) throw; }
        }
    }
}
