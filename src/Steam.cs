using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using Microsoft.Win32;

namespace ProcessLight
{
    /// <summary>Ce que Steam publie lui-même (dossiers, jeu en cours, nom des jeux), et son redémarrage à la demande.</summary>
    public sealed class Steam
    {
        /// <summary>Un jeu ou un logiciel installé, d'après son fichier appmanifest.</summary>
        public sealed class App
        {
            public int Id;
            public string Name;
            /// <summary>Nom de son dossier dans « common ».</summary>
            public string Folder;
        }

        private const string Root = @"Software\Valve\Steam";
        private readonly string folder;

        /// <summary>Le Steam de ce PC, là où Windows dit qu'il est.</summary>
        public static Steam Installed() { return new Steam(null, true); }

        /// <param name="folder">Dossier d'essai, ou null pour aucun Steam. Le vrai n'est alors ni lu, ni fermé, ni ouvert.</param>
        public Steam(string folder) : this(folder, false) { }

        private Steam(string folder, bool real) { this.folder = folder; IsReal = real; }

        /// <summary>Faux pour un dossier d'essai : un lien steam:// ouvrirait quand même le vrai.</summary>
        public bool IsReal { get; private set; }

        /// <summary>Pourquoi Windows refuse de dire où est Steam et quel jeu est ouvert, ou null.</summary>
        public string RegistryError { get; private set; }

        public string Folder
        {
            get
            {
                if (!IsReal) return folder;
                string path = Read(Root, "SteamPath") as string;
                return string.IsNullOrEmpty(path) ? null : path.Replace('/', '\\');
            }
        }

        private string Exe
        {
            get
            {
                if (!IsReal) return folder == null ? null : Path.Combine(folder, "steam.exe");
                string exe = Read(Root, "SteamExe") as string;
                return string.IsNullOrEmpty(exe) ? null : exe.Replace('/', '\\');
            }
        }

        public int RunningAppId()
        {
            object value = IsReal ? Read(Root, "RunningAppID") : null;
            return value is int ? (int)value : 0;
        }

