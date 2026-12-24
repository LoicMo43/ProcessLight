using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace ProcessLight
{
    /// <summary>Part d'un moteur de carte graphique (3D, encodage vidéo…) occupée par un processus.</summary>
    public sealed class GpuShare
    {
        public int Pid;
        /// <summary>Numéro de la carte, dans l'ordre de Windows, comme dans le gestionnaire des tâches.</summary>
        public int Gpu;
        public int Engine;
        /// <summary>« 3D », « Video Encode »…</summary>
        public string Type;
        public double Percent;
        public string Name { get { return "GPU " + Gpu + " - " + Type; } }
    }

    /// <summary>
    /// Compteurs que Windows tient lui-même pour tout le PC. Aucun programme n'est ouvert, et il n'y a pas besoin de droits administrateur.
    /// Chaque valeur est une moyenne entre deux appels à Collect : rien n'est connu au premier.
    /// </summary>
    public sealed class Counters : IDisposable
    {
        private const uint MoreData = 0x800007D2, FormatDouble = 0x200;
        private const int ItemSize = 24; // PDH_FMT_COUNTERVALUE_ITEM en 64 bits
        private const string GpuRefused = "Windows ne donne pas la charge de la carte graphique";

        [DllImport("pdh.dll", CharSet = CharSet.Unicode)] private static extern uint PdhOpenQuery(string source, IntPtr user, out IntPtr query);
        [DllImport("pdh.dll", CharSet = CharSet.Unicode)] private static extern uint PdhAddEnglishCounter(IntPtr query, string path, IntPtr user, out IntPtr counter);
        [DllImport("pdh.dll")] private static extern uint PdhCollectQueryData(IntPtr query);
        [DllImport("pdh.dll", CharSet = CharSet.Unicode)] private static extern uint PdhGetFormattedCounterArray(IntPtr counter, uint format, ref uint size, ref uint count, IntPtr items);
        [DllImport("pdh.dll")] private static extern uint PdhCloseQuery(IntPtr query);

        [StructLayout(LayoutKind.Sequential)] private struct Adapter { public uint Handle, LuidLow; public int LuidHigh; public uint Sources; public int Precise; }
        [StructLayout(LayoutKind.Sequential)] private struct AdapterList { public uint Count; public IntPtr Items; }
        [StructLayout(LayoutKind.Sequential)] private struct AdapterQuestion { public uint Handle; public int Type; public IntPtr Data; public uint Size; }
        [DllImport("gdi32.dll")] private static extern int D3DKMTEnumAdapters2(ref AdapterList list);
        [DllImport("gdi32.dll")] private static extern int D3DKMTQueryAdapterInfo(ref AdapterQuestion question);
        [DllImport("gdi32.dll")] private static extern int D3DKMTCloseAdapter(ref uint handle);

        private static readonly Regex GpuName = new Regex(@"^pid_(\d+)_luid_(0x[0-9A-F]+_0x[0-9A-F]+)_phys_\d+_eng_(\d+)_engtype_(.*)$", RegexOptions.IgnoreCase);

        /// <summary>Ce que dit le nom d'un compteur de carte graphique ; null s'il ne suit pas la forme attendue.</summary>
        private sealed class EngineName { public int Pid, Engine; public string Card, Type; }

        private IntPtr query, gpu, disk, network;
        /// <summary>Noms déjà lus à la mesure précédente. Il y en a des centaines, presque toujours les mêmes d'une seconde à l'autre.</summary>
        private Dictionary<string, EngineName> names = new Dictionary<string, EngineName>();
        /// <summary>Place qu'a demandée chaque compteur la dernière fois.</summary>
        private readonly Dictionary<IntPtr, uint> sizes = new Dictionary<IntPtr, uint>();
        /// <summary>Numéro de chaque carte graphique, par identifiant ; -1 pour celles qui n'existent que dans Windows.</summary>
        private Dictionary<string, int> cards = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        /// <summary>Qui occupe quel moteur des cartes graphiques ; null si Windows ne le dit pas.</summary>
        public List<GpuShare> Gpu { get; private set; }
        /// <summary>Temps d'activité du disque le plus occupé, en %, ou null.</summary>
        public double? Disk { get; private set; }
        /// <summary>Octets par seconde, dans les deux sens, sur la carte réseau la plus occupée, ou null. Les ajouter compterait deux fois ce qui passe par un VPN.</summary>
        public double? Network { get; private set; }
        /// <summary>Pourquoi la carte graphique reste sans valeur, ou null.</summary>
        public string GpuProblem { get; private set; }

        public Counters()
        {
            uint refused = PdhOpenQuery(null, IntPtr.Zero, out query);
            if (refused != 0) { query = IntPtr.Zero; GpuProblem = GpuRefused + " (0x" + refused.ToString("X8") + ")"; return; }
            refused = PdhAddEnglishCounter(query, @"\GPU Engine(*)\Utilization Percentage", IntPtr.Zero, out gpu);
            if (refused != 0) { gpu = IntPtr.Zero; GpuProblem = GpuRefused + " (0x" + refused.ToString("X8") + ")"; }
            else NumberCards();
            if (PdhAddEnglishCounter(query, @"\PhysicalDisk(*)\% Idle Time", IntPtr.Zero, out disk) != 0) disk = IntPtr.Zero;
            if (PdhAddEnglishCounter(query, @"\Network Interface(*)\Bytes Total/sec", IntPtr.Zero, out network) != 0) network = IntPtr.Zero;
        }

        public void Collect()
        {
            Gpu = null;
            Disk = Network = null;
            if (query == IntPtr.Zero || PdhCollectQueryData(query) != 0) return;

            List<KeyValuePair<string, double>> idle = Read(disk), bytes = Read(network);
            if (idle != null) idle.RemoveAll(d => d.Key == "_Total"); // une moyenne : elle cacherait un disque à fond à côté d'un autre au repos
            if (idle != null && idle.Count > 0) Disk = Math.Max(0, Math.Min(100, 100 - idle.Min(d => d.Value)));
            if (bytes != null && bytes.Count > 0) Network = bytes.Max(n => n.Value);

            List<KeyValuePair<string, double>> engines = Read(gpu);
            if (engines == null || !cards.Values.Any(n => n >= 0)) return;
            var shares = new List<GpuShare>(engines.Count);
            var current = new Dictionary<string, EngineName>(engines.Count); // ceux des programmes fermés ne sont pas repris
            bool counted = false;
            foreach (KeyValuePair<string, double> engine in engines)
            {
                EngineName name;
                if (!names.TryGetValue(engine.Key, out name)) name = NameOf(engine.Key);
                current[engine.Key] = name;
                if (name == null) continue;
                int number;
                if (!cards.TryGetValue(name.Card, out number))
                {
                    if (!counted) NumberCards(); // branchée ou relancée depuis
                    counted = true;
                    if (!cards.TryGetValue(name.Card, out number)) cards[name.Card] = number = -1;
                }
                if (number < 0) continue;
                shares.Add(new GpuShare { Pid = name.Pid, Gpu = number, Engine = name.Engine, Type = name.Type, Percent = engine.Value });
            }
            names = current;
            Gpu = shares;
        }

        private static EngineName NameOf(string counter)
        {
            Match name = GpuName.Match(counter);
            return name.Success ? new EngineName { Pid = int.Parse(name.Groups[1].Value), Card = name.Groups[2].Value, Engine = int.Parse(name.Groups[3].Value), Type = TypeOf(name.Groups[4].Value) } : null;
        }

        /// <summary>« VideoEncode » devient « Video Encode », comme dans le gestionnaire des tâches.</summary>
        public static string TypeOf(string name) { return Regex.Replace(name.Replace('_', ' '), "(?<=[a-z])(?=[A-Z])", " ").Trim(); }

        /// <returns>Null si Windows n'a pas de valeur à donner.</returns>
        private List<KeyValuePair<string, double>> Read(IntPtr counter)
        {
            if (counter == IntPtr.Zero) return null;
            uint size, count = 0, answer;
            // Demander d'abord la place nécessaire ferait tout calculer deux fois à Windows : on part de celle de la dernière fois.
            if (!sizes.TryGetValue(counter, out size)) size = 4096;
            IntPtr items = Marshal.AllocHGlobal((int)size);
            try
            {
                while ((answer = PdhGetFormattedCounterArray(counter, FormatDouble, ref size, ref count, items)) == MoreData)
                {
                    size += size / 4; // de quoi en ouvrir quelques-uns de plus d'ici la prochaine mesure
                    sizes[counter] = size;
                    items = Marshal.ReAllocHGlobal(items, (IntPtr)(long)size);
                }
                if (answer != 0 || count == 0) return null;
                var values = new List<KeyValuePair<string, double>>((int)count);
                for (int i = 0; i < count; i++)
                {
                    IntPtr item = IntPtr.Add(items, i * ItemSize);
                    if ((uint)Marshal.ReadInt32(item, 8) > 1) continue; // ni « valide » ni « nouvelle » : trop récent pour avoir une valeur
                    values.Add(new KeyValuePair<string, double>(Marshal.PtrToStringUni(Marshal.ReadIntPtr(item)), BitConverter.Int64BitsToDouble(Marshal.ReadInt64(item, 16))));
                }
                return values;
            }
            finally { Marshal.FreeHGlobal(items); }
        }

        /// <summary>Numérote les cartes graphiques dans l'ordre de Windows, sans les écrans virtuels ni le rendu par le processeur.</summary>
        private void NumberCards()
        {
            const int Max = 64, AdapterType = 15, Renders = 1, Software = 4;
            cards = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            int size = Marshal.SizeOf(typeof(Adapter)), next = 0;
            var list = new AdapterList { Count = Max, Items = Marshal.AllocHGlobal(Max * size) };
            IntPtr answer = Marshal.AllocHGlobal(4);
            try
            {
                int refused = D3DKMTEnumAdapters2(ref list);
                if (refused != 0) { GpuProblem = GpuRefused + " (0x" + refused.ToString("X8") + ")"; return; }
                for (int i = 0; i < list.Count; i++)
                {
                    var adapter = (Adapter)Marshal.PtrToStructure(IntPtr.Add(list.Items, i * size), typeof(Adapter));
                    var question = new AdapterQuestion { Handle = adapter.Handle, Type = AdapterType, Data = answer, Size = 4 };
                    int kind = D3DKMTQueryAdapterInfo(ref question) == 0 ? Marshal.ReadInt32(answer) : 0;
                    D3DKMTCloseAdapter(ref adapter.Handle);
                    bool real = (kind & Renders) != 0 && (kind & Software) == 0;
                    cards["0x" + adapter.LuidHigh.ToString("X8", CultureInfo.InvariantCulture) + "_0x" + adapter.LuidLow.ToString("X8", CultureInfo.InvariantCulture)] = real ? next++ : -1;
                }
                GpuProblem = next > 0 ? null : "Windows n'annonce aucune carte graphique";
            }
            finally { Marshal.FreeHGlobal(answer); Marshal.FreeHGlobal(list.Items); }
        }

        public void Dispose()
        {
            if (query != IntPtr.Zero) PdhCloseQuery(query);
            query = gpu = disk = network = IntPtr.Zero;
        }
    }
}
