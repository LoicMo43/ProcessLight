using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Forms = System.Windows.Forms;

namespace ProcessLight
{
    /// <summary>Le réglage « threads courts » dans les modes d'alimentation de Windows ; remplacé par un faux dans les tests.</summary>
    public interface IPowerPlan
    {
        /// <summary>Ce Windows connaît le réglage.</summary>
        bool Supported { get; }
        /// <summary>Windows a refusé de lire ou d'annoncer le réglage : sa raison, ou null.</summary>
        string Refusal { get; }
        /// <summary>Valeur que Windows annonce en vigueur, sur secteur ou sur batterie selon le moment ; null si rien n'a été annoncé.</summary>
        int? InForce { get; }
        DateTime AnnouncedAt { get; }
        /// <summary>Windows annonce une valeur. Appelé depuis un autre thread.</summary>
        event Action Announced;

        Guid Active();
        /// <summary>Nom du mode, ou null s'il n'existe plus.</summary>
        string NameOf(Guid plan);
        void Read(Guid plan, out int ac, out int dc);
        /// <summary>Écrit dans ce mode et, s'il est actif, attend un court instant que Windows annonce la nouvelle valeur.</summary>
        void Write(Guid plan, int ac, int dc);
    }

    /// <summary>
    /// Seul endroit qui modifie l'alimentation de Windows : les threads courts, et le choix du mode (PowerModes.cs). API documentées par Microsoft
    /// (powrprof), ouvertes à un utilisateur ordinaire : pas de droits administrateur.
    /// </summary>
    public sealed class WindowsPowerPlan : IPowerPlan, IPowerModes, IDisposable
    {
        private static Guid processor = new Guid("54533251-82be-4824-96c1-47b60b740d00"); // SUB_PROCESSOR
        private static Guid setting = new Guid("bae08b81-2d5e-4688-ad6a-13243356654b"); // SHORTSCHEDPOLICY
        // Économiseur d'énergie : le premier existe depuis Windows 11 24H2 et vaut aussi sur secteur ; le second, plus ancien, y reste éteint.
        private static Guid energySaver = new Guid("550e8400-e29b-41d4-a716-446655440000"); // GUID_ENERGY_SAVER_STATUS : 0 désactivé, 1 ou 2 activé
        private static Guid batterySaver = new Guid("e00958c0-c213-4ace-ac77-fecced2eeea5"); // GUID_POWER_SAVING_STATUS : 0 ou 1
        private const uint DeviceNotifyCallback = 2;
        private const int ValueOffset = 20; // POWERBROADCAST_SETTING : GUID, taille, puis la valeur
        private const int ErrorFileNotFound = 2, ErrorNoMoreItems = 259;
        private const uint AccessScheme = 16;
        private static readonly TimeSpan Patience = TimeSpan.FromMilliseconds(500);

        private readonly object gate = new object();
        private readonly NotifyCallback callback; // gardé ici : Windows l'appelle tant que l'inscription existe
        private readonly List<IntPtr> registrations = new List<IntPtr>();
        private int? inForce;
        private bool energySaving, batterySaving;
        private DateTime announcedAt;

        public event Action Announced;
        public bool Supported { get; private set; }
        public string Refusal { get; private set; }
        public int? InForce { get { lock (gate) return inForce; } }
        public DateTime AnnouncedAt { get { lock (gate) return announcedAt; } }

        public WindowsPowerPlan()
        {
            Guid mode;
            try { HasModes = PowerGetUserConfiguredACPowerMode(out mode) == 0 && PowerGetUserConfiguredDCPowerMode(out mode) == 0; }
            catch (EntryPointNotFoundException) { } // Windows 10
            callback = OnSetting;
            Listen(ref energySaver); // un Windows qui n'a pas l'un des deux ne l'annonce jamais
            Listen(ref batterySaver);
            try
            {
                int ac, dc;
                Read(Active(), out ac, out dc);
                Supported = true;
            }
            catch (Win32Exception e)
            {
                if (e.NativeErrorCode != ErrorFileNotFound) Refusal = e.Message; // sinon, ce Windows n'a pas ce réglage
                return;
            }
            uint error = Listen(ref setting);
            if (error != 0) Refusal = new Win32Exception((int)error).Message;
        }

