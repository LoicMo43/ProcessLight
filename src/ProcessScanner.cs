using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.InteropServices;

namespace ProcessLight
{
    public sealed class ProcInfo
    {
        public int Pid;
        public int ParentPid;
        public int SessionId;
        public string Name;
        public long CreateTime;
        public long CpuTime;
        /// <summary>Mémoire que lui seul utilise, en octets : la colonne « Mémoire » du gestionnaire des tâches.</summary>
        public long Memory;
        /// <summary>Octets lus et écrits depuis son démarrage : fichiers, mais aussi échanges avec d'autres programmes.</summary>
        public long Transferred;
        /// <summary>Programme qui l'a démarré, retenu même une fois fermé ; null si on ne l'a jamais vu (ProcessScanner.Link).</summary>
        public ProcInfo Parent;
        /// <summary>Ce parent est encore ouvert.</summary>
        public bool ParentOpen;
        /// <summary>Où se trouve son fichier (ProcessScanner.PathOf), ou null si Windows ne l'a pas dit.</summary>
        public string Path;
        /// <summary>Dossier de jeux où il est rangé, ou null (GameFolders.Find).</summary>
        public GamePlace Place;
        /// <summary>Son classement au dernier passage (Engine.Describe).</summary>
        public Kind Kind;
        /// <summary>Protégé seulement à cause de son dossier.</summary>
        public bool ByPlace;
        /// <summary>C'est un jeu : ProcessLight ne l'ouvre pas, quelle que soit la règle (Classification.Game).</summary>
        public bool Game;

        private string id;
        /// <summary>Le désigne sans confusion possible, même si Windows redonne son numéro (Originals.Id). Pid et CreateTime ne changent plus ensuite.</summary>
        public string Id { get { return id ?? (id = Originals.Id(Pid, CreateTime)); } }

        /// <summary>Le même programme au passage précédent : ce qu'on savait de lui et qui ne change pas est repris, sans le redemander ni le réécrire.</summary>
        internal void Resume(ProcInfo past)
        {
            Path = past.Path;
            id = past.Id;
        }
    }

    /// <summary>
    /// Liste les programmes ouverts en demandant un état global à Windows.
    /// Aucun processus n'est ouvert ici : ni jeu, ni anticheat, ni appli.
    /// </summary>
    public static class ProcessScanner
    {
        private const int SystemProcessInformation = 5;
        private const int StatusInfoLengthMismatch = unchecked((int)0xC0000004);

        [DllImport("ntdll.dll")]
        private static extern int NtQuerySystemInformation(int infoClass, IntPtr buffer, int length, out int needed);

        public static List<ProcInfo> Snapshot()
        {
            int size = 1 << 20;
            for (int attempt = 0; attempt < 8; attempt++)
            {
                IntPtr buffer = Marshal.AllocHGlobal(size);
                try
                {
                    int needed;
                    int status = NtQuerySystemInformation(SystemProcessInformation, buffer, size, out needed);
                    if (status == StatusInfoLengthMismatch)
                    {
                        size = Math.Max(size * 2, needed + (1 << 16));
                        continue;
                    }
                    if (status != 0) throw new Win32Exception("Windows a refusé la liste des programmes (0x" + status.ToString("X8") + ").");
                    return Parse(buffer);
                }
                finally { Marshal.FreeHGlobal(buffer); }
            }
            throw new InvalidOperationException("La liste des programmes change trop vite pour être lue.");
        }

        // Décalages de SYSTEM_PROCESS_INFORMATION en 64 bits (l'appli est compilée en x64 uniquement).
        private static List<ProcInfo> Parse(IntPtr buffer)
        {
            var list = new List<ProcInfo>(256);
            IntPtr entry = buffer;
            while (true)
            {
                int next = Marshal.ReadInt32(entry, 0);
                int nameBytes = (ushort)Marshal.ReadInt16(entry, 56);
                IntPtr namePtr = Marshal.ReadIntPtr(entry, 64);
                var p = new ProcInfo();
                p.Memory = Marshal.ReadInt64(entry, 8);
                p.CreateTime = Marshal.ReadInt64(entry, 32);
                p.CpuTime = Marshal.ReadInt64(entry, 40) + Marshal.ReadInt64(entry, 48);
                p.Pid = (int)Marshal.ReadInt64(entry, 80);
                p.ParentPid = (int)Marshal.ReadInt64(entry, 88);
                p.SessionId = Marshal.ReadInt32(entry, 100);
                p.Transferred = Marshal.ReadInt64(entry, 232) + Marshal.ReadInt64(entry, 240);
                p.Name = namePtr == IntPtr.Zero ? "" : Marshal.PtrToStringUni(namePtr, nameBytes / 2);
                if (p.Pid != 0) list.Add(p);
                if (next == 0) return list;
                entry = IntPtr.Add(entry, next);
            }
        }

