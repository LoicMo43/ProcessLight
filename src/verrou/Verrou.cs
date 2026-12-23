using System;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;

[assembly: AssemblyTitle("ProcessLight, verrou des cœurs")]
[assembly: AssemblyProduct("ProcessLight")]
[assembly: AssemblyDescription("Lance un jeu sans qu'il puisse utiliser d'autres cœurs que ceux de sa règle")]

namespace ProcessLight.Lock
{
    /// <summary>
    /// Petit programme à part, appelé par un fichier de lancement : ProcessLight.Verrou.exe (masque) (programme) (arguments…).
    /// Il entre dans un groupe Windows (« job ») dont les cœurs sont limités, vérifie sur lui-même que la limite tient, démarre le jeu, puis se ferme.
    /// Le jeu naît dans ce groupe et ne peut pas en sortir. Il n'est ni ouvert, ni lu, ni modifié.
    /// Pour un launcher, le masque est suivi de « : » et du nom des groupes préparés par ProcessLight (src\LockGroups.cs), qui peut ainsi voir ce qui est dedans.
    /// </summary>
    public static class Program
    {
        /// <summary>Ajouté aux numéros d'erreur de Windows : les autres viennent de l'invite de commandes, qui n'a pas pu ouvrir ce programme. Proof.cs les relit.</summary>
        private const int Ours = 100000;
        /// <summary>Windows a accepté la limite, mais elle ne tient pas.</summary>
        private const int DoesNotHold = Ours;
        private const int InvalidParameter = Ours + 87, BasicLimitInformation = 2, AlreadyExists = 183;
        private const uint LimitAffinity = 0x10, NewProcessGroup = 0x200;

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

        [StructLayout(LayoutKind.Sequential)]
        private struct StartupInfo
        {
            public int Size;
            public IntPtr Reserved, Desktop, Title;
            public int X, Y, Width, Height, Columns, Rows, Fill, Flags;
            public short ShowWindow, Reserved2Size;
            public IntPtr Reserved2, Input, Output, Error;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct Started { public IntPtr Process, Thread; public int ProcessId, ThreadId; }

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)] private static extern IntPtr CreateJobObject(IntPtr security, string name);
        [DllImport("kernel32.dll", SetLastError = true)] private static extern bool SetInformationJobObject(IntPtr job, int what, ref BasicLimits limits, int size);
        [DllImport("kernel32.dll", SetLastError = true)] private static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);
        [DllImport("kernel32.dll")] private static extern IntPtr GetCurrentProcess();
        [DllImport("kernel32.dll", SetLastError = true)] private static extern bool SetProcessAffinityMask(IntPtr process, UIntPtr mask);
        [DllImport("kernel32.dll", SetLastError = true)] private static extern bool GetProcessAffinityMask(IntPtr process, out UIntPtr mask, out UIntPtr system);
        [DllImport("kernel32.dll")] private static extern IntPtr GetCommandLineW();
        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool CreateProcess(string program, StringBuilder line, IntPtr processSecurity, IntPtr threadSecurity, bool inherit, uint flags, IntPtr environment, string folder, ref StartupInfo info, out Started started);
        [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);

        /// <returns>0 si le jeu est démarré avec le verrou. Sinon le jeu n'est pas démarré, et c'est la raison : le fichier de lancement s'en charge alors sans verrou.</returns>
        public static int Main(string[] args)
        {
            try
            {
                if (args.Length < 2) return InvalidParameter;
                string[] cores = args[0].Split(':');
                int refusal = Enter(Convert.ToUInt64(cores[0], 16), cores.Length > 1 ? cores[1] : null);
                return refusal != 0 ? refusal : Launch(AfterTwoWords(Marshal.PtrToStringUni(GetCommandLineW())));
            }
            catch (Exception) { return InvalidParameter; } // seulement avant le démarrage du jeu : après lui, plus rien ne peut échouer
        }

        /// <summary>Entre dans un groupe limité à ces cœurs, puis essaie d'en sortir.</summary>
        /// <param name="group">Nom des groupes préparés par ProcessLight, ou null.</param>
        private static int Enter(ulong mask, string group)
        {
            for (int number = 1; ; number++)
            {
                // Le groupe existe tant qu'un programme est dedans : il survit à celui-ci, et disparaît avec le jeu.
                IntPtr job = CreateJobObject(IntPtr.Zero, group == null ? null : @"Local\" + group + "." + number);
                bool prepared = group != null && Marshal.GetLastWin32Error() == AlreadyExists;
                if (job == IntPtr.Zero) return LastError();
                var limits = new BasicLimits { Flags = LimitAffinity, Affinity = new UIntPtr(mask) };
                if (!prepared && !SetInformationJobObject(job, BasicLimitInformation, ref limits, Marshal.SizeOf(typeof(BasicLimits)))) return LastError();
                if (AssignProcessToJobObject(job, GetCurrentProcess())) break;
                // Déjà occupé, et on vient d'un autre groupe (celui de l'explorateur) : Windows refuse. Le suivant est peut-être vide.
                if (!prepared) return LastError();
                CloseHandle(job);
            }

            // On ne croit pas Windows sur parole : il répond « oui » à qui veut rouvrir tous les cœurs, c'est le masque relu qui compte.
            UIntPtr now, system;
            if (!GetProcessAffinityMask(GetCurrentProcess(), out now, out system)) return LastError();
            SetProcessAffinityMask(GetCurrentProcess(), system);
            if (!GetProcessAffinityMask(GetCurrentProcess(), out now, out system)) return LastError();
            return now.ToUInt64() == mask ? 0 : DoesNotHold;
        }

        /// <summary>Démarre le jeu comme le ferait « start /b » : même dossier, même environnement, mêmes sorties.</summary>
        private static int Launch(string line)
        {
            var info = new StartupInfo { Size = Marshal.SizeOf(typeof(StartupInfo)) };
            Started game;
            if (!CreateProcess(null, new StringBuilder(line), IntPtr.Zero, IntPtr.Zero, true, NewProcessGroup, IntPtr.Zero, null, ref info, out game)) return LastError();
            CloseHandle(game.Thread);
            CloseHandle(game.Process);
            return 0;
        }

        private static int LastError() { return Ours + Marshal.GetLastWin32Error(); }

        /// <summary>La ligne du jeu telle que Steam l'a écrite, guillemets compris : sans ce programme ni le masque.</summary>
        private static string AfterTwoWords(string line)
        {
            for (int word = 0; word < 2; word++)
            {
                bool quoted = false;
                int i = 0;
                for (line = line.TrimStart(); i < line.Length && (quoted || !char.IsWhiteSpace(line[i])); i++) if (line[i] == '"') quoted = !quoted;
                line = line.Substring(i);
            }
            return line.TrimStart();
        }
    }
}
