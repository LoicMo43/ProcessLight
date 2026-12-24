using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;

namespace ProcessLight
{
    /// <summary>
    /// Images montrées dans la liste. Pour un jeu, la petite image que Steam garde de lui-même, et rien d'autre : son fichier n'est jamais lu.
    /// Pour une appli ou un launcher, l'icône de son fichier .exe, comme dans l'explorateur. Sans image, la liste garde la première lettre du nom.
    /// </summary>
    public sealed class Icons
    {
        /// <summary>Assez grand pour un écran réglé à 200 %.</summary>
        private const int Size = 64;
        /// <summary>Steam peut recevoir une image plus tard, et une appli finir de s'installer.</summary>
        private static readonly TimeSpan RetryDelay = TimeSpan.FromMinutes(1);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern uint PrivateExtractIcons(string file, int index, int width, int height, IntPtr[] icons, uint[] ids, uint count, uint flags);
        [DllImport("user32.dll")] private static extern bool DestroyIcon(IntPtr icon);

        private sealed class Wanted { public string Key, Exe, Program; public int AppId; }

        private readonly object gate = new object();
        private readonly Steam steam;
        private readonly RuleStore store;
        private readonly string folder;
        private readonly Dictionary<string, BitmapSource> found = new Dictionary<string, BitmapSource>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, DateTime> retryAt = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, Wanted> waiting = new Dictionary<string, Wanted>(StringComparer.OrdinalIgnoreCase);
        private int swept = -1;

        public Icons(Steam steam, RuleStore store)
        {
            this.steam = steam;
            this.store = store;
            folder = Path.Combine(store.DataDirectory, "icones");
        }

        /// <summary>Il reste des images à lire, ou celles de règles supprimées à effacer.</summary>
        public bool Pending { get { lock (gate) return waiting.Count > 0 || swept != store.Revision; } }

        /// <summary>Des images demandées n'ont pas encore été cherchées.</summary>
        public bool Missing { get { lock (gate) return waiting.Count > 0; } }

        /// <summary>L'image déjà lue de ce programme, ou null. Ne touche pas au disque : ce qui manque est lu par Load.</summary>
        public BitmapSource Of(ProgramEntry e)
        {
            var wanted = new Wanted { Exe = e.Exe };
            if (IsGame(e))
            {
                KnownGame known = Catalog.FindGame(e.Exe);
                wanted.AppId = e.AppId > 0 ? e.AppId : known == null ? 0 : known.AppId;
                if (wanted.AppId <= 0) return null;
                wanted.Key = "steam|" + wanted.AppId;
            }
            else
            {
                if (Catalog.IsUntouchable(e.Exe)) return null;
                wanted.Program = e.Program;
                wanted.Key = e.Program == null ? "garde|" + e.Exe : "fichier|" + e.Program;
            }
            lock (gate)
            {
                BitmapSource picture;
                if (found.TryGetValue(wanted.Key, out picture)) return picture;
                DateTime retry;
                if (!retryAt.TryGetValue(wanted.Key, out retry) || DateTime.UtcNow >= retry) waiting[wanted.Key] = wanted;
                return null;
            }
        }

        private static bool IsGame(ProgramEntry e) { return e.Game || e.Kind == Kind.Protected || Catalog.FindGame(e.Exe) != null; }

        /// <summary>Lit les images attendues et efface celles des règles supprimées. À appeler hors de l'interface, une fois à la fois.</summary>
        /// <returns>Vrai si une nouvelle image est à montrer.</returns>
        public bool Load()
        {
            List<Wanted> todo;
            lock (gate) { todo = waiting.Values.ToList(); waiting.Clear(); }
            bool any = false;
            foreach (Wanted w in todo)
            {
                BitmapSource picture = null;
                // Une image abîmée ou refusée n'empêche rien : la première lettre reste affichée, et on réessaie plus tard.
                try { picture = w.AppId > 0 ? OfSteam(w.AppId) : w.Program == null ? Kept(w.Exe) : OfFile(w.Program); }
                catch (Exception e) { if (!Disk.Refused(e) && !Damaged(e)) throw; }
                lock (gate)
                {
                    if (picture == null) { retryAt[w.Key] = DateTime.UtcNow + RetryDelay; continue; }
                    found[w.Key] = picture;
                    if (w.Program != null) found["garde|" + w.Exe] = picture; // pour quand elle sera fermée
                }
                any = true;
            }
            KeepRuled();
            return any;
        }

