using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Interop;

namespace ProcessLight
{
    /// <summary>
    /// Alt+V et Alt+X changent les threads courts sans quitter le jeu. Raccourcis déclarés à Windows (RegisterHotKey) :
    /// rien n'écoute le clavier et rien n'entre dans le jeu.
    /// </summary>
    public sealed class Hotkeys : IDisposable
    {
        private sealed class Key
        {
            public string Name;
            public int Code;
            public IList<int> Values;
        }

        private static readonly Key[] Keys =
        {
            new Key { Name = "Alt+V", Code = 'V', Values = ShortThreads.Fast },
            new Key { Name = "Alt+X", Code = 'X', Values = ShortThreads.Every }
        };

        private const int WmHotkey = 0x0312;
        private const uint ModAlt = 1, ModNoRepeat = 0x4000;
        private static readonly IntPtr MessageOnly = new IntPtr(-3);

        private readonly ShortThreads shortThreads;
        private readonly Action<int, int, int> beep;
        private HwndSource window;
        private int beeping;

        /// <summary>Raccourcis déjà pris par un autre programme.</summary>
        public IList<string> Taken { get; private set; }
        /// <summary>Raison du dernier refus, effacée au changement suivant qui réussit.</summary>
        public string LastError { get; private set; }
        /// <summary>Un raccourci vient de servir.</summary>
        public event Action Used;

        /// <param name="beep">Nombre, hauteur et durée des bips ; remplacé dans les tests.</param>
        public Hotkeys(ShortThreads shortThreads, Action<int, int, int> beep = null)
        {
            this.shortThreads = shortThreads;
            this.beep = beep ?? Beep;
            Taken = new string[0];
            if (shortThreads.WantsHotkeys && shortThreads.Supported) Listen();
        }

        public bool Enabled
        {
            get { return window != null; }
            set
            {
                if (value == Enabled) return;
                if (value) Listen(); else Dispose();
                shortThreads.WantsHotkeys = value;
            }
        }

        private void Listen()
        {
            window = new HwndSource(new HwndSourceParameters("ProcessLight.Raccourcis") { ParentWindow = MessageOnly, WindowStyle = 0 });
            window.AddHook(OnMessage);
            Taken = Keys.Where((k, i) => !RegisterHotKey(window.Handle, i, ModAlt | ModNoRepeat, (uint)k.Code)).Select(k => k.Name).ToList();
        }

        public void Dispose()
        {
            if (window == null) return;
            for (int i = 0; i < Keys.Length; i++) UnregisterHotKey(window.Handle, i);
            window.Dispose();
            window = null;
            Taken = new string[0];
            LastError = null;
        }

        private IntPtr OnMessage(IntPtr hwnd, int message, IntPtr id, IntPtr data, ref bool handled)
        {
            if (message != WmHotkey) return IntPtr.Zero;
            handled = true;
            try
            {
                int value = shortThreads.Cycle(Keys[id.ToInt32()].Values);
                LastError = null;
                beep(value + 1, 880, 70); // autant de bips que le numéro affiché dans la liste
            }
            catch (Exception e)
            {
                if (!(e is Win32Exception || e is IOException || e is UnauthorizedAccessException)) throw;
                LastError = e.Message;
                beep(1, 220, 500);
            }
            Action handler = Used;
            if (handler != null) handler();
            return IntPtr.Zero;
        }

        private void Beep(int times, int pitch, int length)
        {
            int turn = Interlocked.Increment(ref beeping);
            Task.Run(delegate
            {
                // Un nouvel appui coupe la série en cours, sinon les bips ne se compteraient plus.
                for (int i = 0; i < times && Volatile.Read(ref beeping) == turn; i++) { Console.Beep(pitch, length); Thread.Sleep(length); }
            });
        }

        [DllImport("user32.dll", SetLastError = true)] private static extern bool RegisterHotKey(IntPtr window, int id, uint modifiers, uint key);
        [DllImport("user32.dll")] private static extern bool UnregisterHotKey(IntPtr window, int id);
    }
}
