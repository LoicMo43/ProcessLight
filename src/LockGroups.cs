using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace ProcessLight
{
    /// <summary>
    /// Groupes Windows (« jobs ») préparés pour les launchers verrouillés. Le programme de src\verrou y entre avant d'ouvrir le launcher,
    /// et ProcessLight n'en garde qu'un droit de lecture : la liste de ce qui est dedans. C'est la preuve du verrou, et aucun programme n'est ouvert pour l'obtenir.
    /// </summary>
    public sealed class LockGroups : IDisposable
    {
        /// <summary>
        /// Groupes vides gardés d'avance. Un programme ouvert depuis le Bureau est déjà dans un groupe de l'explorateur :
        /// Windows ne le laisse alors entrer que dans un groupe encore vide.
        /// </summary>
        private const int Spare = 2;
        private const int BasicLimitInformation = 2, BasicProcessIdList = 3, MoreData = 234, AlreadyExists = 183;
        private const uint LimitAffinity = 0x10, QueryOnly = 0x4;

        [StructLayout(LayoutKind.Sequential)]
        private struct BasicLimits
        {
            public long ProcessTime, JobTime;
            public uint Flags;
            public UIntPtr MinimumWorkingSet, MaximumWorkingSet;
            public uint ActiveProcesses;
            public UIntPtr Affinity;
            public uint PriorityClass, SchedulingClass;
        }

        private sealed class JobHandle : SafeHandleZeroOrMinusOneIsInvalid
        {
            private JobHandle() : base(true) { }
            protected override bool ReleaseHandle() { return CloseHandle(handle); }
        }

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)] private static extern JobHandle CreateJobObject(IntPtr security, string name);
        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)] private static extern JobHandle OpenJobObject(uint access, bool inherit, string name);
        [DllImport("kernel32.dll", SetLastError = true)] private static extern bool SetInformationJobObject(JobHandle job, int what, ref BasicLimits limits, int size);
        [DllImport("kernel32.dll", SetLastError = true)] private static extern bool QueryInformationJobObject(JobHandle job, int what, out BasicLimits limits, int size, IntPtr written);
        [DllImport("kernel32.dll", SetLastError = true)] private static extern bool QueryInformationJobObject(JobHandle job, int what, IntPtr buffer, int size, IntPtr written);
        [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);

        private sealed class Series
        {
            public readonly List<JobHandle> Jobs = new List<JobHandle>();
            /// <summary>Un launcher ouvert avant a pu être verrouillé sans qu'on puisse le voir.</summary>
            public readonly long Since = DateTime.UtcNow.ToFileTimeUtc();
        }

        private readonly Func<ulong, string> nameOf;
        private readonly Dictionary<ulong, Series> groups = new Dictionary<ulong, Series>();
        private Dictionary<int, ulong> members = new Dictionary<int, ulong>();

        /// <summary>Pourquoi Windows refuse de préparer ou de relire un groupe, ou null.</summary>
        public string LastError { get; private set; }

        /// <param name="nameOf">Nom des groupes de ces cœurs, le même que dans les fichiers de lancement (RuleStore.LockGroup).</param>
        public LockGroups(Func<ulong, string> nameOf) { this.nameOf = nameOf; }

        /// <summary>Cœurs auxquels ce programme est tenu par un verrou, constatés au dernier passage ; 0 si aucun verrou n'a été constaté.</summary>
        public ulong MaskOf(ProcInfo p) { ulong mask; return members.TryGetValue(p.Pid, out mask) ? mask : 0; }

        /// <summary>Un verrou posé sur ces cœurs avant cette date a pu nous échapper.</summary>
        public long Since(ulong mask) { Series s; return groups.TryGetValue(mask, out s) ? s.Since : long.MaxValue; }

        /// <summary>Relit qui est dans chaque groupe, et prépare ceux qui manquent.</summary>
        /// <param name="wanted">Cœurs que les règles demandent de verrouiller.</param>
        public void Refresh(ICollection<ulong> wanted)
        {
            LastError = null;
            members = new Dictionary<int, ulong>();
            foreach (ulong mask in wanted) if (!groups.ContainsKey(mask)) groups[mask] = new Series();
            foreach (var g in groups.ToList())
            {
                int empty = g.Value.Jobs.Count(job => IsEmpty(job, g.Key));
                // Un groupe qu'on découvre peut déjà être occupé : le verrou l'a créé lui-même, faute de place dans les nôtres.
                if (wanted.Contains(g.Key)) while (empty < Spare && LastError == null) { if (Prepare(g.Key, g.Value) && IsEmpty(g.Value.Jobs.Last(), g.Key)) empty++; }
                else if (empty == g.Value.Jobs.Count) // plus de règle, et plus personne dedans
                {
                    Close(g.Value);
                    groups.Remove(g.Key);
                }
            }
        }

        /// <summary>Relit ce groupe, et retient les programmes qui y sont.</summary>
        private bool IsEmpty(JobHandle job, ulong mask)
        {
            List<int> inside = Inside(job, mask);
            foreach (int pid in inside) members[pid] = mask;
            return inside.Count == 0;
        }

        private bool Prepare(ulong mask, Series series)
        {
            string name = @"Local\" + nameOf(mask) + "." + (series.Jobs.Count + 1);
            using (JobHandle full = CreateJobObject(IntPtr.Zero, name))
            {
                bool exists = Marshal.GetLastWin32Error() == AlreadyExists; // créé à l'instant par le verrou lui-même : ses limites sont les siennes
                if (full.IsInvalid) { Refused(); return false; }
                var limits = new BasicLimits { Flags = LimitAffinity, Affinity = new UIntPtr(mask) };
                if (!exists && !SetInformationJobObject(full, BasicLimitInformation, ref limits, Marshal.SizeOf(typeof(BasicLimits)))) { Refused(); return false; }
                // Celui qu'on garde ne permet ni de changer le groupe, ni de fermer ce qu'il contient.
                JobHandle kept = OpenJobObject(QueryOnly, false, name);
                if (kept.IsInvalid) { Refused(); return false; }
                series.Jobs.Add(kept);
                return true;
            }
        }

        /// <summary>Numéros des programmes de ce groupe. Vide aussi si sa limite n'est pas celle attendue : il ne prouverait rien.</summary>
        private List<int> Inside(JobHandle job, ulong mask)
        {
            var found = new List<int>();
            BasicLimits limits;
            if (!QueryInformationJobObject(job, BasicLimitInformation, out limits, Marshal.SizeOf(typeof(BasicLimits)), IntPtr.Zero)) { Refused(); return found; }
            if ((limits.Flags & LimitAffinity) == 0 || limits.Affinity.ToUInt64() != mask) return found;
            for (int room = 64; ; room *= 4)
            {
                int size = 8 + 8 * room; // deux nombres de 32 bits, puis un numéro de 64 bits par programme
                IntPtr buffer = Marshal.AllocHGlobal(size);
                try
                {
                    if (QueryInformationJobObject(job, BasicProcessIdList, buffer, size, IntPtr.Zero))
                    {
                        int count = Marshal.ReadInt32(buffer, 4);
                        for (int i = 0; i < count; i++) found.Add((int)Marshal.ReadInt64(buffer, 8 + 8 * i));
                        return found;
                    }
                    if (Marshal.GetLastWin32Error() != MoreData) { Refused(); return found; }
                }
                finally { Marshal.FreeHGlobal(buffer); }
            }
        }

        private void Refused() { LastError = new Win32Exception(Marshal.GetLastWin32Error()).Message; }

        private static void Close(Series series) { foreach (JobHandle job in series.Jobs) job.Dispose(); }

        /// <summary>Ne libère rien de ce qui est verrouillé : un groupe dure tant qu'un programme est dedans. Mais on ne peut plus le relire.</summary>
        public void Dispose()
        {
            foreach (Series s in groups.Values) Close(s);
            groups.Clear();
            members.Clear();
        }
    }
}