        /// <summary>Windows donne la valeur en vigueur dès l'inscription, puis à chaque changement.</summary>
        private uint Listen(ref Guid what)
        {
            var subscriber = new Subscriber { Callback = callback };
            IntPtr registration;
            uint error = PowerSettingRegisterNotification(ref what, DeviceNotifyCallback, ref subscriber, out registration);
            if (error == 0) registrations.Add(registration);
            return error;
        }

        public void Dispose()
        {
            foreach (IntPtr registration in registrations) PowerSettingUnregisterNotification(registration);
            registrations.Clear();
        }

        private uint OnSetting(IntPtr context, uint type, IntPtr data)
        {
            if (data == IntPtr.Zero) return 0;
            var what = (Guid)Marshal.PtrToStructure(data, typeof(Guid));
            int value = Marshal.ReadInt32(data, ValueOffset);
            lock (gate)
            {
                if (what == energySaver) energySaving = value != 0;
                if (what == batterySaver) batterySaving = value != 0;
                if (what != setting) return 0;
                inForce = value;
                announcedAt = DateTime.Now;
                Monitor.PulseAll(gate);
            }
            Action handler = Announced;
            if (handler != null) handler();
            return 0;
        }

        public Guid Active()
        {
            IntPtr plan;
            Check(PowerGetActiveScheme(IntPtr.Zero, out plan));
            try { return (Guid)Marshal.PtrToStructure(plan, typeof(Guid)); }
            finally { LocalFree(plan); }
        }

        public string NameOf(Guid plan)
        {
            uint size = 1024;
            var name = new byte[size];
            if (PowerReadFriendlyName(IntPtr.Zero, ref plan, IntPtr.Zero, IntPtr.Zero, name, ref size) != 0) return null;
            return Encoding.Unicode.GetString(name, 0, (int)size).TrimEnd('\0');
        }

        public void Read(Guid plan, out int ac, out int dc)
        {
            uint onMains, onBattery;
            Check(PowerReadACValueIndex(IntPtr.Zero, ref plan, ref processor, ref setting, out onMains));
            Check(PowerReadDCValueIndex(IntPtr.Zero, ref plan, ref processor, ref setting, out onBattery));
            ac = (int)onMains;
            dc = (int)onBattery;
        }

        public void Write(Guid plan, int ac, int dc)
        {
            Check(PowerWriteACValueIndex(IntPtr.Zero, ref plan, ref processor, ref setting, (uint)ac));
            Check(PowerWriteDCValueIndex(IntPtr.Zero, ref plan, ref processor, ref setting, (uint)dc));
            if (Active() != plan) return;
            Check(PowerSetActiveScheme(IntPtr.Zero, ref plan)); // sans cela, Windows garde l'ancienne valeur en vigueur
            DateTime limit = DateTime.UtcNow + Patience;
            lock (gate)
                while (inForce != ac && inForce != dc)
                {
                    TimeSpan left = limit - DateTime.UtcNow;
                    if (left <= TimeSpan.Zero || !Monitor.Wait(gate, left)) return;
                }
        }

        // ---- Choix du mode ----

        public bool HasModes { get; private set; }
        public bool HasBattery { get { return (Forms.SystemInformation.PowerStatus.BatteryChargeStatus & Forms.BatteryChargeStatus.NoSystemBattery) == 0; } }
        public bool OnBattery { get { return Forms.SystemInformation.PowerStatus.PowerLineStatus == Forms.PowerLineStatus.Offline; } }

        public bool SaverOn { get { lock (gate) return energySaving || batterySaving; } }

        public List<Guid> Plans()
        {
            var found = new List<Guid>();
            for (uint i = 0; ; i++)
            {
                Guid plan;
                uint size = 16, error = PowerEnumerate(IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, AccessScheme, i, out plan, ref size);
                if (error == ErrorNoMoreItems) return found;
                Check(error);
                found.Add(plan);
            }
        }

        public void Activate(Guid plan) { Check(PowerSetActiveScheme(IntPtr.Zero, ref plan)); }

