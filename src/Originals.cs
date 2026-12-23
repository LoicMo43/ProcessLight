using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Web.Script.Serialization;

namespace ProcessLight
{
    /// <summary>
    /// Cœurs que chaque programme ouvert avait avant que ProcessLight le règle, gardés sur le disque :
    /// relancé ou mis à jour, ProcessLight ne prend pas les cœurs de la règle pour ceux d'origine.
    /// </summary>
    public sealed class Originals
    {
        /// <summary>Un programme réglé, pas encore rendu.</summary>
        public sealed class Note
        {
            public int Pid { get; set; }
            public long Created { get; set; }
            /// <summary>Pour qui lit le fichier : Pid et Created suffisent à reconnaître le programme.</summary>
            public string Exe { get; set; }
            /// <summary>Cœurs à rendre, en hexadécimal ; « 0 » quand on ne peut pas les connaître.</summary>
            public string Original { get; set; }
            /// <summary>Derniers cœurs mis par ProcessLight : ce que ce programme démarre naît avec.</summary>
            public string Applied { get; set; }
            /// <summary>L'utilisateur a dit depuis que c'est un jeu protégé.</summary>
            public bool Protected { get; set; }

            [ScriptIgnore] public ulong OriginalMask { get { return Topology.FromHex(Original); } }
            [ScriptIgnore] public ulong AppliedMask { get { return Topology.FromHex(Applied); } }
        }

        private readonly string file;
        private readonly Dictionary<string, Note> notes = new Dictionary<string, Note>();
        private bool loaded, changed;

        /// <summary>Renseigné si le fichier était illisible et a été mis de côté : ces cœurs d'origine-là sont perdus.</summary>
        public string RecoveredFrom { get; private set; }
        /// <summary>Pourquoi le fichier n'a pas pu être lu ou écrit, ou null.</summary>
        public string LastError { get; private set; }

        public Originals(string dataDir)
        {
            file = Path.Combine(dataDir, "coeurs-origine.json");
            Try(Load);
        }

        private void Load()
        {
            string aside;
            foreach (Note note in (Disk.Load<List<Note>>(file, out aside) ?? new List<Note>()).Where(n => n != null)) notes[Id(note.Pid, note.Created)] = note;
            RecoveredFrom = aside;
            loaded = true;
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

        public static string Id(int pid, long created) { return pid + ":" + created; }

        /// <summary>Il reste des programmes ouverts à qui rendre leurs cœurs un jour.</summary>
        public bool Any { get { return notes.Count > 0; } }
        public List<string> Programs { get { return notes.Values.Select(n => n.Exe).Distinct(StringComparer.OrdinalIgnoreCase).ToList(); } }

        public Note Of(ProcInfo p) { Note note; return notes.TryGetValue(Id(p.Pid, p.CreateTime), out note) ? note : null; }

        /// <param name="original">0 si on ne peut pas les connaître.</param>
        public void Add(ProcInfo p, ulong original, ulong applied)
        {
            notes[Id(p.Pid, p.CreateTime)] = new Note { Pid = p.Pid, Created = p.CreateTime, Exe = p.Name, Original = Topology.Hex(original), Applied = Topology.Hex(applied) };
            changed = true;
        }

        /// <summary>La règle qui vise ce programme demande maintenant ces cœurs.</summary>
        public void Aim(Note note, ulong applied)
        {
            if (note.AppliedMask == applied && !note.Protected) return;
            note.Applied = Topology.Hex(applied);
            note.Protected = false;
            changed = true;
        }

        public void Protect(Note note)
        {
            if (note.Protected) return;
            note.Protected = true;
            changed = true;
        }

        public void Remove(ProcInfo p) { changed |= notes.Remove(Id(p.Pid, p.CreateTime)); }

        /// <summary>Une règle vient d'être supprimée : le fichier ne doit plus parler de ses programmes déjà fermés, que Keep vient d'oublier.</summary>
        public void Rewrite()
        {
            changed = true;
            Save();
        }

        /// <summary>Oublie les programmes fermés. Le fichier s'allégera à la prochaine écriture : leurs numéros ne resserviront pas. Il part avec le dernier.</summary>
        public void Keep(IEnumerable<ProcInfo> open)
        {
            if (notes.Count == 0) return;
            var alive = new HashSet<string>(open.Select(p => Id(p.Pid, p.CreateTime)));
            foreach (string gone in notes.Keys.Where(k => !alive.Contains(k)).ToList()) notes.Remove(gone);
            changed |= notes.Count == 0;
        }

        /// <summary>Écrit ce qui a changé. En cas d'échec, LastError le dit et le passage suivant réessaie.</summary>
        public void Save()
        {
            if (loaded && !changed) return;
            Try(delegate
            {
                if (!loaded) Load(); // refusé au démarrage : ce qu'il contient est plus ancien, donc plus juste que ce qu'on a noté depuis
                var json = new JavaScriptSerializer();
                if (changed && notes.Count == 0) File.Delete(file);
                else if (changed) Disk.Write(file, "[" + string.Join(",\r\n", notes.Values.OrderBy(n => n.Exe, StringComparer.OrdinalIgnoreCase).Select(n => json.Serialize(n))) + "]");
                changed = false;
            });
        }
    }
}