        /// <summary>
        /// Demande à Windows où se trouve le fichier d'un programme ouvert, sans ouvrir ni ce programme, ni ce fichier.
        /// </summary>
        /// <returns>Un chemin comme \Device\HarddiskVolume3\Jeux\jeu.exe, ou null si Windows ne le donne pas.</returns>
        public static string PathOf(ProcInfo p)
        {
            const int SystemProcessIdInformation = 88, Size = 24, MaxBytes = 65534;
            IntPtr request = Marshal.AllocHGlobal(Size), text = IntPtr.Zero;
            try
            {
                for (int bytes = 512; ; bytes = MaxBytes) // presque tous les chemins tiennent dans le premier essai
                {
                    Marshal.FreeHGlobal(text);
                    text = IntPtr.Zero;
                    text = Marshal.AllocHGlobal(bytes);
                    Marshal.WriteInt64(request, 0, p.Pid);
                    Marshal.WriteInt64(request, 8, (long)bytes << 16); // longueur 0, place disponible
                    Marshal.WriteIntPtr(request, 16, text);
                    int needed, status = NtQuerySystemInformation(SystemProcessIdInformation, request, Size, out needed);
                    if (status == StatusInfoLengthMismatch && bytes < MaxBytes) continue;
                    // Windows remet parfois ce pointeur à zéro : c'est « text » qu'il faut libérer, pas ce qu'on relit ici.
                    if (status != 0 || Marshal.ReadIntPtr(request, 16) == IntPtr.Zero) return null;
                    string path = Marshal.PtrToStringUni(text, Math.Min(bytes, (ushort)Marshal.ReadInt16(request, 8)) / 2);
                    // Un autre nom : ce programme s'est fermé et son numéro a déjà resservi.
                    return path.EndsWith("\\" + p.Name, StringComparison.OrdinalIgnoreCase) ? path : null;
                }
            }
            finally { Marshal.FreeHGlobal(text); Marshal.FreeHGlobal(request); }
        }

        /// <summary>
        /// Relie chaque programme à celui qui l'a démarré. Un parent vu au passage précédent puis fermé est retenu
        /// tant que ses enfants tournent : un jeu reste un jeu quand son launcher se ferme.
        /// </summary>
        public static void Link(List<ProcInfo> now, List<ProcInfo> before)
        {
            Dictionary<int, ProcInfo> open = ByPid(now), past = ByPid(before);
            foreach (ProcInfo p in now)
            {
                ProcInfo found;
                if (past.TryGetValue(p.Pid, out found) && found.CreateTime == p.CreateTime) p.Resume(found);
                // Un parent plus récent que l'enfant est un numéro de processus réutilisé, pas un vrai parent.
                p.ParentOpen = open.TryGetValue(p.ParentPid, out found) && found.CreateTime <= p.CreateTime;
                if (p.ParentOpen) p.Parent = found;
                else if (past.TryGetValue(p.Pid, out found) && found.CreateTime == p.CreateTime) p.Parent = found.Parent; // déjà relié
                else if (past.TryGetValue(p.ParentPid, out found) && found.CreateTime <= p.CreateTime) p.Parent = found; // fermé entre les deux passages
            }
        }

        private static Dictionary<int, ProcInfo> ByPid(List<ProcInfo> list)
        {
            var byPid = new Dictionary<int, ProcInfo>();
            foreach (ProcInfo p in list) byPid[p.Pid] = p;
            return byPid;
        }

        /// <summary>Temps occupé et temps total de chaque thread du processeur depuis le démarrage, en unités de 100 ns.</summary>
        public static void CpuTimes(out long[] busy, out long[] total)
        {
            const int SystemProcessorPerformanceInformation = 8, Size = 48;
            int count = Environment.ProcessorCount, needed;
            busy = new long[count]; total = new long[count];
            IntPtr buffer = Marshal.AllocHGlobal(count * Size);
            try
            {
                if (NtQuerySystemInformation(SystemProcessorPerformanceInformation, buffer, count * Size, out needed) != 0) return;
                for (int i = 0; i < count; i++)
                {
                    long idle = Marshal.ReadInt64(buffer, i * Size), kernel = Marshal.ReadInt64(buffer, i * Size + 8), user = Marshal.ReadInt64(buffer, i * Size + 16);
                    total[i] = kernel + user; // le temps noyau compte déjà l'inactivité
                    busy[i] = total[i] - idle;
                }
            }
            finally { Marshal.FreeHGlobal(buffer); }
        }

        // ---- Fenêtres visibles : sert seulement à savoir quels programmes montrer en premier ----

        private delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr param);

        [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr param);
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
        [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr hwnd, uint cmd);
        [DllImport("user32.dll")] private static extern int GetWindowThreadProcessId(IntPtr hwnd, out int pid);
        [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static extern IntPtr GetWindowLongPtr(IntPtr hwnd, int index);
        [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr hwnd, int attribute, out int value, int size);

        public static HashSet<int> PidsWithWindow()
        {
            var pids = new HashSet<int>();
            EnumWindowsProc callback = delegate(IntPtr hwnd, IntPtr param)
            {
                const uint GW_OWNER = 4;
                const int GWL_EXSTYLE = -20;
                const long WS_EX_TOOLWINDOW = 0x80;
                const int DWMWA_CLOAKED = 14;

                if (!IsWindowVisible(hwnd) || GetWindow(hwnd, GW_OWNER) != IntPtr.Zero) return true;
                if ((GetWindowLongPtr(hwnd, GWL_EXSTYLE).ToInt64() & WS_EX_TOOLWINDOW) != 0) return true;
                int cloaked;
                if (DwmGetWindowAttribute(hwnd, DWMWA_CLOAKED, out cloaked, 4) == 0 && cloaked != 0) return true;
                int pid;
                GetWindowThreadProcessId(hwnd, out pid);
                if (pid != 0) pids.Add(pid);
                return true;
            };
            EnumWindows(callback, IntPtr.Zero);
            GC.KeepAlive(callback);
            return pids;
        }
    }
}
