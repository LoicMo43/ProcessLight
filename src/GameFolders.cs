using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Web.Script.Serialization;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace ProcessLight
{
    /// <summary>Ce qu'on sait d'un programme parce qu'il est rangé avec les jeux d'un launcher.</summary>
    public sealed class GamePlace
    {
        /// <summary>Launcher qui l'a installé (Catalog.Families).</summary>
        public string Family;
        /// <summary>Numéro Steam, 0 si inconnu.</summary>
        public int AppId;
        /// <summary>Nom donné par ce launcher, ou null.</summary>
        public string Title;

        /// <summary>Deux jeux ouverts ont parfois un programme du même nom : il ne reste que ce qu'ils ont en commun.</summary>
        public static GamePlace Common(GamePlace a, GamePlace b)
        {
            if (a == null || b == null) return a ?? b;
            bool same = a.AppId == b.AppId && a.Title == b.Title;
            return new GamePlace { Family = a.Family == b.Family ? a.Family : null, AppId = same ? a.AppId : 0, Title = same ? a.Title : null };
        }
    }

    /// <summary>
    /// Reconnaît un jeu à son dossier. La seule source est la liste que chaque launcher tient lui-même sur ce PC.
    /// Aucun fichier de jeu n'est ouvert, et un programme inconnu d'ici garde son classement habituel.
    /// </summary>
    public sealed class GameFolders
    {
        /// <summary>Une bibliothèque Steam : son dossier « steamapps ».</summary>
        private sealed class Library
        {
            public string Folder;
            public List<Steam.App> Apps = new List<Steam.App>();
            public DateTime RereadAt;
            public string Refusal;
        }

        private sealed class Root
        {
            /// <summary>Le dossier, nommé comme Windows nomme les programmes ouverts, « \ » compris.</summary>
            public string Path;
            public GamePlace Place;
            public Library Library;
            /// <summary>Où ce dossier se trouve dans la bibliothèque : « common\Jeu\ » pour un jeu déplacé sur un autre disque.</summary>
            public string Inside = "";
        }

        /// <summary>Après un échec, on relit plus vite : Steam était peut-être en train d'écrire.</summary>
        private static readonly TimeSpan RereadDelay = TimeSpan.FromSeconds(10), RetryDelay = TimeSpan.FromSeconds(2);
        private readonly Steam steam;
        private readonly OtherLibraries others;
        private List<Root> roots = new List<Root>();
        private string stamp, refused, unnamed;

        /// <summary>Pourquoi une liste de jeux n'a pas pu être lue, ou null.</summary>
        public string LastError { get { return refused ?? unnamed; } }

        /// <param name="others">Les launchers autres que Steam, ou null.</param>
        public GameFolders(Steam steam, OtherLibraries others) { this.steam = steam; this.others = others; }

        /// <summary>À appeler à chaque passage, avant Find. Ne relit les listes que si l'une d'elles a changé.</summary>
        /// <param name="someNew">Un programme vient de s'ouvrir ; sinon, rien de neuf à reconnaître.</param>
        public void Refresh(bool someNew)
        {
            unnamed = null;
            if (!someNew && refused == null) return;
            string now = null, refusal = null;
            Try(delegate { now = Stamp(); }, ref refusal);
            if (now != null && now == stamp && refused == null) return;

            var found = new List<Root>();
            string unread;
            List<string> libraries = steam.Libraries(out unread);
            refusal = refusal ?? unread;
            foreach (string folder in libraries) Try(delegate { AddLibrary(found, folder); }, ref refusal); // l'une refusée, les autres comptent quand même
            if (others != null)
                foreach (Func<List<OtherLibraries.Game>> list in new Func<List<OtherLibraries.Game>>[] { others.Epic, others.Gog, others.Ubisoft })
                    Try(delegate { foreach (OtherLibraries.Game game in list()) if (!TooWide(game.Folder)) Add(found, game.Folder, new Root { Place = game.Place }); }, ref refusal);
            if (others != null) refusal = refusal ?? others.Damaged;
            roots = found.OrderByDescending(r => r.Path.Length).ToList(); // le plus précis d'abord
            stamp = now;
            refused = refusal;
        }

        /// <param name="path">Chemin donné par ProcessScanner.PathOf, ou null.</param>
        /// <param name="running">Jeu que Steam dit ouvert, ou 0.</param>
        /// <returns>Null si ce programme n'est pas dans un dossier de jeux connu.</returns>
        public GamePlace Find(string path, int running)
        {
            Root root = path == null ? null : roots.FirstOrDefault(r => path.StartsWith(r.Path, StringComparison.OrdinalIgnoreCase));
            if (root == null || root.Library == null) return root == null ? null : root.Place;

            var place = new GamePlace { Family = "steam" };
            string[] inside = (root.Inside + path.Substring(root.Path.Length)).Split('\\');
            if (inside.Length < 3 || !inside[0].Equals("common", StringComparison.OrdinalIgnoreCase)) return place;
            List<Steam.App> apps = AppsIn(root.Library, inside[1]);
            // Plusieurs jeux peuvent partager un dossier : on ne nomme alors que celui que Steam dit ouvert.
            Steam.App app = apps.Count == 1 ? apps[0] : apps.FirstOrDefault(a => a.Id == running);
            if (app != null) { place.AppId = app.Id; place.Title = app.Name; }
            return place;
        }

        /// <summary>Les fichiers appmanifest ne sont lus que si un programme de cette bibliothèque est ouvert et pas encore nommé.</summary>
        private List<Steam.App> AppsIn(Library library, string folder)
        {
            Func<List<Steam.App>> here = () => library.Apps.Where(a => folder.Equals(a.Folder, StringComparison.OrdinalIgnoreCase)).ToList();
            List<Steam.App> found = here();
            if (found.Count > 0) return found;
            if (DateTime.UtcNow >= library.RereadAt)
            {
                library.Refusal = null;
                Try(delegate { library.Apps = Steam.Apps(library.Folder, out library.Refusal); }, ref library.Refusal);
                library.RereadAt = DateTime.UtcNow + (library.Refusal == null ? RereadDelay : RetryDelay);
                found = here();
            }
            if (found.Count == 0) unnamed = unnamed ?? library.Refusal;
            return found;
        }

        private static void Try(Action action, ref string refusal)
        {
            try { action(); }
            catch (Exception e)
            {
                if (!Disk.Refused(e)) throw;
                refusal = refusal ?? e.Message;
            }
        }

        private static void AddLibrary(List<Root> found, string folder)
        {
            var library = new Library { Folder = folder };
            Root whole = Add(found, folder, new Root { Library = library });
            string common = Path.Combine(folder, "common");
            if (whole == null || !Directory.Exists(common)) return;
            // Un jeu déplacé sur un autre disque par une jonction : Windows donne à ses programmes leur vraie place.
            foreach (string moved in new[] { common }.Concat(new DirectoryInfo(common).EnumerateDirectories().Where(d => (d.Attributes & FileAttributes.ReparsePoint) != 0).Select(d => d.FullName)))
            {
                Root root = Add(found, moved, new Root { Library = library, Inside = moved.Substring(folder.Length + 1) + "\\" });
                if (root != null && root.Path.StartsWith(whole.Path, StringComparison.OrdinalIgnoreCase)) found.Remove(root);
            }
        }

        /// <returns>Null si ce dossier n'existe pas ici, par exemple sur un disque débranché.</returns>
        private static Root Add(List<Root> found, string folder, Root root)
        {
            root.Path = NtPath.Of(folder);
            if (root.Path == null) return null;
            found.Add(root);
            return root;
        }

        /// <summary>Un disque entier ou « Program Files » : tout ce qui s'y trouve passerait pour un jeu.</summary>
        private static bool TooWide(string folder)
        {
            string inside = folder.TrimEnd('\\') + "\\";
            if (inside.Equals(Path.GetPathRoot(inside), StringComparison.OrdinalIgnoreCase)) return true;
            return new[] { Environment.SpecialFolder.Windows, Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86, Environment.SpecialFolder.CommonApplicationData, Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolder.DesktopDirectory }
                .Any(shared => (Environment.GetFolderPath(shared) + "\\").StartsWith(inside, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>Change dès qu'une bibliothèque ou un disque apparaît ou disparaît. N'interroge que le disque de Windows et celui de Steam.</summary>
        private string Stamp()
        {
            var parts = Environment.GetLogicalDrives().Select(d => d + NtPath.DeviceOf(d)).ToList();
            parts.Add(steam.Folder + "|" + (steam.Folder == null ? 0 : File.GetLastWriteTimeUtc(Steam.LibraryList(steam.Folder)).Ticks));
            if (others != null) parts.Add(others.Stamp());
            return string.Join("|", parts);
        }
    }

    /// <summary>
    /// Jeux que d'autres launchers déclarent eux-mêmes sur ce PC, chacun avec son dossier.
    /// EA chiffre sa liste ; Battle.net, Rockstar, Riot, BSG et Xbox n'en ont pas qu'on puisse lire à coup sûr : leurs jeux restent reconnus à leur launcher.
    /// </summary>
    public sealed class OtherLibraries
    {
        public sealed class Game { public string Folder; public GamePlace Place; }

        // Remplacés dans les tests.
        public string EpicManifests = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), @"Epic\EpicGamesLauncher\Data\Manifests");
        public RegistryKey Hive = Registry.LocalMachine;
        public string GogGames = @"SOFTWARE\WOW6432Node\GOG.com\Games", UbisoftInstalls = @"SOFTWARE\WOW6432Node\Ubisoft\Launcher\Installs";

        /// <summary>Quel fichier était illisible à la dernière lecture, ou null. Les autres jeux comptent quand même.</summary>
        public string Damaged { get; private set; }

        public string Stamp()
        {
            return Directory.GetLastWriteTimeUtc(EpicManifests).Ticks + "|" + string.Join(",", Each(GogGames, (key, id) => id).Concat(Each(UbisoftInstalls, (key, id) => id)));
        }

        /// <summary>Un fichier .item par jeu installé.</summary>
        public List<Game> Epic()
        {
            var games = new List<Game>();
            Damaged = null;
            if (!Directory.Exists(EpicManifests)) return games;
            foreach (string file in Directory.GetFiles(EpicManifests, "*.item"))
            {
                string text = Disk.Read(file);
                Dictionary<string, object> item;
                // Selon ce qui est abîmé, ce lecteur lance à peu près n'importe quelle erreur. Ce jeu gardera alors son classement habituel.
                try { item = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(text); }
                catch (Exception)
                {
                    Damaged = Damaged ?? "« " + Path.GetFileName(file) + " », écrit par Epic Games, est abîmé.";
                    continue;
                }
                object kinds;
                // Epic range au même endroit des logiciels et des extensions.
                if (item == null || (item.TryGetValue("AppCategories", out kinds) && kinds is IEnumerable && !((IEnumerable)kinds).OfType<string>().Contains("games"))) continue;
                Add(games, "epic", Text(item, "InstallLocation"), Text(item, "DisplayName"));
            }
            return games;
        }

        public List<Game> Gog()
        {
            var games = new List<Game>();
            foreach (string[] game in Each(GogGames, (key, id) => new[] { key.GetValue("path") as string, key.GetValue("gameName") as string, key.GetValue("dependsOn") as string }))
                if (string.IsNullOrEmpty(game[2])) Add(games, "gog", game[0], game[1]); // sinon, c'est une extension
            return games;
        }

        public List<Game> Ubisoft()
        {
            var games = new List<Game>();
            foreach (string folder in Each(UbisoftInstalls, (key, id) => key.GetValue("InstallDir") as string)) Add(games, "ubisoft", folder, null);
            return games;
        }

        private static string Text(Dictionary<string, object> item, string name) { object value; return item.TryGetValue(name, out value) ? value as string : null; }

        private static void Add(List<Game> games, string family, string folder, string title)
        {
            if (string.IsNullOrWhiteSpace(folder) || folder.IndexOfAny(Path.GetInvalidPathChars()) >= 0) return;
            folder = folder.Replace('/', '\\');
            if (folder.Length > 3 && folder[1] == ':' && folder[2] == '\\') games.Add(new Game { Folder = folder, Place = new GamePlace { Family = family, Title = string.IsNullOrWhiteSpace(title) ? null : title } });
        }

        private List<T> Each<T>(string path, Func<RegistryKey, string, T> read)
        {
            var found = new List<T>();
            using (RegistryKey list = Hive.OpenSubKey(path))
                foreach (string id in list == null ? new string[0] : list.GetSubKeyNames())
                    using (RegistryKey key = list.OpenSubKey(id)) if (key != null) found.Add(read(key, id));
            return found;
        }
    }

    /// <summary>Nomme un dossier comme Windows nomme les programmes ouverts : \Device\HarddiskVolume3\…, jonctions suivies.</summary>
    public static class NtPath
    {
        private const uint OpenFolder = 0x02000000, DeviceName = 0x2; // FILE_FLAG_BACKUP_SEMANTICS, VOLUME_NAME_NT
        private const int AccessDenied = 5;

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern SafeFileHandle CreateFile(string name, uint access, FileShare share, IntPtr security, FileMode mode, uint flags, IntPtr template);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern uint GetFinalPathNameByHandle(SafeFileHandle file, StringBuilder path, uint size, uint flags);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern uint QueryDosDevice(string drive, StringBuilder device, uint size);

        /// <returns>Le dossier, « \ » compris, ou null s'il n'existe pas ici.</returns>
        public static string Of(string folder)
        {
            if (!Path.IsPathRooted(folder)) return null;
            // Aucun droit demandé : on ne veut que son nom.
            using (SafeFileHandle handle = CreateFile(folder, 0, FileShare.ReadWrite | FileShare.Delete, IntPtr.Zero, FileMode.Open, OpenFolder, IntPtr.Zero))
            {
                if (handle.IsInvalid)
                {
                    if (Marshal.GetLastWin32Error() == AccessDenied) throw new UnauthorizedAccessException("Windows refuse l'accès au dossier " + folder);
                    return null;
                }
                var path = new StringBuilder(1024);
                uint length = GetFinalPathNameByHandle(handle, path, (uint)path.Capacity, DeviceName);
                if (length >= path.Capacity)
                {
                    path = new StringBuilder((int)length + 1);
                    length = GetFinalPathNameByHandle(handle, path, (uint)path.Capacity, DeviceName);
                }
                return length == 0 || length >= path.Capacity ? null : path.ToString().TrimEnd('\\') + "\\";
            }
        }

        /// <summary>Le même fichier, d'un côté tel que Windows le nomme, de l'autre tel que l'utilisateur l'a choisi. Le fichier lui-même n'est pas ouvert.</summary>
        public static bool Same(string ntPath, string file)
        {
            if (ntPath == null || !ntPath.EndsWith("\\" + Path.GetFileName(file), StringComparison.OrdinalIgnoreCase)) return false;
            string folder = Of(Path.GetDirectoryName(file));
            return folder != null && ntPath.Equals(folder + Path.GetFileName(file), StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>L'inverse, tel que l'utilisateur le connaît : C:\Jeux\jeu.exe ; null si ce disque n'a pas de lettre.</summary>
        public static string ToDos(string ntPath)
        {
            foreach (string drive in Environment.GetLogicalDrives())
            {
                string device = DeviceOf(drive) + "\\";
                if (device.Length > 1 && ntPath.StartsWith(device, StringComparison.OrdinalIgnoreCase)) return drive + ntPath.Substring(device.Length);
            }
            return null;
        }

        /// <summary>Numéro que Windows donne en ce moment à cette lettre de disque. Le disque lui-même n'est pas interrogé.</summary>
        public static string DeviceOf(string drive)
        {
            var device = new StringBuilder(1024);
            return QueryDosDevice(drive.TrimEnd('\\'), device, (uint)device.Capacity) == 0 ? "" : device.ToString();
        }
    }
}