        public string NameOf(int appId)
        {
            if (appId <= 0) return null;
            string name = IsReal ? Read(Root + @"\Apps\" + appId, "Name") as string : null;
            if (!string.IsNullOrEmpty(name)) return name;
            try
            {
                string refusal;
                foreach (string library in Libraries(out refusal))
                {
                    string manifest = Path.Combine(library, "appmanifest_" + appId + ".acf");
                    App app = File.Exists(manifest) ? ReadManifest(manifest) : null;
                    if (app != null && app.Name != null) return app.Name;
                }
            }
            catch (Exception e) { if (!Disk.Refused(e)) throw; } // sans nom, le jeu garde celui de son fichier .exe
            return null;
        }

        // ---- Bibliothèques ----

        public static string LibraryList(string folder) { return Path.Combine(folder, @"steamapps\libraryfolders.vdf"); }

        /// <summary>Le dossier « steamapps » de chaque bibliothèque, présente ou non sur ce PC.</summary>
        /// <param name="refusal">Pourquoi leur liste n'a pas pu être lue, ou null. Celle du dossier de Steam est connue quand même.</param>
        public List<string> Libraries(out string refusal)
        {
            refusal = null;
            var found = new List<string>();
            string root = Folder, text = "";
            if (root == null) return found;
            found.Add(Path.Combine(root, "steamapps"));
            try { if (File.Exists(LibraryList(root))) text = Disk.Read(LibraryList(root)); }
            catch (Exception e)
            {
                if (!Disk.Refused(e)) throw;
                refusal = e.Message;
            }
            foreach (Match m in Regex.Matches(text, "\"path\"" + Value, RegexOptions.IgnoreCase))
            {
                string path = Unescape(m);
                if (path.Length == 0 || path.IndexOfAny(Path.GetInvalidPathChars()) >= 0) continue;
                string library = Path.Combine(path, "steamapps");
                if (!found.Contains(library, StringComparer.OrdinalIgnoreCase)) found.Add(library);
            }
            return found;
        }

        /// <summary>Ce qui est installé dans ce dossier « steamapps ».</summary>
        /// <param name="refusal">Pourquoi un des fichiers n'a pas pu être lu, ou null. Les autres le sont quand même.</param>
        public static List<App> Apps(string library, out string refusal)
        {
            refusal = null;
            var apps = new List<App>();
            foreach (string file in Directory.GetFiles(library, "appmanifest_*.acf"))
            {
                try
                {
                    App app = ReadManifest(file);
                    if (app != null) apps.Add(app); else refusal = refusal ?? "« " + Path.GetFileName(file) + " », écrit par Steam, est incomplet.";
                }
                catch (Exception e)
                {
                    if (!Disk.Refused(e)) throw;
                    refusal = refusal ?? e.Message;
                }
            }
            return apps;
        }

        // Une valeur entre guillemets, « \" » et « \\ » compris.
        private const string Value = "\\s+\"((?:[^\"\\\\]|\\\\.)*)\"";
        private static string Unescape(Match m) { return Regex.Replace(m.Groups[1].Value, @"\\(.)", "$1"); }

        /// <returns>Null si Steam est en train d'écrire ce fichier, ou s'il est abîmé.</returns>
        private static App ReadManifest(string file)
        {
            string text = Disk.Read(file);
            // La première valeur est celle du jeu ; un bloc plus bas peut reprendre les mêmes noms.
            Func<string, string> first = delegate(string key) { Match m = Regex.Match(text, "\"" + key + "\"" + Value, RegexOptions.IgnoreCase); return m.Success ? Unescape(m).Trim() : ""; };
            int id;
            string name = first("name"), folder = first("installdir");
            if (!int.TryParse(first("appid"), out id) || id <= 0 || folder.Length == 0) return null;
            return new App { Id = id, Name = name.Length == 0 ? null : name, Folder = folder.Substring(folder.LastIndexOf('\\') + 1) };
        }

        // ---- Redémarrage ----

        /// <summary>
        /// Ferme Steam proprement avec sa propre commande, exécute l'action, puis le rouvre.
        /// À appeler hors de l'interface : peut prendre plusieurs secondes.
        /// </summary>
        public void RestartAround(Action whileClosed)
        {
            if (RunningAppId() != 0) throw new IOException("un jeu Steam est encore ouvert. Fermez-le d'abord.");
            string exe = Exe;
            if (exe == null || !File.Exists(exe)) throw new IOException("Steam est introuvable. Fermez-le vous-même, ProcessLight fera le reste.");

            if (IsRunning()) using (Process.Start(new ProcessStartInfo(exe, "-shutdown") { UseShellExecute = false })) { }
            Stopwatch wait = Stopwatch.StartNew();
            while (IsRunning())
            {
                if (wait.Elapsed.TotalSeconds > 40) throw new IOException("Steam ne s'est pas fermé. Fermez-le vous-même, ProcessLight fera le reste.");
                Thread.Sleep(300);
            }
            try { whileClosed(); }
            finally
            {
                // Par l'explorateur, pour que Steam démarre comme d'habitude et non comme un enfant de ProcessLight.
                using (Process.Start(new ProcessStartInfo("explorer.exe", "\"" + exe + "\"") { UseShellExecute = false })) { }
            }
        }

        public bool IsRunning()
        {
            // Pour un dossier d'essai, seul le steam.exe qui s'y trouve compte.
            return ProcessScanner.Snapshot().Any(p => p.Name.Equals("steam.exe", StringComparison.OrdinalIgnoreCase) && (IsReal || (folder != null && NtPath.Same(ProcessScanner.PathOf(p), Exe))));
        }

        private object Read(string key, string name)
        {
            try
            {
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(key))
                {
                    if (key == Root) RegistryError = null;
                    return k == null ? null : k.GetValue(name);
                }
            }
            catch (Exception e)
            {
                if (!Disk.Refused(e)) throw;
                if (key == Root) RegistryError = e.Message; // le nom d'un seul jeu, lui, se retrouve dans ses fichiers
                return null;
            }
        }
    }
}
