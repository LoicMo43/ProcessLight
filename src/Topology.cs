using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;

namespace ProcessLight
{
    /// <summary>Cœurs du processeur et masques d'affinité correspondants.</summary>
    public sealed class Topology
    {
        /// <summary>Un masque par cœur physique ; chaque bit est un thread.</summary>
        public readonly IList<ulong> Cores;
        public readonly ulong All;

        public Topology(IEnumerable<ulong> cores)
        {
            Cores = cores.Where(c => c != 0).OrderBy(c => LowestBit(c)).ToList().AsReadOnly();
            if (Cores.Count == 0) throw new ArgumentException("Aucun cœur détecté.");
            ulong all = 0;
            foreach (ulong c in Cores) all |= c;
            All = all;
        }

        public bool HasSmt { get { return Cores.Any(c => CountBits(c) > 1); } }
        public ulong WithoutCore0 { get { return Cores.Count > 1 ? All & ~Cores[0] : All; } }

        /// <summary>Garde le premier thread de chaque cœur.</summary>
        public ulong WithoutSmt
        {
            get { ulong m = 0; foreach (ulong c in Cores) m |= LowestBit(c); return m; }
        }

        public ulong WithoutSmtNorCore0 { get { return Cores.Count > 1 ? WithoutSmt & WithoutCore0 : WithoutSmt; } }

        /// <summary>Retire les cœurs qui n'existent pas ici. Un masque vide redevient « tous les cœurs ».</summary>
        public ulong Clamp(ulong mask)
        {
            ulong m = mask & All;
            return m == 0 ? All : m;
        }

        /// <summary>Le même choix (« Sans cœur 0 »…) fait sur un autre processeur ; null si ces cœurs n'ont pas d'équivalent ici.</summary>
        public ulong? Translate(ulong mask, Topology from)
        {
            if (from.Cores.SequenceEqual(Cores)) return mask;
            if (mask == from.All) return All;
            if (mask == from.WithoutCore0) return WithoutCore0;
            if (mask == from.WithoutSmt) return WithoutSmt;
            if (mask == from.WithoutSmtNorCore0) return WithoutSmtNorCore0;
            return null;
        }

        public string Describe(ulong mask)
        {
            ulong m = Clamp(mask);
            if (m == All) return "Tous les cœurs";
            if (Cores.Count > 1 && m == WithoutCore0) return "Sans cœur 0";
            if (HasSmt && m == WithoutSmt) return "Sans SMT";
            if (HasSmt && Cores.Count > 1 && m == WithoutSmtNorCore0) return "Sans SMT ni cœur 0";
            return CountBits(m) + " threads sur " + CountBits(All);
        }

        /// <summary>Numéros des threads : « 2 à 15 », « 14 et 15 », « 0, 2, 4 et 6 ».</summary>
        public static string List(ulong mask)
        {
            var parts = new List<string>();
            for (int i = 0; i < 64; i++)
            {
                if ((mask >> i & 1) == 0) continue;
                int end = i;
                while (end < 63 && (mask >> (end + 1) & 1) != 0) end++;
                if (end - i >= 2) parts.Add(i + " à " + end);
                else for (int n = i; n <= end; n++) parts.Add(n.ToString());
                i = end;
            }
            if (parts.Count < 2) return string.Concat(parts);
            return string.Join(", ", parts.Take(parts.Count - 1)) + " et " + parts[parts.Count - 1];
        }

        /// <summary>Un masque tel qu'il est rangé dans les fichiers ; 0 si le texte n'en est pas un.</summary>
        public static ulong FromHex(string text)
        {
            ulong mask;
            return ulong.TryParse(text, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out mask) ? mask : 0;
        }

        public static string Hex(ulong mask) { return mask.ToString("X", CultureInfo.InvariantCulture); }

        public static ulong LowestBit(ulong v) { return v & (~v + 1); }
        public static int CountBits(ulong v) { int n = 0; while (v != 0) { v &= v - 1; n++; } return n; }
        public static int BitIndex(ulong bit) { int n = 0; while (bit > 1) { bit >>= 1; n++; } return n; }

        // ---- Détection ----

        [StructLayout(LayoutKind.Sequential)]
        private struct LogicalProcessorInfo
        {
            public UIntPtr Mask;
            public int Relationship;
            public int Padding;
            public ulong Data1;
            public ulong Data2;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetLogicalProcessorInformation(IntPtr buffer, ref int length);

        public static Topology Detect()
        {
            int length = 0;
            GetLogicalProcessorInformation(IntPtr.Zero, ref length);
            if (length == 0) throw new Win32Exception(Marshal.GetLastWin32Error());
            IntPtr buffer = Marshal.AllocHGlobal(length);
            try
            {
                if (!GetLogicalProcessorInformation(buffer, ref length)) throw new Win32Exception(Marshal.GetLastWin32Error());
                int size = Marshal.SizeOf(typeof(LogicalProcessorInfo));
                var cores = new List<ulong>();
                for (int offset = 0; offset + size <= length; offset += size)
                {
                    var info = (LogicalProcessorInfo)Marshal.PtrToStructure(IntPtr.Add(buffer, offset), typeof(LogicalProcessorInfo));
                    if (info.Relationship == 0) cores.Add(info.Mask.ToUInt64());
                }
                return new Topology(cores);
            }
            finally { Marshal.FreeHGlobal(buffer); }
        }
    }
}
