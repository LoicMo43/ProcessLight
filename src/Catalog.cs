using System;
using System.Collections.Generic;
using System.Linq;

namespace ProcessLight
{
    public enum Kind
    {
        /// <summary>Appli ordinaire : ProcessLight peut régler ses cœurs tout de suite.</summary>
        Normal,
        /// <summary>Jeu : jamais ouvert ni modifié, la règle passe par son lancement.</summary>
        Protected,
        /// <summary>Launcher ou explorateur : transmettrait ses cœurs à tout ce qu'il démarre.</summary>
        Launcher,
        /// <summary>Windows ou anticheat : on n'y touche jamais.</summary>
        Untouchable
    }

    public sealed class KnownGame
    {
        public readonly string Prefix;
        public readonly string Title;
        public readonly int AppId;
        /// <summary>Launcher habituel quand le jeu n'est pas lancé par Steam.</summary>
        public readonly string Family;
        public KnownGame(string prefix, string title, int appId, string family = null) { Prefix = prefix; Title = title; AppId = appId; Family = family; }
    }

    public sealed class LauncherFamily
    {
        public readonly string Id;
        public readonly string Name;
        /// <summary>ProcessLight peut régler ce launcher pour que ses jeux héritent de ses cœurs.</summary>
        public readonly bool Adjustable;
        public readonly string[] Exes;
        /// <summary>Noms que bien d'autres programmes portent aussi : ils ne comptent que dans le dossier de ce launcher.</summary>
        public string[] Vague = new string[0];
        /// <summary>Fin du chemin de ce dossier.</summary>
        public string Home;
        /// <summary>Programmes que ce launcher ouvre pour lui. Ils reçoivent ses cœurs, mais les ouvrir n'ouvrirait pas le launcher.</summary>
        public string[] Helpers = new string[0];
        /// <summary>Noms des fichiers qui ouvrent ce launcher. « GalaxyClient* » désigne aussi ses assistants : seul le nom exact l'ouvre.</summary>
        public IEnumerable<string> Openers { get { return Exes.Concat(Vague).Select(n => n.TrimEnd('*')).Except(Helpers, StringComparer.OrdinalIgnoreCase); } }
        public bool Opens(string exe) { return Openers.Contains(Catalog.BaseName(exe), StringComparer.OrdinalIgnoreCase); }
        public LauncherFamily(string id, string name, bool adjustable, params string[] exes) { Id = id; Name = name; Adjustable = adjustable; Exes = exes; }
    }

    public sealed class Classification
    {
        public Kind Kind;
        /// <summary>Launcher parmi les parents de ce programme, ou null.</summary>
        public string Family;
        /// <summary>Vrai si l'utilisateur ne peut pas changer ce classement.</summary>
        public bool Locked;
        /// <summary>Protégé seulement à cause de son dossier.</summary>
        public bool ByPlace;
        /// <summary>C'est un jeu, quoi que dise la règle : aucun réglage ne le fait ouvrir par ProcessLight.</summary>
        public bool Game;
    }

    /// <summary>Décide, à partir des noms, des liens de parenté et des dossiers uniquement, à quoi ProcessLight a le droit de toucher.</summary>
    public static class Catalog
    {
        private static readonly KnownGame[] Games =
        {
            new KnownGame("cs2", "Counter-Strike 2", 730),
            new KnownGame("EscapeFromTarkovArena", "Tarkov Arena", 0, "bsg"),
            new KnownGame("EscapeFromTarkov", "Escape from Tarkov", 3932890, "bsg"),
            new KnownGame("PioneerGame*", "ARC Raiders", 1808500),
            new KnownGame("Discovery*", "The Finals", 2073850),
            new KnownGame("VALORANT*", "Valorant", 0, "riot"),
            new KnownGame("League of Legends", "League of Legends", 0, "riot"),
            new KnownGame("FortniteClient*", "Fortnite", 0, "epic"),
            new KnownGame("r5apex*", "Apex Legends", 1172470, "ea"),
            new KnownGame("TslGame*", "PUBG", 578080),
            new KnownGame("RustClient", "Rust", 252490),
            new KnownGame("RainbowSix*", "Rainbow Six Siege", 359550, "ubisoft"),
            new KnownGame("DayZ*", "DayZ", 221100),
            new KnownGame("destiny2", "Destiny 2", 1085660),
            new KnownGame("eldenring", "Elden Ring", 1245620),
            new KnownGame("cod", "Call of Duty", 0, "battlenet"),
            new KnownGame("bf6", "Battlefield 6", 0, "ea"),
            new KnownGame("Overwatch", "Overwatch", 0, "battlenet")
        };