        private static bool Damaged(Exception e) { return e is NotSupportedException || e is FormatException || e is ArgumentException || e is OverflowException || e is ExternalException; }

        // ---- Jeux ----

        /// <summary>Steam range l'icône d'un jeu sous un nom de 40 chiffres et lettres, à côté de ses autres images.</summary>
        private BitmapSource OfSteam(int appId)
        {
            string root = steam.Folder;
            if (root == null) return null;
            var folder = new DirectoryInfo(Path.Combine(root, @"appcache\librarycache", appId.ToString()));
            if (!folder.Exists) return null;
            FileInfo file = folder.GetFiles("*.jpg").Where(f => Regex.IsMatch(f.Name, @"^[0-9a-f]{40}\.jpg$", RegexOptions.IgnoreCase)).OrderByDescending(f => f.LastWriteTimeUtc).FirstOrDefault();
            return file == null ? null : Decode(Disk.ReadBytes(file.FullName));
        }

        // ---- Applis et launchers ----

        /// <param name="program">Chemin donné par ProcessScanner.PathOf.</param>
        private static BitmapSource OfFile(string program)
        {
            string file = NtPath.ToDos(program);
            if (file == null) return null;
            var icons = new IntPtr[1];
            uint count = PrivateExtractIcons(file, 0, Size, Size, icons, new uint[1], 1, 0);
            if (count == 0 || count == uint.MaxValue || icons[0] == IntPtr.Zero) return null; // ce fichier n'a pas d'icône
            try
            {
                BitmapSource picture = Imaging.CreateBitmapSourceFromHIcon(icons[0], Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                picture.Freeze(); // lue ici, montrée par l'interface
                return picture;
            }
            finally { DestroyIcon(icons[0]); }
        }

        private static BitmapSource Decode(byte[] content)
        {
            using (var stream = new MemoryStream(content))
            {
                BitmapSource picture = BitmapFrame.Create(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
                picture.Freeze();
                return picture;
            }
        }

        // ---- Applis réglées, gardées pour les montrer même fermées ----

        private string FileOf(string exe) { return Path.Combine(folder, RuleStore.SafeName(exe) + ".png"); }

        private BitmapSource Kept(string exe)
        {
            string file = FileOf(exe);
            return File.Exists(file) ? Decode(Disk.ReadBytes(file)) : null;
        }

        /// <summary>Une image par appli qui a une règle, et aucune autre : elle disparaît avec sa règle.</summary>
        private void KeepRuled()
        {
            int revision = store.Revision;
            try
            {
                var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (Rule rule in store.All().Where(r => !r.Protected))
                {
                    string file = FileOf(rule.Exe);
                    used.Add(file);
                    BitmapSource picture;
                    lock (gate) if (!found.TryGetValue("garde|" + rule.Exe, out picture)) continue;
                    byte[] content = Encode(picture);
                    if (File.Exists(file) && Disk.ReadBytes(file).SequenceEqual(content)) continue;
                    Directory.CreateDirectory(folder);
                    Disk.Write(file, content);
                }
                if (Directory.Exists(folder))
                {
                    foreach (string file in Directory.GetFiles(folder).Where(f => !used.Contains(f))) File.Delete(file);
                    if (!Directory.EnumerateFileSystemEntries(folder).Any()) Directory.Delete(folder);
                }
                lock (gate) swept = revision; // une règle changée entre-temps redemandera un passage
            }
            catch (Exception e) { if (!Disk.Refused(e)) throw; } // on réessaie au prochain passage
        }

        private static byte[] Encode(BitmapSource picture)
        {
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(picture));
            using (var stream = new MemoryStream()) { encoder.Save(stream); return stream.ToArray(); }
        }
    }
}
