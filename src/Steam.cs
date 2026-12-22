using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using Microsoft.Win32;

namespace ProcessLight
{
    /// <summary>Ce que Steam publie lui-même (jeu en cours, nom des jeux), et son redémarrage à la demande.</summary>
    public static class Steam
    {
        private const string Root = @"Software\Valve\Steam";

        public static string Folder
        {
            get
            {
                string path = Read(Root, "SteamPath") as string;
                return string.IsNullOrEmpty(path) ? null : path.Replace('/', '\\');
            }
        }

        public static int RunningAppId()
        {
            object value = Read(Root, "RunningAppID");
            return value is int ? (int)value : 0;
        }

        public static string NameOf(int appId)
        {
            if (appId <= 0) return null;
            string name = Read(Root + @"\Apps\" + appId, "Name") as string;
            if (!string.IsNullOrEmpty(name)) return name;
            string root = Folder;
            if (root == null) return null;
            try
            {
                string libraries = Path.Combine(root, @"steamapps\libraryfolders.vdf");
                if (!File.Exists(libraries)) return null;
                foreach (Match m in Regex.Matches(File.ReadAllText(libraries), "\"path\"\\s+\"([^\"]+)\""))
                {
                    string manifest = Path.Combine(m.Groups[1].Value.Replace(@"\\", @"\"), @"steamapps\appmanifest_" + appId + ".acf");
                    if (!File.Exists(manifest)) continue;
                    Match n = Regex.Match(File.ReadAllText(manifest), "\"name\"\\s+\"([^\"]+)\"");
                    if (n.Success) return n.Groups[1].Value;
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            return null;
        }

        /// <summary>
        /// Ferme Steam proprement avec sa propre commande, exécute l'action, puis le rouvre.
        /// À appeler hors de l'interface : peut prendre plusieurs secondes.
        /// </summary>
        public static void RestartAround(Action whileClosed)
        {
            if (RunningAppId() != 0) throw new IOException("un jeu Steam est encore ouvert. Ferme-le d'abord.");
            string exe = Read(Root, "SteamExe") as string;
            exe = string.IsNullOrEmpty(exe) ? null : exe.Replace('/', '\\');
            if (exe == null || !File.Exists(exe)) throw new IOException("Steam est introuvable. Ferme-le toi-même, ProcessLight fera le reste.");

            if (IsRunning()) using (Process.Start(new ProcessStartInfo(exe, "-shutdown") { UseShellExecute = false })) { }
            Stopwatch wait = Stopwatch.StartNew();
            while (IsRunning())
            {
                if (wait.Elapsed.TotalSeconds > 40) throw new IOException("Steam ne s'est pas fermé. Ferme-le toi-même, ProcessLight fera le reste.");
                Thread.Sleep(300);
            }
            try { whileClosed(); }
            finally
            {
                // Par l'explorateur, pour que Steam démarre comme d'habitude et non comme un enfant de ProcessLight.
                using (Process.Start(new ProcessStartInfo("explorer.exe", "\"" + exe + "\"") { UseShellExecute = false })) { }
            }
        }

        public static bool IsRunning() { return ProcessScanner.Snapshot().Any(p => p.Name.Equals("steam.exe", StringComparison.OrdinalIgnoreCase)); }

        private static object Read(string key, string name)
        {
            using (RegistryKey k = Registry.CurrentUser.OpenSubKey(key)) return k == null ? null : k.GetValue(name);
        }
    }
}
