using System;
using System.Runtime.InteropServices;

namespace ProcessLight
{
    public enum ApplyResult
    {
        /// <summary>Relu dans Windows : le programme a bien ces cœurs.</summary>
        Applied,
        Denied,
        Gone,
        /// <summary>Un autre programme remet sans cesse d'autres cœurs.</summary>
        Overridden
    }

    /// <summary>
    /// Seul endroit de ProcessLight qui ouvre un autre programme.
    /// Accepte les applis ordinaires et quelques launchers ; refuse jeux et anticheats, même si l'appelant se trompe.
    /// </summary>
    public static class Affinity
    {
        private const uint ProcessSetInformation = 0x0200;
        private const uint ProcessQueryLimitedInformation = 0x1000;
        private const int ErrorInvalidParameter = 87;

        [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr OpenProcess(uint access, bool inherit, int pid);
        [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);
        [DllImport("kernel32.dll", SetLastError = true)] private static extern bool SetProcessAffinityMask(IntPtr handle, UIntPtr mask);
        [DllImport("kernel32.dll", SetLastError = true)] private static extern bool GetProcessAffinityMask(IntPtr handle, out UIntPtr mask, out UIntPtr system);
        [DllImport("kernel32.dll", SetLastError = true)] private static extern bool GetProcessTimes(IntPtr handle, out long created, out long exited, out long kernel, out long user);

        /// <param name="path">Chemin de ce programme, ou null s'il est inconnu.</param>
        public static bool Allowed(string exe, Kind kind, string path = null)
        {
            if (Catalog.IsUntouchable(exe) || Catalog.FindGame(exe) != null) return false;
            LauncherFamily family = Catalog.FamilyOf(exe, path);
            return family != null ? kind == Kind.Launcher && family.Adjustable : kind == Kind.Normal && !Catalog.IsLauncher(exe, path);
        }

        public static ApplyResult Apply(ProcInfo process, Kind kind, ulong mask, out ulong previous)
        {
            previous = 0;
            if (process.Game || !Allowed(process.Name, kind, process.Path))
                throw new InvalidOperationException("ProcessLight ne modifie jamais ce programme : " + process.Name);

            IntPtr handle = OpenProcess(ProcessSetInformation | ProcessQueryLimitedInformation, false, process.Pid);
            if (handle == IntPtr.Zero)
                return Marshal.GetLastWin32Error() == ErrorInvalidParameter ? ApplyResult.Gone : ApplyResult.Denied;
            try
            {
                long created, exited, kernel, user;
                if (!GetProcessTimes(handle, out created, out exited, out kernel, out user)) return ApplyResult.Denied;
                if (created != process.CreateTime) return ApplyResult.Gone; // numéro repris par un autre programme

                UIntPtr current, system;
                if (!GetProcessAffinityMask(handle, out current, out system)) return ApplyResult.Denied;
                previous = current.ToUInt64();
                if (!SetProcessAffinityMask(handle, new UIntPtr(mask))) return ApplyResult.Denied;
                // On ne croit pas Windows sur parole : on relit.
                return GetProcessAffinityMask(handle, out current, out system) && current.ToUInt64() == mask ? ApplyResult.Applied : ApplyResult.Denied;
            }
            finally { CloseHandle(handle); }
        }

        /// <summary>Relit les cœurs réels d'un programme que ProcessLight a réglé. Mêmes interdits que Apply.</summary>
        public static ApplyResult Read(ProcInfo process, Kind kind, out ulong mask)
        {
            mask = 0;
            if (process.Game || !Allowed(process.Name, kind, process.Path)) throw new InvalidOperationException("ProcessLight n'ouvre jamais ce programme : " + process.Name);
            IntPtr handle = OpenProcess(ProcessQueryLimitedInformation, false, process.Pid);
            if (handle == IntPtr.Zero) return Marshal.GetLastWin32Error() == ErrorInvalidParameter ? ApplyResult.Gone : ApplyResult.Denied;
            try
            {
                long created, exited, kernel, user;
                if (!GetProcessTimes(handle, out created, out exited, out kernel, out user)) return ApplyResult.Denied;
                if (created != process.CreateTime) return ApplyResult.Gone;
                UIntPtr current, system;
                if (!GetProcessAffinityMask(handle, out current, out system)) return ApplyResult.Denied;
                mask = current.ToUInt64();
                return ApplyResult.Applied;
            }
            finally { CloseHandle(handle); }
        }
    }
}