        /// <summary>Windows veut un fichier : le profil rangé dans ProcessLight.exe est posé dans le dossier temporaire, le temps de l'ajouter.</summary>
        public void Import(Guid plan)
        {
            if (NameOf(plan) != null) return; // donné une deuxième fois, Windows refuse et efface celui qui était là (constaté en 24H2)
            string file = Path.Combine(Path.GetTempPath(), "ProcessLight-" + Guid.NewGuid().ToString("N") + ".pow");
            IntPtr wanted = Marshal.AllocHGlobal(Marshal.SizeOf(typeof(Guid)));
            try
            {
                using (Stream profile = Assembly.GetExecutingAssembly().GetManifestResourceStream("ProcessLight.pow"))
                using (var copy = new FileStream(file, FileMode.CreateNew, FileAccess.Write)) profile.CopyTo(copy);
                Marshal.StructureToPtr(plan, wanted, false);
                IntPtr given = wanted; // sans numéro imposé, Windows en inventerait un, et ProcessLight ne reconnaîtrait plus son profil
                Check(PowerImportPowerScheme(IntPtr.Zero, file, ref given));
            }
            finally
            {
                Marshal.FreeHGlobal(wanted);
                try { File.Delete(file); }
                catch (Exception e) { if (!Disk.Refused(e)) throw; } // reste dans le dossier temporaire, sans conséquence
            }
        }

        public void Delete(Guid plan) { Check(PowerDeleteScheme(IntPtr.Zero, ref plan)); }

        public Guid ModeOf(bool battery)
        {
            Guid mode;
            Check(battery ? PowerGetUserConfiguredDCPowerMode(out mode) : PowerGetUserConfiguredACPowerMode(out mode));
            return mode;
        }

        public void SetMode(bool battery, Guid mode) { Check(battery ? PowerSetUserConfiguredDCPowerMode(ref mode) : PowerSetUserConfiguredACPowerMode(ref mode)); }

        private static void Check(uint error) { if (error != 0) throw new Win32Exception((int)error); }

        // ---- Windows ----

        private delegate uint NotifyCallback(IntPtr context, uint type, IntPtr data);

        [StructLayout(LayoutKind.Sequential)]
        private struct Subscriber
        {
            public NotifyCallback Callback;
            public IntPtr Context;
        }

        [DllImport("powrprof.dll")] private static extern uint PowerGetActiveScheme(IntPtr root, out IntPtr plan);
        [DllImport("powrprof.dll")] private static extern uint PowerSetActiveScheme(IntPtr root, ref Guid plan);
        [DllImport("powrprof.dll", CharSet = CharSet.Unicode)] private static extern uint PowerImportPowerScheme(IntPtr root, string file, ref IntPtr plan);
        [DllImport("powrprof.dll")] private static extern uint PowerDeleteScheme(IntPtr root, ref Guid plan);
        [DllImport("powrprof.dll")] private static extern uint PowerEnumerate(IntPtr root, IntPtr plan, IntPtr group, uint access, uint index, out Guid found, ref uint size);
        [DllImport("powrprof.dll")] private static extern uint PowerGetUserConfiguredACPowerMode(out Guid mode);
        [DllImport("powrprof.dll")] private static extern uint PowerGetUserConfiguredDCPowerMode(out Guid mode);
        [DllImport("powrprof.dll")] private static extern uint PowerSetUserConfiguredACPowerMode(ref Guid mode);
        [DllImport("powrprof.dll")] private static extern uint PowerSetUserConfiguredDCPowerMode(ref Guid mode);
        [DllImport("powrprof.dll")] private static extern uint PowerReadACValueIndex(IntPtr root, ref Guid plan, ref Guid group, ref Guid setting, out uint value);
        [DllImport("powrprof.dll")] private static extern uint PowerReadDCValueIndex(IntPtr root, ref Guid plan, ref Guid group, ref Guid setting, out uint value);
        [DllImport("powrprof.dll")] private static extern uint PowerWriteACValueIndex(IntPtr root, ref Guid plan, ref Guid group, ref Guid setting, uint value);
        [DllImport("powrprof.dll")] private static extern uint PowerWriteDCValueIndex(IntPtr root, ref Guid plan, ref Guid group, ref Guid setting, uint value);
        [DllImport("powrprof.dll")] private static extern uint PowerReadFriendlyName(IntPtr root, ref Guid plan, IntPtr group, IntPtr setting, byte[] name, ref uint size);
        [DllImport("powrprof.dll")] private static extern uint PowerSettingRegisterNotification(ref Guid setting, uint flags, ref Subscriber recipient, out IntPtr registration);
        [DllImport("powrprof.dll")] private static extern uint PowerSettingUnregisterNotification(IntPtr registration);
        [DllImport("kernel32.dll")] private static extern IntPtr LocalFree(IntPtr memory);
    }
}
