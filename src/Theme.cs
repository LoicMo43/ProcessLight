using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Media;

namespace ProcessLight
{
    /// <summary>Mode sombre ou clair de la fenêtre : les couleurs des deux, et le choix de l'utilisateur, gardé sur le disque.</summary>
    public sealed class Theme
    {
        /// <summary>Une couleur de l'interface : son nom dans MainWindow.xaml, puis sa valeur dans chaque mode.</summary>
        private sealed class Shade
        {
            public readonly string Name, Dark, Light;
            public Shade(string name, string dark, string light) { Name = name; Dark = dark; Light = light; }
        }

        private static readonly Shade[] Shades =
        {
            // Fonds
            new Shade("Back", "#101114", "#F3F4F6"),
            new Shade("Panel", "#16181D", "#FAFBFC"),
            new Shade("Card", "#1C1F25", "#FFFFFF"),
            new Shade("Field", "#14161A", "#F3F4F6"),
            new Shade("Hover", "#23262E", "#E9EBF0"),
            new Shade("Selected", "#2C303A", "#DFE3EA"),
            new Shade("Raised", "#343843", "#D5DAE3"),
            // Traits, carré derrière une première lettre, interrupteurs et barre de défilement
            new Shade("Line", "#2B2F38", "#D9DDE4"),
            new Shade("Tile", "#2B2F38", "#C9CFDA"),
            new Shade("Track", "#343843", "#8A91A0"),
            new Shade("Knob", "#C9CCD4", "#FFFFFF"),
            new Shade("Thumb", "#3A3F4B", "#B4BAC6"),
            // Cases de la page « Processus », de la moins à la plus chargée : l'ambre de l'accent, de plus en plus présent
            new Shade("Heat0", "#1B1916", "#F3F1ED"),
            new Shade("Heat1", "#2B251A", "#F3EADA"),
            new Shade("Heat2", "#42351F", "#F3E0BD"),
            new Shade("Heat3", "#614C25", "#F2D399"),
            new Shade("Heat4", "#7D602B", "#F2C268"),
            // Textes
            new Shade("Text", "#E8E9ED", "#1B1E24"),
            new Shade("Muted", "#9BA1AE", "#505665"),
            new Shade("Good", "#66CF9A", "#17683F"),
            new Shade("Bad", "#F08A7B", "#AD3024"),
            // Accent : un fond, le texte posé dessus, puis l'accent écrit ou tracé, car l'ambre serait illisible sur du blanc
            new Shade("Accent", "#F2B544", "#F2B544"),
            new Shade("OnAccent", "#1A1405", "#1A1405"),
            new Shade("AccentText", "#F2B544", "#7D4F00")
        };

        private sealed class Saved { public bool Light { get; set; } }

        private readonly string file;
        private bool light;

        /// <summary>Pourquoi le choix précédent n'a pas pu être relu, ou null. Le mode sombre le remplace.</summary>
        public string Problem { get; private set; }

        /// <summary>Relit le choix précédent. Si c'est impossible, le journal le dit.</summary>
        public static Theme Load(string dataDir, Journal journal)
        {
            var theme = new Theme(dataDir);
            if (theme.Problem != null) journal.Add(theme.Problem);
            return theme;
        }

        public Theme(string dataDir)
        {
            file = Path.Combine(dataDir, "apparence.json");
            try
            {
                string aside;
                Saved saved = Disk.Load<Saved>(file, out aside);
                light = saved != null && saved.Light;
                if (aside != null) Problem = "Le choix du mode sombre ou clair était illisible : refaites-le dans Réglages. Le fichier a été mis de côté ici : " + aside;
            }
            catch (Exception e)
            {
                if (!Disk.Refused(e)) throw;
                Problem = "Le choix du mode sombre ou clair n'a pas pu être lu : " + e.Message;
            }
        }

        /// <summary>Mode clair. Le changement vaut tout de suite, même si l'écriture du fichier échoue ensuite.</summary>
        public bool Light
        {
            get { return light; }
            set
            {
                light = value;
                Directory.CreateDirectory(Path.GetDirectoryName(file));
                Disk.Write(file, new JavaScriptSerializer().Serialize(new Saved { Light = value }));
            }
        }

        /// <summary>Les couleurs d'un mode, par nom.</summary>
        public static Dictionary<string, Color> Colors(bool light) { return Shades.ToDictionary(s => s.Name, s => (Color)ColorConverter.ConvertFromString(light ? s.Light : s.Dark)); }

        /// <summary>Donne à la fenêtre les couleurs du mode choisi. Déjà ouverte, elle change d'un coup.</summary>
        public void Paint(Window window)
        {
            var colors = new ResourceDictionary();
            foreach (KeyValuePair<string, Color> color in Colors(light))
            {
                var brush = new SolidColorBrush(color.Value);
                brush.Freeze();
                colors[color.Key] = brush;
            }
            IList<ResourceDictionary> merged = window.Resources.MergedDictionaries;
            if (merged.Count == 0) merged.Add(colors); else merged[0] = colors;
        }
    }
}
