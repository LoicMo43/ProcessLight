using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace ProcessLight
{
    /// <summary>Quelque chose à signaler près de l'horloge.</summary>
    public sealed class Alert
    {
        public string Title, Text;
        /// <summary>Programme dont la règle a un problème, ou null si c'est ProcessLight lui-même.</summary>
        public string Exe;
        /// <summary>De quoi on parle, puis « | » et ce qui ne va pas. Deux alertes de même clé sont le même problème.</summary>
        public string Key;
        /// <summary>Un fait déjà arrivé, et non un état qui peut passer : on l'annonce sans attendre.</summary>
        public bool Certain;
    }

    /// <summary>Décide quand prévenir : un problème n'est annoncé qu'une fois, même s'il dure, s'il va et vient, ou si ProcessLight est relancé.</summary>
    public sealed class Alerts
    {
        /// <summary>Un état doit durer autant pour être annoncé : un fichier que Steam est en train d'écrire n'est pas un problème.</summary>
        public static readonly TimeSpan Patience = TimeSpan.FromSeconds(5);
        /// <summary>Un problème absent depuis ce temps est réglé. S'il revient, c'en est un nouveau.</summary>
        public static readonly TimeSpan Settled = TimeSpan.FromMinutes(2);

        private readonly string file;
        private string written = "";
        /// <summary>Problèmes du moment, et depuis quand on les voit.</summary>
        private readonly Dictionary<string, DateTime> since = new Dictionary<string, DateTime>();
        /// <summary>Problèmes déjà annoncés, et depuis quand on ne les voit plus ; null tant qu'ils sont là.</summary>
        private readonly Dictionary<string, DateTime?> announced = new Dictionary<string, DateTime?>();

        /// <summary>Problèmes du dernier passage, annoncés ou non.</summary>
        public List<Alert> Current { get; private set; }
        /// <summary>Pourquoi la liste des problèmes déjà annoncés n'a pas pu être lue ou écrite, ou null.</summary>
        public string LastError { get; private set; }

        public Alerts(string dataDir)
        {
            Current = new List<Alert>();
            file = Path.Combine(dataDir, "alertes.txt");
            Try(delegate
            {
                if (File.Exists(file)) written = Disk.Read(file);
                foreach (string key in written.Split(new[] { "\r\n" }, StringSplitOptions.RemoveEmptyEntries)) announced[key] = null;
            });
        }

        /// <summary>Oublie tout de suite ce qui a été annoncé sur les règles qui n'existent plus : ces problèmes-là ne reviendront pas.</summary>
        /// <param name="kind">Début commun aux sujets des règles.</param>
        /// <param name="subjects">Sujets des règles qui existent.</param>
        public void Forget(string kind, ICollection<string> subjects)
        {
            foreach (string key in announced.Keys.Where(k => k.StartsWith(kind, StringComparison.Ordinal) && !subjects.Contains(SubjectOf(k))).ToList()) announced.Remove(key);
        }

        private static string SubjectOf(string key) { return key.Substring(0, key.LastIndexOf('|') + 1); }

        /// <summary>À appeler à chaque passage.</summary>
        /// <param name="now">Tous les problèmes du moment.</param>
        /// <param name="undecided">Sujets dont on ne peut rien dire en ce moment : la règle d'un programme fermé n'est pas réparée pour autant.</param>
        /// <returns>Les problèmes à annoncer.</returns>
        public List<Alert> Look(List<Alert> now, ICollection<string> undecided, DateTime clock)
        {
            Current = now;
            var keys = new HashSet<string>(now.Select(a => a.Key));
            foreach (string gone in since.Keys.Where(k => !keys.Contains(k)).ToList()) since.Remove(gone);
            foreach (string key in keys.Where(k => !since.ContainsKey(k))) since[key] = clock;

            foreach (string key in announced.Keys.ToList())
            {
                if (keys.Contains(key) || undecided.Contains(SubjectOf(key))) announced[key] = null;
                else if (announced[key] == null) announced[key] = clock;
                else if (clock - announced[key] >= Settled) announced.Remove(key);
            }
            List<Alert> news = now.Where(a => !announced.ContainsKey(a.Key) && (a.Certain || clock - since[a.Key] >= Patience)).ToList();
            foreach (Alert a in news) announced[a.Key] = null;

            // Une erreur imprévue est déjà dans le journal : après un redémarrage, elle n'existe plus.
            string text = string.Join("\r\n", announced.Keys.Where(k => !now.Any(a => a.Certain && a.Key == k)).OrderBy(k => k, StringComparer.Ordinal));
            if (text != written) Try(delegate { if (text.Length == 0) File.Delete(file); else Disk.Write(file, text); written = text; });
            return news;
        }

        private void Try(Action action)
        {
            try { action(); LastError = null; }
            catch (Exception e)
            {
                if (!Disk.Refused(e)) throw;
                LastError = e.Message;
            }
        }
    }
}
