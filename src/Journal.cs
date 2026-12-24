using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;

namespace ProcessLight
{
    /// <summary>
    /// Les erreurs que rien n'avait prévues : écrites dans un fichier de taille limitée, et gardées en mémoire pour l'écran.
    /// Utilisable depuis n'importe quel thread. N'échoue jamais : s'il ne peut pas écrire, WriteError le dit.
    /// </summary>
    public sealed class Journal
    {
        /// <summary>Une erreur, avec toutes ses répétitions.</summary>
        public sealed class Entry
        {
            public string Text;
            public DateTime Last;
            public int Count;
            internal string Key;
        }

        public const int MaxBytes = 200 * 1024;
        private const int MaxDetails = 8000, MaxEntries = 20;

        private readonly object gate = new object();
        private readonly List<Entry> entries = new List<Entry>();

        public readonly string File;
        /// <summary>Pourquoi la dernière erreur n'a pas pu être écrite dans le fichier, ou null.</summary>
        public string WriteError { get; private set; }

        public Journal(string dataDir) { File = Path.Combine(dataDir, "journal.txt"); }

        /// <summary>Ce que l'utilisateur n'a pas encore marqué comme vu, dans l'ordre d'arrivée.</summary>
        public List<Entry> Entries { get { lock (gate) return entries.Select(e => new Entry { Text = e.Text, Last = e.Last, Count = e.Count, Key = e.Key }).ToList(); } }

        public void Clear() { lock (gate) entries.Clear(); }

        /// <summary>Exécute une étape. Si elle échoue, c'est noté et l'appelant peut continuer.</summary>
        /// <param name="during">Ce qu'on faisait, pour compléter « Erreur imprévue pendant … ».</param>
        /// <returns>Vrai si l'étape est allée au bout.</returns>
        public bool Guard(string during, Action step)
        {
            try { step(); return true; }
            catch (Exception e) { Add(during, e); return false; }
        }

        /// <summary>Exécute une action demandée par l'utilisateur. Son échec se dit à l'écran ; si rien ne l'avait prévu, il est aussi noté ici.</summary>
        /// <returns>La raison de l'échec, ou null.</returns>
        public string Try(string during, Action action)
        {
            try { action(); return null; }
            catch (Exception e)
            {
                if (!(Disk.Refused(e) || e is ExternalException || e is ArgumentException || e is FormatException)) Add(during, e);
                return e.Message;
            }
        }

        /// <returns>L'erreur en une phrase, telle qu'elle sera montrée.</returns>
        public string Add(string during, Exception e)
        {
            string text = "Erreur imprévue pendant " + during + " : " + e.GetBaseException().Message;
            // Le message peut contenir une heure ou un numéro : c'est l'endroit qui dit si c'est la même erreur.
            string place = (e.GetBaseException().StackTrace ?? "").Split('\n')[0];
            Add(during + "|" + e.GetBaseException().GetType() + "|" + place, text, e.ToString());
            return text;
        }

        /// <summary>Note un fait à montrer à l'utilisateur, sans erreur derrière.</summary>
        public void Add(string text) { Add(text, text, null); }

        private void Add(string key, string text, string details)
        {
            lock (gate)
            {
                DateTime now = DateTime.Now;
                Entry entry = entries.FirstOrDefault(e => e.Key == key);
                if (entry == null)
                {
                    if (entries.Count == MaxEntries) entries.RemoveAt(0);
                    entries.Add(entry = new Entry { Key = key });
                }
                entry.Text = text;
                entry.Last = now;
                entry.Count++;
                // Une erreur qui revient à chaque passage ne doit pas chasser les autres du fichier.
                if (entry.Count > 1 && !IsPowerOfTen(entry.Count)) return;
                string line = now.ToString("dd/MM/yyyy HH:mm:ss") + "  ProcessLight " + Assembly.GetExecutingAssembly().GetName().Version.ToString(3) + "\r\n" + text + "\r\n";
                if (entry.Count > 1) line += "Déjà " + entry.Count + " fois.\r\n";
                else if (details != null) line += (details.Length > MaxDetails ? details.Substring(0, MaxDetails) + "…" : details) + "\r\n";
                Write(line + "\r\n");
            }
        }

        private static bool IsPowerOfTen(int n) { while (n % 10 == 0) n /= 10; return n == 1; }

        private void Write(string line)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(File));
                string before = System.IO.File.Exists(File) ? Disk.Read(File) : "";
                if (Encoding.UTF8.GetByteCount(before + line) > MaxBytes)
                {
                    // On garde les plus récentes, à partir d'une ligne vide : jamais un morceau d'erreur sans sa date.
                    int cut = before.IndexOf("\r\n\r\n", Math.Max(0, before.Length - MaxBytes / 4), StringComparison.Ordinal);
                    before = cut < 0 ? "" : before.Substring(cut + 4);
                }
                Disk.Write(File, before + line);
                WriteError = null;
            }
            catch (Exception e)
            {
                if (!Disk.Refused(e)) throw;
                WriteError = e.Message;
            }
        }
    }
}