        /// <summary>Noms que le fichier .exe écrit mal : « obs64 » donnerait « Obs64 ». Ne sert qu'à l'affichage.</summary>
        private static readonly Dictionary<string, string> Titles = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "cmd", "Invite de commandes" }, { "powershell", "PowerShell" }, { "pwsh", "PowerShell" }, { "wsl", "WSL" },
            { "msedge", "Microsoft Edge" }, { "msedgewebview2", "Microsoft Edge WebView2" }, { "devenv", "Visual Studio" },
            { "obs64", "OBS Studio" }, { "obs32", "OBS Studio" }, { "vlc", "VLC" }, { "iCUE", "iCUE" }, { "qbittorrent", "qBittorrent" },
            { "ts3client_win64", "TeamSpeak 3" }, { "zerotier-one_x64", "ZeroTier" }, { "steamwebhelper", "Steam WebHelper" },
            { "BsgLauncher", "BSG Launcher" }, { "upc", "Ubisoft Connect" },
            // Windows : les noms du gestionnaire des tâches
            { "System", "Système" }, { "explorer", "Explorateur Windows" }, { "dwm", "Gestionnaire de fenêtres du Bureau" }, { "svchost", "Hôte de service" },
            { "Taskmgr", "Gestionnaire des tâches" }, { "SearchHost", "Rechercher" }, { "SearchIndexer", "Indexeur Windows Search" }, { "StartMenuExperienceHost", "Menu Démarrer" },
            { "TextInputHost", "Expérience d'entrée Windows" }, { "ctfmon", "Chargeur CTF" }, { "RuntimeBroker", "Runtime Broker" }, { "WmiPrvSE", "WMI Provider Host" },
            { "WUDFHost", "Windows Driver Foundation" }, { "MsMpEng", "Microsoft Defender Antimalware" }, { "NisSrv", "Microsoft Defender, réseau" }, { "audiodg", "Audio de Windows" },
            { "spoolsv", "Spouleur d'impression" }, { "csrss", "Processus d'exécution client-serveur" }, { "conhost", "Hôte de la fenêtre de console" }
        };

        private static readonly string[] AntiCheats =
        {
            "EasyAntiCheat*", "start_protected_game", "BEService*", "BELauncher*", "EscapeFromTarkov_BE", "faceit*",
            "vgc", "vgm", "vgtray", "EAAntiCheat*", "ESEA*", "GameGuard*", "GameMon*", "PnkBstr*", "ACE-*",
            "SGuard*", "AntiCheatExpert*", "denuvo-anti-cheat*", "EQU8*", "*.equ8"
        };

        /// <summary>
        /// Logiciels que Steam range avec les jeux, ou qu'un launcher ouvre : eux seuls peuvent y être réglés comme des applis.
        /// Dans le doute, un programme n'est pas ajouté ici : ProcessLight ouvrirait un jeu.
        /// </summary>
        private static readonly string[] Software =
        {
            "chrome", "msedge", "firefox", "brave", "opera", "vivaldi", "Discord", "Spotify",
            "wallpaper32", "wallpaper64", "obs32", "obs64", "LosslessScaling", "Soundpad", "RTSS", "MSIAfterburner",
            "vrserver", "vrmonitor", "vrcompositor", "blender", "krita", "Aseprite"
        };

        private static readonly string[] WindowsCore =
        {
            "System", "Registry", "Secure System", "Memory Compression", "smss", "csrss", "wininit", "winlogon", "services",
            "lsass", "lsaiso", "svchost", "fontdrvhost", "dwm", "sihost", "ctfmon", "conhost", "dllhost", "RuntimeBroker",
            "taskhostw", "SecurityHealth*", "MsMpEng", "NisSrv", "LogonUI", "ShellExperienceHost", "StartMenuExperienceHost",
            "SearchHost", "TextInputHost", "ApplicationFrameHost", "WUDFHost", "audiodg", "spoolsv", "smartscreen", "ProcessLight", "ProcessLight.Verrou"
        };

        public static readonly LauncherFamily[] Families =
        {
            // Steam a mieux : une option de lancement par jeu (SteamConfig.cs).
            new LauncherFamily("steam", "Steam", false, "steam", "steamwebhelper", "steamservice", "steamerrorreporter*", "GameOverlayUI*"),
            new LauncherFamily("bsg", "BSG", true, "BsgLauncher"),
            new LauncherFamily("epic", "Epic Games", true, "EpicGamesLauncher", "EpicWebHelper") { Helpers = new[] { "EpicWebHelper" } },
            new LauncherFamily("ea", "EA", true, "EADesktop", "EALauncher*", "EALaunchHelper", "EABackgroundService") { Helpers = new[] { "EALaunchHelper", "EABackgroundService" } },
            new LauncherFamily("ubisoft", "Ubisoft", true, "UbisoftConnect", "upc", "UplayWebCore") { Helpers = new[] { "UplayWebCore" } },
            new LauncherFamily("battlenet", "Battle.net", true, "Battle.net"),
            new LauncherFamily("gog", "GOG Galaxy", true, "GalaxyClient*"),
            new LauncherFamily("rockstar", "Rockstar", true, "RockstarGamesLauncher") { Vague = new[] { "Launcher", "LauncherPatcher" }, Home = @"\Rockstar Games\Launcher\" },
            // Vanguard surveille de près : on laisse le client Riot tranquille.
            new LauncherFamily("riot", "Riot", false, "RiotClient*"),
            // Les jeux Xbox sont démarrés par un service de Windows : rien à hériter de l'appli Xbox.
            new LauncherFamily("xbox", "Xbox", false, "XboxPcApp*", "XboxPcTray")
        };

        /// <param name="path">Chemin de ce fichier, ou null s'il est inconnu : son nom décide alors seul.</param>
        public static LauncherFamily FamilyOf(string exe, string path = null)
        {
            return Families.FirstOrDefault(f => MatchesAny(exe, f.Exes) || (MatchesAny(exe, f.Vague) && (path == null || path.Substring(0, path.LastIndexOf('\\') + 1).EndsWith(f.Home, StringComparison.OrdinalIgnoreCase))));
        }
        /// <summary>« Launcher.exe » : ce nom ne dit pas de quel programme il s'agit.</summary>
        public static bool IsVague(string exe) { return Families.Any(f => MatchesAny(exe, f.Vague)); }
        public static LauncherFamily Family(string id) { return Families.FirstOrDefault(f => f.Id == id); }
        public static KnownGame FindGame(string exe) { return Games.FirstOrDefault(g => Matches(BaseName(exe), g.Prefix)); }
        public static bool IsAntiCheat(string exe) { return MatchesAny(exe, AntiCheats); }
        public static bool IsSoftware(string exe) { return MatchesAny(exe, Software); }
        public static bool IsUntouchable(string exe) { return MatchesAny(exe, AntiCheats) || MatchesAny(exe, WindowsCore); }
        public static bool IsLauncher(string exe, string path = null) { return FamilyOf(exe, path) != null || BaseName(exe).Equals("explorer", StringComparison.OrdinalIgnoreCase); }

        public static string BaseName(string exe)
        {
            return exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? exe.Substring(0, exe.Length - 4) : exe;
        }

        /// <param name="saved">Nom déjà enregistré, ou null. Celui de nos listes passe avant : une ancienne version a pu mal l'écrire.</param>
        public static string TitleFor(string exe, string saved = null)
        {
            KnownGame game = FindGame(exe);
            if (game != null) return game.Title;
            string name = BaseName(exe), title;
            if (Titles.TryGetValue(name, out title)) return title;
            if (!string.IsNullOrWhiteSpace(saved)) return saved;
            return name.Length == 0 ? exe : char.ToUpper(name[0]) + name.Substring(1);
        }

        /// <param name="p">Programme déjà relié à ses parents (ProcessScanner.Link). Son dossier, s'il est connu, peut ajouter une protection, jamais en retirer.</param>
        /// <param name="rule">Règle déjà enregistrée pour ce programme, ou null. Elle ne compte pas pour un jeu : lancé par un launcher ou un anticheat, ou rangé avec les jeux.</param>
        /// <param name="steamGameRunning">Steam signale un jeu en cours.</param>
        public static Classification Classify(ProcInfo p, Rule rule, bool steamGameRunning)
        {
            var result = new Classification();
            if (IsUntouchable(p.Name)) { result.Kind = Kind.Untouchable; result.Locked = true; return result; }
            if (IsLauncher(p.Name, p.Path)) { result.Kind = Kind.Launcher; result.Locked = true; return result; }

            bool gameParent, sure;
            Ancestry(p, out gameParent, out sure, out result.Family);

            if (FindGame(p.Name) != null) { result.Kind = Kind.Protected; result.Locked = result.Game = true; return result; }
            result.Game = !IsSoftware(p.Name) && (sure || p.Place != null);
            if (result.Game) { result.Kind = Kind.Protected; result.ByPlace = !gameParent; return result; }
            if (rule != null) { result.Kind = rule.Protected ? Kind.Protected : Kind.Normal; return result; }

            // Dans le doute (parent disparu pendant qu'un jeu Steam tourne), on considère que c'est un jeu.
            bool doubt = gameParent || (!p.ParentOpen && steamGameRunning);
            result.ByPlace = !doubt && p.Place != null;
            result.Kind = doubt || result.ByPlace ? Kind.Protected : Kind.Normal;
            return result;
        }

        /// <summary>Remonte les parents, ouverts ou retenus après leur fermeture, jusqu'au premier launcher.</summary>
        /// <param name="sure">Aucun logiciel connu entre les deux : ce qu'un navigateur ouvre n'est pas forcément un jeu, même s'il vient d'un launcher.</param>
        private static void Ancestry(ProcInfo p, out bool gameParent, out bool sure, out string family)
        {
            bool direct = true;
            gameParent = sure = false; family = null;
            ProcInfo parent = p.Parent;
            for (int depth = 0; depth < 32 && parent != null; depth++, parent = parent.Parent)
            {
                string name = BaseName(parent.Name);
                if (name.Equals("explorer", StringComparison.OrdinalIgnoreCase)) return;
                if (IsAntiCheat(parent.Name) || FindGame(parent.Name) != null || IsLauncher(parent.Name)) { gameParent = true; sure |= direct; }
                if (IsSoftware(parent.Name)) direct = false;
                if (IsLauncher(parent.Name))
                {
                    LauncherFamily found = FamilyOf(parent.Name, parent.Path);
                    if (found != null) { family = found.Id; return; }
                    // Un « Launcher.exe » d'un autre programme : ce qu'il démarre reste protégé, mais le launcher à nommer est plus haut.
                }
            }
        }

        private static bool MatchesAny(string exe, string[] patterns)
        {
            string name = BaseName(exe);
            foreach (string pattern in patterns) if (Matches(name, pattern)) return true;
            return false;
        }

        private static bool Matches(string name, string pattern)
        {
            if (pattern.StartsWith("*")) return name.EndsWith(pattern.Substring(1), StringComparison.OrdinalIgnoreCase);
            if (pattern.EndsWith("*")) return name.StartsWith(pattern.Substring(0, pattern.Length - 1), StringComparison.OrdinalIgnoreCase);
            return name.Equals(pattern, StringComparison.OrdinalIgnoreCase);
        }
    }
}
