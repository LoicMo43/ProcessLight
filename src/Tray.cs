using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using Forms = System.Windows.Forms;

namespace ProcessLight
{
    /// <summary>L'icône près de l'horloge : ouvre la fenêtre, et prévient quand quelque chose ne marche pas.</summary>
    public sealed class Tray : IDisposable
    {
        // Limites de Windows : au-delà, .NET lève une exception ou le texte est coupé au milieu d'un mot.
        private const int MaxHint = 63, MaxTitle = 63, MaxText = 255;

        private readonly Forms.NotifyIcon icon = new Forms.NotifyIcon();
        private readonly Icon normal = Draw(Forms.SystemInformation.SmallIconSize.Width, false), alert = Draw(Forms.SystemInformation.SmallIconSize.Width, true);
        private readonly Action<Alert> openAlert;
        private List<Alert> current = new List<Alert>();
        /// <summary>Où mène un clic sur la dernière notification.</summary>
        private Action follow = delegate { };

        public Tray(Action open, Action<Alert> openAlert, Func<bool> updateReady, Action openUpdate, Func<List<LockedLauncher>> launchers, Action<string> openLauncher, Action quit)
        {
            this.openAlert = openAlert;
            icon.MouseClick += delegate(object sender, Forms.MouseEventArgs e) { if (e.Button == Forms.MouseButtons.Left) open(); };
            icon.BalloonTipClicked += delegate { follow(); };
            var menu = new Forms.ContextMenuStrip();
            menu.Items.Add("Ouvrir ProcessLight", null, delegate { open(); });
            Forms.ToolStripItem problem = menu.Items.Add("", null, delegate { if (current.Count > 0) openAlert(current[0]); });
            Forms.ToolStripItem update = menu.Items.Add("Mise à jour disponible", null, delegate { openUpdate(); });
            menu.Items.Add("Quitter", null, delegate { quit(); });
            menu.Opening += delegate
            {
                problem.Visible = current.Count > 0;
                problem.Text = current.Count == 1 ? "Voir le problème" : "Voir les " + current.Count + " problèmes";
                update.Visible = updateReady();
                List(menu.Items, launchers(), openLauncher);
            };
            icon.ContextMenuStrip = menu;
            Show(current, current);
            icon.Visible = true;
        }

        /// <summary>Met les launchers verrouillés juste sous « Ouvrir ProcessLight », à la place de ceux de la fois d'avant.</summary>
        public static void List(Forms.ToolStripItemCollection items, List<LockedLauncher> launchers, Action<string> open)
        {
            foreach (Forms.ToolStripItem old in items.Cast<Forms.ToolStripItem>().Where(i => i.Tag is LockedLauncher).ToList()) { items.Remove(old); old.Dispose(); }
            int at = 1;
            foreach (LockedLauncher launcher in launchers)
            {
                string exe = launcher.Exe;
                items.Insert(at++, new Forms.ToolStripMenuItem(launcher.Text.Replace("&", "&&"), null, delegate { open(exe); }) { Enabled = launcher.Ready, Tag = launcher });
            }
        }

        /// <summary>Met l'icône en accord avec les problèmes en cours, et annonce les nouveaux en une seule notification.</summary>
        public void Show(List<Alert> now, List<Alert> news)
        {
            current = now;
            Icon wanted = now.Count > 0 ? alert : normal;
            if (icon.Icon != wanted) icon.Icon = wanted;
            string hint = Hint(now);
            if (icon.Text != hint) icon.Text = hint;
            if (news.Count == 0) return;
            follow = delegate { openAlert(news[0]); };
            icon.ShowBalloonTip(10000, BalloonTitle(news), BalloonText(news), Forms.ToolTipIcon.Warning);
        }

        /// <summary>Annonce une bonne nouvelle.</summary>
        public void Say(string title, string text, Action clicked)
        {
            follow = clicked;
            icon.ShowBalloonTip(10000, title, text, Forms.ToolTipIcon.Info);
        }

        /// <summary>Texte au survol de l'icône.</summary>
        public static string Hint(List<Alert> now) { return now.Count == 0 ? "ProcessLight" : Cut("ProcessLight : " + (now.Count == 1 ? "1 problème" : now.Count + " problèmes"), MaxHint); }
        public static string BalloonTitle(List<Alert> news) { return Cut(news.Count == 1 ? news[0].Title : news.Count + " problèmes", MaxTitle); }
        public static string BalloonText(List<Alert> news) { return Cut(news.Count == 1 ? news[0].Text : string.Join("\n", news.Select(a => a.Title + " : " + a.Text)), MaxText); }
        private static string Cut(string text, int max) { return text.Length <= max ? text : text.Substring(0, max - 1) + "…"; }

        public void Dispose()
        {
            icon.Visible = false;
            icon.Dispose();
            normal.Dispose();
            alert.Dispose();
        }

        /// <summary>L'icône de ProcessLight, avec un point rouge s'il y a un problème.</summary>
        public static Icon Draw(int size, bool dot)
        {
            // Icon.ToBitmap lit mal une icône faite d'images PNG, comme la nôtre : on prend l'image elle-même dans le fichier.
            byte[] ico;
            using (Stream file = Assembly.GetExecutingAssembly().GetManifestResourceStream("processlight.ico"))
            using (var reader = new BinaryReader(file)) ico = reader.ReadBytes((int)file.Length);
            // Sommaire du fichier : 16 octets par image, dont le côté (0 pour 256), puis la longueur et le début.
            int nearest = Enumerable.Range(0, BitConverter.ToUInt16(ico, 4)).Select(i => 6 + 16 * i).OrderBy(at => Math.Abs((ico[at] == 0 ? 256 : ico[at]) - size)).First();
            using (var png = new MemoryStream(ico, BitConverter.ToInt32(ico, nearest + 12), BitConverter.ToInt32(ico, nearest + 8)))
            using (var picture = new Bitmap(png))
            {
                if (dot) DrawDot(picture);
                IntPtr handle = picture.GetHicon();
                try { using (Icon borrowed = Icon.FromHandle(handle)) return (Icon)borrowed.Clone(); } // la copie est à nous, pas l'original
                finally { DestroyIcon(handle); }
            }
        }

        private static void DrawDot(Bitmap picture)
        {
            float line = picture.Width / 16f, size = picture.Width / 2f;
            using (Graphics g = Graphics.FromImage(picture))
            using (var red = new SolidBrush(Color.FromArgb(0xFF, 0x4D, 0x3A)))
            using (var edge = new Pen(Color.FromArgb(0x1C, 0x1F, 0x25), line * 1.5f))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                var place = new RectangleF(picture.Width - size - line, line, size, size);
                g.DrawEllipse(edge, place);
                g.FillEllipse(red, place);
            }
        }

        [DllImport("user32.dll")] private static extern bool DestroyIcon(IntPtr icon);
    }
}
