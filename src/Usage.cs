using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;

namespace ProcessLight
{
    /// <summary>Ce que consomme un processus, ou un programme avec tous ses processus réunis. Null : pas encore connu.</summary>
    public sealed class Consumption
    {
        public string Exe;
        /// <summary>Numéro du processus ; 0 pour un programme entier.</summary>
        public int Pid;
        /// <summary>En % de tout le processeur.</summary>
        public double? Cpu;
        /// <summary>Mémoire que lui seul utilise, en octets.</summary>
        public long Memory;
        /// <summary>Octets lus et écrits par seconde. Windows ne dit pas aux programmes ordinaires quelle part passe vraiment par le disque.</summary>
        public double? Transfer;
        /// <summary>Moteur de carte graphique qu'il occupe le plus, en %.</summary>
        public double? Gpu;
        /// <summary>Nom de ce moteur, ou null s'il ne se sert d'aucune carte.</summary>
        public string Engine;
        /// <summary>Les processus de ce programme ; null pour un processus.</summary>
        public List<Consumption> Processes;
    }

    /// <summary>Une mesure de tout le PC.</summary>
    public sealed class UsageReading
    {
        public List<Consumption> Programs;
        /// <summary>Nombre de processus ouverts.</summary>
        public int Count;
        /// <summary>Mémoire occupée, en %.</summary>
        public double Memory;
        /// <summary>Mémoire installée, en octets.</summary>
        public long Installed;
        public double? Transfer, Gpu, Disk, Network;
        public string GpuProblem;
    }

    /// <summary>
    /// Mesure ce que consomme chaque programme, seulement quand la page « Processus » est sous les yeux.
    /// Tout vient de la liste globale et des compteurs de Windows : aucun programme n'est ouvert, ni jeu, ni anticheat.
    /// </summary>
    public sealed class Usage
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct MemoryStatus { public uint Length, Load; public ulong Total, Free, PageTotal, PageFree, VirtualTotal, VirtualFree, Extended; }
        [DllImport("kernel32.dll", SetLastError = true)] private static extern bool GlobalMemoryStatusEx(ref MemoryStatus status);

        private Counters counters;
        private Dictionary<string, ProcInfo> before;
        private long beforeAt;

        /// <summary>La page est affichée : c'est elle qui le dit.</summary>
        public volatile bool Wanted;

        /// <summary>Dernière mesure, ou null.</summary>
        public UsageReading Last { get; internal set; }

        /// <param name="open">Les programmes ouverts, tels que Windows vient de les donner.</param>
        /// <param name="at">Quand il les a donnés (Stopwatch.GetTimestamp).</param>
        public void Measure(List<ProcInfo> open, long at)
        {
            if (before != null && at <= beforeAt) return; // la même liste : rien de neuf à en tirer
            counters = counters ?? new Counters();
            counters.Collect();
            var reading = Read(open, before, (at - beforeAt) * 1e7 / Stopwatch.Frequency, counters.Gpu, Environment.ProcessorCount);
            var memory = new MemoryStatus { Length = (uint)Marshal.SizeOf(typeof(MemoryStatus)) };
            if (!GlobalMemoryStatusEx(ref memory)) throw new Win32Exception();
            reading.Memory = memory.Load;
            reading.Installed = (long)memory.Total;
            reading.Disk = counters.Disk;
            reading.Network = counters.Network;
            reading.GpuProblem = counters.GpuProblem;
            before = open.ToDictionary(Id);
            beforeAt = at;
            Last = reading;
        }

        /// <summary>La page n'est plus affichée : plus rien n'est mesuré, et la prochaine mesure repartira de zéro.</summary>
        public void Stop()
        {
            if (counters != null) counters.Dispose();
            counters = null;
            before = null;
            Last = null;
        }

        /// <param name="before">Les processus de la mesure précédente, ou null.</param>
        /// <param name="elapsed">Temps écoulé depuis, en unités de 100 ns.</param>
        /// <param name="gpu">Null si Windows ne le donne pas.</param>
        public static UsageReading Read(List<ProcInfo> open, Dictionary<string, ProcInfo> before, double elapsed, List<GpuShare> gpu, int threads)
        {
            ILookup<int, GpuShare> shares = gpu == null ? null : gpu.ToLookup(s => s.Pid);
            var programs = new List<Consumption>();
            foreach (IGrouping<string, ProcInfo> group in open.GroupBy(p => p.Name, StringComparer.OrdinalIgnoreCase))
            {
                var processes = new List<Consumption>();
                foreach (ProcInfo p in group)
                {
                    var c = new Consumption { Exe = p.Name, Pid = p.Pid, Memory = p.Memory };
                    if (before != null)
                    {
                        ProcInfo past;
                        // Absent de la mesure précédente : il s'est ouvert depuis, tout ce qu'il a consommé date donc d'après.
                        if (!before.TryGetValue(Id(p), out past)) past = new ProcInfo();
                        c.Cpu = Math.Min(100, Math.Max(0, p.CpuTime - past.CpuTime) * 100.0 / elapsed / threads);
                        c.Transfer = Math.Max(0, p.Transferred - past.Transferred) * 1e7 / elapsed;
                    }
                    if (shares != null) Busiest(shares[p.Pid], c);
                    processes.Add(c);
                }
                var program = new Consumption { Exe = processes[0].Exe, Processes = processes, Memory = processes.Sum(c => c.Memory) };
                if (before != null) { program.Cpu = Math.Min(100, processes.Sum(c => c.Cpu.Value)); program.Transfer = processes.Sum(c => c.Transfer.Value); }
                if (shares != null) Busiest(group.SelectMany(p => shares[p.Pid]), program);
                programs.Add(program);
            }
            var reading = new UsageReading { Programs = programs, Count = open.Count };
            if (before != null) reading.Transfer = programs.Sum(p => p.Transfer.Value);
            if (gpu != null) { var all = new Consumption(); Busiest(gpu, all); reading.Gpu = all.Gpu; }
            return reading;
        }

        /// <summary>
        /// Le moteur le plus occupé : une carte encode une vidéo et dessine un jeu en même temps, additionner ces deux charges n'aurait pas de sens.
        /// Plusieurs processus sur le même moteur s'ajoutent, eux.
        /// </summary>
        private static void Busiest(IEnumerable<GpuShare> shares, Consumption c)
        {
            c.Gpu = 0;
            var top = shares.GroupBy(s => new { s.Gpu, s.Engine }).Select(g => new { First = g.First(), Percent = Math.Round(Math.Min(100, g.Sum(s => s.Percent)), 1) })
                // Au repos, toujours le même : la 3D de la première carte.
                .OrderByDescending(e => e.Percent).ThenBy(e => e.First.Gpu).ThenBy(e => e.First.Type == "3D" ? 0 : 1).ThenBy(e => e.First.Engine).FirstOrDefault();
            if (top == null) return;
            c.Gpu = top.Percent;
            c.Engine = top.First.Name;
        }

        private static string Id(ProcInfo p) { return Originals.Id(p.Pid, p.CreateTime); }
    }
}
