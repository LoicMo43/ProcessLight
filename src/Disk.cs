using System;
using System.IO;
using System.Security;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

namespace ProcessLight
{
    /// <summary>Lit et écrit les petits fichiers de ProcessLight sans jamais laisser un fichier à moitié écrit.</summary>
    public static class Disk
    {
        private const int Attempts = 5;
        private static readonly Encoding Utf8 = new UTF8Encoding(false);

        /// <summary>Fichier ou registre absent, verrouillé ou interdit : une raison à montrer à l'utilisateur, pas un défaut de ProcessLight.</summary>
        public static bool Refused(Exception e) { return e is IOException || e is UnauthorizedAccessException || e is SecurityException; }

        /// <summary>Un antivirus tient parfois un fichier un court instant : on insiste, deux dixièmes de seconde au plus, avant de renoncer.</summary>
        private static T Insist<T>(Func<T> action)
        {
            for (int attempt = 1; ; attempt++)
            {
                try { return action(); }
                catch (IOException e) { if (attempt == Attempts || e is FileNotFoundException || e is DirectoryNotFoundException) throw; }
                catch (UnauthorizedAccessException) { if (attempt == Attempts) throw; }
                Thread.Sleep(20 * attempt);
            }
        }

        public static string Read(string path, Encoding encoding = null) { return Insist(() => File.ReadAllText(path, encoding ?? Utf8)); }

        /// <summary>Un fichier que l'invite de commandes peut réécrire au même instant : le lire ne doit pas l'en empêcher, sinon ce qu'elle note est perdu.</summary>
        public static string ReadLive(string path)
        {
            return Insist(delegate
            {
                using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (var reader = new StreamReader(stream, Utf8)) return reader.ReadToEnd();
            });
        }

        public static byte[] ReadBytes(string path) { return Insist(() => File.ReadAllBytes(path)); }

        public static void Write(string path, string content, Encoding encoding = null) { Write(path, (encoding ?? Utf8).GetBytes(content)); }

        /// <summary>Écrit à côté puis échange les deux fichiers : coupé au milieu, l'ancien reste entier.</summary>
        public static void Write(string path, byte[] content)
        {
            string temp = path + ".tmp";
            try
            {
                Insist<object>(delegate
                {
                    using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write))
                    {
                        stream.Write(content, 0, content.Length);
                        stream.Flush(true); // sur le disque avant l'échange : une coupure de courant laisserait sinon un fichier vide
                    }
                    if (File.Exists(path)) File.Replace(temp, path, null); else File.Move(temp, path);
                    return null;
                });
            }
            catch
            {
                try { File.Delete(temp); }
                catch (Exception e) { if (!Refused(e)) throw; } // l'erreur à montrer est celle de l'écriture
                throw;
            }
        }

        /// <summary>Relit un fichier écrit par ProcessLight. Illisible ou vide, il est mis de côté : rien n'est écrasé.</summary>
        /// <param name="aside">Où il a été mis de côté, ou null.</param>
        /// <returns>Le contenu, ou null si le fichier n'existe pas, était illisible ou vide.</returns>
        public static T Load<T>(string path, out string aside) where T : class
        {
            aside = null;
            if (!File.Exists(path)) return null;
            string text = Read(path);
            T found = null;
            try { found = new JavaScriptSerializer().Deserialize<T>(text); }
            catch (Exception) { } // selon ce qui est abîmé, ce lecteur lance à peu près n'importe quelle erreur
            // Null sans erreur : le fichier est vide. ProcessLight n'en écrit jamais, son contenu est donc perdu lui aussi.
            if (found != null) return found;
            aside = Aside(path);
            File.Move(path, aside);
            return null;
        }

        /// <summary>Garde une copie d'un fichier dont une partie seulement est lisible, avant qu'il soit réécrit sans le reste.</summary>
        /// <returns>Où est cette copie.</returns>
        public static string KeepCopy(string path)
        {
            string aside = Aside(path);
            File.Copy(path, aside);
            return aside;
        }

        private static string Aside(string path) { return path + "." + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".illisible"; }
    }
}
