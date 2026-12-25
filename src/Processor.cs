using System;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace ProcessLight
{
    /// <summary>Le processeur de ce PC, tel que Windows le note à chaque démarrage. Lecture seule.</summary>
    public static class Processor
    {
        private const string Key = @"HARDWARE\DESCRIPTION\System\CentralProcessor\0";

        /// <summary>« AMD Ryzen 7 9800X3D », ou null si Windows ne le dit pas.</summary>
        public static string Name
        {
            get
            {
                try { using (RegistryKey key = Registry.LocalMachine.OpenSubKey(Key)) return key == null ? null : Clean(key.GetValue("ProcessorNameString") as string); }
                catch (Exception e) { if (!Disk.Refused(e)) throw; return null; }
            }
        }

        /// <summary>Retire ce que les fabricants ajoutent autour du modèle : marques déposées, « CPU », nombre de cœurs, fréquence, carte graphique intégrée.</summary>
        public static string Clean(string raw)
        {
            string name = Regex.Replace(raw ?? "", @"\((R|TM|C)\)|®|™", " ", RegexOptions.IgnoreCase);
            name = Regex.Replace(name, @"\s+(@.*|w/.*|with\s.*)$", "", RegexOptions.IgnoreCase);
            name = Regex.Replace(name, @"\b([\w-]+-Cores?( Processor)?|CPU|Processor)\b", " ", RegexOptions.IgnoreCase);
            name = Regex.Replace(name, @"\s+", " ").Trim();
            return name.Length == 0 ? null : name;
        }

        /// <summary>« 8 cœurs, 16 threads ».</summary>
        public static string Describe(Topology topology)
        {
            int cores = topology.Cores.Count, threads = Topology.CountBits(topology.All);
            return cores + (cores < 2 ? " cœur, " : " cœurs, ") + threads + (threads < 2 ? " thread" : " threads");
        }
    }
}
