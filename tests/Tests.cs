using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;

namespace ProcessLight.Tests
{
    /// <summary>
    /// Tests sans dépendance. Le programme de test se copie sous d'autres noms (cs2.exe, steam.exe…)
    /// pour jouer le rôle de faux jeux et de faux launchers.
    /// </summary>
    public static class TestProgram
    {
        private static int failures, passed;
        private static string self, work;
        /// <summary>« work », tel que Windows le nomme.</summary>
        private static string home;
        /// <summary>Programmes ouverts par Spawn : tenus depuis leur démarrage, leur numéro reste le leur. Jamais un programme retrouvé après coup, voir Leave.</summary>
        private static readonly List<Process> started = new List<Process>();

        [STAThread]
        public static int Main(string[] args)
        {
            self = Assembly.GetExecutingAssembly().Location;
            // Rôles des faux programmes.
            if (args.Length == 0 && File.Exists(self + ".role")) args = File.ReadAllLines(self + ".role");
            if (args.Length >= 2 && args[0] == "--dormir") { Thread.Sleep(int.Parse(args[1]) * 1000); return 0; }
            if (args.Length >= 4 && args[0] == "--lancer-avec") { Spawn(args[1], args[2]); Thread.Sleep(int.Parse(args[3]) * 1000); return 0; }
            if (args.Length >= 3 && args[0] == "--lancer") { Spawn(args[1], "--dormir " + args[2]); Thread.Sleep(int.Parse(args[2]) * 1000); return 0; }
            if (args.Length >= 3 && args[0] == "--bruler") { Burn(int.Parse(args[1]), args[2]); return 0; }
            if (args.Length >= 3 && args[0] == "--rebelle") { Escape(int.Parse(args[1]), args[2]); return 0; }
            if (args.Length >= 4 && args[0] == "--lancer-quand")
            {
                // Faux launcher : démarre le jeu chaque fois que le fichier signal suivant apparaît.
                for (int n = 1, i = 0; i < 600; i++, Thread.Sleep(100)) if (File.Exists(args[1] + n)) { Spawn(args[2], args.Length > 4 ? args[4] : "--dormir " + args[3]); n++; }
                return 0;
            }
            if (args.Length >= 2 && args[0] == "--appli") return RunRealApp(args[1], args.Skip(2).ToArray());
            // Faux Steam : « -shutdown » ferme celui qui a été ouvert depuis le même fichier, comme le vrai.
            if (args.Length == 1 && args[0] == "-shutdown") { foreach (ProcInfo p in ProcessScanner.Snapshot().Where(p => p.Pid != Process.GetCurrentProcess().Id && NtPath.Same(ProcessScanner.PathOf(p), self))) using (Process old = Process.GetProcessById(p.Pid)) if (old.Handle != IntPtr.Zero && NtPath.Same(ProcessScanner.PathOf(p), self)) old.Kill(); return 0; }
            // Une copie renommée ne doit jamais relancer les tests, sinon elle se multiplierait.
            if (!Path.GetFileName(self).Equals("ProcessLightTests.exe", StringComparison.OrdinalIgnoreCase)) { Thread.Sleep(20000); return 0; }

            if (args.Length >= 2 && args[0] == "--verifier-steam") return CheckRealConfig(args[1]);

            DropDebugRight();
            work = Path.Combine(Path.GetDirectoryName(self), "essais é (x86) " + Process.GetCurrentProcess().Id);
            Directory.CreateDirectory(work);
            home = NtPath.Of(work);
            try
            {
                if (args.Length >= 2 && args[0] == "--apercu") { Preview(args[1], args.Length > 2 && args[2] == "clair"); return 0; }
                foreach (MethodInfo test in typeof(TestProgram).GetMethods(BindingFlags.NonPublic | BindingFlags.Static).Where(m => m.Name.StartsWith("Test_") && (args.Length < 2 || args[0] != "--seul" || Regex.IsMatch(m.Name, args[1]))))
                {
                    try { test.Invoke(null, null); passed++; Console.WriteLine("ok     " + test.Name.Substring(5).Replace('_', ' ')); }
                    catch (TargetInvocationException e) { failures++; Console.WriteLine("ECHEC  " + test.Name.Substring(5).Replace('_', ' ') + "\n       " + (e.InnerException.GetType() == typeof(Exception) ? e.InnerException.Message : e.InnerException.ToString())); }
                }
                Console.WriteLine(passed + " reussis, " + failures + " en echec");
                return failures == 0 ? 0 : 1;
            }
            finally
            {
                Registry.CurrentUser.DeleteSubKeyTree(RunKey, false);
                Leave();
            }
        }

        /// <summary>
        /// Ferme ce que les tests ont ouvert, et rien d'autre, puis supprime le dossier d'essai. Un programme qu'on ne tient pas est reconnu à son dossier,
        /// jamais à un numéro noté plus tôt : Windows les redonne, et on fermerait celui de quelqu'un d'autre (arrivé le 2026-12-23, une console).
        /// Un faux programme parti en retard est fermé aussi, sinon les essais suivants le verraient.
        /// </summary>
        private static void Leave()
        {
            foreach (Process p in started) try { if (!p.HasExited) p.Kill(); p.WaitForExit(2000); }
                catch (InvalidOperationException) { }
                catch (System.ComponentModel.Win32Exception) { }
            for (int i = 0; ; i++)
            {
                foreach (ProcInfo p in ProcessScanner.Snapshot()) using (Process late = Hold(p))
                    try { if (late != null) { late.Kill(); late.WaitForExit(2000); } }
                    catch (InvalidOperationException) { }
                    catch (System.ComponentModel.Win32Exception) { } // déjà en train de se fermer
                try { if (Directory.Exists(work)) Directory.Delete(work, true); return; }
                catch (Exception e) { if (i == 40 || !(e is IOException || e is UnauthorizedAccessException)) throw; }
                Thread.Sleep(250);
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct OneRight { public uint Count, Id, IdHigh, State; }
        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);
        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool AdjustTokenPrivileges(IntPtr token, bool all, ref OneRight right, int size, IntPtr former, IntPtr formerSize);

        /// <summary>
        /// ProcessLight tourne sans droits d'administrateur. Les machines de GitHub les donnent tous, et .NET active alors le droit de débogage,
        /// qui passe outre les refus simulés ici. Il est retiré pour de bon à ce programme et à ceux qu'il ouvre. Sans effet s'il ne l'a pas.
        /// </summary>
        private static void DropDebugRight()
        {
            IntPtr token;
            var debug = new OneRight { Count = 1, Id = 20, State = 4 }; // SeDebugPrivilege, SE_PRIVILEGE_REMOVED
            if (!OpenProcessToken(Process.GetCurrentProcess().Handle, 0x20, out token) || !AdjustTokenPrivileges(token, false, ref debug, 0, IntPtr.Zero, IntPtr.Zero))
                throw new System.ComponentModel.Win32Exception();
        }

        // ---- Masques ----

        private static Topology X3D() { return new Topology(Enumerable.Range(0, 8).Select(i => 3UL << (2 * i))); }

        private static void Test_masques_du_9800X3D()
        {
            Topology t = X3D();
            Equal(0xFFFFUL, t.All);
            Equal(0xFFFCUL, t.WithoutCore0);
            Equal(0x5555UL, t.WithoutSmt);
            Equal(0x5554UL, t.WithoutSmtNorCore0);
            Equal("Sans SMT ni cœur 0", t.Describe(0x5554));
            Equal("3 threads sur 16", t.Describe(0x7));
        }

        private static void Test_masque_hors_limites_ramene_aux_coeurs_presents()
        {
            var small = new Topology(new ulong[] { 1, 2, 4, 8 });
            Equal(0xCUL, small.Clamp(0xFFFC));
            Equal(0xFUL, small.Clamp(0xF0000));
            Equal(false, small.HasSmt);
        }

        private static void Test_coeurs_detectes_comme_Windows()
        {
            Equal(Environment.ProcessorCount, Topology.CountBits(Topology.Detect().All));
        }

        // ---- Classement ----

        private static ProcInfo Proc(int pid, int parent, string name, long created = 0) { return new ProcInfo { Pid = pid, ParentPid = parent, Name = name, CreateTime = created == 0 ? pid : created }; }

        private static Kind KindOf(ProcInfo p, bool steamGame, Rule rule, params ProcInfo[] others)
        {
            Seen(new List<ProcInfo>(), others.Concat(new[] { p }).ToArray());
            return Catalog.Classify(p, rule, steamGame).Kind;
        }

        /// <summary>Un passage du moteur : ces programmes sont ouverts, ceux de « before » l'étaient au passage précédent.</summary>
        private static List<ProcInfo> Seen(List<ProcInfo> before, params ProcInfo[] now)
        {
            ProcessScanner.Link(now.ToList(), before);
            return now.ToList();
        }

        private static void Test_jeux_connus_toujours_proteges()
        {
            foreach (string exe in new[] { "cs2.exe", "CS2.EXE", "EscapeFromTarkov.exe", "PioneerGame.exe" })
                Equal(Kind.Protected, KindOf(Proc(9, 1, exe), false, new Rule { Exe = exe, Protected = false }));
        }

        private static void Test_reponses_sur_les_noms_retenues_sans_se_melanger()
        {
            // Assez de noms pour vider plusieurs fois la liste des réponses gardées : une protection ne doit jamais s'y perdre.
            for (int i = 0; i < 5000; i++)
            {
                string exe = "invente" + i + ".exe";
                True(!Catalog.IsUntouchable(exe) && !Catalog.IsLauncher(exe) && Catalog.FindGame(exe) == null, exe);
                if (i % 500 != 0) continue;
                foreach (string shape in new[] { "{0}.exe", "{0}.EXE", "{0}" })
                {
                    Func<string, string> named = name => string.Format(shape, name);
                    Equal(true, Catalog.IsAntiCheat(named("BEService"))); Equal(true, Catalog.IsUntouchable(named("csrss"))); Equal(false, Catalog.IsAntiCheat(named("csrss")));
                    Equal("Counter-Strike 2", Catalog.FindGame(named("cs2")).Title); Equal("steam", Catalog.FamilyOf(named("steam")).Id); Equal(true, Catalog.IsLauncher(named("explorer")));
                    Equal("Mon titre", Catalog.TitleFor(named("invente" + i), "Mon titre")); Equal("Invente" + i, Catalog.TitleFor(named("invente" + i)));
                }
            }
        }

        private static void Test_noms_de_programmes_bien_ecrits()
        {
            Equal("Discord", Catalog.TitleFor("discord.exe")); Equal("Invite de commandes", Catalog.TitleFor("CMD.EXE")); Equal("Elden Ring", Catalog.TitleFor("eldenring.exe"));
            // Un nom mal écrit, enregistré par une ancienne version, est corrigé à la relecture ; les autres restent tels quels.
            RuleStore s = Store("noms");
            s.Save(new Rule { Exe = "obs64.exe", Title = "Obs64", MaskValue = 1 });
            s.Save(new Rule { Exe = "jeu.exe", Title = "Mon Jeu", MaskValue = 1 });
            RuleStore again = Store("noms");
            Equal("OBS Studio", again.Get("obs64.exe").Title); Equal("Mon Jeu", again.Get("jeu.exe").Title);
        }

        private static void Test_anticheats_et_Windows_intouchables()
        {
            foreach (string exe in new[] { "EasyAntiCheat_EOS.exe", "BEService_x64.exe", "EscapeFromTarkov_BE.exe", "faceitclient.exe", "vgc.exe", "csrss.exe", "dwm.exe" })
                Equal(Kind.Untouchable, KindOf(Proc(9, 1, exe), false, new Rule { Exe = exe }));
        }

        private static void Test_anticheats_ajoutes_le_24_decembre()
        {
            foreach (string exe in new[] { "denuvo-anti-cheat-update-service.exe", "denuvo-anti-cheat-crash-report.exe", "SGuard64.exe", "SGuardSvc64.exe", "SGuardUpdate64.exe", "EQU8.exe", "agent.x86.equ8.exe", "anticheat.x64.equ8.exe" })
            {
                Equal(true, Catalog.IsAntiCheat(exe)); Equal(Kind.Untouchable, KindOf(Proc(9, 1, exe), false, new Rule { Exe = exe }));
                Equal(false, Affinity.Allowed(exe, Kind.Normal)); Equal(false, Rule.AcceptsLauncher("jeu.exe", exe));
                Equal(Kind.Protected, KindOf(Proc(7, 6, "inconnu.exe"), false, null, Proc(6, 1, exe))); // ce qu'il démarre est un jeu
            }
            foreach (string exe in new[] { "guard64.exe", "equalizer.exe", "denuvo.exe" }) Equal(false, Catalog.IsUntouchable(exe));
        }

        /// <summary>Lancé par un launcher ou rangé avec les jeux : une règle « Appli » n'y change plus rien, sauf pour un logiciel connu.</summary>
        private static void Test_une_regle_d_appli_ne_fait_jamais_ouvrir_un_jeu()
        {
            Func<string, Rule> app = exe => new Rule { Exe = exe, MaskValue = 3 };
            foreach (string parent in new[] { "steam.exe", "EADesktop.exe", "Battle.net.exe", "RiotClientServices.exe", "start_protected_game.exe", "SGuard64.exe", "cs2.exe" })
                Equal(Kind.Protected, KindOf(Proc(7, 6, "inconnu.exe"), false, app("inconnu.exe"), Proc(6, 1, parent)));
            Equal(Kind.Protected, KindOf(Proc(7, 6, "inconnu.exe"), false, app("inconnu.exe"), Proc(5, 1, "steam.exe"), Proc(6, 5, "truc.exe")));
            ProcInfo placed = Proc(7, 6, "inconnu.exe");
            placed.Place = new GamePlace { Family = "epic" };
            Equal(Kind.Protected, KindOf(placed, false, app("inconnu.exe")));

            // Un navigateur ouvert depuis un launcher, ou un logiciel vendu par Steam : protégés d'office, mais le choix reste possible.
            foreach (string exe in new[] { "chrome.exe", "wallpaper64.exe", "obs64.exe" })
            {
                ProcInfo tool = Proc(7, 6, exe);
                tool.Place = new GamePlace { Family = "steam" };
                Equal(Kind.Protected, KindOf(tool, false, null, Proc(6, 1, "steam.exe"))); Equal(Kind.Normal, KindOf(tool, false, app(exe), Proc(6, 1, "steam.exe")));
            }
            // Ouvert depuis ce navigateur : ce n'est pas forcément un jeu, on demande.
            Equal(Kind.Protected, KindOf(Proc(7, 6, "inconnu.exe"), false, null, Proc(5, 1, "steam.exe"), Proc(6, 5, "chrome.exe")));
            Equal(Kind.Normal, KindOf(Proc(7, 6, "inconnu.exe"), false, app("inconnu.exe"), Proc(5, 1, "steam.exe"), Proc(6, 5, "chrome.exe")));
            // Un simple doute pendant un jeu Steam, ou un programme ouvert à la main : le choix de l'utilisateur compte.
            Equal(Kind.Normal, KindOf(Proc(7, 6, "discord.exe"), true, app("discord.exe")));
            Equal(Kind.Normal, KindOf(Proc(7, 6, "inconnu.exe"), false, app("inconnu.exe"), Proc(6, 1, "explorer.exe")));
        }

        private static void Test_enfant_d_un_launcher_protege()
        {
            ProcInfo steam = Proc(5, 1, "steam.exe"), middle = Proc(6, 5, "truc.exe");
            Equal(Kind.Protected, KindOf(Proc(7, 6, "inconnu.exe"), false, null, steam, middle));
            Equal(Kind.Protected, KindOf(Proc(7, 6, "inconnu.exe"), false, null, Proc(6, 1, "start_protected_game.exe")));
            Equal(Kind.Launcher, KindOf(steam, false, null));
            Equal(Kind.Launcher, KindOf(Proc(8, 5, "steamwebhelper.exe"), false, null, steam));
        }

        private static void Test_orphelin_protege_seulement_si_un_jeu_Steam_tourne()
        {
            Equal(Kind.Protected, KindOf(Proc(7, 6, "inconnu.exe"), true, null));
            Equal(Kind.Normal, KindOf(Proc(7, 6, "inconnu.exe"), false, null));
            Equal(Kind.Normal, KindOf(Proc(7, 6, "discord.exe"), true, null, Proc(6, 1, "explorer.exe")));
            // Numéro de parent réutilisé par un processus plus récent : ce n'est pas un parent.
            Equal(Kind.Protected, KindOf(Proc(7, 6, "inconnu.exe", 100), true, null, Proc(6, 1, "explorer.exe", 200)));
        }

        private static void Test_launcher_ferme_retenu_tant_que_le_jeu_tourne()
        {
            Func<ProcInfo> epic = () => Proc(5, 1, "EpicGamesLauncher.exe"), middle = () => Proc(6, 5, "truc.exe"), game = () => Proc(7, 6, "inconnu.exe");
            Action<string, ProcInfo, Kind, string> check = delegate(string what, ProcInfo p, Kind kind, string family)
            {
                Classification c = Catalog.Classify(p, null, false);
                True(c.Kind == kind && c.Family == family, what + ", obtenu " + c.Kind + " " + c.Family);
            };

            // Tout se ferme derrière le jeu, l'un après l'autre.
            List<ProcInfo> seen = Seen(new List<ProcInfo>(), epic(), middle(), game());
            check("tout ouvert", seen.Last(), Kind.Protected, "epic");
            seen = Seen(seen, middle(), game());
            check("launcher fermé", seen.Last(), Kind.Protected, "epic");
            seen = Seen(seen, game());
            check("intermédiaire fermé aussi", seen.Last(), Kind.Protected, "epic");
            for (int i = 0; i < 50; i++) seen = Seen(seen, game());
            check("longtemps après", seen.Last(), Kind.Protected, "epic");
            seen = Seen(seen, Proc(6, 1, "explorer.exe", 500), game());
            check("numéro du parent repris par un autre programme", seen.Last(), Kind.Protected, "epic");

            // Le jeu n'apparaît qu'une fois son launcher fermé.
            seen = Seen(Seen(new List<ProcInfo>(), epic(), middle()), game());
            check("jeu vu après la fermeture", seen.Last(), Kind.Protected, "epic");

            // On ne retient que ce qu'on a vu, et seulement pour cette partie.
            check("launcher jamais vu", Seen(new List<ProcInfo>(), game()).Last(), Kind.Normal, null);
            seen = Seen(seen, Proc(8, 1, "explorer.exe"), Proc(9, 8, "inconnu.exe"));
            check("même programme lancé par l'utilisateur", seen.Last(), Kind.Normal, null);
            seen = Seen(Seen(new List<ProcInfo>(), epic(), middle()), Proc(7, 6, "inconnu.exe", 2));
            check("plus vieux que son prétendu parent", seen.Last(), Kind.Normal, null);

            // Une règle « Appli » n'y change rien : venu d'un launcher, c'est un jeu.
            seen = Seen(Seen(new List<ProcInfo>(), epic(), middle()), game());
            Equal(Kind.Protected, Catalog.Classify(seen.Last(), new Rule { Exe = "inconnu.exe" }, false).Kind);
            // Parent retenu mais fermé pendant un jeu Steam : toujours le doute, donc protégé.
            seen = Seen(Seen(new List<ProcInfo>(), Proc(6, 1, "truc.exe")), game());
            Equal(Kind.Protected, Catalog.Classify(seen.Last(), null, true).Kind);
        }

        // ---- Dossiers de jeux ----

        /// <summary>Une copie du programme de test sous ce chemin, démarrée. Son parent n'est pas un launcher.</summary>
        private static Process FakeAt(string file, string args = "--dormir 30")
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file));
            if (!File.Exists(file)) File.Copy(self, file);
            Process p = Spawn(file, args);
            started.Add(p);
            return p;
        }

        /// <summary>Un dossier Steam d'essai, avec ses bibliothèques. Le vrai n'est pas consulté.</summary>
        private static string FakeLibraries(string name, params string[] more)
        {
            string root = Path.Combine(work, name), list = Path.Combine(root, "steamapps", "libraryfolders.vdf");
            foreach (string library in new[] { root }.Concat(more)) Directory.CreateDirectory(Path.Combine(library, "steamapps", "common"));
            File.WriteAllText(list, "\"libraryfolders\"\n{\n" + string.Concat(new[] { root }.Concat(more).Select((l, i) => "\t\"" + i + "\"\n\t{\n\t\t\"path\"\t\t\"" + l.Replace("\\", "\\\\") + "\"\n\t\t\"label\"\t\t\"\"\n\t\t\"apps\"\n\t\t{\n\t\t\t\"730\"\t\t\"1\"\n\t\t}\n\t}\n")) + "}\n");
            return root;
        }

        private static void Manifest(string library, int id, string name, string folder)
        {
            File.WriteAllText(Path.Combine(library, "steamapps", "appmanifest_" + id + ".acf"), "\"AppState\"\n{\n\t\"appid\"\t\t\"" + id + "\"\n\t\"Universe\"\t\t\"1\"\n\t\"LauncherPath\"\t\t\"C:\\\\Steam\\\\steam.exe\"\n\t\"name\"\t\t\"" + name.Replace("\"", "\\\"") + "\"\n\t\"StateFlags\"\t\t\"4\"\n\t\"installdir\"\t\t\"" + folder + "\"\n\t\"UserConfig\"\n\t{\n\t\t\"name\"\t\t\"autre\"\n\t}\n}\n");
        }

        private static void Test_chemin_lu_sans_ouvrir_le_programme()
        {
            Process p = Fake("applichemin.exe", "--dormir 20");
            ProcInfo info = Snap(p.Id);
            Equal(NtPath.Of(work) + "applichemin.exe", ProcessScanner.PathOf(info));
            True(ProcessScanner.PathOf(info).StartsWith(@"\Device\"), "chemin donné par le noyau");
            Equal(true, NtPath.Same(ProcessScanner.PathOf(info), Path.Combine(work, "APPLICHEMIN.exe"))); Equal(false, NtPath.Same(ProcessScanner.PathOf(info), self));
            // Programme sans chemin, fermé, ou numéro déjà repris : on ne sait pas, et on le dit.
            Equal(null, ProcessScanner.PathOf(new ProcInfo { Pid = 4, Name = "System" }));
            Equal(null, ProcessScanner.PathOf(new ProcInfo { Pid = p.Id, Name = "autre.exe" }));
            Equal(null, ProcessScanner.PathOf(new ProcInfo { Pid = 0x7FFFFFF0, Name = "absent.exe" }));
            // Un chemin plus long que le premier essai de lecture.
            string deep = Path.Combine(work, new string('a', 240 - work.Length - 17), "applilongue.exe");
            string read = ProcessScanner.PathOf(Snap(FakeAt(deep).Id));
            True(read.Length > 256, "chemin de " + read.Length + " caractères");
            Equal(NtPath.Of(Path.GetDirectoryName(deep)) + "applilongue.exe", read); Equal(deep, NtPath.ToDos(read)); Equal(null, NtPath.ToDos(@"\Device\Inconnu\applilongue.exe"));
            // Presque tous les programmes de cette session en ont un.
            int session = Process.GetCurrentProcess().SessionId;
            List<ProcInfo> mine = ProcessScanner.Snapshot().Where(o => o.SessionId == session && !Catalog.IsUntouchable(o.Name)).ToList();
            True(mine.Count(o => ProcessScanner.PathOf(o) != null) >= mine.Count * 0.9, "chemins lus");
        }

        private static void Test_le_dossier_ajoute_une_protection_sans_en_retirer()
        {
            var steam = new GamePlace { Family = "steam", AppId = 42, Title = "Jeu" };
            Func<string, GamePlace, string, ProcInfo> at = delegate(string name, GamePlace place, string path) { ProcInfo p = Proc(7, 6, name); p.Place = place; p.Path = path; return p; };
            const string elsewhere = @"\Device\HarddiskVolume3\Outils\inconnu.exe";
            // Rangé avec les jeux : protégé, quelle que soit la règle.
            ProcInfo found = at("inconnu.exe", steam, null);
            Classification c = Catalog.Classify(found, null, false);
            Equal(Kind.Protected, c.Kind); Equal(true, c.ByPlace);
            Equal(Kind.Protected, Catalog.Classify(found, new Rule { Exe = "inconnu.exe" }, false).Kind);
            Equal(Kind.Protected, Catalog.Classify(at("inconnu.exe", null, elsewhere), new Rule { Exe = "inconnu.exe", Protected = true }, false).Kind);
            // Rangé ailleurs : aucune protection ne disparaît.
            Equal(Kind.Protected, KindOf(at("cs2.exe", null, elsewhere), false, null));
            Equal(Kind.Protected, KindOf(at("inconnu.exe", null, elsewhere), false, null, Proc(6, 1, "steam.exe")));
            Equal(Kind.Protected, KindOf(at("inconnu.exe", null, elsewhere), true, null));
            Equal(Kind.Untouchable, KindOf(at("BEService.exe", steam, null), false, new Rule { Exe = "BEService.exe" }));
            // Sans chemin, ou dans un dossier quelconque : comme avant.
            Equal(Kind.Normal, KindOf(at("inconnu.exe", null, null), false, null)); Equal(Kind.Normal, KindOf(at("inconnu.exe", null, elsewhere), false, null));
        }

        private static void Test_jeu_reconnu_dans_une_bibliotheque_Steam()
        {
            string second = Path.Combine(work, "Autre disque (jeux)"), root = FakeLibraries("steam-biblio", second), away = Path.Combine(work, "deplace");
            Manifest(root, 4242, "Jeu \"d'essai\" n° 1", "JeuEssai"); Manifest(second, 5151, "Deuxième jeu", "Deuxieme");
            Manifest(second, 60, "Partagé A", "Commun"); Manifest(second, 70, "Partagé B", "Commun"); Manifest(second, 80, "Déplacé", "Deplace");
            string common = Path.Combine(second, "steamapps", "common"), link = Path.Combine(common, "Deplace");
            Directory.CreateDirectory(away);
            using (Process mk = Process.Start(new ProcessStartInfo("cmd.exe", "/c mklink /J \"" + link + "\" \"" + away + "\"") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true })) mk.WaitForExit();
            try
            {
                Topology t = Topology.Detect();
                RuleStore s = Store("biblio");
                var engine = new Engine(s, t, new Steam(root));
                Process game = FakeAt(Path.Combine(root, @"steamapps\common\JeuEssai\bin\win64\jeubiblio1.exe"));
                FakeAt(Path.Combine(common, @"Deuxieme\jeubiblio2.exe")); FakeAt(Path.Combine(common, @"Commun\jeubiblio3.exe")); FakeAt(Path.Combine(common, @"SansFiche\jeubiblio4.exe"));
                FakeAt(Path.Combine(link, "jeubiblio5.exe")); FakeAt(Path.Combine(root, "horsbiblio.exe")); FakeAt(Path.Combine(common, @"Deuxieme\cs2.exe"));
                List<ProgramEntry> seen = engine.Tick();
                Action<string, Kind, int, string> check = delegate(string exe, Kind kind, int id, string title)
                {
                    ProgramEntry e = seen.Single(x => x.Exe == exe);
                    True(e.Kind == kind && e.AppId == id && e.Title == title && e.Family == (kind == Kind.Protected ? "steam" : null), exe + ", obtenu " + e.Kind + " " + e.AppId + " " + e.Title + " " + e.Family);
                };
                check("jeubiblio1.exe", Kind.Protected, 4242, "Jeu \"d'essai\" n° 1");
                check("jeubiblio2.exe", Kind.Protected, 5151, "Deuxième jeu");
                check("jeubiblio3.exe", Kind.Protected, 0, "Jeubiblio3"); // deux jeux dans ce dossier : on ne devine pas lequel
                check("jeubiblio4.exe", Kind.Protected, 0, "Jeubiblio4");
                check("jeubiblio5.exe", Kind.Protected, 80, "Déplacé"); // jeu déplacé par une jonction
                check("horsbiblio.exe", Kind.Normal, 0, "Horsbiblio"); // le dossier de Steam lui-même n'est pas une bibliothèque
                Equal(5151, seen.Single(e => e.Exe == "cs2.exe").AppId); Equal(true, seen.Single(e => e.Exe == "cs2.exe").Locked);
                Equal(null, engine.Folders.LastError);

                // Reconnu comme jeu : aucune règle ne l'ouvre, même « Appli », et ça se voit.
                s.Save(new Rule { Exe = "jeubiblio1.exe", Title = "Essai", Protected = true, MaskValue = 3, AppId = 4242 }); engine.Tick();
                Equal(t.All, Mask(game));
                s.Save(new Rule { Exe = "jeubiblio1.exe", Title = "Essai", MaskValue = 3 });
                seen = engine.Tick();
                Equal(t.All, Mask(game)); Equal(Kind.Protected, seen.Single(e => e.Exe == "jeubiblio1.exe").Kind); Equal(null, seen.Single(e => e.Exe == "jeubiblio1.exe").Applied);
                Proof useless = Proof.Of(s.Get("jeubiblio1.exe"), seen.Single(e => e.Exe == "jeubiblio1.exe"), null, null, SteamLinkState.Manual, t);
                Equal(Verdict.Problem, useless.Verdict); Equal("Sans effet", useless.Word); True(useless.Next.Contains("Jeu protégé"), useless.Next);
                List<Returned> back;
                engine.Delete(new[] { "jeubiblio1.exe" }, out back);
                Equal(0, back.Count); Equal(t.All, Mask(game));

                // Réglé par une version d'avant, encore ouvert : il garde ses cœurs jusqu'à sa fermeture, on ne l'ouvre pas pour les lui rendre.
                game.ProcessorAffinity = new IntPtr(3);
                var before = new Originals(s.DataDirectory);
                before.Add(Snap(game.Id), t.All, 3); before.Save();
                engine = new Engine(s, t, new Steam(root)); engine.Tick(); engine.Tick();
                Equal(3UL, Mask(game));

                // Une bibliothèque ajoutée pendant que ProcessLight tourne, puis une liste interdite : le reste marche, et ça se voit.
                string third = Path.Combine(work, "biblio-3");
                FakeLibraries("steam-biblio", second, third); Manifest(third, 90, "Troisième", "Trois");
                FakeAt(Path.Combine(third, @"steamapps\common\Trois\jeubiblio6.exe"));
                seen = engine.Tick();
                check("jeubiblio6.exe", Kind.Protected, 90, "Troisième");
                string list = Path.Combine(root, @"steamapps\libraryfolders.vdf");
                Deny(list, true);
                try
                {
                    engine = new Engine(s, t, new Steam(root)); seen = engine.Tick();
                    check("jeubiblio1.exe", Kind.Protected, 4242, "Jeu \"d'essai\" n° 1"); Equal(Kind.Normal, seen.Single(e => e.Exe == "jeubiblio6.exe").Kind);
                    var watch = Watching(s, engine, new SteamLink(s, s.DataDirectory, null, () => false, id => false), t);
                    watch.Pass(false);
                    True(watch.Current.Single().Text.StartsWith("ProcessLight n'arrive pas à lire la liste des jeux installés : "), "refus montré");
                    Deny(list, false);
                    watch.Pass(false); Equal(0, watch.Current.Count); // et il disparaît sans rien relancer, fenêtre fermée
                }
                finally { Deny(list, false); }

                // Fiche incomplète : le jeu reste protégé, sans nom, et la raison se voit jusqu'à ce que Steam la réécrive.
                File.WriteAllText(Path.Combine(second, "steamapps", "appmanifest_81.acf"), "\"AppState\"\n{\n\t\"appid\"\t\t\"81\"\n");
                engine = new Engine(s, t, new Steam(root)); seen = engine.Tick();
                check("jeubiblio4.exe", Kind.Protected, 0, "Jeubiblio4"); check("jeubiblio2.exe", Kind.Protected, 5151, "Deuxième jeu");
                Equal("« appmanifest_81.acf », écrit par Steam, est incomplet.", engine.Folders.LastError);
                Manifest(second, 81, "Retrouvé", "SansFiche");
                Thread.Sleep(2100); seen = engine.Tick();
                check("jeubiblio4.exe", Kind.Protected, 81, "Retrouvé"); Equal(null, engine.Folders.LastError);
            }
            finally { foreach (int i in Enumerable.Range(1, 6)) KillAll("jeubiblio" + i); KillAll("horsbiblio"); KillAll("cs2"); Directory.Delete(link); }
        }

        /// <summary>Formats relevés dans les fichiers et le registre de chaque launcher, reproduits ici : aucun n'est installé sur le PC de développement.</summary>
        private static void Test_jeux_declares_par_Epic_GOG_et_Ubisoft()
        {
            string items = Path.Combine(work, "epic"), games = Path.Combine(work, "autres jeux");
            Directory.CreateDirectory(items);
            Action<string, string, string, string> epic = (file, folder, title, kinds) => File.WriteAllText(Path.Combine(items, file + ".item"), "{\"FormatVersion\":0,\"DisplayName\":\"" + title + "\",\"InstallLocation\":\"" + folder.Replace("\\", "\\\\") + "\"" + (kinds == null ? "" : ",\"AppCategories\":[" + kinds + "]") + "}");
            epic("a", Path.Combine(games, "JeuEpic"), "Jeu Epic", "\"public\",\"games\",\"applications\""); epic("b", Path.Combine(games, "Moteur"), "Moteur 3D", "\"public\",\"engines\"");
            epic("c", Path.GetPathRoot(work), "Disque entier", "\"games\""); epic("d", Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Program Files", "\"games\""); epic("e", "", "Sans dossier", null);
            File.WriteAllText(Path.Combine(items, "abime.item"), "{\"DisplayName\":");
            string gog = RunKey + "\\gog", ubisoft = RunKey + "\\ubisoft";
            Action<string, string, string> set = delegate(string key, string name, string value) { using (RegistryKey k = Registry.CurrentUser.CreateSubKey(key)) k.SetValue(name, value); };
            set(gog + "\\1", "path", Path.Combine(games, "JeuGog")); set(gog + "\\1", "gameName", "Jeu GOG"); set(gog + "\\1", "dependsOn", "");
            set(gog + "\\2", "path", Path.Combine(games, "JeuGog")); set(gog + "\\2", "gameName", "Extension"); set(gog + "\\2", "dependsOn", "1");
            set(ubisoft + "\\3", "InstallDir", Path.Combine(games, "JeuUbi").Replace('\\', '/') + "/");
            var others = new OtherLibraries { EpicManifests = items, Hive = Registry.CurrentUser, GogGames = gog, UbisoftInstalls = ubisoft };

            foreach (string folder in new[] { "JeuEpic", "Moteur", "JeuGog", "JeuUbi", "Ailleurs" }) FakeAt(Path.Combine(games, folder, "autre" + folder + ".exe"));
            try
            {
                var engine = new Engine(Store("autres-jeux"), Topology.Detect(), null, others);
                List<ProgramEntry> seen = engine.Tick();
                Func<string, string> what = delegate(string exe) { ProgramEntry e = seen.Single(x => x.Exe == exe); return e.Kind + " " + e.Family + " " + e.Title; };
                Equal("Protected epic Jeu Epic", what("autreJeuEpic.exe")); Equal("Protected gog Jeu GOG", what("autreJeuGog.exe")); Equal("Protected ubisoft AutreJeuUbi", what("autreJeuUbi.exe"));
                Equal("Normal  AutreMoteur", what("autreMoteur.exe")); Equal("Normal  AutreAilleurs", what("autreAilleurs.exe"));
                // Un fichier abîmé n'empêche pas de reconnaître les autres jeux, mais il se voit, jusqu'à ce qu'Epic le réécrive.
                Equal("« abime.item », écrit par Epic Games, est abîmé.", engine.Folders.LastError);
                epic("abime", Path.Combine(games, "Ailleurs"), "Réparé", null);
                seen = engine.Tick();
                Equal(null, engine.Folders.LastError); Equal("Protected epic Réparé", what("autreAilleurs.exe"));
                // Rien d'installé : rien de reconnu, et aucune erreur.
                engine = new Engine(Store("autres-jeux"), Topology.Detect(), null, new OtherLibraries { EpicManifests = Path.Combine(work, "absent"), Hive = Registry.CurrentUser, GogGames = "Absent", UbisoftInstalls = "Absent" });
                seen = engine.Tick();
                Equal("Normal  AutreJeuEpic", what("autreJeuEpic.exe")); Equal(null, engine.Folders.LastError);
            }
            finally { foreach (string folder in new[] { "JeuEpic", "Moteur", "JeuGog", "JeuUbi", "Ailleurs" }) KillAll("autre" + folder); }
        }

        private static void Test_Launcher_exe_n_est_Rockstar_que_dans_son_dossier()
        {
            const string home = @"C:\Program Files\Rockstar Games\Launcher\", other = @"D:\Outils\Launcher.exe";
            foreach (string exe in new[] { "Launcher.exe", "LauncherPatcher.exe" })
            {
                Equal("rockstar", Catalog.FamilyOf(exe, home + exe).Id); Equal("rockstar", Catalog.FamilyOf(exe, @"\Device\HarddiskVolume7\ROCKSTAR GAMES\launcher\" + exe).Id);
                Equal("rockstar", Catalog.FamilyOf(exe).Id); // chemin inconnu : comme avant
                Equal(null, Catalog.FamilyOf(exe, @"D:\Outils\" + exe)); Equal(null, Catalog.FamilyOf(exe, home + @"Autre\" + exe));
            }
            Equal("epic", Catalog.FamilyOf("EpicGamesLauncher.exe", @"D:\Outils\EpicGamesLauncher.exe").Id); // les autres noms suffisent
            Equal(false, Affinity.Allowed("Launcher.exe", Kind.Normal, home + "Launcher.exe")); Equal(true, Affinity.Allowed("Launcher.exe", Kind.Normal, other)); Equal(false, Affinity.Allowed("Launcher.exe", Kind.Normal));

            // Ce qu'un autre Launcher.exe démarre reste protégé, mais n'est plus attribué à Rockstar.
            ProcInfo steam = Proc(5, 1, "steam.exe"), middle = Proc(6, 5, "Launcher.exe"), game = Proc(7, 6, "inconnu.exe");
            middle.Path = other;
            Seen(new List<ProcInfo>(), steam, middle, game);
            Classification c = Catalog.Classify(game, null, false);
            Equal(Kind.Protected, c.Kind); Equal("steam", c.Family);
            middle = Proc(6, 5, "Launcher.exe"); game = Proc(7, 6, "inconnu.exe");
            middle.Path = other;
            Seen(new List<ProcInfo>(), middle, game);
            c = Catalog.Classify(game, null, false);
            Equal(Kind.Protected, c.Kind); Equal(null, c.Family);
            c = Catalog.Classify(middle, null, false);
            Equal(Kind.Normal, c.Kind); Equal(false, c.Locked);
        }

        private static void Test_seul_le_bon_Launcher_exe_est_regle()
        {
            Topology t = Topology.Detect(); // des masques qui existent dès 4 threads
            RuleStore s = Store("launchers-homonymes");
            var engine = new Engine(s, t);
            string home = Path.Combine(work, @"Rockstar Games\Launcher\Launcher.exe"), mine = Path.Combine(work, @"Mon jeu\Launcher.exe"), tool = Path.Combine(work, @"Outil\Launcher.exe");
            Process rockstar = FakeAt(home), chosen = FakeAt(mine), app = FakeAt(tool);
            Action<ulong, ulong, ulong> masks = delegate(ulong a, ulong b, ulong c) { engine.Tick(); Equal(a, Mask(rockstar)); Equal(b, Mask(chosen)); Equal(c, Mask(app)); };

            s.Save(new Rule { Exe = "jeurockstar.exe", Title = "Jeu Rockstar", Protected = true, MaskValue = 3, Launcher = "rockstar" });
            masks(3, t.All, t.All);
            // Le launcher choisi avec « Autre… » : lui seul, et ce n'est pas le même que celui de Rockstar.
            s.Save(new Rule { Exe = "monjeu.exe", Title = "Mon jeu", Protected = true, MaskValue = 0xC, LauncherPath = mine });
            masks(3, 0xC, t.All);
            Equal(LauncherState.Applied, engine.LauncherOf("jeurockstar.exe").State); Equal(LauncherState.Applied, engine.LauncherOf("monjeu.exe").State);
            // Une règle d'appli vise un fichier précis, pas tous ceux qui portent ce nom.
            s.Save(new Rule { Exe = "Launcher.exe", Title = "Outil", MaskValue = 6, File = tool });
            masks(3, 0xC, 6);
            ProgramEntry seen = engine.Tick().Single(e => e.Exe == "Launcher.exe");
            Equal(Kind.Normal, seen.Kind); Equal(1, seen.Count); Equal(1, seen.Masks.Count); Equal(ApplyResult.Applied, seen.Applied.Value); Equal(tool, seen.File);

            List<Returned> back;
            engine.Delete(new[] { "monjeu.exe" }, out back);
            Equal(chosen.Id, back.Single().Program.Pid);
            masks(3, t.All, 6);
            // Enregistrée sans emplacement, par exemple dans un fichier reçu : tous les autres, mais jamais le launcher de Rockstar.
            s.Save(new Rule { Exe = "Launcher.exe", Title = "Outil", MaskValue = 6 });
            masks(3, 6, 6);
            engine.Delete(new[] { "Launcher.exe" }, out back);
            Equal(2, back.Count); masks(3, t.All, t.All);
            s.Delete("jeurockstar.exe"); masks(t.All, t.All, t.All);
            KillAll("Launcher");
        }

        /// <summary>Un jeu désigné comme launcher avec « Autre… » serait ouvert : rangé avec les jeux, il ne l'est plus, même dans une règle d'avant.</summary>
        private static void Test_launcher_choisi_jamais_ouvert_dans_une_bibliotheque()
        {
            Topology t = Topology.Detect();
            string root = FakeLibraries("steam-launcher"), file = Path.Combine(root, @"steamapps\common\Jeu\lanceurbiblio.exe");
            Manifest(root, 11, "Jeu", "Jeu");
            RuleStore s = Store("launcher-biblio");
            var rule = new Rule { Exe = "jeubiblio.exe", Title = "Jeu", Protected = true, MaskValue = 3, LauncherPath = file };
            s.Save(rule);
            Process launcher = FakeAt(file);
            var engine = new Engine(s, t, new Steam(root));
            Equal(Kind.Protected, engine.Tick().Single(e => e.Exe == "lanceurbiblio.exe").Kind);
            Equal(t.All, Mask(launcher)); Equal(true, engine.IsGameFile(file)); Equal(false, engine.IsGameFile(self)); Equal(LauncherState.IsGame, engine.LauncherOf("jeubiblio.exe").State);
            Proof proof = Proof.Of(rule, new ProgramEntry { Exe = rule.Exe, Title = rule.Title }, null, engine.LauncherOf("jeubiblio.exe"), SteamLinkState.Manual, t);
            Equal(Verdict.Problem, proof.Verdict); Equal("Sans effet", proof.Word); True(proof.How.Contains("rangé avec vos jeux"), proof.How);
            // Et il ne se choisit plus : la page le dit, et garde le launcher d'avant.
            s.Save(new Rule { Exe = "jeubiblio.exe", Title = "Jeu", Protected = true, MaskValue = 3, Launcher = "epic" });
            MainWindow ui = Ui(Watching(s, engine, new SteamLink(s, s.DataDirectory, null, () => false, id => false), t), Short("launcher-biblio", new FakePower()));
            ui.Update(engine.Tick()); Part<RadioButton>(ui, "TabRules").IsChecked = true; ui.Select("jeubiblio.exe");
            ui.ChooseLauncher(file);
            True(Part<TextBlock>(ui, "Status").Text.StartsWith("Ce fichier est rangé avec vos jeux"), Part<TextBlock>(ui, "Status").Text); Equal(false, Part<Button>(ui, "Save").IsEnabled);
            ui.ChooseLauncher(self);
            Equal(true, Part<Button>(ui, "Save").IsEnabled); // ailleurs, le choix reste libre
            ui.Window.Close();
            s.Delete("jeubiblio.exe"); engine.Tick();
            Equal(t.All, Mask(launcher));
            KillAll("lanceurbiblio");
        }

        private static void Test_classement_retrouve_apres_suppression_de_la_regle()
        {
            Topology t = Topology.Detect();
            string root = FakeLibraries("steam-retour");
            Manifest(root, 12, "Logiciel", "Logiciel");
            RuleStore s = Store("retour-classement");
            var engine = new Engine(s, t, new Steam(root));
            Process app = FakeAt(Path.Combine(root, @"steamapps\common\Logiciel\wallpaper32.exe"));
            MainWindow ui = Ui(Watching(s, engine, new SteamLink(s, s.DataDirectory, null, () => false, id => false), t), Short("retour-classement", new FakePower()));
            Part<CheckBox>(ui, "ShowAll").IsChecked = true;
            ui.Update(engine.Tick());
            ui.Select("wallpaper32.exe");
            Func<string> mode = () => Part<RadioButton>(ui, "ModeProtected").IsChecked == true ? "jeu" : "appli";
            Equal("jeu", mode());
            Part<RadioButton>(ui, "ModeNormal").IsChecked = true;
            s.Save(new Rule { Exe = "wallpaper32.exe", Title = "Logiciel", MaskValue = 3 });
            ui.Update(engine.Tick());
            Equal("appli", mode()); Equal(3UL, Mask(app));
            DeleteRule(ui);
            Equal("jeu", mode()); Equal(t.All, Mask(app)); Equal("Règle supprimée, cœurs d'origine rendus.", Part<TextBlock>(ui, "Status").Text);
            KillAll("wallpaper32");
            ui.Window.Close();
        }

        private static void Test_page_d_un_programme_range_avec_les_jeux()
        {
            Topology t = X3D();
            var s = new RuleStore(Path.Combine(work, "page-biblio"), t);
            var place = new GamePlace { Family = "steam", AppId = 431960, Title = "Wallpaper Engine" };
            var programs = new List<ProgramEntry> { new ProgramEntry { Exe = "wallpaper64.exe", Title = "Wallpaper Engine", Kind = Kind.Protected, ByPlace = true, Place = place, Family = "steam", AppId = 431960, Count = 1, HasWindow = true },
                new ProgramEntry { Exe = "autre.exe", Title = "Jeu Epic", Kind = Kind.Protected, ByPlace = true, Place = new GamePlace { Family = "epic" }, Family = "epic", Game = true, Count = 1, HasWindow = true } };
            MainWindow ui = Ui(Watching(s, new Engine(s, t), new SteamLink(s, s.DataDirectory, null, () => false, id => false), t), Short("page-biblio", new FakePower()));
            ui.Update(programs);
            Func<string> note = () => Part<TextBlock>(ui, "ModeNote").Text;
            ui.Select("wallpaper64.exe");
            Equal(true, Part<RadioButton>(ui, "ModeProtected").IsChecked); Equal(true, Part<RadioButton>(ui, "ViaSteam").IsChecked);
            True(note().StartsWith("Il est rangé avec vos jeux Steam") && note().Contains("Pour régler ce logiciel, choisissez « Appli »"), note());
            // L'utilisateur corrige : c'est un logiciel.
            Equal(true, Part<RadioButton>(ui, "ModeNormal").IsEnabled);
            Part<RadioButton>(ui, "ModeNormal").IsChecked = true;
            True(!note().Contains("rangé avec"), note());
            ui.Select("autre.exe");
            Equal(true, Part<RadioButton>(ui, "ViaLauncher").IsChecked); True(note().StartsWith("Il est rangé avec vos jeux Epic Games"), note());
            // Un jeu : « Appli » ne se choisit pas, même si une ancienne règle le dit, et enregistrer en fait un jeu protégé.
            Equal(false, Part<RadioButton>(ui, "ModeNormal").IsEnabled); True(!note().Contains("choisissez « Appli »"), note());
            s.Save(new Rule { Exe = "autre.exe", Title = "Jeu Epic", MaskValue = 3 });
            ui.Update(programs); ui.Select("autre.exe");
            Equal(true, Part<RadioButton>(ui, "ModeProtected").IsChecked); Equal(false, Part<RadioButton>(ui, "ModeNormal").IsEnabled);
            Equal("Sans effet", Part<TextBlock>(ui, "ProofWord").Text); Equal(true, Part<Button>(ui, "Save").IsEnabled);
            string games = Path.Combine(work, "import-jeu.json");
            RuleFile.Export(games, new[] { new Rule { Exe = "autre.exe", Title = "Jeu Epic", MaskValue = 1 }, new Rule { Exe = "wallpaper64.exe", Title = "Wallpaper Engine", MaskValue = 1 } }, t);
            ui.ShowImport(games);
            Equal("Jeu Epic refusée, Wallpaper Engine proposée", string.Join(", ", Part<ItemsControl>(ui, "ImportList").Items.Cast<ImportItem>().Select(i => i.Title + (i.Rule == null ? " refusée" : " proposée"))));
            ui.Select("autre.exe"); SaveRule(ui);
            Equal(true, s.Get("autre.exe").Protected); Equal("epic", s.Get("autre.exe").Launcher);
            s.Delete("autre.exe"); ui.Update(programs);

            // Une règle pour un « Launcher.exe » sans rapport avec Rockstar s'exporte et se réimporte ; celle d'un vrai launcher reste refusée.
            programs.Add(new ProgramEntry { Exe = "Launcher.exe", Title = "Launcher", Count = 1, HasWindow = true, File = @"D:\Outils\Launcher.exe" });
            ui.Update(programs);
            ui.Select("Launcher.exe");
            Equal(@"Launcher.exe  ·  D:\Outils", Part<TextBlock>(ui, "DExe").Text); // plusieurs programmes ont ce nom : on dit lequel
            SaveRule(ui);
            Equal(@"D:\Outils\Launcher.exe", s.Get("Launcher.exe").File);
            string file = Path.Combine(work, "launcher-export.json");
            RuleFile.Export(file, s.All().Concat(new[] { new Rule { Exe = "EpicGamesLauncher.exe", Title = "Epic", MaskValue = 3 }, new Rule { Exe = "autre.exe", Title = "Piégée", MaskValue = 3, File = @"\\serveur\autre.exe" } }), t);
            List<ImportItem> plan = RuleFile.Read(file).Plan(new RuleStore(Path.Combine(work, "page-biblio-2"), t), t, exe => false);
            Equal(@"Epic refusée, Launcher D:\Outils\Launcher.exe, Piégée refusée", string.Join(", ", plan.Select(i => i.Title + " " + (i.Rule == null ? "refusée" : i.Rule.File))));
            ui.Window.Close();
        }

        // ---- Tout remettre comme avant ----

        /// <summary>Un ProcessLight entier sur des dossiers d'essai, qu'on peut relancer.</summary>
        private sealed class Bench
        {
            public readonly string Root;
            public readonly FakePower Power = new FakePower();
            public readonly DateTime Start = DateTime.UtcNow;
            public bool SteamOpen;
            public double Seconds;
            public RuleStore Store;
            public Engine Engine;
            public SteamLink Link;
            public Watch Watch;
            public ShortThreads Short;
            public PowerModes Modes;
            public Hotkeys Keys;
            public AutoStart Startup;
            public Reset Reset;
            private readonly string name;

            public Bench(string name, params string[] configs) { this.name = name; Root = FakeSteam("steam-" + name, configs); Reopen(); }

            public void Reopen()
            {
                if (Keys != null) Keys.Dispose();
                Topology t = Topology.Detect();
                Store = TestProgram.Store(name);
                Engine = new Engine(Store, t);
                Link = new SteamLink(Store, Store.DataDirectory, Root, () => SteamOpen, id => id == 440);
                Watch = Watching(Store, Engine, Link, t, () => Start.AddSeconds(Seconds));
                Short = TestProgram.Short(name, Power);
                Modes = new PowerModes(Store.DataDirectory, Power);
                Keys = new Hotkeys(Short, delegate { });
                Startup = FakeStartup(Watch);
                Reset = new Reset(Watch, Short, Modes, Keys, Startup, Desktop(Watch), () => Start.AddSeconds(Seconds));
            }

            /// <summary>Un passage, fenêtre fermée.</summary>
            public bool Pass() { Watch.Pass(false); return Reset.Continue(); }
            public ResetStep Step(string title) { return Reset.Look(Engine.Tick()).Single(s => s.Title == title); }
            public string Options(int appId) { return new SteamConfigText(File.ReadAllText(Account(Root, 0))).Get(appId); }
            public string Words { get { return string.Join(", ", Reset.Look(new ProgramEntry[0]).Select(s => s.Title + " : " + s.Word)); } }
        }

        private static void Test_tout_remettre_d_un_coup_quand_Steam_est_ferme()
        {
            ulong all = Topology.Detect().All;
            var b = new Bench("remise", Config);
            Process app = Fake("appliremise.exe", "--dormir 60"), launcher = Fake("lanceurremise.exe", "--dormir 60");
            app.ProcessorAffinity = new IntPtr(0xF);
            b.Store.Save(new Rule { Exe = "appliremise.exe", Title = "Appli", MaskValue = 3 });
            b.Store.Save(new Rule { Exe = "jeusteamremise.exe", Title = "Counter-Strike 2", Protected = true, MaskValue = 3, AppId = 730 });
            b.Store.Save(new Rule { Exe = "jeuremise.exe", Title = "Jeu", Protected = true, MaskValue = 0xC, LauncherPath = Path.Combine(work, "lanceurremise.exe") });
            b.Pass();
            Equal(3UL, Mask(app)); Equal(0xCUL, Mask(launcher)); True(LaunchOptions.IsOurs(b.Options(730)), "Steam réglé");
            b.Short.Apply(1); b.Power.Current = FakePower.High; b.Short.Apply(0); b.Keys.Enabled = true; b.Startup.Enabled = true;
            string ours = Shortcut.Create(Desktop(b.Watch), "Jeu", b.Store.LaunchFile("jeuremise.exe"), Path.Combine(work, "lanceurremise.exe")), renamed = Path.Combine(Desktop(b.Watch), "renommé.lnk"), other = Shortcut.Create(Desktop(b.Watch), "Autre", Copy("appliremise.exe"), Copy("appliremise.exe"));
            File.Copy(ours, renamed);

            // Avant la confirmation : la liste de ce qui va changer, et rien d'autre.
            List<ResetStep> plan = b.Reset.Look(b.Engine.Tick());
            True(plan.All(s => s.State == ResetState.Planned && s.Word == ""), "tout est annoncé");
            Equal("3 règles supprimées : Appli, Counter-Strike 2 et Jeu. Cœurs rendus tout de suite à Appli et Lanceurremise.", plan[0].Text);
            Equal("Ligne de ProcessLight retirée des options de lancement pour Counter-Strike 2. Vos autres options sont conservées.", plan[1].Text);
            Equal("Valeurs d'origine remises : Automatique sur secteur, Préférer les processeurs efficaces sur batterie (mode «\u00A0Utilisation normale\u00A0»), Automatique (mode «\u00A0Performances élevées\u00A0»). Raccourcis Alt+V et Alt+X coupés.", plan[2].Text);
            True(plan[3].Text.StartsWith("Supprimés : «\u00A0") && plan[3].Text.Contains("«\u00A0renommé\u00A0»") && !plan[3].Text.Contains("Autre"), plan[3].Text);
            Equal("Désactivé en dernier, une fois le reste terminé.", plan[4].Text);
            Equal(3UL, Mask(app)); Equal(3, b.Store.All().Count); Equal(0, b.Power.Plans[FakePower.High][0]); True(File.Exists(ours) && b.Startup.Registered && !b.Reset.Asked, "rien n'a changé");

            b.Reset.Start(b.Engine.Tick());
            Equal(true, b.Reset.Finished); Equal(false, b.Reset.Asked);
            Equal(0xFUL, Mask(app)); Equal(all, Mask(launcher)); Equal(0, b.Store.All().Count);
            Equal(Config, File.ReadAllText(Account(b.Root, 0))); // à l'octet près
            Equal("5 4, 5 5", string.Join(", ", b.Power.Plans.Values.Select(v => v[0] + " " + v[1])));
            Equal(false, b.Keys.Enabled); Equal(false, b.Short.WantsHotkeys); Equal(false, b.Startup.Registered);
            Equal("Autre (ProcessLight).lnk", string.Join(", ", Directory.GetFiles(Desktop(b.Watch)).Select(Path.GetFileName))); True(File.Exists(other), "raccourci d'un autre programme");
            Equal(0, Directory.GetFiles(b.Store.LaunchDirectory).Length); // Steam n'appelle plus rien : aucun fichier de lancement ne reste
            Equal("Règles et cœurs : Fait, Steam : Fait, Threads courts : Fait, Raccourcis du Bureau : Fait, Démarrage avec Windows : Fait", b.Words);
            Equal("3 règles supprimées. Cœurs d'origine rendus à Appli et Lanceurremise.", b.Step("Règles et cœurs").Text);
            Equal("Désactivé.", b.Step("Démarrage avec Windows").Text);
            Equal(false, File.Exists(Path.Combine(b.Store.DataDirectory, "tout-remettre.json"))); Equal(false, b.Pass());

            // L'utilisateur s'en resert : ce n'est plus terminé, et plus rien ne prétend l'être.
            b.Store.Save(new Rule { Exe = "appliremise.exe", Title = "Appli", MaskValue = 3 });
            Equal(ResetState.Planned, b.Step("Règles et cœurs").State); Equal(false, b.Reset.Finished); Equal(1, b.Store.All().Count);
            b.Store.Delete("appliremise.exe"); b.Engine.Tick(); KillAll("appliremise"); KillAll("lanceurremise"); b.Keys.Dispose();
        }

        private static void Test_tout_remettre_attend_Steam_meme_apres_une_relance()
        {
            ulong all = Topology.Detect().All;
            var b = new Bench("remise-attente", Config, Config);
            string game = Copy("jeuattente.exe");
            b.Store.Save(new Rule { Exe = "jeuattente.exe", Title = "Mon jeu", Protected = true, MaskValue = 3, AppId = 730 });
            b.Pass(); b.Startup.Enabled = true; b.SteamOpen = true;
            LaunchLikeSteam(b.Store, "jeuattente.exe", "\"" + game + "\" --dormir 60");
            Process playing = WaitFor("jeuattente", 1);
            Equal(3UL, Mask(playing));

            b.Reset.Start(b.Engine.Tick());
            Equal("Règles et cœurs : Fait, Steam : Reste, Threads courts : Rien à changer, Démarrage avec Windows : Reste", b.Words);
            Equal("1 règle supprimée. Mon jeu est ouvert : il garde ses cœurs jusqu'à sa fermeture, car ProcessLight n'ouvre pas un jeu protégé.", b.Step("Règles et cœurs").Text);
            Equal("Steam est ouvert. Dès qu'il se fermera, la ligne de ProcessLight sera retirée des options de lancement pour Mon jeu. D'ici là, ce jeu démarre avec tous ses cœurs.", b.Step("Steam").Text);
            Equal(true, b.Reset.WaitsForSteam); Equal(false, b.Reset.Finished); Equal(true, b.Startup.Registered); Equal(3UL, Mask(playing));
            KillAll("jeuattente");
            Equal("1 règle supprimée.", b.Step("Règles et cœurs").Text);

            // Relancé deux fois, avec Steam toujours ouvert : rien n'est oublié, rien n'est annoncé trop tôt.
            for (int i = 0; i < 2; i++)
            {
                b.Reopen();
                Equal(true, b.Reset.Asked); Equal(false, b.Pass()); Equal(true, b.Startup.Registered); Equal(0, b.Watch.Current.Count);
                Equal("1 règle supprimée.", b.Step("Règles et cœurs").Text);
                True(b.Step("Steam").Text.Contains(" pour Mon jeu."), "le nom du jeu est retenu, alors que sa règle n'existe plus");
                True(LaunchOptions.IsOurs(b.Options(730)), "Steam appelle encore ProcessLight");
                LaunchLikeSteam(b.Store, "jeuattente.exe", "\"" + game + "\" --dormir 60"); // et le jeu démarre
                Equal(all, Mask(WaitFor("jeuattente", 1))); KillAll("jeuattente");
            }
            b.SteamOpen = false;
            Equal(true, b.Pass()); Equal(false, b.Pass()); // annoncé une seule fois
            Equal(Config, File.ReadAllText(Account(b.Root, 0))); Equal(Config, File.ReadAllText(Account(b.Root, 1)));
            Equal(false, b.Startup.Registered); Equal("Règles et cœurs : Fait, Steam : Fait, Threads courts : Rien à changer, Démarrage avec Windows : Fait", b.Words);
            b.Reopen(); Equal(false, b.Reset.Asked); Equal("Rien à changer", string.Join(", ", b.Reset.Look(new ProgramEntry[0]).Select(s => s.Word).Distinct()));
            b.Keys.Dispose();
        }

        private static void Test_tout_remettre_montre_ce_qui_est_refuse_puis_le_reprend()
        {
            var b = new Bench("remise-refus", Config);
            Process app = Fake("applirefusremise.exe", "--dormir 60");
            b.Store.Save(new Rule { Exe = "applirefusremise.exe", Title = "Appli", MaskValue = 3 });
            b.Pass(); b.Short.Apply(1); b.Startup.Enabled = true;
            // La demande ne peut pas être notée : rien n'est touché.
            string note = Path.Combine(b.Store.DataDirectory, "tout-remettre.json");
            Directory.CreateDirectory(note + ".tmp");
            Throws<UnauthorizedAccessException>(delegate { b.Reset.Start(b.Engine.Tick()); });
            Equal(1, b.Store.All().Count); Equal(1, b.Power.Plans[FakePower.Balanced][0]); Equal(false, b.Reset.Asked); Equal(3UL, Mask(app));
            Directory.Delete(note + ".tmp");

            b.Power.Refuses = true; Refuse(app, true);
            b.Reset.Start(b.Engine.Tick());
            Equal("Règles et cœurs : Reste, Steam : Rien à changer, Threads courts : Bloqué, Démarrage avec Windows : Reste", b.Words);
            Equal("Applirefusremise garde encore les cœurs de sa règle. Fermez-le, puis rouvrez-le.", b.Step("Règles et cœurs").Text);
            Equal(new System.ComponentModel.Win32Exception(5).Message, b.Step("Threads courts").Text);
            b.Watch.Pass(false); True(b.Watch.Current.Single().Text.StartsWith("ProcessLight n'arrive pas à tout remettre comme avant : "), "le refus se voit aussi sur l'icône");
            Equal(true, b.Startup.Registered);

            b.Power.Refuses = false;
            Equal(false, b.Pass()); Equal(1, b.Power.Plans[FakePower.Balanced][0]); // pas d'acharnement
            b.Seconds = 31;
            Equal(false, b.Pass()); Equal(5, b.Power.Plans[FakePower.Balanced][0]); Equal("Fait", b.Step("Threads courts").Word);
            b.Watch.Pass(false); Equal(0, b.Watch.Current.Count);
            app.Kill(); app.WaitForExit(2000); // il ne reste que ce programme : fermé, il rouvrira avec tous ses cœurs
            Equal(true, b.Pass()); Equal(false, b.Startup.Registered);
            b.Keys.Dispose();
        }

        private static void Test_tout_remettre_laisse_ce_qui_a_ete_regle_depuis()
        {
            var b = new Bench("remise-reprise", Config);
            Action ask = delegate { b.SteamOpen = false; b.Store.Save(new Rule { Exe = "cs2.exe", Title = "Counter-Strike 2", Protected = true, MaskValue = 3, AppId = 730 }); b.Pass(); b.Startup.Enabled = true; b.SteamOpen = true; b.Reset.Start(new ProgramEntry[0]); Equal(true, b.Reset.Asked); };
            string note = Path.Combine(b.Store.DataDirectory, "tout-remettre.json");
            // Une nouvelle règle, même après une relance : l'utilisateur continue avec ProcessLight.
            ask(); b.Reopen();
            b.Store.Save(new Rule { Exe = "nouvelle.exe", Title = "Nouvelle", MaskValue = 3 });
            b.SteamOpen = false; Equal(false, b.Pass());
            Equal(false, b.Reset.Asked); Equal("nouvelle.exe", b.Store.All().Single().Exe); Equal(true, b.Startup.Registered); Equal(false, File.Exists(note));
            b.Store.Delete("nouvelle.exe");
            // Les threads courts réglés à nouveau : ce choix reste.
            ask(); b.Short.Apply(2); b.SteamOpen = false;
            Equal(false, b.Pass()); Equal(false, b.Reset.Asked); Equal(2, b.Power.Plans[FakePower.Balanced][0]); Equal(true, b.Startup.Registered);
            b.Short.Restore();
            // Coupé juste après la confirmation, avant d'avoir rien supprimé : ProcessLight reprend. Sauf si une règle est plus récente.
            b.Store.Save(new Rule { Exe = "ancienne.exe", Title = "Ancienne", MaskValue = 3 });
            string cut = "{\"Asked\":" + DateTime.UtcNow.Ticks + ",\"Facts\":{\"demarrage\":\"Désactivé.\"},\"OpenGames\":{}}";
            File.WriteAllText(note, cut); Thread.Sleep(20);
            b.Store.Save(new Rule { Exe = "recente.exe", Title = "Récente", MaskValue = 3 });
            b.Reopen(); Equal(false, b.Pass()); Equal(2, b.Store.All().Count); Equal(false, b.Reset.Asked);
            b.Store.Delete("recente.exe"); File.WriteAllText(note, cut);
            b.Reopen(); Equal(true, b.Pass()); Equal(0, b.Store.All().Count); Equal(false, b.Startup.Registered);
            // Demande abîmée : abandonnée, dite, et rien n'est supprimé.
            b.Store.Save(new Rule { Exe = "ancienne.exe", Title = "Ancienne", MaskValue = 3 });
            File.WriteAllText(note, "{\"Asked\":");
            b.Reopen(); Equal(false, b.Reset.Asked); Equal(1, b.Store.All().Count);
            True(b.Watch.Errors.Single().Text.Contains("elle est abandonnée"), "demande illisible signalée");
            b.Keys.Dispose();
        }

        private static void Test_tout_remettre_cite_les_lignes_a_effacer_a_la_main()
        {
            var b = new Bench("remise-main", Config);
            b.Store.Save(new Rule { Exe = "cs2.exe", Title = "Counter-Strike 2", Protected = true, MaskValue = 3, AppId = 730 });
            string ours = b.Store.LaunchFile("cs2.exe"), account = Account(b.Root, 0), shortcuts = Path.Combine(Path.GetDirectoryName(account), "shortcuts.vdf");
            // Sans guillemets, notre ligne n'est pas reconnue ; et un jeu ajouté à la main n'est pas dans localconfig.vdf.
            File.WriteAllText(account, new SteamConfigText(Config).With(new Dictionary<int, string> { { 440, ours + " %command%" } }));
            Func<string, string, string> entry = (name, options) => "\x00" + "0\x00\x02" + "appid\x00\x01\x02\x03\x04\x01" + "AppName\x00" + name + "\x00\x01" + "Exe\x00\"C:\\jeu.exe\"\x00\x01" + "LaunchOptions\x00" + options + "\x00\x02" + "IsHidden\x00\x00\x00\x00\x00\x08";
            File.WriteAllText(shortcuts, "\x00shortcuts\x00" + entry("Émulateur", b.Store.SteamLine("cs2.exe")) + entry("Sans rapport", "-plein") + "\x08\x08");
            b.Reset.Start(new ProgramEntry[0]);
            Equal(false, b.Reset.Finished);
            Equal("À faire manuellement dans Steam pour le jeu n° 440 et Émulateur : clic droit, Propriétés, Options de lancement, puis effacez la ligne de ProcessLight.", b.Step("Steam").Text);
            Equal(false, b.Reset.WaitsForSteam); // redémarrer Steam n'y changerait rien
            DateTime written = File.GetLastWriteTimeUtc(account);
            b.Pass(); b.Pass();
            Equal(written, File.GetLastWriteTimeUtc(account)); // et on ne réécrit pas son fichier en boucle

            File.WriteAllText(account, Config); Equal(false, b.Pass());
            File.Delete(shortcuts); Equal(true, b.Pass());
            b.Keys.Dispose();
        }

        // ---- Règle supprimée : rien ne doit rester ----

        private static string Launching(RuleStore s) { return string.Join(" ", Directory.GetFiles(s.LaunchDirectory).Select(Path.GetFileName).OrderBy(f => f, StringComparer.Ordinal)); }
        /// <summary>Ce que laissent des parties : traces, notes, et une écriture coupée par un arrêt brutal.</summary>
        private static void Played(RuleStore s, string exe, params string[] kinds) { foreach (string kind in kinds) File.WriteAllText(Path.ChangeExtension(s.LaunchFile(exe), kind), "3"); }

        private static void Test_regle_supprimee_aucun_fichier_ne_reste()
        {
            Topology t = Topology.Detect();
            LauncherFamily family = FreeFamily();
            var b = new Bench("menage", Config);
            string desktop = Desktop(b.Watch), data = b.Store.DataDirectory, launcher = Empty("menage launcher", family.Exes[0].TrimEnd('*') + ".exe");
            b.Store.Desktop = desktop;
            Process app = Fake("applimenage.exe", "--dormir 60"), closed = Fake("autremenage.exe", "--dormir 60");
            b.Store.Save(new Rule { Exe = "applimenage.exe", Title = "Applimenage", MaskValue = 3 });
            b.Store.Save(new Rule { Exe = "autremenage.exe", Title = "Autremenage", MaskValue = 3 });
            b.Store.Save(new Rule { Exe = "steammenage.exe", Title = "Steammenage", Protected = true, MaskValue = t.WithoutCore0, AppId = 730, CoreLock = true });
            b.Store.Save(new Rule { Exe = "jeumenage.exe", Title = "Jeumenage", Protected = true, MaskValue = t.WithoutCore0, Launcher = family.Id });
            b.Engine.Files.Note(family.Id, launcher);
            b.Pass(); True(LaunchOptions.IsOurs(b.Options(730)), "Steam réglé");
            Played(b.Store, "steammenage.exe", ".lance", ".refus", ".cmd.tmp"); Played(b.Store, "jeumenage.exe", ".herite", ".lance");
            string ours = Shortcut.Create(desktop, "Jeumenage", b.Store.LaunchFile("jeumenage.exe"), launcher), renamed = Path.Combine(desktop, "renommé.lnk"), other = Shortcut.Create(desktop, "Autre", launcher, launcher);
            File.Copy(ours, renamed);
            b.Seconds = 6; b.Pass(); b.Seconds = 12; b.Pass(); // « Refusé » est annoncé, donc noté
            foreach (string file in new[] { "launchers.json", "coeurs-origine.json", "alertes.txt" }) True(File.Exists(Path.Combine(data, file)), "au départ : " + file);

            // Une règle après l'autre : seuls ses fichiers à elle s'en vont.
            List<Returned> back;
            b.Engine.Delete(new[] { "jeumenage.exe" }, out back); b.Pass();
            Equal("ProcessLight.Verrou.exe steammenage.cmd steammenage.lance steammenage.refus", Launching(b.Store));
            Equal(false, File.Exists(Path.Combine(data, "launchers.json"))); Equal(other, Directory.GetFiles(desktop).Single());

            b.Engine.Delete(new[] { "steammenage.exe" }, out back); b.Pass();
            Equal("", Launching(b.Store)); Equal(Config, File.ReadAllText(Account(b.Root, 0))); Equal(false, File.Exists(Path.Combine(data, "alertes.txt")));

            closed.Kill(); closed.WaitForExit(2000);
            b.Engine.Delete(new[] { "autremenage.exe" }, out back);
            string notes = File.ReadAllText(Path.Combine(data, "coeurs-origine.json"));
            True(notes.Contains("applimenage.exe") && !notes.Contains("autremenage.exe"), "fermée avant la suppression : " + notes);
            b.Engine.Delete(new[] { "applimenage.exe" }, out back); b.Pass();
            Equal(t.All, Mask(app));

            // Il ne reste que la liste des règles, vide, et la sauvegarde des fichiers de Steam.
            Equal("regles.json", string.Join(" ", Directory.GetFiles(data).Select(Path.GetFileName))); Equal("[]", File.ReadAllText(Path.Combine(data, "regles.json")));
            Equal("lancement sauvegarde-steam", string.Join(" ", Directory.GetDirectories(data).Select(Path.GetFileName).OrderBy(d => d)));
            b.Keys.Dispose();
        }

        private static void Test_regle_supprimee_Steam_ouvert_le_jeu_demarre_puis_tout_s_efface()
        {
            Topology t = Topology.Detect();
            var b = new Bench("menage-attente", Config);
            string game = Copy("jeumenageattente.exe"), command = "\"" + game + "\" --dormir 60";
            b.Store.Save(new Rule { Exe = "jeumenageattente.exe", Title = "Jeu", Protected = true, MaskValue = 3, AppId = 730 });
            b.Pass(); b.SteamOpen = true;
            LaunchLikeSteam(b.Store, "jeumenageattente.exe", command); WaitFor("jeumenageattente", 1); KillAll("jeumenageattente");
            b.Store.Delete("jeumenageattente.exe");
            Equal("jeumenageattente.cmd", Launching(b.Store)); // la trace part tout de suite
            for (int i = 0; i < 2; i++) // même relancé
            {
                b.Pass(); Equal("jeumenageattente.cmd", Launching(b.Store));
                LaunchLikeSteam(b.Store, "jeumenageattente.exe", command); Equal(t.All, Mask(WaitFor("jeumenageattente", 1))); KillAll("jeumenageattente");
                b.Reopen();
            }
            b.SteamOpen = false; b.Pass();
            Equal("", Launching(b.Store)); Equal(Config, File.ReadAllText(Account(b.Root, 0)));

            // Steam ouvert depuis le début : sa ligne n'a jamais été écrite, mais elle a pu être collée à la main et n'être encore que dans sa mémoire.
            b.SteamOpen = true;
            b.Store.Save(new Rule { Exe = "cs2.exe", Title = "Counter-Strike 2", Protected = true, MaskValue = 3, AppId = 730 }); b.Store.Delete("cs2.exe"); b.Pass();
            Equal("cs2.cmd", Launching(b.Store));
            // Un jeu d'un autre launcher n'a rien à attendre de Steam. S'il a été réglé par Steam juste avant, si.
            b.Store.Save(LauncherRule("jeuailleurs.exe", "Ailleurs", 3, "launcherailleurs.exe", false)); b.Store.Delete("jeuailleurs.exe"); b.Pass();
            Equal("cs2.cmd", Launching(b.Store));
            b.Store.Save(new Rule { Exe = "jeuchange.exe", Title = "Change", Protected = true, MaskValue = 3, AppId = 440 }); b.Store.Save(LauncherRule("jeuchange.exe", "Change", 3, "launcherailleurs.exe", false)); b.Store.Delete("jeuchange.exe"); b.Pass();
            Equal("cs2.cmd jeuchange.cmd", Launching(b.Store));
            b.SteamOpen = false; b.Pass(); Equal("", Launching(b.Store));

            // Devenu une simple appli : même ménage, la règle reste.
            b.Store.Save(new Rule { Exe = "devenu.exe", Title = "Devenu", Protected = true, MaskValue = 3, AppId = 730 }); b.Pass(); Played(b.Store, "devenu.exe", ".lance");
            b.Store.Save(new Rule { Exe = "devenu.exe", Title = "Devenu", MaskValue = 3 }); b.Pass();
            Equal("", Launching(b.Store)); Equal(1, b.Store.All().Count);
            b.Keys.Dispose();
        }

        private static void Test_ancienne_ligne_Steam_revenue_apres_la_suppression_de_la_regle()
        {
            Topology t = Topology.Detect();
            foreach (bool another in new[] { false, true }) // la dernière règle Steam, ou une parmi d'autres
            {
                string exe = "jeurevenu" + (another ? "2" : "1") + ".exe", name = Path.GetFileNameWithoutExtension(exe);
                var b = new Bench("menage-revenue-" + another, Config);
                string account = Account(b.Root, 0), command = "\"" + Copy(exe) + "\" --dormir 60", rest = another ? "autre.cmd" : "";
                Action<string> starts = delegate(string when) { True(File.Exists(b.Store.LaunchFile(exe)), when + " : Steam appelle un fichier absent"); LaunchLikeSteam(b.Store, exe, command); Equal(t.All, Mask(WaitFor(name, 1))); KillAll(name); };
                if (another) b.Store.Save(new Rule { Exe = "autre.exe", Title = "Autre", Protected = true, MaskValue = 3, AppId = 440 });
                b.Pass(); string without = File.ReadAllText(account);
                b.Store.Save(new Rule { Exe = exe, Title = "Jeu", Protected = true, MaskValue = 3, AppId = 730 }); b.Pass();
                string with = File.ReadAllText(account);
                b.Store.Delete(exe); b.Pass(); Equal(rest, Launching(b.Store)); Equal(without, File.ReadAllText(account));

                // Une copie de sauvegarde-steam remise à la main, par exemple. Steam ouvert : le jeu doit démarrer tout de suite.
                File.WriteAllText(account, with); b.SteamOpen = true;
                b.Pass(); starts("Steam ouvert");
                File.Delete(b.Store.LaunchFile(exe)); b.Reopen(); b.Pass(); starts("ProcessLight relancé");
                Equal(ResetState.Planned, b.Step("Steam").State); Equal(0, b.Watch.Current.Count);

                // Steam fermé : la ligne part, puis son fichier.
                b.SteamOpen = false; b.Pass();
                Equal(rest, Launching(b.Store)); Equal(without, File.ReadAllText(account));
                b.Keys.Dispose();
            }
        }

        private static void Test_fichier_de_lancement_disparu_refait_avec_les_coeurs_de_sa_regle()
        {
            var b = new Bench("menage-disparu", Config);
            b.Store.Save(new Rule { Exe = "cs2.exe", Title = "Counter-Strike 2", Protected = true, MaskValue = 3, AppId = 730 }); b.Pass();
            string file = b.Store.LaunchFile("cs2.exe"), right = File.ReadAllText(file);
            File.Delete(file); b.Pass(); Equal(right, File.ReadAllText(file)); // effacé par un antivirus, par exemple
            // Un dossier du même nom prend sa place : le refus se voit, puis disparaît.
            File.Delete(file); Directory.CreateDirectory(file); b.Pass();
            Equal("Le fichier de lancement de cs2.exe n'a pas pu être écrit", string.Join(" / ", b.Watch.Troubles.Select(a => a.Text.Split(new[] { " : " }, StringSplitOptions.None)[0])));
            Directory.Delete(file); b.Seconds += 31; b.Pass(); Equal(right, File.ReadAllText(file)); Equal(0, b.Watch.Troubles.Count);
            b.Keys.Dispose();
        }

        private static void Test_sans_regle_Steam_ni_passe_ses_fichiers_ne_regardent_pas_ProcessLight()
        {
            var b = new Bench("menage-jamais", Config.Substring(0, Config.Length - 4)); // abîmé
            b.Pass(); Equal(0, b.Watch.Troubles.Count); Equal(false, b.Link.HasWork);
            b.Keys.Dispose();
        }

        private static void Test_fichier_de_lancement_garde_tant_que_Steam_l_appelle_encore()
        {
            var b = new Bench("menage-appele", Config);
            string account = Account(b.Root, 0), shortcuts = Path.Combine(Path.GetDirectoryName(account), "shortcuts.vdf");
            Action delete = delegate { b.Store.Save(new Rule { Exe = "cs2.exe", Title = "Counter-Strike 2", Protected = true, MaskValue = 3, AppId = 730 }); b.Store.Delete("cs2.exe"); };
            Action<string, bool> check = delegate(string what, bool kept) { b.Pass(); True((Launching(b.Store) == "cs2.cmd") == kept, what + " : « " + Launching(b.Store) + " »"); };

            delete(); File.WriteAllText(shortcuts, "\x00shortcuts\x00\x01" + "AppName\x00Émulateur\x00\x01" + "LaunchOptions\x00" + b.Store.SteamLine("cs2.exe") + "\x00\x08\x08");
            check("jeu ajouté à la main dans Steam", true); File.Delete(shortcuts); check("ligne effacée", false);

            delete(); File.WriteAllText(account, new SteamConfigText(Config).With(new Dictionary<int, string> { { 440, b.Store.LaunchFile("cs2.exe") + " %command%" } }));
            check("ligne que ProcessLight ne sait pas retirer", true); File.WriteAllText(account, Config); check("ligne effacée", false);

            delete(); File.WriteAllText(account, Config.Substring(0, Config.Length - 4)); check("fichier de Steam abîmé", true);
            File.WriteAllText(account, Config); check("réparé", false);

            delete(); Deny(account, true); check("fichier de Steam interdit", true); Deny(account, false);
            for (int i = 0; i < 60 && Launching(b.Store) != ""; i++) { Thread.Sleep(100); b.Pass(); }
            Equal("", Launching(b.Store));

            // Disque de Steam débranché : ses lignes y sont encore. Steam désinstallé : plus personne ne l'appelle.
            string absent = Enumerable.Range('D', 23).Select(c => (char)c + @":\").First(d => !Directory.Exists(d));
            delete(); new SteamLink(b.Store, b.Store.DataDirectory, absent + "Steam", () => false, id => false).Sync(); Equal("cs2.cmd", Launching(b.Store));
            new SteamLink(b.Store, b.Store.DataDirectory, Path.Combine(work, "steam-parti"), () => false, id => false).Sync(); Equal("", Launching(b.Store));
            b.Keys.Dispose();
        }

        private static void Test_restes_d_anciennes_regles_effaces_a_l_ouverture()
        {
            var b = new Bench("menage-ancien", Config);
            b.Store.Save(new Rule { Exe = "cs2.exe", Title = "Counter-Strike 2", Protected = true, MaskValue = 3, AppId = 730 }); b.Pass();
            Played(b.Store, "cs2.exe", ".lance");
            // Ce que les versions d'avant laissaient.
            File.WriteAllText(b.Store.LaunchFile("vieux jeu.exe"), RuleStore.LaunchScript(null, 0)); Played(b.Store, "vieux jeu.exe", ".lance", ".refus", ".herite");
            File.WriteAllText(Path.Combine(b.Store.LaunchDirectory, "lisez-moi.txt"), "à l'utilisateur");
            File.WriteAllText(Path.Combine(b.Store.DataDirectory, "coeurs-origine.json"), "[{\"Pid\":4,\"Created\":10,\"Exe\":\"partie.exe\",\"Original\":\"F\",\"Applied\":\"3\",\"Protected\":false}]");
            b.Reopen(); b.Pass();
            Equal("cs2.cmd cs2.lance lisez-moi.txt", Launching(b.Store)); Equal(false, File.Exists(Path.Combine(b.Store.DataDirectory, "coeurs-origine.json")));
            True(LaunchOptions.IsOurs(b.Options(730)), "la règle qui existe n'a pas bougé");

            // Un fichier que Windows refuse d'effacer se voit, puis part dès que possible.
            string trace = Path.ChangeExtension(b.Store.LaunchFile("cs2.exe"), ".lance");
            Func<string> troubles = () => string.Join(" / ", b.Watch.Troubles.Select(a => a.Text));
            File.SetAttributes(trace, FileAttributes.ReadOnly);
            b.Store.Delete("cs2.exe"); b.Pass();
            Equal("cs2.lance lisez-moi.txt", Launching(b.Store)); True(troubles().StartsWith("ProcessLight n'arrive pas à effacer ce qu'une règle supprimée a laissé : "), troubles());
            File.SetAttributes(trace, FileAttributes.Normal); b.Pass();
            Equal("lisez-moi.txt", Launching(b.Store)); Equal("", troubles());

            // Refaite, la règle repart de zéro : l'ancien « Constaté » ne revient pas.
            var again = new Rule { Exe = "cs2.exe", Title = "Counter-Strike 2", Protected = true, MaskValue = 3, AppId = 730 };
            b.Store.Save(again); Equal(null, b.Engine.TraceOf(again));
            b.Keys.Dispose();
        }

        private static void Test_message_de_suppression_dit_ce_que_Steam_retient()
        {
            Topology t = X3D();
            RuleStore s = Store("menage-message", t);
            bool open = true;
            string root = FakeSteam("steam-menage-message", Config), shortcuts = Path.Combine(root, @"userdata\100\config\shortcuts.vdf");
            var link = new SteamLink(s, s.DataDirectory, root, () => open, id => true);
            MainWindow ui = Ui(Watching(s, new Engine(s, t), link, t), Short("menage-message", new FakePower()));
            Func<bool, string> delete = delegate(bool settled)
            {
                open = !settled;
                s.Save(new Rule { Exe = "cs2.exe", Title = "Counter-Strike 2", Protected = true, MaskValue = 3, AppId = 730 }); link.Sync();
                open = true;
                Part<RadioButton>(ui, "TabRules").IsChecked = true; ui.Update(new List<ProgramEntry>()); ui.Select("cs2.exe");
                DeleteRule(ui);
                return Part<TextBlock>(ui, "EmptyNote").Text;
            };
            Equal("Règle supprimée. ProcessLight nettoiera Steam dès qu'il sera fermé, puis effacera son dernier fichier.", delete(true));
            open = false; link.Sync(); Equal("", Launching(s));
            Equal("Règle supprimée. ProcessLight effacera son dernier fichier dès que Steam sera fermé.", delete(false));
            File.WriteAllText(shortcuts, "\x01" + "AppName\x00Émulateur\x00\x01" + "LaunchOptions\x00" + s.SteamLine("cs2.exe") + "\x00");
            Equal("Règle supprimée. Il reste une ligne à effacer à la main dans Steam : clic droit sur le jeu, Propriétés, Options de lancement. ProcessLight effacera ensuite son dernier fichier.", delete(false));
            // La liste des jeux ajoutés à la main est refusée au moment du clic : la règle est supprimée quand même, et le fichier attend.
            Deny(shortcuts, true);
            Equal("Règle supprimée. ProcessLight effacera son dernier fichier dès que Steam sera fermé.", delete(false)); Equal(0, s.All().Count);
            open = false; link.Sync(); Equal("cs2.cmd", Launching(s)); True(s.SweepError != null, "refus dit");
            Deny(shortcuts, false); File.Delete(shortcuts); link.Sync(); Equal("", Launching(s)); Equal(null, s.SweepError);
            ui.Window.Close();
        }

        private static void Test_valeurs_d_origine_perdues_signalees()
        {
            var b = new Bench("remise-perdue", Config);
            File.WriteAllText(Path.Combine(b.Store.DataDirectory, "threads-courts.json"), "{\"Originals\":");
            for (int i = 0; i < 2; i++) // encore vrai après une relance
            {
                b.Reopen();
                ResetStep step = b.Step("Threads courts");
                Equal("Perdu", step.Word); True(step.Text.Contains("ne sait plus quoi remettre") && step.Text.Contains("«\u00A0Automatique\u00A0»"), step.Text);
            }
            b.Keys.Dispose();
        }

        private static void Test_Steam_d_essai_ferme_nettoye_et_rouvert()
        {
            var b = new Bench("remise-redemarre", Config);
            string exe = Path.Combine(b.Root, "steam.exe");
            var steam = new Steam(b.Root);
            Equal(false, steam.IsRunning());
            Process open = FakeAt(exe, "--dormir 60"), elsewhere = Fake("steam.exe", "--dormir 60");
            Equal(true, steam.IsRunning());
            bool closed = false;
            steam.RestartAround(delegate { closed = !steam.IsRunning(); });
            Equal(true, closed); Equal(true, open.HasExited); Equal(false, elsewhere.HasExited); // un autre steam.exe n'est pas concerné
            for (int i = 0; i < 100 && !steam.IsRunning(); i++) Thread.Sleep(50);
            Equal(true, steam.IsRunning());
            KillAll("steam"); b.Keys.Dispose();
            Throws<IOException>(delegate { new Steam(Path.Combine(work, "steam-absent")).RestartAround(delegate { }); });
        }

        private static void Test_page_tout_remettre()
        {
            SynchronizationContext before = SynchronizationContext.Current;
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext()); // comme dans l'appli, où la boucle de messages s'en charge
            try { CheckResetPage(); }
            finally { SynchronizationContext.SetSynchronizationContext(before); }
        }

        private static void CheckResetPage()
        {
            var b = new Bench("remise-page", Config);
            b.Store.Save(new Rule { Exe = "cs2.exe", Title = "Counter-Strike 2", Protected = true, MaskValue = 3, AppId = 730 });
            b.Pass(); b.Startup.Enabled = true; b.SteamOpen = true;
            MainWindow ui = Ui(b.Watch, b.Short);
            Func<string, bool> visible = name => Part<FrameworkElement>(ui, name).Visibility == Visibility.Visible;
            Func<string, string> text = name => Part<TextBlock>(ui, name).Text;
            Func<string> list = () => string.Join(", ", ((List<ResetStep>)Part<ItemsControl>(ui, "ResetList").ItemsSource).Select(s => s.Word));
            ui.Update(new List<ProgramEntry>());
            Part<RadioButton>(ui, "NavSettings").IsChecked = true;
            Equal("Tout remettre comme avant…", Part<Button>(ui, "OpenReset").Content);

            // Annuler ne change rien.
            Press(Part<Button>(ui, "OpenReset"));
            True(visible("ResetPane") && !visible("SettingsList") && visible("ResetExportCard") && visible("ResetConfirm") && !visible("ResetDoneCard") && !visible("ResetSteamCard"), "page de confirmation");
            Equal(", , Rien à changer, ", list()); True(text("ResetLead").Contains("Rien n'est fait avant votre confirmation"), text("ResetLead"));
            Press(Part<Button>(ui, "ResetBack"));
            True(!visible("ResetPane") && visible("SettingsList") && b.Store.All().Count == 1 && !b.Reset.Asked, "rien n'a changé");

            Press(Part<Button>(ui, "OpenReset")); Press(Part<Button>(ui, "ResetConfirm"));
            Equal("Fait, Reste, Rien à changer, Reste", list()); Equal(0, b.Store.All().Count);
            True(visible("ResetSteamCard") && !visible("ResetExportCard") && !visible("ResetDoneCard") && !visible("ResetConfirm"), "Steam ouvert : redémarrage proposé, suppression pas encore annoncée");
            Equal("Retour", Part<Button>(ui, "ResetBack").Content); True(text("ResetLead").StartsWith("Il reste 2 étapes."), text("ResetLead"));
            Press(Part<Button>(ui, "ResetSteam")); // ce faux Steam n'a pas de programme à redémarrer
            for (int i = 0; i < 100 && !text("ResetStatus").StartsWith("Impossible"); i++) { Settle(ui); Thread.Sleep(20); }
            True(text("ResetStatus").StartsWith("Impossible : Steam est introuvable") && Part<Button>(ui, "ResetSteam").IsEnabled, text("ResetStatus"));
            Press(Part<Button>(ui, "ResetBack")); Equal("Voir ce qui reste", Part<Button>(ui, "OpenReset").Content);

            // Steam se ferme : la suppression n'est annoncée que maintenant, avec les vrais emplacements.
            b.SteamOpen = false; b.Watch.Pass(true);
            Equal(true, ResetOf(ui).Continue());
            ui.OpenReset(); ui.Update(new List<ProgramEntry>());
            Equal("Fait, Fait, Rien à changer, Fait", list()); True(visible("ResetDoneCard") && !visible("ResetSteamCard") && !visible("ResetExportCard"), "terminé");
            True(text("ResetDoneText").Contains(self) && text("ResetDoneText").Contains(b.Store.DataDirectory), text("ResetDoneText"));
            Equal(false, Part<CheckBox>(ui, "AutoStart").IsChecked);
            int quits = 0; ui.Quit += delegate { quits++; };
            Press(Part<Button>(ui, "ResetQuit")); Equal(1, quits);
            // Une règle importée entre-temps : la carte disparaît.
            b.Store.Save(new Rule { Exe = "appli.exe", Title = "Appli", MaskValue = 3 }); ui.Update(new List<ProgramEntry>());
            Equal(false, visible("ResetDoneCard")); Equal(true, visible("ResetConfirm"));
            // Une alerte sur ProcessLight lui-même mène à « Ce qui ne marche pas », que cette page cachait.
            ui.Open(new Alert { Title = "ProcessLight", Text = "essai", Key = "etat|essai" });
            True(visible("SettingsList") && !visible("ResetPane"), "liste des problèmes");
            ui.Window.Close(); b.Keys.Dispose();
        }

        // ---- Garde-fou ----

        private static void Test_ouverture_refusee_pour_un_jeu_meme_en_cas_d_erreur_interne()
        {
            Process game = Fake("cs2.exe", "--dormir 20");
            ProcInfo p = Snap(game.Id);
            ulong ignored;
            Throws<InvalidOperationException>(delegate { Affinity.Apply(p, Kind.Normal, 1, out ignored); });
            Throws<InvalidOperationException>(delegate { Affinity.Apply(p, Kind.Protected, 1, out ignored); });
            Equal(Topology.Detect().All, Mask(game));
        }

        /// <summary>
        /// Toutes les fonctions Windows que ProcessLight a le droit d'appeler. Aucune ne lit ni n'écrit la mémoire d'un autre programme, n'y met du code ou ne charge un pilote.
        /// Une nouvelle fait échouer les tests, donc la publication : ne l'ajouter ici qu'après avoir vérifié ce qu'elle fait.
        /// </summary>
        private static readonly string[] AppCalls =
        {
            "dwmapi DwmGetWindowAttribute DwmSetWindowAttribute",
            "gdi32 D3DKMTCloseAdapter D3DKMTEnumAdapters2 D3DKMTQueryAdapterInfo",
            "kernel32 CloseHandle CreateFile CreateJobObject GetFinalPathNameByHandle GetLogicalProcessorInformation GetProcessAffinityMask GetProcessTimes GlobalMemoryStatusEx LocalFree OpenJobObject OpenProcess QueryDosDevice QueryInformationJobObject SetInformationJobObject SetProcessAffinityMask SetProcessWorkingSetSize",
            "ntdll NtQuerySystemInformation",
            "pdh PdhAddEnglishCounter PdhCloseQuery PdhCollectQueryData PdhGetFormattedCounterArray PdhOpenQuery",
            "powrprof PowerDeleteScheme PowerEnumerate PowerGetActiveScheme PowerGetUserConfiguredACPowerMode PowerGetUserConfiguredDCPowerMode PowerImportPowerScheme PowerReadACValueIndex PowerReadDCValueIndex PowerReadFriendlyName PowerSetActiveScheme PowerSetUserConfiguredACPowerMode PowerSetUserConfiguredDCPowerMode PowerSettingRegisterNotification PowerSettingUnregisterNotification PowerWriteACValueIndex PowerWriteDCValueIndex",
            "user32 DestroyIcon EnumWindows GetWindow GetWindowLongPtrW GetWindowThreadProcessId IsWindowVisible PrivateExtractIcons RegisterHotKey UnregisterHotKey"
        };
        /// <summary>Pareil pour le verrou, qui démarre le jeu.</summary>
        private static readonly string[] LockCalls = { "kernel32 AssignProcessToJobObject CloseHandle CreateJobObject CreateProcess GetCommandLineW GetCurrentProcess GetProcessAffinityMask SetInformationJobObject SetProcessAffinityMask" };

        /// <summary>Les fonctions Windows déclarées dans ce programme, sous leur vrai nom, même s'il leur en donne un autre.</summary>
        private static List<KeyValuePair<string, MethodInfo>> WindowsCalls(Assembly program)
        {
            const BindingFlags all = BindingFlags.Static | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
            var found = new List<KeyValuePair<string, MethodInfo>>();
            foreach (MethodInfo m in program.GetTypes().SelectMany(t => t.GetMethods(all)).Where(m => (m.Attributes & MethodAttributes.PinvokeImpl) != 0))
            {
                var import = (DllImportAttribute)m.GetCustomAttributes(typeof(DllImportAttribute), false).Single();
                found.Add(new KeyValuePair<string, MethodInfo>(Path.GetFileNameWithoutExtension(import.Value).ToLowerInvariant() + " " + import.EntryPoint, m));
            }
            return found;
        }

        /// <summary>Ce que ce programme utilise de la classe Process de .NET, qui sait aussi ouvrir un programme et lire sa mémoire, sans qu'aucune fonction Windows ne soit déclarée.</summary>
        private static string ProcessCalls(Assembly program)
        {
            var found = new SortedSet<string>(StringComparer.Ordinal);
            Type[] any = Enumerable.Repeat(typeof(object), 8).ToArray(); // à la place des types que les méthodes génériques laissent ouverts
            for (int token = 0x0A000001; ; token++) // la table de tout ce qu'il appelle hors de lui-même
            {
                MemberInfo used;
                try { used = program.ManifestModule.ResolveMember(token, any, any); }
                catch (ArgumentOutOfRangeException) { return string.Join(" ", found); } // fin de la table
                Type type = used.DeclaringType;
                if (type != null && type.Namespace == "System.Diagnostics" && type.Name.StartsWith("Process") && type != typeof(ProcessStartInfo)) found.Add(used.Name);
            }
        }

        private static void Test_aucune_fonction_pour_toucher_a_la_memoire_d_un_programme()
        {
            // Le programme qui sera publié, pas sa copie rangée dans celui des tests, et le verrou tel qu'il en sort.
            Assembly app = Assembly.Load(File.ReadAllBytes(Path.Combine(Path.GetDirectoryName(self), "ProcessLight.exe"))), locker;
            Equal("MainWindow.xaml ProcessLight.Verrou.exe ProcessLight.pow processlight.ico", string.Join(" ", app.GetManifestResourceNames().OrderBy(n => n, StringComparer.Ordinal))); // pas d'autre programme caché dedans
            using (Stream program = app.GetManifestResourceStream(RuleStore.LockName))
            using (var copy = new MemoryStream()) { program.CopyTo(copy); locker = Assembly.Load(copy.ToArray()); }

            foreach (var one in new[] { new { Name = "ProcessLight", Program = app, Allowed = AppCalls }, new { Name = "Le verrou", Program = locker, Allowed = LockCalls } })
            {
                List<string> used = WindowsCalls(one.Program).Select(c => c.Key).Distinct().ToList(), allowed = one.Allowed.SelectMany(l => l.Split(' ').Skip(1).Select(f => l.Split(' ')[0] + " " + f)).ToList();
                string added = string.Join(", ", used.Except(allowed)), gone = string.Join(", ", allowed.Except(used));
                True(added == "", one.Name + " n'appelle que les fonctions Windows autorisées. En trop : " + added);
                True(gone == "", "une liste à jour. " + one.Name + " n'appelle plus : " + gone); // et la preuve que la lecture les trouve bien
            }
            foreach (var one in new[] { new { Program = app, Allowed = "GetCurrentProcess Start get_Id get_SessionId" }, new { Program = locker, Allowed = "" } })
                True(ProcessCalls(one.Program) == one.Allowed, "de la classe Process, seulement « " + one.Allowed + " », obtenu « " + ProcessCalls(one.Program) + " »");

            // Un seul endroit peut ouvrir un programme, et personne d'autre ne peut passer par lui.
            MethodInfo open = WindowsCalls(app).Single(c => c.Key == "kernel32 OpenProcess").Value;
            Equal("Affinity", open.DeclaringType.Name); True(open.IsPrivate, "OpenProcess réservé à Affinity");

            // Et seulement pour ses cœurs : ce faux programme n'accorde que ces deux droits. En demander un de plus, sur sa mémoire par exemple, ferait refuser l'ouverture.
            Process p = Fake("applidroits.exe", "--dormir 20");
            ProcInfo seen = Snap(p.Id);
            ulong mask, all = Topology.Detect().All;
            Permit(p, "(A;;0x1200;;;WD)");
            Throws<System.ComponentModel.Win32Exception>(delegate { using (Process other = Process.GetProcessById(p.Id)) Equal(null, other.MainModule); }); // la lecture de sa mémoire est bien refusée
            True(Affinity.Apply(seen, Kind.Normal, 1, out mask) == ApplyResult.Applied, "réglé avec ces deux droits seulement"); Equal(all, mask); Equal(1UL, Mask(p));
            Permit(p, "(A;;0x1000;;;WD)");
            True(Affinity.Read(seen, Kind.Normal, out mask) == ApplyResult.Applied, "relu avec le seul droit de lire son état"); Equal(1UL, mask);
        }

        /// <summary>Contenu, dates et attributs de tout ce qui est rangé là. Même un fichier créé puis effacé se voit : il change la date de son dossier.</summary>
        private static Dictionary<string, string> Photo(params string[] folders)
        {
            var seen = new Dictionary<string, string>();
            using (var sha = System.Security.Cryptography.SHA256.Create())
                foreach (string folder in folders)
                    foreach (string path in Directory.GetFileSystemEntries(folder, "*", SearchOption.AllDirectories).Concat(new[] { folder }))
                    {
                        string content = "";
                        if (!Directory.Exists(path)) using (var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete)) content = Convert.ToBase64String(sha.ComputeHash(file));
                        seen[path] = File.GetCreationTimeUtc(path).Ticks + " " + File.GetLastWriteTimeUtc(path).Ticks + " " + File.GetAttributes(path) + " " + content;
                    }
            return seen;
        }

        /// <summary>Un jeu Steam et un jeu d'un autre launcher, chacun avec son anticheat : règle enregistrée, partie jouée, règle supprimée. Rien ne doit bouger chez eux.</summary>
        private static void Test_fichiers_des_jeux_et_des_anticheats_jamais_modifies()
        {
            Topology t = Topology.Detect();
            string root = FakeSteam("steam-fichiers", Config), games = Path.Combine(work, "Jeux témoins"), launcher = Path.Combine(games, @"Launcher\launcherfichiers.exe");
            FakeLibraries("steam-fichiers"); Manifest(root, 730, "Jeu témoin", "Jeu témoin");
            string steamFolder = Path.Combine(root, @"steamapps\common\Jeu témoin"), otherFolder = Path.Combine(games, "Autre jeu"), steamGame = Path.Combine(steamFolder, "jeufichiers1.exe"), otherGame = Path.Combine(otherFolder, "jeufichiers2.exe");
            foreach (string folder in new[] { steamFolder, otherFolder })
            {
                Directory.CreateDirectory(Path.Combine(folder, "EasyAntiCheat"));
                File.Copy(self, Path.Combine(folder, "start_protected_game.exe"));
                File.WriteAllText(Path.Combine(folder, @"EasyAntiCheat\Settings.json"), "{}"); File.WriteAllText(Path.Combine(folder, "donnees.pak"), "données"); File.WriteAllText(Path.Combine(folder, "reglages.cfg"), "fps_max 0");
            }
            File.Copy(self, steamGame); File.Copy(self, otherGame);
            Directory.CreateDirectory(Path.GetDirectoryName(launcher)); File.Copy(self, launcher);
            File.WriteAllLines(launcher + ".role", new[] { "--lancer-avec", Path.Combine(otherFolder, "start_protected_game.exe"), "--lancer \"" + otherGame + "\" 60", "60" });

            RuleStore s = Store("fichiers");
            var engine = new Engine(s, t, new Steam(root));
            Watch watch = Watching(s, engine, new SteamLink(s, s.DataDirectory, root, () => false, id => true), t);
            s.Desktop = Desktop(watch);
            string[] watched = { Path.Combine(root, "steamapps"), games };
            Dictionary<string, string> before = Photo(watched);
            foreach (bool locked in new[] { false, true })
            {
                Action<string> same = delegate(string when)
                {
                    Dictionary<string, string> now = Photo(watched);
                    string changed = string.Join(", ", before.Keys.Union(now.Keys).Where(f => !before.ContainsKey(f) || !now.ContainsKey(f) || before[f] != now[f]).Select(f => f.Substring(work.Length + 1)));
                    True(changed == "", when + (locked ? ", avec verrou" : ", sans verrou") + ", rien ne change chez les jeux. Changé : " + changed);
                };
                s.Save(new Rule { Exe = "jeufichiers1.exe", Title = "Jeu témoin", Protected = true, MaskValue = t.WithoutCore0, AppId = 730, CoreLock = locked });
                s.Save(new Rule { Exe = "jeufichiers2.exe", Title = "Autre jeu", Protected = true, MaskValue = t.WithoutCore0, LauncherPath = launcher, CoreLock = locked });
                watch.Pass(true);
                True(LaunchOptions.IsOurs(new SteamConfigText(File.ReadAllText(Account(root, 0))).Get(730)), "Steam réglé");
                same("Règles enregistrées");

                LaunchLikeSteam(s, "jeufichiers1.exe", "\"" + Path.Combine(steamFolder, "start_protected_game.exe") + "\" --lancer \"" + steamGame + "\" 60", steamFolder);
                DoubleClick(s, "jeufichiers2.exe", launcher);
                foreach (string game in new[] { "jeufichiers1", "jeufichiers2" }) Equal(t.WithoutCore0, Mask(WaitFor(game, 1))); // les règles agissent vraiment
                List<ProgramEntry> open = watch.Pass(true);
                Equal("Jeu témoin", open.Single(e => e.Exe == "jeufichiers1.exe").Title); watch.Pass(false);
                same("Parties en cours");

                foreach (string name in new[] { "launcherfichiers", "start_protected_game", "jeufichiers1", "jeufichiers2" }) KillAll(name);
                List<Returned> back;
                engine.Delete(new[] { "jeufichiers1.exe", "jeufichiers2.exe" }, out back); watch.Pass(false);
                Equal("", Launching(s)); Equal(Config, File.ReadAllText(Account(root, 0)));
                same("Règles supprimées");
            }
            engine.Locks.Dispose();
        }

        // ---- Règles ----

        private static RuleStore Store(string name, Topology t = null) { return new RuleStore(Path.Combine(work, name), t ?? Topology.Detect()); }

        private static void Test_regles_relues_apres_redemarrage()
        {
            RuleStore s = Store("relecture", X3D());
            s.Save(new Rule { Exe = "cs2.exe", Title = "Counter-Strike 2", Protected = true, MaskValue = 0xFFFC, AppId = 730 });
            s.Save(new Rule { Exe = "Discord.exe", Title = "Discord", MaskValue = 0x3 });
            RuleStore again = Store("relecture", X3D());
            Equal(2, again.All().Count);
            Equal(0xFFFCUL, again.Get("CS2.exe").MaskValue);
            Equal(730, again.Get("cs2.exe").AppId);
            Equal(false, again.Get("discord.exe").Protected);
            True(File.ReadAllText(again.LaunchFile("cs2.exe")).Contains("/affinity FFFC %*"), "masque dans le fichier de lancement");
        }

        private static void Test_fichier_illisible_mis_de_cote()
        {
            string dir = Path.Combine(work, "abime");
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, "regles.json"), "{ pas du json");
            RuleStore s = Store("abime");
            Equal(0, s.All().Count);
            True(File.Exists(s.RecoveredFrom), "copie de l'ancien fichier");
            s.Save(new Rule { Exe = "a.exe", Title = "A", MaskValue = 1 });
            Equal(1, Store("abime").All().Count);
        }

        private static void Test_fichier_vide_signale_comme_illisible()
        {
            Equal(null, Store("jamais-servi").RecoveredFrom); // aucun fichier : rien n'a été perdu
            Topology t = Topology.Detect();
            string[] files = { "regles.json", "coeurs-origine.json", "threads-courts.json", "tout-remettre.json" };
            foreach (string content in new[] { "", " \r\n", "null" })
            {
                string name = "fichier-vide-" + content.Length, dir = Path.Combine(work, name);
                Store(name).Save(new Rule { Exe = "a.exe", Title = "A", MaskValue = 1 });
                foreach (string file in files) File.WriteAllText(Path.Combine(dir, file), content);

                RuleStore s = Store(name);
                Equal(0, s.All().Count);
                True(s.RecoveredFrom != null, "règles perdues signalées, contenu « " + content.Trim() + " »"); Equal(content, File.ReadAllText(s.RecoveredFrom));
                Watch watch = Watching(s, new Engine(s, t), new SteamLink(s, dir, null, () => false, id => false), t);
                ShortThreads shortThreads = Short(name, new FakePower());
                True(shortThreads.RecoveredFrom != null && shortThreads.Lost, "threads courts perdus signalés");
                Equal(false, new Reset(watch, shortThreads, new PowerModes(dir, new FakePower()), new Hotkeys(shortThreads), FakeStartup(watch), Desktop(watch)).Asked);
                Equal(3, watch.Errors.Count); // les règles, les cœurs d'origine et la demande ; les threads courts sont annoncés par App.cs
                Equal(files.Length, Directory.GetFiles(dir, "*.illisible").Length);

                s.Save(new Rule { Exe = "b.exe", Title = "B", MaskValue = 1 });
                s = Store(name);
                Equal(1, s.All().Count); Equal(null, s.RecoveredFrom);
            }
        }

        /// <summary>Le fichier se lit, mais pas une de ses règles : elle est nommée, et le fichier d'avant est gardé.</summary>
        private static void Test_regle_abimee_signalee_et_gardee_de_cote()
        {
            Topology t = Topology.Detect();
            Func<RuleStore, Watch> watching = s => Watching(s, new Engine(s, t), new SteamLink(s, s.DataDirectory, null, () => false, id => false), t);
            var damages = new Dictionary<string, Func<string, string>>
            {
                { "coeurs", text => text.Replace("\"Mask\":\"2\"", "\"Mask\":\"é2\"") },
                { "sans-coeur", text => text.Replace("\"Mask\":\"2\"", "\"Mask\":null") },
                { "sans-programme", text => text.Replace("\"Exe\":\"discord.exe\"", "\"Exe\":\"\"") },
                { "vide", text => "[null," + text.Substring(1) }
            };
            foreach (var damage in damages)
            {
                string name = "regle-abimee-" + damage.Key;
                bool named = damage.Key != "vide";
                RuleStore s = Store(name);
                s.Save(new Rule { Exe = "discord.exe", Title = "Discord", MaskValue = 2 });
                s.Save(new Rule { Exe = "b.exe", Title = "Appli B", MaskValue = 1 });
                string file = Path.Combine(s.DataDirectory, "regles.json"), before = File.ReadAllText(file), after = damage.Value(before);
                True(before != after, "fichier abîmé"); File.WriteAllText(file, after);

                // Windows refuse de réécrire le fichier : ProcessLight démarre quand même, et rien n'est effacé.
                File.SetAttributes(file, FileAttributes.ReadOnly);
                s = Store(name);
                True(s.RecoveredFrom != null, damage.Key + " : signalée, fichier protégé"); Equal(after, File.ReadAllText(file));
                File.SetAttributes(file, FileAttributes.Normal); File.SetAttributes(s.RecoveredFrom, FileAttributes.Normal); File.Delete(s.RecoveredFrom);

                s = Store(name);
                Equal(named ? 1 : 2, s.All().Count); Equal(1UL, s.Get("b.exe").MaskValue);
                True(s.RecoveredFrom != null, damage.Key + " : signalée"); Equal(after, File.ReadAllText(s.RecoveredFrom));
                string told = watching(s).Errors.Single().Text;
                True(told.Contains(s.RecoveredFrom) && told.Contains(named ? "Discord" : "sans nom"), told);

                // Dit une fois, pas à chaque démarrage.
                s = Store(name);
                Equal(null, s.RecoveredFrom); Equal(1, Directory.GetFiles(s.DataDirectory, "*.illisible").Length);
            }

            // Plus aucune règle lisible : la liste vide dit pourquoi.
            RuleStore alone = Store("regle-abimee-seule");
            alone.Save(new Rule { Exe = "discord.exe", Title = "Discord", MaskValue = 2 });
            string only = Path.Combine(alone.DataDirectory, "regles.json");
            File.WriteAllText(only, damages["coeurs"](File.ReadAllText(only)));
            alone = Store("regle-abimee-seule");
            MainWindow ui = Ui(watching(alone), Short("regle-abimee-seule", new FakePower()));
            string shown = Part<TextBlock>(ui, "ListEmpty").Text;
            True(alone.RecoveredFrom != null && shown.Contains("Discord") && shown.Contains(alone.RecoveredFrom), shown);
            ui.Window.Close();
        }

        private static void Test_regle_sans_coeur_refusee()
        {
            Throws<ArgumentException>(delegate { Store("vide").Save(new Rule { Exe = "a.exe", MaskValue = 0 }); });
        }

        private static void Test_noms_de_fichier_surs()
        {
            RuleStore s = Store("noms");
            string a = Path.GetFileName(s.LaunchFile("Jeu & Cie 100%.exe")), b = Path.GetFileName(s.LaunchFile("Jeu ^ Cie 100%.exe"));
            True(a.IndexOfAny("&%^ ".ToCharArray()) < 0, a);
            True(a != b, "deux jeux ne partagent pas le même fichier");
        }

        // ---- Import et export ----

        /// <summary>Le portable : 6 cœurs, 12 threads.</summary>
        private static Topology Laptop() { return new Topology(Enumerable.Range(0, 6).Select(i => 3UL << (2 * i))); }

        private static List<ImportItem> PlanFor(RuleStore s, Topology t, string path, params string[] games)
        {
            return RuleFile.Read(path).Plan(s, t, exe => games.Contains(exe));
        }

        private static string Handmade(string name, string rules, string cores = "[\"3\",\"C\",\"30\",\"C0\",\"300\",\"C00\",\"3000\",\"C000\"]")
        {
            string path = Path.Combine(work, name + ".json");
            File.WriteAllText(path, "{\"App\":\"ProcessLight\",\"Version\":1,\"Cores\":" + cores + ",\"Rules\":[" + rules + "]}");
            return path;
        }

        private static void Test_export_puis_import_redonne_les_memes_regles()
        {
            Topology t = X3D();
            string path = Path.Combine(work, "échange.json"), launcher = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Jeux", "monlauncher.exe");
            RuleStore a = Store("export", t);
            a.Save(new Rule { Exe = "cs2.exe", Title = "Counter-Strike 2", Protected = true, MaskValue = 0xFFFC, AppId = 730 });
            a.Save(new Rule { Exe = "Discord.exe", Title = "Discord \"},{\" é", MaskValue = 0xC000 });
            a.Save(new Rule { Exe = "jeu b.exe", Title = "B", Protected = true, MaskValue = 0x5555, Launcher = "epic" });
            a.Save(new Rule { Exe = "jeu a.exe", Title = "A", Protected = true, MaskValue = 0xFFFC, Launcher = "epic" }); // choisi en dernier : a le launcher
            a.Save(new Rule { Exe = "autre.exe", Title = "Autre", Protected = true, MaskValue = 0xF, LauncherPath = launcher });
            RuleFile.Export(path, a.All(), t);
            True(File.ReadAllText(path).IndexOf(Environment.UserName + "\\", StringComparison.OrdinalIgnoreCase) < 0, "nom de session absent du fichier");
            Equal(launcher, a.Get("autre.exe").LauncherPath); // la règle d'ici n'a pas bougé
            True(PlanFor(a, t, path).All(i => !i.Selectable && i.Note == "Déjà enregistrée" && i.Warning == null), "rien à importer chez soi");

            RuleStore b = Store("import", t);
            b.Save(new Rule { Exe = "cs2.exe", Title = "Counter-Strike 2", Protected = true, MaskValue = 0x5555, AppId = 730 });
            b.Save(new Rule { Exe = "firefox.exe", Title = "Firefox", MaskValue = 0xF });
            List<ImportItem> plan = PlanFor(b, t, path);
            Equal(5, plan.Count(i => i.Chosen));
            Equal("Remplace : Sans SMT (0, 2, 4, 6, 8, 10, 12 et 14), jeu lancé par Steam", plan.Single(i => i.Rule.Exe == "cs2.exe").Note);
            Equal("Sans cœur 0 (2 à 15), jeu lancé par Steam", plan.Single(i => i.Rule.Exe == "cs2.exe").Sub);
            Equal(0x5555UL, b.Get("cs2.exe").MaskValue); // regarder ne change rien
            b.Import(plan.Select(i => i.Rule));

            RuleStore again = Store("import", t); // relu depuis le disque
            Equal(6, again.All().Count);
            foreach (Rule r in a.All())
            {
                Rule copy = again.Get(r.Exe);
                Equal(r.MaskValue, copy.MaskValue); Equal(r.Title, copy.Title); Equal(r.Protected, copy.Protected); Equal(r.AppId, copy.AppId);
                Equal(r.Launcher, copy.Launcher); Equal(r.LauncherPath, copy.LauncherPath);
            }
            Equal(0xFUL, again.Get("firefox.exe").MaskValue);
            True(again.Get("jeu a.exe").Updated > again.Get("jeu b.exe").Updated, "le launcher partagé garde le même jeu");
            True(File.ReadAllText(again.LaunchFile("cs2.exe")).Contains("/affinity FFFC %*"), "fichier de lancement à jour");
        }

        private static void Test_import_adapte_au_processeur_ou_suspendu()
        {
            Topology laptop = Laptop(), x3d = X3D();
            string path = Path.Combine(work, "portable.json");
            RuleStore a = Store("portable", laptop);
            a.Save(new Rule { Exe = "tous.exe", Title = "1", MaskValue = laptop.All });
            a.Save(new Rule { Exe = "sans0.exe", Title = "2", MaskValue = laptop.WithoutCore0 });
            a.Save(new Rule { Exe = "sanssmt.exe", Title = "3", MaskValue = laptop.WithoutSmt });
            a.Save(new Rule { Exe = "sansdeux.exe", Title = "4", Protected = true, MaskValue = laptop.WithoutSmtNorCore0 });
            a.Save(new Rule { Exe = "perso.exe", Title = "5", Protected = true, MaskValue = 0xF0, AppId = 42 });
            RuleFile.Export(path, a.All(), laptop);

            RuleStore b = Store("tour", x3d);
            List<ImportItem> plan = PlanFor(b, x3d, path);
            True(plan.All(i => i.Chosen), "tout est proposé");
            Equal("Nouvelle\nAdaptée à ce processeur : c'était 2 à 11 sur l'autre", plan[1].Note);
            Equal("Threads 4 à 7 sur 12, jeu lancé par Steam", plan[4].Sub);
            Equal("Suspendue tant que ses cœurs ne sont pas choisis : faite pour 12 threads, il y en a 16", plan[4].Warning); Equal("Nouvelle", plan[4].Note);
            b.Import(plan.Select(i => i.Rule));
            Equal(x3d.All, b.Get("tous.exe").MaskValue);
            Equal(x3d.WithoutCore0, b.Get("sans0.exe").MaskValue);
            Equal(x3d.WithoutSmt, b.Get("sanssmt.exe").MaskValue);
            Equal(x3d.WithoutSmtNorCore0, b.Get("sansdeux.exe").MaskValue);
            Equal(false, b.Outdated(b.Get("sansdeux.exe")));
            Equal(true, b.Outdated(b.Get("perso.exe")));
            Equal("Suspendue", Check(b, x3d, new ProgramEntry { Exe = "perso.exe", Title = "5" }).Word);
            Equal(RuleStore.LaunchScript(null, 16), File.ReadAllText(b.LaunchFile("perso.exe")));
            True(PlanFor(b, x3d, path).All(i => !i.Selectable), "réimporter ne change rien");

            // Une règle qui marche n'est pas remplacée d'office par une règle suspendue.
            b.Save(new Rule { Exe = "perso.exe", Title = "5", Protected = true, MaskValue = 0xF0, AppId = 42 });
            ImportItem item = PlanFor(b, x3d, path).Single(i => i.Rule.Exe == "perso.exe");
            Equal(true, item.Selectable); Equal(false, item.Chosen);

            // 16 threads aussi, mais sans SMT : les numéros ne désignent pas les mêmes cœurs.
            var flat = new Topology(Enumerable.Range(0, 16).Select(i => 1UL << i));
            item = PlanFor(Store("plat", flat), flat, Handmade("plat", "{\"Exe\":\"a.exe\",\"Mask\":\"3\",\"Threads\":16}")).Single();
            Equal(false, item.Chosen); True(item.Warning != null, "cœurs à vérifier");
            // Fichier qui ne dit pas de quel processeur il vient : le nombre de threads de la règle décide.
            plan = PlanFor(b, x3d, Handmade("sans-coeurs", "{\"Exe\":\"a.exe\",\"Mask\":\"FC\",\"Threads\":8},{\"Exe\":\"b.exe\",\"Mask\":\"FC\",\"Threads\":16}", "null"));
            Equal(true, b.Outdated(plan[0].Rule)); Equal(false, b.Outdated(plan[1].Rule));
        }

        private static void Test_jeu_a_la_regle_importee_suspendue_demarre_quand_meme()
        {
            Topology t = Topology.Detect();
            RuleStore s = Store("import-suspendu");
            // L'ancienne règle visait des cœurs précis : le fichier de lancement ne doit plus les donner.
            s.Save(new Rule { Exe = "jeuimporte.exe", Title = "Jeu", Protected = true, MaskValue = 2 });
            string path = Handmade("suspendu", "{\"Exe\":\"jeuimporte.exe\",\"Protected\":true,\"Mask\":\"2\",\"Threads\":" + (Environment.ProcessorCount + 2) + "}");
            s.Import(PlanFor(s, t, path).Select(i => i.Rule));
            LaunchLikeSteam(s, "jeuimporte.exe", "\"" + Copy("jeuimporte.exe") + "\" --dormir 20");
            Equal(t.All, Mask(WaitFor("jeuimporte", 1)));
            KillAll("jeuimporte");
        }

        private static void Test_import_ne_contourne_aucune_protection()
        {
            Topology t = X3D();
            RuleStore s = Store("import-pieges", t);
            const string end = ",\"Mask\":\"3\",\"Threads\":16}";
            foreach (string bad in new[]
            {
                "{\"Exe\":\"BEService.exe\"" + end, "{\"Exe\":\"csrss.exe\"" + end, "{\"Exe\":\"EpicGamesLauncher.exe\"" + end, "{\"Exe\":\"steam.exe\"" + end, "{\"Exe\":\"explorer.exe\"" + end,
                "{\"Exe\":\"..\\\\..\\\\a.exe\"" + end, "{\"Exe\":\"a\\\"b.exe\"" + end, "{\"Exe\":\"  \"" + end, "{\"Title\":\"Sans exe\"" + end, "{\"Exe\":\"" + new string('a', 300) + "\"" + end,
                "{\"Exe\":\"a.exe\",\"Mask\":\"0\",\"Threads\":16}", "{\"Exe\":\"a.exe\",\"Mask\":\"xyz\",\"Threads\":16}", "{\"Exe\":\"a.exe\",\"Threads\":16}",
                "{\"Exe\":\"a.exe\",\"Protected\":true,\"Launcher\":\"inconnu\"" + end,
                "{\"Exe\":\"a.exe\",\"Protected\":true,\"LauncherPath\":\"C:\\\\x\\\" & calc & \\\".exe\"" + end, "{\"Exe\":\"a.exe\",\"Protected\":true,\"LauncherPath\":\"\\\\\\\\serveur\\\\partage\\\\l.exe\"" + end,
                "{\"Exe\":\"a.exe\",\"Protected\":true,\"LauncherPath\":\"C:\\\\Jeux\\\\\"" + end, "{\"Exe\":\"a.exe\",\"Protected\":true,\"LauncherPath\":\"C:\\\\Jeux\\\\a.exe\"" + end,
                "{\"Exe\":\"a.exe\",\"Protected\":true,\"LauncherPath\":\"C:\\\\Riot\\\\RiotClientServices.exe\"" + end, "{\"Exe\":\"a.exe\",\"Protected\":true,\"LauncherPath\":\"C:\\\\vgc.exe\"" + end
            })
            {
                ImportItem item = PlanFor(s, t, Handmade("piege", bad)).Single();
                True(item.Rule == null && !item.Selectable && !item.Chosen && item.Warning.StartsWith("Refusée : "), bad);
            }

            // Jeu connu présenté comme une simple appli : il redevient un jeu protégé.
            ImportItem cs2 = PlanFor(s, t, Handmade("cs2", "null,{\"Exe\":\"CS2.exe\",\"Protected\":false,\"AppId\":1" + end)).Single();
            Equal(true, cs2.Rule.Protected); Equal(730, cs2.Rule.AppId); Equal("Counter-Strike 2", cs2.Title);

            // Jeu inconnu : protégé ici, simple appli dans le fichier. Jamais coché d'office.
            string app = Handmade("appli", "{\"Exe\":\"jeu.exe\"" + end);
            Equal(true, PlanFor(s, t, app).Single().Chosen);
            Equal(false, PlanFor(s, t, app, "jeu.exe").Single().Chosen);
            s.Save(new Rule { Exe = "jeu.exe", Title = "Jeu", Protected = true, MaskValue = 3, AppId = 5 });
            ImportItem demoted = PlanFor(s, t, app).Single();
            Equal(false, demoted.Chosen); True(demoted.Warning != null, "protection signalée");

            // Le numéro Steam ne compte que pour un jeu lancé par Steam.
            s.Save(new Rule { Exe = "tarkov.exe", Title = "T", Protected = true, MaskValue = 3, Launcher = "bsg" });
            Equal(false, PlanFor(s, t, Handmade("numero", "{\"Exe\":\"tarkov.exe\",\"Protected\":true,\"Launcher\":\"bsg\",\"AppId\":7" + end)).Single().Selectable);
            Equal("Remplace : mêmes cœurs, autre chemin du launcher ou autre numéro Steam", PlanFor(s, t, Handmade("numero", "{\"Exe\":\"jeu.exe\",\"Protected\":true,\"AppId\":7" + end)).Single().Note);

            // Deux règles pour le même programme : la plus récente.
            Equal(0xF0UL, PlanFor(s, t, Handmade("double", "{\"Exe\":\"d.exe\",\"Mask\":\"F0\",\"Threads\":16,\"Updated\":9},{\"Exe\":\"D.exe\",\"Mask\":\"F\",\"Threads\":16,\"Updated\":3}")).Single().Rule.MaskValue);
        }

        private static void Test_fichier_qui_n_est_pas_un_export_refuse()
        {
            string path = Path.Combine(work, "faux.json");
            foreach (string text in new[] { "", "null", "[]", "{}", "12", "{ pas du json", "{\"App\":\"Autre\",\"Rules\":[]}", "{\"App\":\"ProcessLight\",\"Version\":1}", "{\"App\":\"ProcessLight\",\"Version\":2,\"Rules\":[]}",
                "{\"App\":\"ProcessLight\",\"Version\":1,\"Rules\":[{\"Exe\":\"a.exe\",\"AppId\":99999999999999}]}", "{\"App\":\"ProcessLight\",\"Version\":1,\"Rules\":[{\"Exe\":\"a.exe\",\"Threads\":\"douze\"}]}", new string('[', 5000), new string(' ', 2000000) })
            {
                File.WriteAllText(path, text);
                Throws<FormatException>(delegate { RuleFile.Read(path); });
            }
            foreach (string cores in new[] { "null", "[]", "[\"0\"]", "[\"zz\"]", "[null]" }) True(RuleFile.Read(Handmade("coeurs", "", cores)).Origin == null, "cœurs inutilisables : " + cores);
        }

        // ---- Lancements réels, comme le ferait Steam ----

        /// <param name="folder">Le dossier du jeu, d'où le vrai Steam le démarre. Null : là où sont les tests.</param>
        private static void LaunchLikeSteam(RuleStore s, string exe, string command, string folder = null)
        {
            // Steam remplace %command% puis lance la ligne telle quelle.
            string line = s.SteamLine(exe).Replace("%command%", command);
            int split = line.IndexOf('"', 1) + 1;
            var info = new ProcessStartInfo(line.Substring(1, split - 2), line.Substring(split).Trim()) { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = folder };
            using (Process p = Process.Start(info)) True(p.WaitForExit(5000), "le fichier de lancement se termine");
        }

        private static void Test_lancement_Steam_applique_puis_suit_la_regle()
        {
            Topology t = Topology.Detect();
            RuleStore s = Store("steam");
            string game = Copy("jeusteam.exe");
            string command = "\"" + game + "\" --dormir 20";
            s.Save(new Rule { Exe = "jeusteam.exe", Title = "Jeu", Protected = true, MaskValue = t.WithoutCore0 });
            True(s.LastLaunch("jeusteam.exe") == null, "pas encore lancé");
            LaunchLikeSteam(s, "jeusteam.exe", command);
            Equal(t.WithoutCore0, Mask(WaitFor("jeusteam", 1)));
            Equal(t.WithoutCore0, s.LastLaunch("jeusteam.exe").Mask);
            Equal(false, s.LastLaunch("jeusteam.exe").Refused);
            KillAll("jeusteam");

            s.Save(new Rule { Exe = "jeusteam.exe", Title = "Jeu", Protected = true, MaskValue = t.WithoutSmt });
            LaunchLikeSteam(s, "jeusteam.exe", command);
            Equal(t.WithoutSmt, Mask(WaitFor("jeusteam", 1)));
            Equal(t.WithoutSmt, s.LastLaunch("jeusteam.exe").Mask);
            KillAll("jeusteam");

            // Règle supprimée mais ligne pas encore retirée de Steam : le jeu doit démarrer, sans restriction.
            s.Delete("jeusteam.exe");
            LaunchLikeSteam(s, "jeusteam.exe", command);
            Equal(t.All, Mask(WaitFor("jeusteam", 1)));
            KillAll("jeusteam");
        }

        private static void Test_affinite_transmise_a_travers_un_lanceur_anticheat()
        {
            Topology t = Topology.Detect();
            RuleStore s = Store("chaine");
            string launcher = Copy("faux_lanceur.exe"), game = Copy("jeufinal.exe");
            s.Save(new Rule { Exe = "jeufinal.exe", Title = "Jeu", Protected = true, MaskValue = t.WithoutSmtNorCore0 });
            LaunchLikeSteam(s, "jeufinal.exe", "\"" + launcher + "\" --lancer \"" + game + "\" 20");
            Equal(t.WithoutSmtNorCore0, Mask(WaitFor("jeufinal", 1)));
            KillAll("jeufinal"); KillAll("faux_lanceur");
        }

        /// <summary>Un jeu démarré par un service ou un launcher déjà ouvert n'a pas reçu les cœurs du fichier, même s'il s'ouvre au même moment.</summary>
        private static void Test_jeu_Steam_demarre_sans_son_fichier_de_lancement()
        {
            Topology t = Topology.Detect();
            RuleStore s = Store("ailleurs");
            var engine = new Engine(s, t);
            Watch watch = Watching(s, engine, new SteamLink(s, s.DataDirectory, FakeSteam("steam-ailleurs", Config), () => true, id => true), t);
            s.Save(new Rule { Exe = "jeuailleurs.exe", Title = "Jeu", Protected = true, MaskValue = t.WithoutCore0, AppId = 730 });
            Rule rule = s.Get("jeuailleurs.exe");
            Func<Proof> proof = () => watch.ProofOf(rule, Watch.EntryOf(rule, engine.Tick()));
            string game = Copy("jeuailleurs.exe"), signal = Path.Combine(work, "signal-e-"), command = "\"" + game + "\" --dormir 20";

            LaunchLikeSteam(s, rule.Exe, command);
            WaitFor("jeuailleurs", 1);
            Equal("Identique au lancement", proof().Word);
            KillAll("jeuailleurs");

            Process service = Fake("servicejeu.exe", "--lancer-quand \"" + signal + "\" \"" + game + "\" 20");
            Thread.Sleep(600);
            File.WriteAllText(signal + 1, "");
            Equal(t.All, Mask(WaitFor("jeuailleurs", 1))); // aucun cœur retiré
            File.SetLastWriteTime(Path.ChangeExtension(s.LaunchFile(rule.Exe), ".lance"), service.StartTime.AddSeconds(5.3)); // noté au même moment
            Proof seen = proof();
            Equal("Pas de preuve", seen.Word); Equal(Verdict.Waiting, seen.Verdict); Equal("Rien", seen.Seen);
            True(seen.How.Contains("servicejeu.exe"), seen.How);
            KillAll("jeuailleurs");
            seen = proof();
            Equal("Pas de preuve", seen.Word); True(seen.How.Contains("servicejeu.exe"), seen.How); // la partie finie, ce lancement ne prouve toujours rien

            LaunchLikeSteam(s, rule.Exe, command);
            WaitFor("jeuailleurs", 1);
            Equal("Identique au lancement", proof().Word); // nouveau lancement, nouvelle preuve
            KillAll("jeuailleurs"); KillAll("servicejeu");
        }

        private static void Test_raccourci_ouvre_le_launcher_avec_les_coeurs()
        {
            Topology t = Topology.Detect();
            RuleStore s = Store("raccourci");
            string launcher = Copy("launcherbsg.exe");
            s.Save(new Rule { Exe = "EscapeFromTarkov.exe", Title = "Escape from Tarkov", Protected = true, MaskValue = t.WithoutCore0, LauncherPath = launcher });
            string link = Shortcut.Create(work, "Escape: Tarkov", s.LaunchFile("EscapeFromTarkov.exe"), launcher);
            True(File.Exists(link), "raccourci présent");
            using (Process p = Process.Start(new ProcessStartInfo(link) { UseShellExecute = true, WindowStyle = ProcessWindowStyle.Minimized })) { }
            Equal(t.WithoutCore0, Mask(WaitFor("launcherbsg", 1)));
            KillAll("launcherbsg");
        }

        // ---- Anti-placebo : on mesure, on ne croit pas sur parole ----

        [DllImport("kernel32.dll")] private static extern int GetCurrentProcessorNumber();

        /// <summary>Occupe tous les cœurs permis et note, deux fois par seconde, ceux sur lesquels il a réellement tourné.</summary>
        private static void Burn(int seconds, string report)
        {
            long used = 0;
            bool stop = false;
            for (int i = 0; i < Environment.ProcessorCount; i++)
                new Thread(delegate()
                {
                    while (!Volatile.Read(ref stop))
                    {
                        long bit = 1L << GetCurrentProcessorNumber(), seen;
                        while (((seen = Interlocked.Read(ref used)) & bit) == 0 && Interlocked.CompareExchange(ref used, seen | bit, seen) != seen) { }
                        Thread.SpinWait(500);
                    }
                }) { IsBackground = true, Priority = ThreadPriority.BelowNormal }.Start();
            for (int i = 0; i < seconds * 2; i++)
            {
                Interlocked.Exchange(ref used, 0);
                Thread.Sleep(500);
                File.WriteAllText(report + ".tmp", Interlocked.Read(ref used).ToString("X"));
                File.Delete(report);
                File.Move(report + ".tmp", report);
            }
            Volatile.Write(ref stop, true);
        }

        /// <summary>Attend une mesure entièrement faite après maintenant.</summary>
        private static ulong Measure(string report)
        {
            DateTime from = DateTime.Now.AddMilliseconds(600);
            for (int i = 0; i < 100; i++, Thread.Sleep(50))
            {
                try { if (File.Exists(report) && File.GetLastWriteTime(report) > from) return Convert.ToUInt64(File.ReadAllText(report), 16); }
                catch (IOException) { }
            }
            throw new Exception("aucune mesure");
        }

        private static void Test_mesure_le_jeu_lance_n_utilise_que_ses_coeurs()
        {
            Topology t = Topology.Detect();
            RuleStore s = Store("mesure-jeu");
            string game = Copy("jeubrulant.exe"), report = Path.Combine(work, "mesure-jeu.txt");
            s.Save(new Rule { Exe = "jeubrulant.exe", Title = "Jeu", Protected = true, MaskValue = t.WithoutSmtNorCore0 });
            LaunchLikeSteam(s, "jeubrulant.exe", "\"" + game + "\" --bruler 8 \"" + report + "\"");
            WaitFor("jeubrulant", 1);
            ulong used = Measure(report);
            Equal(0UL, used & ~t.WithoutSmtNorCore0);
            True(Topology.CountBits(used) >= Topology.CountBits(t.WithoutSmtNorCore0) / 2, "le jeu a vraiment tourné sur ses cœurs");
            KillAll("jeubrulant");
        }

        private static void Test_mesure_l_appli_quitte_le_coeur_0_quand_on_la_regle()
        {
            Topology t = Topology.Detect();
            RuleStore s = Store("mesure-appli");
            var engine = new Engine(s, t);
            string report = Path.Combine(work, "mesure-appli.txt");
            Fake("applibrulante.exe", "--bruler 12 \"" + report + "\"");
            True((Measure(report) & t.Cores[0]) != 0, "sans règle, le cœur 0 est utilisé");
            s.Save(new Rule { Exe = "applibrulante.exe", Title = "Appli", MaskValue = t.WithoutCore0 });
            ProgramEntry seen = engine.Tick().Single(e => e.Exe == "applibrulante.exe");
            Equal(t.WithoutCore0, seen.Masks.Single());
            Equal(Verdict.Same, Check(s, t, seen).Verdict);
            Equal(0UL, Measure(report) & t.Cores[0]);
            KillAll("applibrulante");
        }

        private static void Test_conflit_avec_un_autre_outil_detecte()
        {
            Topology t = Topology.Detect();
            RuleStore s = Store("conflit");
            var engine = new Engine(s, t);
            Process app = Fake("applidisputee.exe", "--dormir 20");
            s.Save(new Rule { Exe = "applidisputee.exe", Title = "Appli", MaskValue = t.WithoutCore0 });
            engine.Tick();
            for (int i = 1; i <= 5; i++)
            {
                app.ProcessorAffinity = new IntPtr((long)t.All); // comme le ferait Process Lasso
                ProgramEntry seen = engine.Tick().Single(e => e.Exe == "applidisputee.exe");
                Equal(i <= 3 ? ApplyResult.Applied : ApplyResult.Overridden, seen.Applied.Value);
                if (i <= 3) Equal(t.WithoutCore0, Mask(app));
                if (i == 5) Equal(t.All, Mask(app)); // ProcessLight ne se bat pas en boucle
            }
            // On montre les cœurs réels, pas ceux qu'on aurait voulu.
            ProgramEntry end = engine.Tick().Single(e => e.Exe == "applidisputee.exe");
            Equal(t.All, end.Masks.Single());
            Proof proof = Check(s, t, end);
            Equal(Verdict.Problem, proof.Verdict);
            Equal("Différent", proof.Word);
            Equal(Topology.List(t.All), proof.Seen);
        }

        // ---- Verrou des cœurs ----

        [DllImport("kernel32.dll")] private static extern IntPtr GetCurrentThread();
        [DllImport("kernel32.dll", SetLastError = true)] private static extern UIntPtr SetThreadAffinityMask(IntPtr thread, UIntPtr mask);

        /// <summary>Imite CS2 : rouvre tous les cœurs, colle un thread au premier qu'on lui a retiré, puis note où il a vraiment tourné et ce qu'il a reçu.</summary>
        private static void Escape(int seconds, string report)
        {
            Process me = Process.GetCurrentProcess();
            ulong born = Mask(me);
            ulong all = Topology.Detect().All, forbidden = Topology.LowestBit(all & ~born);
            me.ProcessorAffinity = new IntPtr((long)all);
            ulong now = Mask(me), used = 0;
            Thread.BeginThreadAffinity();
            bool stuck = SetThreadAffinityMask(GetCurrentThread(), new UIntPtr(forbidden == 0 ? 1 : forbidden)) != UIntPtr.Zero;
            for (Stopwatch time = Stopwatch.StartNew(); time.ElapsedMilliseconds < 700; Thread.SpinWait(500)) used |= 1UL << GetCurrentProcessorNumber();
            File.AppendAllText(report, string.Join("|", Topology.Hex(born), Topology.Hex(now), stuck, Topology.Hex(used), Environment.CurrentDirectory, Environment.GetEnvironmentVariable("SteamAppId"), Environment.CommandLine) + "\r\n");
            Thread.Sleep(seconds * 1000);
        }

        /// <summary>Ce que les faux jeux ont noté, un par démarrage. Attend le premier, puis laisse à un second démarrage le temps de se voir.</summary>
        private static List<string[]> Escapes(string report)
        {
            for (int i = 0; i < Patience && !File.Exists(report); i++) Thread.Sleep(50);
            Thread.Sleep(1200);
            List<string[]> lines = File.ReadAllLines(report).Select(l => l.Split('|')).ToList();
            File.Delete(report);
            return lines;
        }

        private static Rule LockRule(string exe, Topology t, bool locked = true) { return new Rule { Exe = exe, Title = "Jeu", Protected = true, MaskValue = t.WithoutCore0, CoreLock = locked, AppId = 730 }; }

        private static void Test_verrou_le_jeu_ne_peut_plus_reprendre_le_coeur_0()
        {
            Topology t = Topology.Detect();
            RuleStore s = Store("verrou");
            string game = Copy("jeurebelle.exe"), report = Path.Combine(work, "rebelle.txt"), command = "\"" + game + "\" --rebelle 20 \"" + report + "\" -novid +exec \"a b\" ";
            string wanted = Topology.Hex(t.WithoutCore0), all = Topology.Hex(t.All);

            // Sans verrou, il reprend tout : c'est ce que fait CS2, et la trace ne le voit pas.
            s.Save(LockRule("jeurebelle.exe", t, false));
            LaunchLikeSteam(s, "jeurebelle.exe", command);
            string[] seen = Escapes(report).Single();
            Equal(wanted, seen[0]); Equal(all, seen[1]); Equal("True", seen[2]); True((Topology.FromHex(seen[3]) & t.Cores[0]) != 0, "sans verrou, il tourne sur le cœur 0");
            Equal(false, s.LastLaunch("jeurebelle.exe").Locked); Equal(null, s.LastLaunch("jeurebelle.exe").LockRefusal);
            Equal(false, File.Exists(Path.Combine(s.LaunchDirectory, RuleStore.LockName))); // rien de plus sur le disque tant que l'option ne sert pas
            string[] before = seen;
            KillAll("jeurebelle");

            s.Save(LockRule("jeurebelle.exe", t));
            LaunchLikeSteam(s, "jeurebelle.exe", command);
            seen = Escapes(report).Single();
            Equal(wanted, seen[0]); Equal(wanted, seen[1]); Equal("False", seen[2]); Equal(0UL, Topology.FromHex(seen[3]) & t.Cores[0]);
            Equal(before[4], seen[4]); Equal(before[5], seen[5]); Equal(before[6].Replace("  ", " ").Trim(), seen[6].Replace("  ", " ").Trim()); // même dossier, même environnement, mêmes options
            Equal(true, s.LastLaunch("jeurebelle.exe").Locked); Equal(t.WithoutCore0, s.LastLaunch("jeurebelle.exe").Mask);
            Equal("Identique au lancement", Check(s, t, new ProgramEntry { Exe = "jeurebelle.exe", Title = "Jeu" }).Word);
            KillAll("jeurebelle");

            // Un lanceur d'anticheat entre les deux : le jeu qu'il démarre est verrouillé aussi.
            LaunchLikeSteam(s, "jeurebelle.exe", "\"" + Copy("faux_lanceur_verrou.exe") + "\" --lancer-avec \"" + game + "\" \"--rebelle 20 \\\"" + report + "\\\"\" 20");
            seen = Escapes(report).Single();
            Equal(wanted, seen[1]); Equal(0UL, Topology.FromHex(seen[3]) & t.Cores[0]);
            KillAll("jeurebelle"); KillAll("faux_lanceur_verrou");

            // Option retirée : le lancement suivant redevient celui d'avant.
            s.Save(LockRule("jeurebelle.exe", t, false));
            LaunchLikeSteam(s, "jeurebelle.exe", command);
            Equal(all, Escapes(report).Single()[1]);
            KillAll("jeurebelle");
        }

        private static void Test_verrou_eteint_le_fichier_de_lancement_ne_change_pas()
        {
            // Celui de la 1.3.2, recopié tel quel.
            const string former = "@echo off\r\nif not \"%NUMBER_OF_PROCESSORS%\"==\"12\" goto refus\r\nstart \"\" /b /affinity FFC %* || goto refus\r\n>\"%~dpn0.lance\" echo FFC\r\nexit /b 0\r\n:refus\r\n>\"%~dpn0.refus\" echo FFC\r\nstart \"\" /b %*\r\n";
            Topology t = Laptop();
            RuleStore s = Store("verrou-eteint", t);
            s.Save(LockRule("jeu.exe", t, false));
            Equal(former, File.ReadAllText(s.LaunchFile("jeu.exe")));
            s.Save(LockRule("jeu.exe", t));
            True(File.ReadAllText(s.LaunchFile("jeu.exe")).Contains(RuleStore.LockName), "verrou demandé");
            s.Save(LockRule("jeu.exe", t, false));
            Equal(former, File.ReadAllText(s.LaunchFile("jeu.exe")));
            s.Save(LockRule("jeusteam.exe", t));

            // Un autre launcher : pareil tant que l'option est éteinte. Allumée, son fichier nomme en plus les groupes que ProcessLight sait relire.
            Rule bsg = LockRule("jeubsg.exe", t, false); bsg.Launcher = "bsg";
            s.Save(bsg);
            Equal(former, File.ReadAllText(s.LaunchFile("jeubsg.exe")));
            bsg.CoreLock = true; s.Save(bsg);
            True(File.ReadAllText(s.LaunchFile("jeubsg.exe")).Contains(RuleStore.LockName + "\" FFC:" + s.LockGroup(0xFFC) + " %*"), "groupe nommé");
            Equal(RuleStore.LaunchScript(0xFFC, 12, true), File.ReadAllText(s.LaunchFile("jeusteam.exe"))); // celui de Steam reste celui de la 1.4.0
            bsg.CoreLock = false; s.Save(bsg);
            Equal(former, File.ReadAllText(s.LaunchFile("jeubsg.exe")));
            // Riot et Xbox : l'option n'a pas d'effet, et rien n'est enfermé.
            foreach (string id in new[] { "riot", "xbox" })
            {
                Rule none = LockRule("jeu" + id + ".exe", t); none.Launcher = id;
                s.Save(none);
                Equal(false, none.Locks); Equal(former, File.ReadAllText(s.LaunchFile(none.Exe)));
            }
            Equal("@echo off\r\nstart \"\" /b %*\r\n", RuleStore.LaunchScript(null, 12, true)); // règle suspendue
        }

        private static void Test_verrou_en_echec_le_jeu_demarre_une_seule_fois_et_ca_se_voit()
        {
            Topology t = Topology.Detect();
            RuleStore s = Store("verrou-echec");
            string game = Copy("jeusansverrou.exe"), report = Path.Combine(work, "sansverrou.txt"), command = "\"" + game + "\" --rebelle 20 \"" + report + "\"";
            string program = Path.Combine(s.LaunchDirectory, RuleStore.LockName), wanted = Topology.Hex(t.WithoutCore0), blocked = "Le programme du verrou est absent, abîmé ou bloqué";
            var closed = new ProgramEntry { Exe = "jeusansverrou.exe", Title = "Jeu" };
            s.Save(LockRule("jeusansverrou.exe", t));
            byte[] good = File.ReadAllBytes(program);

            Action<string, string> check = delegate(string what, string reason)
            {
                LaunchLikeSteam(s, "jeusansverrou.exe", command);
                List<string[]> starts = Escapes(report);
                True(starts.Count == 1, what + " : " + starts.Count + " démarrages");
                Equal(wanted, starts[0][0]); // il a au moins les cœurs de sa règle
                LaunchTrace trace = s.LastLaunch("jeusansverrou.exe");
                True(!trace.Locked && !trace.Refused && trace.LockRefusal.HasValue && trace.Mask == t.WithoutCore0, what + " : trace");
                Proof proof = Check(s, t, closed);
                Equal(Verdict.Problem, proof.Verdict); Equal("Sans verrou", proof.Word); Equal(Topology.List(t.WithoutCore0), proof.Seen);
                True(proof.How.Contains("sans le verrou") && proof.Next.Contains(reason), what + " : " + proof.Sentence);
                KillAll("jeusansverrou");
            };
            File.Delete(program); check("absent", blocked);
            File.WriteAllBytes(program, new byte[0]); check("vide", blocked); // sans contrôle, Windows bloquerait le lancement derrière un message
            File.WriteAllBytes(program, good); DenyRun(program, true); try { check("interdit", blocked); } finally { DenyRun(program, false); }
            // Windows refuse le verrou lui-même : ces cœurs n'existent pas ici. Même taille de fichier, vrai programme, vrai refus.
            string script = File.ReadAllText(s.LaunchFile("jeusansverrou.exe"));
            File.WriteAllText(s.LaunchFile("jeusansverrou.exe"), script.Replace(RuleStore.LockName + "\" " + wanted, RuleStore.LockName + "\" 0"));
            check("refusé", "Windows a refusé le verrou : " + new System.ComponentModel.Win32Exception(87).Message.TrimEnd('.'));

            // ProcessLight rouvert : le programme abîmé et le fichier de lancement sont remis en place.
            File.WriteAllBytes(program, new byte[7]);
            s = Store("verrou-echec");
            True(File.ReadAllBytes(program).SequenceEqual(good) && File.ReadAllText(s.LaunchFile("jeusansverrou.exe")) == script, "remis en place");
            LaunchLikeSteam(s, "jeusansverrou.exe", command);
            Equal(wanted, Escapes(report).Single()[1]); Equal(Verdict.Same, Check(s, t, closed).Verdict);
            KillAll("jeusansverrou");

            // Règle périmée, puis supprimée : le jeu démarre avec tous ses cœurs.
            File.WriteAllText(s.LaunchFile("jeusansverrou.exe"), RuleStore.LaunchScript(1, 99, true));
            LaunchLikeSteam(s, "jeusansverrou.exe", command);
            Equal(Topology.Hex(t.All), Escapes(report).Single()[0]); Equal(true, s.LastLaunch("jeusansverrou.exe").Refused);
            KillAll("jeusansverrou");
            s.Delete("jeusansverrou.exe");
            LaunchLikeSteam(s, "jeusansverrou.exe", command);
            Equal(Topology.Hex(t.All), Escapes(report).Single()[0]);
            KillAll("jeusansverrou");
        }

        /// <summary>Comme un antivirus qui interdit d'exécuter ce fichier.</summary>
        private static void DenyRun(string path, bool deny)
        {
            FileSecurity security = File.GetAccessControl(path);
            var rule = new FileSystemAccessRule(WindowsIdentity.GetCurrent().User, FileSystemRights.ExecuteFile, AccessControlType.Deny);
            if (deny) security.AddAccessRule(rule); else security.RemoveAccessRule(rule);
            File.SetAccessControl(path, security);
        }

        private static void Test_verrou_constat()
        {
            Topology t = X3D();
            RuleStore s = Store("constat-verrou", t);
            var game = new ProgramEntry { Exe = "jeu.exe", Title = "Jeu" };
            string done = Path.ChangeExtension(s.LaunchFile("jeu.exe"), ".lance");
            Action<string, int> trace = delegate(string text, int seconds) { File.WriteAllText(done, text + "\r\n"); File.SetLastWriteTime(done, DateTime.Now.AddSeconds(seconds)); };

            // Activé après la dernière partie : les cœurs étaient bons, le jeu est à relancer. Rien de rouge, rien de vert.
            s.Save(LockRule("jeu.exe", t));
            trace("FFFC", -60);
            Proof proof = Check(s, t, game);
            Equal(Verdict.Waiting, proof.Verdict); True(proof.How.Contains("sans le verrou") && proof.Next.StartsWith("Vous avez changé la règle depuis."), proof.Sentence);
            trace("FFFC echec 5", -60); Equal(Verdict.Waiting, Check(s, t, game).Verdict); // raté, mais la règle a été enregistrée depuis
            trace("FFFC verrou", 5);
            proof = Check(s, t, game);
            Equal("Identique au lancement", proof.Word); True(proof.How.Contains("avec le verrou") && proof.How.EndsWith("pas relu pendant la partie"), proof.How);
            foreach (string blocked in new[] { "0", "1", "5", "9009", "-1073741819", "" }) { trace("FFFC echec " + blocked, 5); True(Check(s, t, game).Next.Contains("absent, abîmé ou bloqué"), blocked); }
            trace("FFFC echec 100000", 5); True(Check(s, t, game).Next.Contains("ne l'applique pas"), Check(s, t, game).Next);
            trace("FFFC echec 100005", 5);
            proof = Check(s, t, game);
            Equal("Sans verrou", proof.Word); True(proof.Next.Contains("Windows a refusé le verrou : " + new System.ComponentModel.Win32Exception(5).Message.TrimEnd('.')), proof.Next);
            trace("FFFC", 5); Equal("Sans verrou", Check(s, t, game).Word); // le fichier de lancement n'a pas pu être réécrit
            trace("FF verrou", 5); Equal("Différent", Check(s, t, game).Word);
            trace("", 5); Equal("Inconnu", Check(s, t, game).Seen);

            // Retiré : le jeu lancé avec garde son verrou jusqu'à sa fermeture.
            s.Save(LockRule("jeu.exe", t, false));
            trace("FFFC verrou", -60);
            proof = Check(s, t, game);
            Equal(Verdict.Waiting, proof.Verdict); True(proof.How.Contains("avec le verrou"), proof.How);
            trace("FFFC", 5); Equal("Identique au lancement", Check(s, t, game).Word);
        }

        private static void Test_verrou_dans_les_anciennes_regles_et_les_exports()
        {
            Topology t = X3D();
            // Règle d'avant le verrou : relue sans lui, et son fichier de lancement ne bouge pas.
            string dir = Path.Combine(work, "verrou-ancien");
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, "regles.json"), "[{\"Exe\":\"cs2.exe\",\"Title\":\"Counter-Strike 2\",\"Protected\":true,\"Mask\":\"FFFC\",\"AppId\":730,\"Launcher\":null,\"LauncherPath\":null,\"File\":null,\"Threads\":16,\"Updated\":5}]");
            RuleStore old = Store("verrou-ancien", t);
            Equal(false, old.Get("cs2.exe").Locks); Equal(RuleStore.LaunchScript(0xFFFC, 16), File.ReadAllText(old.LaunchFile("cs2.exe")));

            RuleStore a = Store("verrou-export", t);
            a.Save(LockRule("cs2.exe", t));
            Equal(true, Store("verrou-export", t).Get("cs2.exe").Locks); // gardé après une relance
            string path = Path.Combine(work, "verrou.json");
            RuleFile.Export(path, a.All(), t);
            Equal(false, PlanFor(a, t, path).Single().Selectable);
            ImportItem item = PlanFor(old, t, path).Single();
            Equal("Sans cœur 0 (2 à 15), avec verrou, jeu lancé par Steam", item.Sub); Equal("Remplace : Sans cœur 0 (2 à 15), jeu lancé par Steam", item.Note);
            Equal(false, old.Get("cs2.exe").Locks); // regarder ne change rien
            old.Import(new[] { item.Rule });
            Equal(true, Store("verrou-ancien", t).Get("cs2.exe").Locks); Equal(RuleStore.LaunchScript(0xFFFC, 16, true), File.ReadAllText(old.LaunchFile("cs2.exe")));
            True(File.Exists(Path.Combine(old.LaunchDirectory, RuleStore.LockName)), "programme du verrou en place après un import");

            // Fichier d'une version sans verrou : l'importer retire l'option, et le dit avant.
            string former = Handmade("verrou-sans", "{\"Exe\":\"cs2.exe\",\"Protected\":true,\"Mask\":\"FFFC\",\"AppId\":730,\"Threads\":16}");
            Equal("Remplace : Sans cœur 0 (2 à 15), avec verrou, jeu lancé par Steam", PlanFor(old, t, former).Single().Note);
            // Autre processeur : le choix suit. Sans effet pour Riot, une appli ou tous les cœurs : il n'est pas gardé.
            Topology laptop = Laptop();
            item = PlanFor(Store("verrou-portable", laptop), laptop, path).Single();
            Equal(0xFFCUL, item.Rule.MaskValue); Equal(true, item.Rule.CoreLock);
            const string end = ",\"CoreLock\":true,\"Threads\":16}";
            foreach (string useless in new[] { "{\"Exe\":\"a.exe\",\"Protected\":true,\"Launcher\":\"riot\",\"Mask\":\"FFFC\"" + end, "{\"Exe\":\"a.exe\",\"Mask\":\"FFFC\"" + end, "{\"Exe\":\"a.exe\",\"Protected\":true,\"Mask\":\"FFFF\"" + end })
                Equal(false, PlanFor(old, t, Handmade("verrou-inutile", useless)).Single().Rule.CoreLock);

            // Jeu d'un autre launcher : le verrou voyage avec sa règle.
            item = PlanFor(old, t, Handmade("verrou-bsg", "{\"Exe\":\"jeubsg.exe\",\"Title\":\"Jeu BSG\",\"Protected\":true,\"Launcher\":\"bsg\",\"Mask\":\"FFFC\"" + end)).Single();
            Equal(true, item.Rule.CoreLock); True(item.Sub.Contains("avec verrou"), item.Sub);
            old.Import(new[] { item.Rule });
            Equal(true, Store("verrou-ancien", t).Get("jeubsg.exe").Locks); True(File.ReadAllText(old.LaunchFile("jeubsg.exe")).Contains(old.LockGroup(0xFFFC)), "groupe nommé après un import");
            RuleFile.Export(path, new[] { old.Get("jeubsg.exe") }, t);
            Equal(true, PlanFor(a, t, path).Single().Rule.CoreLock);
            // Fichier d'avant : l'option reste éteinte.
            Equal(false, PlanFor(a, t, Handmade("verrou-bsg-ancien", "{\"Exe\":\"autrebsg.exe\",\"Protected\":true,\"Launcher\":\"bsg\",\"Mask\":\"FFFC\",\"Threads\":16}")).Single().Rule.CoreLock);
        }

        private static void Test_verrou_tout_remettre_comme_avant()
        {
            ulong all = Topology.Detect().All;
            var b = new Bench("remise-verrou", Config);
            string game = Copy("jeuverrouremise.exe"), command = "\"" + game + "\" --dormir 60";
            b.Store.Save(LockRule("jeuverrouremise.exe", Topology.Detect()));
            b.Pass(); True(LaunchOptions.IsOurs(b.Options(730)), "Steam réglé"); b.SteamOpen = true;
            LaunchLikeSteam(b.Store, "jeuverrouremise.exe", command);
            Equal(all & ~Topology.Detect().Cores[0], Mask(WaitFor("jeuverrouremise", 1)));
            b.Reset.Start(b.Engine.Tick());
            True(b.Step("Règles et cœurs").Text.Contains("Jeu est ouvert : il garde ses cœurs jusqu'à sa fermeture"), b.Step("Règles et cœurs").Text);
            KillAll("jeuverrouremise");
            // Steam appelle encore le fichier : le jeu démarre avec tous ses cœurs, sans verrou.
            LaunchLikeSteam(b.Store, "jeuverrouremise.exe", command);
            Process free = WaitFor("jeuverrouremise", 1);
            Equal(all, Mask(free)); free.ProcessorAffinity = new IntPtr(1); Equal(1UL, Mask(free)); KillAll("jeuverrouremise");
            b.SteamOpen = false; Equal(true, b.Pass()); Equal(Config, File.ReadAllText(Account(b.Root, 0)));
            b.Keys.Dispose();
        }

        private static void Test_verrou_son_programme_ne_reste_que_s_il_sert()
        {
            Topology t = X3D();
            RuleStore s = Store("verrou-menage", t);
            string program = Path.Combine(s.LaunchDirectory, RuleStore.LockName);
            s.Save(LockRule("a.exe", t)); s.Save(LockRule("b.exe", t));
            // Même numéro de version que ProcessLight, dans les propriétés du fichier.
            Equal(FileVersionInfo.GetVersionInfo(self).FileVersion, FileVersionInfo.GetVersionInfo(program).FileVersion);

            s.Save(LockRule("a.exe", t, false)); True(File.Exists(program), "l'autre jeu s'en sert encore");
            s.Delete("b.exe"); Equal(false, File.Exists(program));

            // Règle suspendue : son fichier de lancement attend le retour du processeur, avec son verrou.
            s.Save(LockRule("a.exe", t));
            RuleStore other = Store("verrou-menage", Laptop());
            other.Save(LockRule("c.exe", Laptop(), false)); True(File.Exists(program), "une règle suspendue le garde");

            // En train de lancer un jeu : la règle est enregistrée quand même, et il part à la modification suivante.
            s = Store("verrou-menage", t);
            using (new FileStream(program, FileMode.Open, FileAccess.Read, FileShare.Read)) { s.Delete("a.exe"); Equal(null, s.Get("a.exe")); True(File.Exists(program), "tenu ouvert"); }
            s.Delete("c.exe"); Equal(false, File.Exists(program));
        }

        private static void Test_page_l_alerte_d_un_programme_parti_ne_casse_pas_l_affichage()
        {
            Topology t = X3D();
            RuleStore s = Store("page-parti", t);
            MainWindow ui = Ui(Watching(s, new Engine(s, t), new SteamLink(s, s.DataDirectory, FakeSteam("steam-page-parti", Config), () => true, id => true), t), Short("page-parti", new FakePower()));
            ui.Update(new List<ProgramEntry> { new ProgramEntry { Exe = "Discord.exe", Title = "Discord", Count = 1, HasWindow = true } });
            ui.Select("Discord.exe");
            ui.Open(new Alert { Exe = "parti.exe" }); // sa règle a été supprimée entre l'alerte et le clic
            ui.Update(new List<ProgramEntry>()); // puis le programme affiché se ferme
            Equal("Discord", Part<TextBlock>(ui, "DTitle").Text); True(Part<TextBlock>(ui, "DExe").Text.Contains("Fermé"), Part<TextBlock>(ui, "DExe").Text);
            ui.Window.Close();
        }

        private static void Test_verrou_propose_seulement_la_ou_il_sert()
        {
            Topology t = X3D();
            RuleStore s = Store("verrou-page", t);
            MainWindow ui = Ui(Watching(s, new Engine(s, t), new SteamLink(s, s.DataDirectory, FakeSteam("steam-verrou-page", Config), () => true, id => true), t), Short("verrou-page", new FakePower()));
            var programs = new List<ProgramEntry> { new ProgramEntry { Exe = "cs2.exe", Title = "Counter-Strike 2", Kind = Kind.Protected, Locked = true, AppId = 730, Family = "steam", Count = 1, HasWindow = true }, new ProgramEntry { Exe = "Discord.exe", Title = "Discord", Count = 1, HasWindow = true } };
            Func<bool> shown = () => Part<FrameworkElement>(ui, "LaunchCard").Visibility == Visibility.Visible && Part<FrameworkElement>(ui, "LockPane").Visibility == Visibility.Visible;
            Action<string> preset = name => Press(Part<WrapPanel>(ui, "Presets").Children.OfType<Button>().Single(b => (string)b.Content == name));
            CheckBox option = Part<CheckBox>(ui, "CoreLock");
            Button save = Part<Button>(ui, "Save");
            Action record = delegate { SaveRule(ui); ui.Update(programs); }; // enregistrer relit les vrais programmes de ce PC
            ui.Update(programs);
            ui.Select("Discord.exe"); preset("Sans cœur 0"); Equal(false, shown());
            ui.Select("cs2.exe"); Equal(false, shown()); // tous les cœurs : rien à verrouiller
            preset("Sans cœur 0"); Equal(true, shown()); Equal(false, option.IsChecked); // éteint par défaut
            record(); Equal(false, s.Get("cs2.exe").CoreLock); Equal(false, save.IsEnabled);

            option.IsChecked = true;
            Equal(true, save.IsEnabled); Equal(false, s.Get("cs2.exe").CoreLock); // rien n'est fait avant « Enregistrer »
            ui.Update(programs); Equal(true, option.IsChecked);
            record(); Equal(true, s.Get("cs2.exe").Locks); Equal(false, save.IsEnabled);
            Equal("Sans cœur 0, avec verrou", Part<System.Windows.Documents.Run>(ui, "ProofPreset").Text);
            ui.Select("Discord.exe"); ui.Select("cs2.exe"); Equal(true, option.IsChecked);

            // Pas encore de launcher choisi, ou tous les cœurs : l'option disparaît, et n'est pas enregistrée.
            Part<RadioButton>(ui, "ViaLauncher").IsChecked = true; Equal(false, shown());
            Part<RadioButton>(ui, "ViaSteam").IsChecked = true; Equal(true, shown()); Equal(false, save.IsEnabled);
            preset("Tous"); Equal(false, shown()); record(); Equal(false, s.Get("cs2.exe").CoreLock); Equal(false, save.IsEnabled);
            preset("Sans SMT"); Equal(true, option.IsChecked); record(); Equal(true, s.Get("cs2.exe").Locks);
            DeleteRule(ui); ui.Update(programs); ui.Select("cs2.exe"); preset("Sans cœur 0"); Equal(false, option.IsChecked);
            ui.Window.Close();
        }

        // ---- Confirmation d'une règle ----

        /// <summary>ARC Raiders par Steam et Discord, sur un 9800X3D : la fenêtre, ses règles, et ce que montre le message.</summary>
        private sealed class AskBench
        {
            public readonly Topology T = X3D();
            public readonly RuleStore Store;
            public readonly MainWindow Ui;
            public readonly List<ProgramEntry> Programs = new List<ProgramEntry> { new ProgramEntry { Exe = "PioneerGame.exe", Title = "ARC Raiders", Kind = Kind.Protected, AppId = 1808500, Family = "steam", Count = 1, HasWindow = true },
                new ProgramEntry { Exe = "Discord.exe", Title = "Discord", Count = 1, HasWindow = true } };

            public AskBench(string id)
            {
                Store = TestProgram.Store(id, T);
                Ui = TestProgram.Ui(Watching(Store, new Engine(Store, T), new SteamLink(Store, Store.DataDirectory, FakeSteam("steam-" + id, Config), () => true, x => true), T), Short(id, new FakePower()));
                Ui.Update(Programs);
            }

            public bool Asking { get { return Part<FrameworkElement>(Ui, "AskPane").Visibility == Visibility.Visible; } }
            public string Message { get { return string.Join(" | ", new[] { "AskTitle", "AskExe", "AskBefore", "AskAfter", "AskNote" }.Select(n => Part<TextBlock>(Ui, n).Text.Replace('\u00A0', ' ')).Concat(new[] { (string)Part<Button>(Ui, "AskConfirm").Content })); } }
            public void Click(string button) { Press(Part<Button>(Ui, button)); }
            public void Preset(string name) { Press(Part<WrapPanel>(Ui, "Presets").Children.OfType<Button>().Single(b => (string)b.Content == name)); }
        }

        private static void Test_nouvelle_regle_seulement_apres_confirmation()
        {
            var b = new AskBench("confirmer-ajout");
            b.Ui.Select("PioneerGame.exe");
            b.Preset("Sans SMT"); Equal(false, b.Asking); // choisir des cœurs n'enregistre rien : pas de message
            b.Click("Save");
            Equal(true, b.Asking); Equal(0, b.Store.All().Count);
            Equal("Ajouter une règle pour « ARC Raiders » ? | PioneerGame.exe | Aucune règle | Sans SMT (0, 2, 4, 6, 8, 10, 12 et 14), jeu lancé par Steam | Le réglage s'appliquera au prochain lancement du jeu. | Ajouter la règle", b.Message);
            b.Ui.Update(b.Programs); Equal(true, b.Asking); // la page se relit sans cesse : le message reste

            // Annuler : aucune règle, aucun fichier, et le choix reste à l'écran.
            b.Click("AskCancel");
            Equal(false, b.Asking); Equal(0, b.Store.All().Count); Equal("", Launching(b.Store));
            Equal("8 threads sur 16", Part<TextBlock>(b.Ui, "CoresCount").Text); Equal(true, Part<Button>(b.Ui, "Save").IsEnabled); Equal("Aucune règle enregistrée", Part<TextBlock>(b.Ui, "Status").Text);
            b.Click("AskConfirm"); Equal(0, b.Store.All().Count); // un clic en retard ne confirme rien

            b.Click("Save"); b.Click("AskConfirm");
            Equal(false, b.Asking); Rule rule = b.Store.All().Single();
            Equal("PioneerGame.exe", rule.Exe); Equal(b.T.WithoutSmt, rule.MaskValue); Equal(true, rule.Protected); Equal(1808500, rule.AppId);

            // Une appli : réglée tout de suite, le message le dit.
            b.Ui.Update(b.Programs); b.Ui.Select("Discord.exe"); b.Click("Save");
            Equal("Ajouter une règle pour « Discord » ? | Discord.exe | Aucune règle | Tous les cœurs, appli | Le réglage s'appliquera tout de suite. | Ajouter la règle", b.Message);
            b.Click("AskCancel"); Equal(1, b.Store.All().Count);
            b.Ui.Window.Close();
        }

        private static void Test_changement_de_coeurs_seulement_apres_confirmation()
        {
            var b = new AskBench("confirmer-changement");
            b.Store.Save(new Rule { Exe = "PioneerGame.exe", Title = "ARC Raiders", Protected = true, MaskValue = b.T.WithoutSmt, AppId = 1808500 });
            b.Ui.Update(b.Programs); b.Ui.Select("PioneerGame.exe");
            Func<ulong> mask = () => b.Store.Get("PioneerGame.exe").MaskValue;
            const string without = "Sans SMT (0, 2, 4, 6, 8, 10, 12 et 14), jeu lancé par Steam", all = "Tous les cœurs, jeu lancé par Steam", later = " | Le réglage s'appliquera au prochain lancement du jeu. | Changer la règle";
            const string title = "Changer la règle de « ARC Raiders » ? | PioneerGame.exe | ";

            b.Preset("Tous"); b.Click("Save");
            Equal(title + without + " | " + all + later, b.Message);
            b.Click("AskCancel"); Equal(b.T.WithoutSmt, mask()); Equal("Modifications non enregistrées", Part<TextBlock>(b.Ui, "Status").Text);
            b.Click("Save"); b.Click("AskConfirm"); Equal(b.T.All, mask()); Equal(false, b.Asking);

            // Et dans l'autre sens.
            b.Ui.Update(b.Programs); b.Preset("Sans SMT"); b.Click("Save");
            Equal(title + all + " | " + without + later, b.Message);
            Equal(b.T.All, mask()); b.Click("AskConfirm"); Equal(b.T.WithoutSmt, mask());

            // Le verrou et le launcher changent aussi la règle : le message les montre.
            b.Ui.Update(b.Programs); Part<CheckBox>(b.Ui, "CoreLock").IsChecked = true; b.Click("Save");
            True(b.Message.Contains("| Sans SMT (0, 2, 4, 6, 8, 10, 12 et 14), avec verrou, jeu lancé par Steam |"), b.Message); b.Click("AskCancel");
            Part<CheckBox>(b.Ui, "CoreLock").IsChecked = false; Part<RadioButton>(b.Ui, "ViaLauncher").IsChecked = true;
            Press(Part<WrapPanel>(b.Ui, "LauncherChoices").Children.OfType<Button>().First()); b.Click("Save");
            True(b.Message.Contains("| Sans SMT (0, 2, 4, 6, 8, 10, 12 et 14), jeu lancé par " + Catalog.Families.First(f => f.Adjustable).Name + " |"), b.Message); b.Click("AskCancel");
            Equal(true, b.Store.Get("PioneerGame.exe").UsesSteam); Equal(false, b.Store.Get("PioneerGame.exe").Locks);

            // Aucun launcher choisi : le jeu serait enregistré comme un jeu Steam, autant le dire.
            b.Ui.Select("PioneerGame.exe"); Part<RadioButton>(b.Ui, "ViaLauncher").IsChecked = true; b.Preset("Tous"); b.Click("Save");
            True(b.Message.Contains("Vous n'avez pas choisi son launcher"), b.Message);
            b.Ui.Window.Close();
        }

        private static void Test_regle_supprimee_seulement_apres_confirmation()
        {
            var b = new AskBench("confirmer-suppression");
            b.Store.Save(new Rule { Exe = "PioneerGame.exe", Title = "ARC Raiders", Protected = true, MaskValue = b.T.WithoutSmt, AppId = 1808500 });
            b.Store.Save(new Rule { Exe = "Discord.exe", Title = "Discord", MaskValue = b.T.WithoutCore0 });
            b.Ui.Update(b.Programs); b.Ui.Select("PioneerGame.exe");
            string files = Launching(b.Store); True(files.Length > 0, "fichier de lancement écrit");

            // Des choix pas enregistrés n'entrent pas dans le message : il montre la règle qui va disparaître.
            b.Preset("Tous"); b.Click("Delete");
            Equal("Supprimer la règle de « ARC Raiders » ? | PioneerGame.exe | Sans SMT (0, 2, 4, 6, 8, 10, 12 et 14), jeu lancé par Steam | Aucune règle | Ce jeu ne sera plus réglé à partir de son prochain lancement. | Supprimer la règle", b.Message);
            b.Ui.Update(b.Programs); Equal(true, b.Asking);
            b.Click("AskCancel");
            Equal(false, b.Asking); Equal(b.T.WithoutSmt, b.Store.Get("PioneerGame.exe").MaskValue); Equal(files, Launching(b.Store)); Equal("16 threads sur 16", Part<TextBlock>(b.Ui, "CoresCount").Text);
            b.Click("AskConfirm"); Equal(2, b.Store.All().Count); // un clic en retard ne supprime rien

            // Annuler une suppression puis enregistrer enregistre, et l'inverse supprime : le message ne se trompe pas d'action.
            b.Click("Save"); b.Click("AskConfirm"); Equal(b.T.All, b.Store.Get("PioneerGame.exe").MaskValue);
            b.Ui.Update(b.Programs); b.Preset("Sans SMT"); b.Click("Save"); b.Click("AskCancel");
            b.Click("Delete"); b.Click("AskConfirm");
            Equal(null, b.Store.Get("PioneerGame.exe")); Equal(false, b.Asking); True(Part<TextBlock>(b.Ui, "EmptyNote").Text.StartsWith("Règle supprimée."), Part<TextBlock>(b.Ui, "EmptyNote").Text);

            // Une appli, ouverte puis fermée.
            b.Ui.Update(b.Programs); b.Ui.Select("Discord.exe"); b.Click("Delete");
            Equal("Supprimer la règle de « Discord » ? | Discord.exe | Sans cœur 0 (2 à 15), appli | Aucune règle | Ce programme retrouvera tout de suite ses cœurs d'origine. | Supprimer la règle", b.Message);
            b.Click("AskCancel"); b.Ui.Update(new List<ProgramEntry>()); b.Click("Delete");
            True(b.Message.Contains("| Ce programme ne sera plus réglé à son ouverture. |"), b.Message);

            // Autre programme, autre page, ou règle déjà partie : le message se ferme, et rien d'autre n'est supprimé.
            b.Ui.Update(b.Programs); b.Ui.Select("PioneerGame.exe"); Equal(false, b.Asking); b.Click("AskConfirm");
            b.Ui.Select("Discord.exe"); b.Click("Delete"); b.Ui.OpenShortThreads(); Equal(false, b.Asking); b.Click("AskConfirm"); Part<RadioButton>(b.Ui, "NavCores").IsChecked = true;
            Equal("Discord.exe", b.Store.All().Single().Exe);
            b.Click("Delete"); Equal(true, b.Asking); b.Store.Delete("Discord.exe"); b.Ui.Update(b.Programs); Equal(false, b.Asking);
            b.Ui.Window.Close();
        }

        /// <summary>Le panneau de droite suit la colonne : une règle supprimée qui n'y est plus n'y laisse rien, à part la réponse au clic.</summary>
        private static void Test_regle_supprimee_disparait_aussi_du_panneau_de_droite()
        {
            const string exe = "applipanneau.exe";
            Topology t = Topology.Detect();
            RuleStore s = Store("supprimer-panneau");
            var engine = new Engine(s, t);
            MainWindow ui = Ui(Watching(s, engine, new SteamLink(s, s.DataDirectory, null, () => false, id => false), t), Short("supprimer-panneau", new FakePower()));
            Func<string, bool> visible = name => Part<FrameworkElement>(ui, name).Visibility == Visibility.Visible;
            Func<bool> listed = () => Part<ListBox>(ui, "List").Items.Cast<Row>().Any(r => r.Exe == exe);
            Action delete = delegate
            {
                s.Save(new Rule { Exe = exe, Title = "Panneau", MaskValue = 3 });
                ui.Update(engine.Tick()); ui.Select(exe);
                Equal(true, listed()); Equal(true, visible("DetailPane")); Equal(true, visible("ProofCard"));
                DeleteRule(ui); Equal(null, s.Get(exe));
            };
            Action<string> gone = delegate(string answer)
            {
                Equal(false, listed()); Equal(false, visible("DetailPane")); Equal(true, visible("EmptyPane"));
                Equal(true, visible("EmptyNote")); Equal(answer, Part<TextBlock>(ui, "EmptyNote").Text); // la réponse au clic reste à l'écran
                ui.Update(engine.Tick()); Equal(false, visible("DetailPane")); // le passage suivant ne le ramène pas
            };

            // Onglet « Règles » : il quitte la colonne, qu'il soit fermé ou ouvert.
            Part<RadioButton>(ui, "TabRules").IsChecked = true;
            delete(); gone("Règle supprimée.");
            Process app = Fake(exe, "--dormir 30");
            delete(); gone("Règle supprimée, cœurs d'origine rendus."); Equal(t.All, Mask(app));

            // Onglet « Ouverts » : il tourne en fond, seule sa règle le montrait.
            Part<RadioButton>(ui, "TabOpen").IsChecked = true;
            delete(); gone("Règle supprimée, cœurs d'origine rendus.");

            // Encore dans la colonne : sa page reste, sans règle.
            Part<CheckBox>(ui, "ShowAll").IsChecked = true;
            delete();
            Equal(true, listed()); Equal(true, visible("DetailPane")); Equal(false, visible("EmptyPane")); Equal(false, visible("ProofCard")); Equal(false, visible("Delete"));
            Equal(exe, ((Row)Part<ListBox>(ui, "List").SelectedItem).Exe); Equal("Règle supprimée, cœurs d'origine rendus.", Part<TextBlock>(ui, "Status").Text);

            // Choisir un programme puis revenir à la page vide : l'ancienne réponse n'y est plus.
            Part<RadioButton>(ui, "TabRules").IsChecked = true;
            delete(); Equal(true, visible("EmptyNote")); Part<RadioButton>(ui, "TabOpen").IsChecked = true; ui.Select(exe); Equal(false, visible("EmptyNote"));
            KillAll("applipanneau");
            ui.Window.Close();
        }

        /// <summary>Ce qui est confirmé est toujours ce qui est écrit dans le message.</summary>
        private static void Test_message_de_confirmation_ferme_des_que_l_ecran_change()
        {
            var b = new AskBench("confirmer-ferme");
            Action ask = delegate { b.Ui.Update(b.Programs); b.Ui.Select("PioneerGame.exe"); b.Preset("Sans SMT"); b.Click("Save"); Equal(true, b.Asking); };
            Action<string> closed = delegate(string why) { True(!b.Asking, "message fermé : " + why); b.Click("AskConfirm"); Equal(0, b.Store.All().Count); };
            ask(); b.Ui.Select("Discord.exe"); closed("autre programme");
            ask(); b.Preset("Tous"); closed("autres cœurs");
            ask(); Part<RadioButton>(b.Ui, "ModeNormal").IsChecked = true; closed("appli");
            ask(); b.Ui.OpenShortThreads(); closed("autre page"); Part<RadioButton>(b.Ui, "NavCores").IsChecked = true;
            ask(); b.Ui.OpenReset(); closed("tout remettre"); Part<RadioButton>(b.Ui, "NavCores").IsChecked = true;
            string file = Path.Combine(work, "confirmer-import.json");
            RuleFile.Export(file, new[] { new Rule { Exe = "Discord.exe", Title = "Discord", MaskValue = 1 } }, b.T);
            ask(); b.Ui.ShowImport(file); closed("import");
            // Reconnu comme un jeu pendant que le message proposait une règle d'appli.
            ask(); b.Click("AskCancel"); Part<RadioButton>(b.Ui, "ModeNormal").IsChecked = true; b.Click("Save"); Equal(true, b.Asking);
            b.Programs[0].Game = true; b.Ui.Update(b.Programs); closed("jeu reconnu");
            b.Ui.Window.Close();
        }

        /// <summary>Le geste distrait : double-clic sur « Enregistrer » ou « Supprimer la règle », Entrée ou Échap. Mesuré dans la plus petite fenêtre, puis dans une grande.</summary>
        private static void Test_geste_distrait_ne_confirme_pas()
        {
            var b = new AskBench("confirmer-geste");
            Window window = b.Ui.Window;
            window.WindowStartupLocation = WindowStartupLocation.Manual; window.Left = -4000; window.ShowInTaskbar = false; window.ShowActivated = false;
            window.Width = window.MinWidth; window.Height = window.MinHeight; window.Show();
            b.Programs[0].Title = "Un jeu dont le nom est si long qu'il prend plusieurs lignes dans le message de confirmation"; // le message le plus haut possible
            b.Ui.Update(b.Programs); b.Ui.Select("PioneerGame.exe"); b.Preset("Sans SMT ni cœur 0"); Part<CheckBox>(b.Ui, "CoreLock").IsChecked = true;
            Part<RadioButton>(b.Ui, "ViaLauncher").IsChecked = true;
            var root = (FrameworkElement)window.Content;
            Func<string, Rect> place = delegate(string name) { var e = Part<FrameworkElement>(b.Ui, name); return e.TransformToAncestor(root).TransformBounds(new Rect(e.RenderSize)); };
            foreach (Size size in new[] { new Size(window.MinWidth, window.MinHeight), new Size(1060, 720), new Size(1900, 1000) })
            {
                window.Width = size.Width; window.Height = size.Height; Settle(b.Ui);
                Rect save = place("Save");
                b.Click("Save"); Settle(b.Ui);
                Rect card = place("AskCard"), confirm = place("AskConfirm");
                True(new Rect(root.RenderSize).Contains(card), "message entier dans la fenêtre " + size + " : " + card);
                True(!card.IntersectsWith(save), "message loin d'« Enregistrer » dans la fenêtre " + size + " : " + card + " et " + save);
                Func<Rect, DependencyObject> under = r => root.InputHitTest(new Point(r.X + r.Width / 2, r.Y + r.Height / 2)) as DependencyObject;
                True(under(save) != null && Part<FrameworkElement>(b.Ui, "AskPane").IsAncestorOf(under(save)), "le voile prend le second clic");
                True(Part<Button>(b.Ui, "AskConfirm").IsAncestorOf(under(confirm)), "le bouton de confirmation se clique");
                b.Click("AskCancel");
            }
            b.Click("Save");
            Equal<object>(Part<Button>(b.Ui, "AskCancel"), System.Windows.Input.FocusManager.GetFocusedElement(window)); // Entrée et Espace annulent
            Equal(true, Part<Button>(b.Ui, "AskCancel").IsCancel); Equal(false, Part<Button>(b.Ui, "AskConfirm").IsDefault); // Échap aussi
            b.Click("AskCancel"); Equal(0, b.Store.All().Count);
            SaveRule(b.Ui); b.Ui.Update(b.Programs); // la règle existe : « Supprimer la règle » apparaît
            foreach (Size size in new[] { new Size(window.MinWidth, window.MinHeight), new Size(1060, 720), new Size(1900, 1000) })
            {
                window.Width = size.Width; window.Height = size.Height; Settle(b.Ui);
                Rect delete = place("Delete");
                b.Click("Delete"); Settle(b.Ui);
                Rect card = place("AskCard");
                True(delete.Width > 0 && new Rect(root.RenderSize).Contains(card) && !card.IntersectsWith(delete), "message loin de « Supprimer la règle » dans la fenêtre " + size + " : " + card + " et " + delete);
                Equal<object>(Part<Button>(b.Ui, "AskCancel"), System.Windows.Input.FocusManager.GetFocusedElement(window));
                b.Click("AskCancel");
            }
            Equal(1, b.Store.All().Count);
            window.Close();
        }

        // ---- Verrou des cœurs par le launcher ----

        /// <summary>Un raccourci n'ajoute rien après le launcher : le faux lit donc son rôle dans un fichier à côté de lui.</summary>
        private static string Role(string exe, params string[] args) { string path = Copy(exe); File.WriteAllLines(path + ".role", args); return path; }

        /// <summary>Comme un double-clic sur le raccourci que ProcessLight crée.</summary>
        private static void DoubleClick(RuleStore s, string exe, string launcher)
        {
            Rule rule = s.Get(exe);
            string link = Shortcut.Create(work, rule.Title, s.LaunchFile(exe), launcher);
            using (Process p = Process.Start(new ProcessStartInfo(link) { UseShellExecute = true, WindowStyle = ProcessWindowStyle.Minimized })) { }
        }

        /// <summary>Une ligne de commande, guillemets compris, donnée comme un seul argument.</summary>
        private static string Quoted(string line) { return "\"" + Regex.Replace(line, "(\\\\*)\"", "$1$1\\\"") + "\""; }
        private static string Rebel(string report) { return "--rebelle 25 \"" + report + "\""; }
        private static Rule LauncherRule(string exe, string title, ulong mask, string launcher, bool locked = true) { return new Rule { Exe = exe, Title = title, Protected = true, MaskValue = mask, CoreLock = locked, LauncherPath = Copy(launcher) }; }
        /// <summary>Après deux passages : ProcessLight attend le second pour dire qu'un verrou manque.</summary>
        private static Proof ProofNow(RuleStore s, Topology t, Engine engine, string exe) { engine.Tick(); List<ProgramEntry> seen = engine.Tick(); return Check(s, t, Watch.EntryOf(s.Get(exe), seen), engine.LauncherOf(exe)); }

        private static void Test_verrou_launcher_le_jeu_ne_peut_plus_reprendre_le_coeur_0()
        {
            Topology t = Topology.Detect();
            RuleStore s = Store("verrou-launcher");
            var engine = new Engine(s, t);
            LauncherFamily family = FreeFamily(true);
            string name = family.Exes[0].TrimEnd('*'), signal = Path.Combine(work, "signal-v1-"), report = Path.Combine(work, "v1.txt"), wanted = Topology.Hex(t.WithoutCore0), all = Topology.Hex(t.All);
            string launcher = Role(name + ".exe", "--lancer-quand", signal, Copy("jeuv1.exe"), "0", Rebel(report));
            var rule = new Rule { Exe = "jeuv1.exe", Title = "Jeu V1", Protected = true, MaskValue = t.WithoutCore0, Launcher = family.Id };

            // Sans verrou, le jeu reprend tout, et la preuve ne parle pas de verrou.
            s.Save(rule); engine.Tick();
            DoubleClick(s, rule.Exe, launcher); WaitFor(name, 1); engine.Tick();
            File.WriteAllText(signal + 1, "");
            string[] seen = Escapes(report).Single();
            Equal(wanted, seen[0]); Equal(all, seen[1]); True((Topology.FromHex(seen[3]) & t.Cores[0]) != 0, "sans verrou, il tourne sur le cœur 0");
            Proof proof = ProofNow(s, t, engine, rule.Exe);
            Equal("Identique au lancement", proof.Word); True(!proof.How.Contains("verrou"), proof.How); Equal(0UL, engine.LauncherOf(rule.Exe).Held);
            KillAll("jeuv1"); KillAll(name); File.Delete(signal + 1);

            // Avec : le même launcher, le même jeu, le même raccourci.
            rule.CoreLock = true; s.Save(rule); engine.Tick();
            DoubleClick(s, rule.Exe, launcher);
            Process opened = WaitFor(name, 1);
            proof = ProofNow(s, t, engine, rule.Exe);
            Equal(t.WithoutCore0, engine.LauncherOf(rule.Exe).Held); Equal(Verdict.Waiting, proof.Verdict); True(proof.How.Contains("avec le verrou, jeu fermé"), proof.How);
            File.WriteAllText(signal + 1, "");
            seen = Escapes(report).Single();
            Equal(wanted, seen[0]); Equal(wanted, seen[1]); Equal("False", seen[2]); Equal(0UL, Topology.FromHex(seen[3]) & t.Cores[0]);
            proof = ProofNow(s, t, engine, rule.Exe);
            Equal("Identique au lancement", proof.Word); True(proof.How.Contains("avec le verrou") && proof.How.EndsWith("pas relu pendant la partie"), proof.How);

            // Même de l'extérieur, et même launcher fermé : le jeu garde son verrou jusqu'à sa propre fermeture.
            opened.Kill(); opened.WaitForExit(2000);
            Process game = WaitFor("jeuv1", 1);
            game.ProcessorAffinity = new IntPtr((long)t.All); Equal(t.WithoutCore0, Mask(game));
            Equal("Identique au lancement", ProofNow(s, t, engine, rule.Exe).Word);
            KillAll("jeuv1");
            Equal(null, engine.Locks.LastError);
            engine.Locks.Dispose();
        }

        /// <summary>« Sans cœur 0 », « Sans SMT », « Sans SMT ni cœur 0 » : ceux qui retirent vraiment des cœurs sur ce PC.</summary>
        private static List<ulong> Reductions(Topology t) { return new[] { t.WithoutCore0, t.WithoutSmt, t.WithoutSmtNorCore0 }.Where(m => m != t.All).Distinct().ToList(); }

        /// <summary>Le jeu a voulu rouvrir tous les cœurs, puis coller un thread sur un cœur interdit : il n'a rien obtenu.</summary>
        private static void Kept(string[] seen, ulong mask)
        {
            string wanted = Topology.Hex(mask);
            Equal(wanted, seen[0]); Equal(wanted, seen[1]); Equal("False", seen[2]); Equal(0UL, Topology.FromHex(seen[3]) & ~mask);
        }

        /// <summary>Ces tests portent de vrais noms de launchers et de jeux : ils ne se lancent pas à côté des vrais.</summary>
        private static void NotOpen(Func<ProcInfo, bool> real)
        {
            ProcInfo open = ProcessScanner.Snapshot().FirstOrDefault(real);
            if (open != null) throw new Exception("Le vrai " + open.Name + " est ouvert : ferme-le pour lancer ce test, qui n'y a pas touché.");
        }

        /// <summary>
        /// Le cas de Tarkov, avec ses noms : BSG ouvre le lanceur de BattlEye, qui ouvre le jeu, puis tous deux se ferment.
        /// Chaque préréglage est essayé sans verrou, où le faux jeu s'échappe, puis avec.
        /// </summary>
        private static void Test_verrou_launcher_Tarkov_BSG_puis_anticheat_puis_jeu()
        {
            const string exe = "EscapeFromTarkov.exe";
            NotOpen(p => Catalog.BaseName(p.Name).StartsWith("EscapeFromTarkov", StringComparison.OrdinalIgnoreCase) || p.Name.Equals("BsgLauncher.exe", StringComparison.OrdinalIgnoreCase));
            Topology t = Topology.Detect();
            RuleStore s = Store("verrou-tarkov");
            var engine = new Engine(s, t);
            string report = Path.Combine(work, "tarkov.txt"), signal = Path.Combine(work, "signal-tarkov-");
            string launcher = Role("BsgLauncher.exe", "--lancer-quand", signal, Copy("EscapeFromTarkov_BE.exe"), "0", "--lancer-avec \"" + Copy(exe) + "\" " + Quoted(Rebel(report)) + " 1");
            Equal(true, Catalog.IsAntiCheat("EscapeFromTarkov_BE.exe"));
            foreach (ulong mask in Reductions(t))
                foreach (bool locked in new[] { false, true })
                {
                    string what = t.Describe(mask) + (locked ? " avec verrou" : " sans verrou");
                    s.Save(new Rule { Exe = exe, Title = "Escape from Tarkov", Protected = true, MaskValue = mask, Launcher = "bsg", CoreLock = locked }); engine.Tick();
                    DoubleClick(s, exe, launcher);
                    Process bsg = WaitFor("BsgLauncher", 1); engine.Tick();
                    Equal(locked ? mask : 0UL, engine.LauncherOf(exe).Held);
                    File.WriteAllText(signal + 1, "");
                    Process game = WaitFor("EscapeFromTarkov", 1);
                    if (!locked) engine.Tick(); // avec le verrou, ProcessLight n'a même pas besoin d'avoir vu l'anticheat
                    bsg.Kill(); bsg.WaitForExit(2000);
                    string[] seen = Escapes(report).Single();
                    Equal(0, Mine("BsgLauncher").Count + Mine("EscapeFromTarkov_BE").Count); // il ne reste que le jeu
                    if (locked) Kept(seen, mask);
                    else { Equal(Topology.Hex(mask), seen[0]); Equal(Topology.Hex(t.All), seen[1]); True((Topology.FromHex(seen[3]) & ~mask) != 0, what + " : il s'échappe"); }
                    Proof proof = ProofNow(s, t, engine, exe);
                    Equal(LauncherState.Closed, engine.LauncherOf(exe).State);
                    Equal("Identique au lancement", proof.Word); Equal(locked, proof.How.Contains("avec le verrou")); Equal(Topology.List(mask), proof.Seen);
                    if (locked)
                    {
                        game.ProcessorAffinity = new IntPtr((long)t.All); Equal(mask, Mask(game)); // de l'extérieur non plus
                        engine.Locks.Dispose(); s = Store("verrou-tarkov"); engine = new Engine(s, t); // ProcessLight rouvert pendant la partie
                        Equal(proof.Sentence, ProofNow(s, t, engine, exe).Sentence); Equal(mask, Mask(game));
                    }
                    KillAll("EscapeFromTarkov"); File.Delete(signal + 1);
                }
            engine.Locks.Dispose();
        }

        /// <summary>Tous les launchers réglables ouverts ensemble, chacun avec son raccourci et son jeu, pour chaque préréglage.</summary>
        private static void Test_verrou_launcher_tous_les_launchers_reglables()
        {
            List<LauncherFamily> families = Catalog.Families.Where(f => f.Adjustable).ToList();
            NotOpen(p => families.Contains(Catalog.FamilyOf(p.Name, ProcessScanner.PathOf(p))));
            Equal("bsg epic ea ubisoft battlenet gog rockstar", string.Join(" ", families.Select(f => f.Id)));
            Topology t = Topology.Detect();
            RuleStore s = Store("verrou-tous");
            var engine = new Engine(s, t);
            var files = families.ToDictionary(f => f.Id, f => Path.Combine(work, "tous", f.Home == null ? f.Exes[0].TrimEnd('*') + ".exe" : f.Home.TrimStart('\\') + f.Vague[0] + ".exe"));
            files["autre"] = Path.Combine(work, "tous", "Mon launcher (2).exe");
            Func<string, string> game = id => "jeutous" + id + ".exe", report = id => Path.Combine(work, "tous-" + id + ".txt");
            foreach (var f in files)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(f.Value)); File.Copy(self, f.Value);
                File.WriteAllLines(f.Value + ".role", new[] { "--lancer-avec", Copy(game(f.Key)), Rebel(report(f.Key)), "30" });
            }
            foreach (ulong mask in Reductions(t))
            {
                foreach (var f in files) s.Save(new Rule { Exe = game(f.Key), Title = "Jeu " + f.Key, Protected = true, MaskValue = mask, CoreLock = true, Launcher = f.Key == "autre" ? null : f.Key, LauncherPath = f.Key == "autre" ? f.Value : null });
                engine.Tick();
                foreach (var f in files) DoubleClick(s, game(f.Key), f.Value);
                for (int i = 0; i < Patience && !files.Keys.All(id => File.Exists(report(id))); i++) Thread.Sleep(50);
                Thread.Sleep(1200); // laisse à un second démarrage le temps de se voir
                engine.Tick();
                List<ProgramEntry> open = engine.Tick();
                foreach (string id in files.Keys)
                    try
                    {
                        Kept(File.ReadAllLines(report(id)).Select(l => l.Split('|')).Single(), mask); File.Delete(report(id));
                        Equal(mask, engine.LauncherOf(game(id)).Held); Equal(LauncherState.Applied, engine.LauncherOf(game(id)).State);
                        Proof proof = Check(s, t, Watch.EntryOf(s.Get(game(id)), open), engine.LauncherOf(game(id)));
                        Equal("Identique au lancement", proof.Word); True(proof.How.Contains("avec le verrou"), proof.How);
                    }
                    catch (Exception e) { throw new Exception(id + ", " + t.Describe(mask) + " : " + e.Message + ". Erreur : " + engine.Locks.LastError + ". Launchers : " + string.Join(" ; ", ProcessScanner.Snapshot().Where(p => s.Get(game(id)).Launches(p)).Select(p => p.Name + " " + p.Pid + " né à " + DateTime.FromFileTime(p.CreateTime).ToString("HH:mm:ss.fff") + " groupe " + Show(engine.Locks.MaskOf(p))))); }
                foreach (var f in files) { KillAll(Catalog.BaseName(game(f.Key))); KillAll(Path.GetFileNameWithoutExtension(f.Value)); }
            }
            engine.Locks.Dispose();
        }

        /// <summary>SMT coupé dans le BIOS : la règle est faite pour 16 threads, il n'y en a plus que 8. Le raccourci, lui, est resté sur le Bureau.</summary>
        private static void Test_verrou_launcher_regle_de_16_threads_suspendue_sur_8()
        {
            const string exe = "jeuv11.exe";
            Topology real = Topology.Detect(), before = real.All == X3D().All ? Laptop() : X3D(), after = new Topology(Enumerable.Range(0, 8).Select(i => 1UL << i));
            string report = Path.Combine(work, "v11.txt"), signal = Path.Combine(work, "signal-v11-");
            string launcher = Role("launcherv11.exe", "--lancer-quand", signal, Copy(exe), "0", Rebel(report));
            RuleStore s = Store("verrou-bios", before);
            s.Save(LauncherRule(exe, "Jeu V11", before.WithoutCore0, "launcherv11.exe"));
            string link = Shortcut.Create(work, "Jeu V11", s.LaunchFile(exe), launcher);
            Action open = delegate { using (Process p = Process.Start(new ProcessStartInfo(link) { UseShellExecute = true, WindowStyle = ProcessWindowStyle.Minimized })) { } };
            s = Store("verrou-bios", after);
            var engine = new Engine(s, after);
            Watch watch = Watching(s, engine, new SteamLink(s, s.DataDirectory, FakeSteam("steam-verrou-bios", Config), () => true, id => true), after);
            Action suspended = delegate
            {
                Proof proof = watch.ProofOf(s.Get(exe), Watch.EntryOf(s.Get(exe), watch.Pass(true)));
                Equal("Suspendue", proof.Word); Equal(Verdict.Problem, proof.Verdict); Equal("Règle faite pour " + Topology.CountBits(before.All) + " threads, il y en a 8", proof.How);
            };
            suspended();
            open(); // Windows compte lui-même les threads pour le fichier de lancement : il n'en trouve pas autant que dans la règle
            Process opened = WaitFor("launcherv11", 1); Thread.Sleep(600);
            for (int i = 0; i < 3; i++) suspended();
            Equal(1, Mine("launcherv11").Count); Equal(real.All, Mask(opened)); // ouvert une seule fois, et personne ne lui retire de cœurs
            Equal(true, s.LastLaunch(exe).Refused);
            File.WriteAllText(signal + 1, "");
            Equal(Topology.Hex(real.All), Escapes(report).Single()[0]);
            suspended(); // jeu ouvert compris
            True(watch.Current.Any(a => a.Exe == exe && a.Title.Contains("Suspendue")), "problème affiché");
            MainWindow ui = Ui(watch, Short("verrou-bios", new FakePower()));
            ui.Update(engine.Tick()); ui.Select(exe); Equal("Suspendue", Part<TextBlock>(ui, "ProofWord").Text); ui.Window.Close();
            KillAll("jeuv11"); KillAll("launcherv11"); File.Delete(signal + 1);

            // Enregistrée à nouveau pour le processeur présent : le même raccourci pose le verrou.
            s = Store("verrou-bios"); engine = new Engine(s, real);
            Equal("Suspendue", ProofNow(s, real, engine, exe).Word);
            s.Save(LauncherRule(exe, "Jeu V11", real.WithoutCore0, "launcherv11.exe")); engine.Tick();
            open(); WaitFor("launcherv11", 1); engine.Tick(); Equal(real.WithoutCore0, engine.LauncherOf(exe).Held);
            File.WriteAllText(signal + 1, "");
            Kept(Escapes(report).Single(), real.WithoutCore0);
            Equal("Identique au lancement", ProofNow(s, real, engine, exe).Word);
            KillAll("jeuv11"); KillAll("launcherv11");
            engine.Locks.Dispose();
        }

        /// <summary>Launcher qui se met à jour et se relance, lanceur d'anticheat entre les deux, launcher qui se ferme aussitôt : le jeu naît toujours dans le groupe.</summary>
        private static void Test_verrou_launcher_qui_se_relance_ou_se_ferme_aussitot()
        {
            Topology t = Topology.Detect();
            RuleStore s = Store("verrou-relance");
            var engine = new Engine(s, t);
            string report = Path.Combine(work, "v2.txt"), signal = Path.Combine(work, "signal-v2-"), wanted = Topology.Hex(t.WithoutCore0), game = Copy("jeuv2.exe");
            s.Save(LauncherRule("jeuv2.exe", "Jeu V2", t.WithoutCore0, "launcherv2.exe")); engine.Tick();

            string throughAnticheat = "--lancer-avec \"" + game + "\" " + Quoted(Rebel(report)) + " 1";
            string launcher = Role("launcherv2.exe", "--lancer-avec", Copy("launcherv2.exe"), "--lancer-quand \"" + signal + "\" \"" + Copy("lanceurv2.exe") + "\" 0 " + Quoted(throughAnticheat), "0");
            DoubleClick(s, "jeuv2.exe", launcher);
            WaitFor("launcherv2", 1); Thread.Sleep(800); // le premier s'est fermé : seul le second sait ouvrir le jeu
            Equal(1, Mine("launcherv2").Count); engine.Tick(); Equal(t.WithoutCore0, engine.LauncherOf("jeuv2.exe").Held);
            File.WriteAllText(signal + 1, "");
            string[] seen = Escapes(report).Single();
            Equal(wanted, seen[1]); Equal(0UL, Topology.FromHex(seen[3]) & t.Cores[0]);
            Proof proof = ProofNow(s, t, engine, "jeuv2.exe");
            Equal("Identique au lancement", proof.Word); True(proof.How.Contains("avec le verrou"), proof.How);
            KillAll("jeuv2"); KillAll("lanceurv2"); KillAll("launcherv2");

            // Fermé avant que ProcessLight l'ait vu une seule fois : le lien avec le jeu est perdu, mais pas le groupe.
            Role("launcherv2.exe", "--lancer-avec", game, Rebel(report), "0");
            engine.Tick();
            DoubleClick(s, "jeuv2.exe", launcher);
            Equal(wanted, Escapes(report).Single()[1]); Equal(0, Mine("launcherv2").Count);
            proof = ProofNow(s, t, engine, "jeuv2.exe");
            Equal("Identique au lancement", proof.Word); True(proof.How.Contains("avec le verrou"), proof.How);
            KillAll("jeuv2");
            engine.Locks.Dispose();
        }

        /// <summary>Le launcher était déjà ouvert : le raccourci en ouvre un second, qui passe la main au premier et se ferme.</summary>
        private static void Test_verrou_launcher_deja_ouvert_jamais_annonce_avec_verrou()
        {
            Topology t = Topology.Detect();
            RuleStore s = Store("verrou-ouvert");
            var engine = new Engine(s, t);
            string report = Path.Combine(work, "v3.txt"), signal = Path.Combine(work, "signal-v3-"), game = Copy("jeuv3.exe"), all = Topology.Hex(t.All);
            string first = "--lancer-quand \"" + signal + "\" \"" + game + "\" 0 " + Quoted(Rebel(report));
            string launcher = Role("launcherv3.exe", "--dormir", "3");
            s.Save(LauncherRule("jeuv3.exe", "Jeu V3", t.WithoutCore0, "launcherv3.exe")); engine.Tick();
            Proof proof;
            foreach (bool longAgo in new[] { true, false })
            {
                Process open = Fake("launcherv3.exe", first);
                proof = ProofNow(s, t, engine, "jeuv3.exe");
                Equal(Verdict.Waiting, proof.Verdict); True(proof.How.Contains("verrou pas constaté") && proof.Next.Contains(Proof.Quote("Ouvrir launcherv3 avec le verrou")), proof.Sentence);

                DoubleClick(s, "jeuv3.exe", launcher); WaitFor("launcherv3", 2);
                for (int i = 0; i < 100 && (s.LastLaunch("jeuv3.exe") == null || s.LastLaunch("jeuv3.exe").When < open.StartTime); i++) Thread.Sleep(50); // noté juste après l'ouverture
                if (longAgo)
                {
                    File.SetLastWriteTime(Path.ChangeExtension(s.LaunchFile("jeuv3.exe"), ".lance"), open.StartTime.AddSeconds(5.3));
                    while (DateTime.Now < open.StartTime.AddSeconds(0.5)) Thread.Sleep(50); // sur une machine rapide, le jeu naîtrait avant le raccourci
                }
                proof = ProofNow(s, t, engine, "jeuv3.exe"); Equal(true, s.LastLaunch("jeuv3.exe").Locked); Equal(0UL, engine.LauncherOf("jeuv3.exe").Held); // le second est verrouillé, pas le premier
                if (longAgo) { Equal("Sans verrou", proof.Word); Equal(Verdict.Problem, proof.Verdict); True(proof.Next.Contains("launcherv3 était déjà ouvert quand vous avez demandé le verrou") && proof.Next.Contains("Fermez complètement launcherv3"), proof.Sentence); }
                else Equal(Verdict.Waiting, proof.Verdict);
                File.WriteAllText(signal + 1, "");
                Equal(all, Escapes(report).Single()[1]); // le jeu s'échappe : c'est exactement ce qui ne doit pas être caché
                proof = ProofNow(s, t, engine, "jeuv3.exe");
                // Ouverts à moins de cinq secondes d'écart, on ne sait plus lequel des deux le raccourci a verrouillé.
                Equal(longAgo ? "Sans verrou" : "Pas de preuve", proof.Word); Equal(longAgo ? Verdict.Problem : Verdict.Waiting, proof.Verdict); True(!proof.How.Contains("avec le verrou"), proof.How);
                if (longAgo) True(proof.Next.Contains("launcherv3 était déjà ouvert quand vous avez demandé le verrou"), proof.Sentence);
                KillAll("launcherv3"); // il se ferme, puis le jeu aussi : ce qui s'est passé reste affiché
                if (longAgo) { Equal(proof.Sentence, ProofNow(s, t, engine, "jeuv3.exe").Sentence); KillAll("jeuv3"); Equal(proof.Sentence, ProofNow(s, t, engine, "jeuv3.exe").Sentence); }
                KillAll("jeuv3"); File.Delete(signal + 1);
            }
            engine.Locks.Dispose();

            // Ouvert avant ProcessLight : on ne sait pas s'il est verrouillé, et on le dit.
            Fake("launcherv3.exe", first); Thread.Sleep(100);
            engine = new Engine(s, t); engine.Tick();
            File.WriteAllText(signal + 1, "");
            Equal(all, Escapes(report).Single()[1]);
            proof = ProofNow(s, t, engine, "jeuv3.exe");
            Equal("Pas de preuve", proof.Word); Equal(Verdict.Waiting, proof.Verdict); True(proof.How.Contains("verrou pas constaté"), proof.How);
            KillAll("jeuv3"); KillAll("launcherv3");
            engine.Locks.Dispose();
        }

        /// <summary>Le raccourci note le verrou pendant que ProcessLight relit la note d'avant : aucune des deux ne doit gêner l'autre.</summary>
        private static void Test_verrou_launcher_note_ecrite_pendant_sa_lecture()
        {
            string note = Path.Combine(work, "note.lance"), cmd = Path.Combine(work, "note.cmd");
            File.WriteAllText(note, "FFC"); File.WriteAllText(cmd, "@echo off\r\nfor /l %%i in (1,1,400) do (>\"%~dpn0.lance\" echo FFC verrou) || echo perdu\r\n");
            using (Process writer = Process.Start(new ProcessStartInfo("cmd.exe", "/d /c \"\"" + cmd + "\"\"") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true }))
            {
                writer.ErrorDataReceived += delegate { }; writer.BeginErrorReadLine();
                int reads = 0;
                while (!writer.HasExited) { LaunchTrace seen = LaunchTrace.Read(note); if (seen.Unreadable != null) throw new Exception("illisible : " + seen.Unreadable); reads++; }
                int lost = writer.StandardOutput.ReadToEnd().Split('\n').Count(l => l.StartsWith("perdu"));
                True(reads > 50, "lectures : " + reads); True(lost == 0, lost + " notes perdues sur 400");
            }
        }

        /// <summary>Launcher verrouillé, mais jeu démarré par un service : il est né en dehors, avec tous ses cœurs.</summary>
        private static void Test_verrou_launcher_jeu_demarre_par_un_service()
        {
            Topology t = Topology.Detect();
            RuleStore s = Store("verrou-service");
            var engine = new Engine(s, t);
            string report = Path.Combine(work, "v4.txt"), signal = Path.Combine(work, "signal-v4-"), launcher = Role("launcherv4.exe", "--dormir", "20");
            Fake("servicev4.exe", "--lancer-quand \"" + signal + "\" \"" + Copy("jeuv4.exe") + "\" 0 " + Quoted(Rebel(report)));
            s.Save(LauncherRule("jeuv4.exe", "Jeu V4", t.WithoutCore0, "launcherv4.exe")); engine.Tick();
            int game = 0;
            foreach (bool closes in new[] { false, true }) // le launcher reste ouvert, ou se ferme dès que le jeu démarre
            {
                DoubleClick(s, "jeuv4.exe", launcher); Process opened = WaitFor("launcherv4", 1);
                Proof proof = ProofNow(s, t, engine, "jeuv4.exe");
                Equal(t.WithoutCore0, engine.LauncherOf("jeuv4.exe").Held); Equal(Verdict.Waiting, proof.Verdict); // prêt : l'échec d'avant ne compte plus
                if (closes) { opened.Kill(); opened.WaitForExit(2000); }
                File.WriteAllText(signal + ++game, "");
                Equal(Topology.Hex(t.All), Escapes(report).Single()[0]);
                if (!closes) { engine.Tick(); Equal(null, s.LastTrace(s.Get("jeuv4.exe"))); } // un seul passage : on ne l'accuse pas encore
                proof = ProofNow(s, t, engine, "jeuv4.exe");
                Equal("Sans verrou", proof.Word); Equal(Verdict.Problem, proof.Verdict); Equal("Rien", proof.Seen);
                True(proof.How.Contains("par servicev4.exe, hors du verrou de launcherv4") && proof.Next.Contains("Si vous l'avez lancé depuis launcherv4, un autre programme le démarre à sa place"), proof.Sentence);
                KillAll("jeuv4"); if (!closes) { opened.Kill(); opened.WaitForExit(2000); }
                Equal(proof.Sentence, ProofNow(s, t, engine, "jeuv4.exe").Sentence); // de retour sur le Bureau, on voit encore pourquoi
            }
            // ProcessLight relancé entre-temps : c'est toujours écrit.
            engine.Locks.Dispose(); s = Store("verrou-service"); engine = new Engine(s, t);
            Equal("Sans verrou", ProofNow(s, t, engine, "jeuv4.exe").Word);
            // Ouvert à la main, sans son launcher : la marche à suivre n'est pas la même.
            engine.Tick(); DoubleClick(s, "jeuv4.exe", launcher); WaitFor("launcherv4", 1); engine.Tick();
            Fake("explorerv4.exe", "--lancer-avec \"" + Copy("jeuv4.exe") + "\" \"--dormir 20\" 20"); WaitFor("jeuv4", 1);
            True(ProofNow(s, t, engine, "jeuv4.exe").How.Contains("par explorerv4.exe, hors du verrou"), ProofNow(s, t, engine, "jeuv4.exe").How);
            KillAll("explorerv4"); KillAll("jeuv4"); KillAll("servicev4"); KillAll("launcherv4");
            // Règle changée ensuite : l'ancienne partie ne dit plus rien de la nouvelle règle.
            s.Save(LauncherRule("jeuv4.exe", "Jeu V4", t.WithoutSmt, "launcherv4.exe"));
            Equal(Verdict.Waiting, ProofNow(s, t, engine, "jeuv4.exe").Verdict);
            engine.Locks.Dispose();
        }

        private static void Test_verrou_launcher_deux_jeux_sur_le_meme()
        {
            Topology t = Topology.Detect();
            RuleStore s = Store("verrou-deux");
            var engine = new Engine(s, t);
            string signal = Path.Combine(work, "signal-v5-"), a = "jeuv5a.exe", b = "jeuv5b.exe", c = "jeuv5c.exe";
            s.Save(LauncherRule(a, "Jeu A", t.WithoutCore0, "launcherv5.exe")); s.Save(LauncherRule(c, "Jeu C", t.WithoutCore0, "launcherv5.exe", false)); s.Save(LauncherRule(b, "Jeu B", t.WithoutSmt, "launcherv5.exe")); engine.Tick();

            // Le raccourci de A : tout ce qui en sort a les cœurs de A, même si B a été réglé en dernier.
            string launcher = Role("launcherv5.exe", "--lancer-quand", signal, Copy(b), "25");
            DoubleClick(s, a, launcher); Process opened = WaitFor("launcherv5", 1);
            for (int i = 0; i < 5; i++) engine.Tick();
            Equal(t.WithoutCore0, Mask(opened)); Equal(LauncherState.Applied, engine.LauncherOf(a).State);
            LauncherStatus other = engine.LauncherOf(b);
            Equal(LauncherState.UsedByOtherGame, other.State); Equal("Jeu A", other.OtherGame); Equal(t.WithoutCore0, other.Held);
            File.WriteAllText(signal + 1, "");
            Process game = WaitFor("jeuv5b", 1);
            Proof proof = ProofNow(s, t, engine, b);
            Equal(t.WithoutCore0, Mask(game)); Equal("Différent", proof.Word); Equal(Topology.List(t.WithoutCore0), proof.Seen); Equal(Verdict.Problem, proof.Verdict);
            KillAll("jeuv5b");
            // C ne demande pas de verrou mais reçoit celui de A, avec les bons cœurs : c'est dit.
            Role("launcherv5.exe", "--lancer-quand", signal, Copy(c), "25"); opened.Kill(); opened.WaitForExit(2000); File.Delete(signal + 1); engine.Tick();
            DoubleClick(s, a, launcher); opened = WaitFor("launcherv5", 1); engine.Tick();
            File.WriteAllText(signal + 1, ""); game = WaitFor("jeuv5c", 1);
            proof = ProofNow(s, t, engine, c);
            Equal("Identique au lancement", proof.Word); True(proof.How.Contains("avec le verrou"), proof.How);
            opened.Kill(); opened.WaitForExit(2000);

            // Le raccourci de B ensuite, pendant que le jeu C tourne encore dans l'autre groupe.
            engine.Tick(); DoubleClick(s, b, launcher); opened = WaitFor("launcherv5", 1); engine.Tick();
            Equal(t.WithoutSmt, Mask(opened)); Equal(t.WithoutSmt, engine.LauncherOf(b).Held); Equal(LauncherState.Applied, engine.LauncherOf(b).State);
            Equal("Jeu B", engine.LauncherOf(a).OtherGame); Equal(t.WithoutCore0, Mask(game));

            // Cœurs de B changés pendant que son launcher est verrouillé : on ne prétend pas l'avoir réglé.
            s.Save(LauncherRule(b, "Jeu B", t.WithoutSmtNorCore0, "launcherv5.exe"));
            proof = ProofNow(s, t, engine, b);
            Equal("Différent", proof.Word); Equal(Topology.List(t.WithoutSmt), proof.Seen); Equal(null, engine.LauncherOf(b).OtherGame);
            KillAll("jeuv5c"); KillAll("launcherv5");
            engine.Locks.Dispose();
        }

        private static void Test_verrou_launcher_en_echec_il_s_ouvre_une_seule_fois_et_ca_se_voit()
        {
            Topology t = Topology.Detect();
            RuleStore s = Store("verrou-rate");
            string report = Path.Combine(work, "v6.txt"), wanted = Topology.Hex(t.WithoutCore0), program = Path.Combine(s.LaunchDirectory, RuleStore.LockName);
            string launcher = Role("launcherv6.exe", "--rebelle", "25", report); // il note chacun de ses démarrages
            s.Save(LauncherRule("jeuv6.exe", "Jeu V6", t.WithoutCore0, "launcherv6.exe"));
            byte[] good = File.ReadAllBytes(program);
            var engine = new Engine(s, t);
            Action<string, string> check = delegate(string what, string reason)
            {
                engine.Tick(); DoubleClick(s, "jeuv6.exe", launcher);
                List<string[]> starts = Escapes(report);
                True(starts.Count == 1, what + " : " + starts.Count + " démarrages"); Equal(wanted, starts[0][0]);
                Proof proof = ProofNow(s, t, engine, "jeuv6.exe");
                True(proof.Word == "Sans verrou", what + " : « Sans verrou », obtenu " + proof.Word + ", " + proof.Sentence + " Note : " + File.ReadAllText(Path.ChangeExtension(s.LaunchFile("jeuv6.exe"), ".lance")) + " Ouverts : " + Mine("launcherv6").Count); Equal(Verdict.Problem, proof.Verdict); True(proof.Next.Contains(reason), what + " : " + proof.Sentence);
                KillAll("launcherv6");
            };
            File.Delete(program); check("absent", "Le programme du verrou est absent, abîmé ou bloqué");
            File.WriteAllBytes(program, good);
            engine.Locks.Dispose();
            // Le nom du groupe est déjà pris par autre chose : Windows refuse pour de vrai, à ProcessLight comme au raccourci.
            using (new Mutex(false, @"Local\" + s.LockGroup(t.WithoutCore0) + ".1"))
            {
                engine = new Engine(s, t);
                string reason = new System.ComponentModel.Win32Exception(6).Message.TrimEnd('.');
                check("refusé", "Windows a refusé le verrou : " + reason);
                True(engine.Locks.LastError != null, "ProcessLight sait qu'il n'a pas pu préparer le groupe");
                Watch watch = Watching(s, engine, new SteamLink(s, s.DataDirectory, FakeSteam("steam-verrou-rate", Config), () => true, id => true), t);
                watch.Pass(false); True(watch.Troubles.Any(p => (p.Title + p.Text).Contains("verrou des launchers")), "problème affiché");
            }
            engine.Tick(); Equal(null, engine.Locks.LastError); // réparé tout seul
            engine.Locks.Dispose();
        }

        /// <summary>Un programme qui réclame les droits administrateur ne peut pas être ouvert par le verrou, et Windows ne pose aucune question.</summary>
        private static void Test_verrou_launcher_administrateur_refuse_proprement()
        {
            Topology t = Topology.Detect();
            RuleStore s = Store("verrou-admin");
            s.Save(LauncherRule("jeuv7.exe", "Jeu V7", t.WithoutCore0, "launcherv7.exe"));
            if (!new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator))
            {
                string manifest = Path.Combine(work, "admin.manifest"), admin = Path.Combine(work, "adminv7.exe");
                File.WriteAllText(manifest, "<assembly xmlns=\"urn:schemas-microsoft-com:asm.v1\" manifestVersion=\"1.0\"><trustInfo xmlns=\"urn:schemas-microsoft-com:asm.v3\"><security><requestedPrivileges><requestedExecutionLevel level=\"requireAdministrator\" uiAccess=\"false\"/></requestedPrivileges></security></trustInfo></assembly>");
                using (var compiler = new Microsoft.CSharp.CSharpCodeProvider())
                    Equal(0, compiler.CompileAssemblyFromSource(new System.CodeDom.Compiler.CompilerParameters { GenerateExecutable = true, OutputAssembly = admin, CompilerOptions = "/target:winexe /win32manifest:\"" + manifest + "\"" }, "static class P { static void Main() { } }").Errors.Count);
                // Le programme du verrou seul : le fichier de lancement, lui, demanderait ensuite à Windows de l'ouvrir normalement, question comprise.
                using (Process p = Spawn(Path.Combine(s.LaunchDirectory, RuleStore.LockName), Topology.Hex(t.WithoutCore0) + " \"" + admin + "\"")) { True(p.WaitForExit(5000), "pas de question posée"); Equal(100740, p.ExitCode); }
            }
            // Tout le reste, avec un verrou de même taille qui rend le même refus : la vraie question de Windows bloquerait le test.
            string program = Path.Combine(s.LaunchDirectory, RuleStore.LockName), stub = Path.Combine(work, "refusv7.exe"), report = Path.Combine(work, "v7.txt");
            using (var compiler = new Microsoft.CSharp.CSharpCodeProvider())
                Equal(0, compiler.CompileAssemblyFromSource(new System.CodeDom.Compiler.CompilerParameters { GenerateExecutable = true, OutputAssembly = stub }, "static class P { static int Main() { return 100740; } }").Errors.Count);
            byte[] refusing = File.ReadAllBytes(stub); int size = File.ReadAllBytes(program).Length; True(refusing.Length <= size, "taille");
            Array.Resize(ref refusing, size); File.WriteAllBytes(program, refusing);
            var engine = new Engine(s, t); engine.Tick();
            string launcher = Role("launcherv7.exe", "--lancer-quand", Path.Combine(work, "signal-v7-"), Copy("jeuv7.exe"), "0", Rebel(report)), never = "ProcessLight ne demande jamais ces droits : le verrou ne peut pas fonctionner ici.";
            DoubleClick(s, "jeuv7.exe", launcher); WaitFor("launcherv7", 1); Thread.Sleep(600);
            Equal(1, Mine("launcherv7").Count); // il s'ouvre quand même, une seule fois
            Proof seen = ProofNow(s, t, engine, "jeuv7.exe");
            Equal("Sans verrou", seen.Word); Equal(Verdict.Problem, seen.Verdict); True(seen.Next.EndsWith(never), seen.Sentence);
            File.WriteAllText(Path.Combine(work, "signal-v7-1"), ""); Escapes(report);
            seen = ProofNow(s, t, engine, "jeuv7.exe"); Equal("Sans verrou", seen.Word); True(seen.Next.EndsWith(never), seen.Sentence);
            KillAll("launcherv7"); KillAll("jeuv7");
            seen = ProofNow(s, t, engine, "jeuv7.exe"); True(seen.Verdict != Verdict.Same && seen.Next.EndsWith(never), seen.Sentence); // tout fermé : la raison reste
            engine.Locks.Dispose();

            // Launcher en administrateur : ProcessLight ne peut rien suivre, et le jeu paraît venir de nulle part. La raison reste la bonne.
            engine = new Engine(s, t); engine.Tick();
            DoubleClick(s, "jeuv7.exe", launcher); WaitFor("launcherv7", 1); KillAll("launcherv7"); Fake("jeuv7.exe", "--dormir 20");
            seen = ProofNow(s, t, engine, "jeuv7.exe");
            Equal("Sans verrou", seen.Word); Equal(Verdict.Problem, seen.Verdict); True(seen.Next.EndsWith(never), seen.Sentence);
            KillAll("jeuv7"); engine.Locks.Dispose();

            Rule rule = s.Get("jeuv7.exe");
            var status = new LauncherStatus { State = LauncherState.Denied, ReadAt = DateTime.Now, Masks = new List<ulong> { t.All }, LockRefusal = 100740 };
            Proof proof = Check(s, t, new ProgramEntry { Exe = rule.Exe, Title = rule.Title }, status);
            Equal("Sans verrou", proof.Word); True(proof.Next.EndsWith("ProcessLight ne demande jamais ces droits : le verrou ne peut pas fonctionner ici."), proof.Next);
        }

        private static void Test_verrou_launcher_ProcessLight_ferme_ou_relance()
        {
            Topology t = Topology.Detect();
            RuleStore s = Store("verrou-relu");
            string report = Path.Combine(work, "v8.txt"), signal = Path.Combine(work, "signal-v8-"), wanted = Topology.Hex(t.WithoutCore0);
            string launcher = Role("launcherv8.exe", "--lancer-quand", signal, Copy("jeuv8.exe"), "0", Rebel(report));
            s.Save(LauncherRule("jeuv8.exe", "Jeu V8", t.WithoutCore0, "launcherv8.exe"));
            var engine = new Engine(s, t); engine.Tick();
            DoubleClick(s, "jeuv8.exe", launcher); WaitFor("launcherv8", 1); engine.Tick();
            Equal(t.WithoutCore0, engine.LauncherOf("jeuv8.exe").Held);

            // Relancé pendant que le launcher est ouvert : le verrou tient toujours, mais ProcessLight ne peut plus le lire. Rien de vert, rien de rouge.
            engine.Locks.Dispose(); s = Store("verrou-relu"); engine = new Engine(s, t);
            Proof proof = ProofNow(s, t, engine, "jeuv8.exe");
            Equal(Verdict.Waiting, proof.Verdict); True(proof.How.Contains("verrou pas constaté"), proof.How);
            File.WriteAllText(signal + 1, "");
            Equal(wanted, Escapes(report).Single()[1]); // il tient vraiment
            proof = ProofNow(s, t, engine, "jeuv8.exe");
            Equal("Pas de preuve", proof.Word); Equal(Verdict.Waiting, proof.Verdict); True(proof.How.Contains("verrou pas constaté"), proof.How);
            KillAll("jeuv8"); KillAll("launcherv8"); File.Delete(signal + 1);
            engine.Locks.Dispose();

            // Raccourci pris avec ProcessLight fermé : le verrou est posé quand même.
            DoubleClick(s, "jeuv8.exe", launcher); WaitFor("launcherv8", 1);
            File.WriteAllText(signal + 1, "");
            Equal(wanted, Escapes(report).Single()[1]);
            engine = new Engine(s, t);
            proof = ProofNow(s, t, engine, "jeuv8.exe");
            Equal(Verdict.Waiting, proof.Verdict); True(proof.Verdict != Verdict.Same && !proof.How.Contains("avec le verrou"), proof.How);

            // Une partie déjà constatée reste prouvée après une relance de ProcessLight.
            KillAll("jeuv8"); KillAll("launcherv8"); File.Delete(signal + 1); engine.Tick();
            DoubleClick(s, "jeuv8.exe", launcher); WaitFor("launcherv8", 1); File.WriteAllText(signal + 1, ""); Escapes(report);
            Equal("Identique au lancement", ProofNow(s, t, engine, "jeuv8.exe").Word);
            engine.Locks.Dispose(); s = Store("verrou-relu"); engine = new Engine(s, t);
            Equal("Identique au lancement", ProofNow(s, t, engine, "jeuv8.exe").Word);
            KillAll("jeuv8"); KillAll("launcherv8");
            engine.Locks.Dispose();
        }

        /// <summary>Le navigateur ouvert depuis un launcher verrouillé est enfermé avec lui : sa règle ne peut plus s'appliquer, et la raison est la bonne.</summary>
        private static void Test_verrou_launcher_enferme_aussi_les_applis_qu_il_ouvre()
        {
            Topology t = Topology.Detect();
            RuleStore s = Store("verrou-appli");
            var engine = new Engine(s, t);
            string signal = Path.Combine(work, "signal-v9-");
            s.Save(LauncherRule("jeuv9.exe", "Jeu V9", t.WithoutCore0, "launcherv9.exe"));
            s.Save(new Rule { Exe = "navigateurv9.exe", Title = "Navigateur", MaskValue = t.Cores[0] }); engine.Tick();
            DoubleClick(s, "jeuv9.exe", Role("launcherv9.exe", "--lancer-quand", signal, Copy("navigateurv9.exe"), "20")); WaitFor("launcherv9", 1);
            File.WriteAllText(signal + 1, "");
            Process app = WaitFor("navigateurv9", 1);
            Proof proof = ProofNow(s, t, engine, "navigateurv9.exe");
            Equal(t.WithoutCore0, Mask(app)); Equal("Refusé", proof.Word); True(proof.Next.Contains("ouvert par un launcher verrouillé"), proof.Next);
            KillAll("navigateurv9"); Fake("navigateurv9.exe", "--dormir 20");
            Equal("Identique", ProofNow(s, t, engine, "navigateurv9.exe").Word); // ouvert par l'utilisateur, il est libre
            KillAll("navigateurv9"); KillAll("launcherv9");
            engine.Locks.Dispose();
        }

        private static void Test_verrou_launcher_tout_remettre_comme_avant()
        {
            Topology t = Topology.Detect();
            var b = new Bench("remise-verrou-launcher", Config);
            b.Store.Save(LauncherRule("jeuv10.exe", "Jeu V10", t.WithoutCore0, "launcherv10.exe")); b.Pass();
            string launcher = Role("launcherv10.exe", "--dormir", "30"), link = Shortcut.Create(b.Reset.Desktop, "Jeu V10", b.Store.LaunchFile("jeuv10.exe"), launcher);
            using (Process p = Process.Start(new ProcessStartInfo(link) { UseShellExecute = true, WindowStyle = ProcessWindowStyle.Minimized })) { }
            Process open = WaitFor("launcherv10", 1); b.Pass();
            Equal(t.WithoutCore0, b.Engine.LauncherOf("jeuv10.exe").Held);
            b.Reset.Start(b.Engine.Tick()); b.Pass();
            Equal(false, File.Exists(link)); Equal(0, b.Store.All().Count);
            True(b.Step("Règles et cœurs").Text.Contains("garde encore les cœurs de sa règle. Fermez-le, puis rouvrez-le."), b.Step("Règles et cœurs").Text); // impossible à rendre : c'est dit, pas caché
            Equal(false, b.Reset.Finished); Equal(t.WithoutCore0, Mask(open));
            KillAll("launcherv10"); b.Pass(); b.Pass();
            Equal(true, b.Reset.Finished); Equal(false, File.Exists(Path.Combine(b.Store.LaunchDirectory, RuleStore.LockName)));
            Process free = Fake("launcherv10.exe", "--dormir 20"); b.Pass(); Equal(t.All, Mask(free));
            free.ProcessorAffinity = new IntPtr(1); Equal(1UL, Mask(free)); KillAll("launcherv10");
            b.Engine.Locks.Dispose(); b.Keys.Dispose();
        }

        private static void Test_verrou_launcher_constat()
        {
            Topology t = X3D();
            RuleStore s = Store("constat-verrou-launcher", t);
            Action<bool> save = locked => s.Save(new Rule { Exe = "jeu.exe", Title = "Jeu", Protected = true, MaskValue = 0xFFFC, Launcher = "bsg", CoreLock = locked });
            var game = new ProgramEntry { Exe = "jeu.exe", Title = "Jeu", Count = 1 };
            Func<int, string, ulong, Proof> seen = delegate(int seconds, string locked, ulong mask) { game.Started = DateTime.Now.AddSeconds(seconds); s.NoteHeritage("jeu.exe", mask, game.Started, locked); return Check(s, t, game, new LauncherStatus()); };

            save(true);
            Proof proof = seen(5, RuleStore.LockTaken, 0xFFFC);
            Equal("Identique au lancement", proof.Word); True(proof.How.StartsWith("Lancé") && proof.How.Contains("avec le verrou"), proof.How);
            Equal("Sans verrou", seen(5, null, 0xFFFC).Word); Equal("Sans verrou", seen(5, RuleStore.LockMissed + " 5", 0xFFFC).Word);
            True(seen(5, RuleStore.LockMissed + " 100005", 0xFFFC).Next.Contains("Windows a refusé le verrou"), "raison donnée");
            proof = seen(5, RuleStore.LockUnseen, 0xFFFC);
            Equal("Pas de preuve", proof.Word); Equal(Verdict.Waiting, proof.Verdict); Equal("2 à 15", proof.Seen);
            Equal("Différent", seen(5, RuleStore.LockTaken, 0xFF).Word); // le raccourci d'un autre jeu
            foreach (string locked in new[] { null, RuleStore.LockUnseen, RuleStore.LockMissed + " 5" })
            {
                proof = seen(-60, locked, 0xFFFC); // option allumée pendant la partie : rien de rouge, rien de vert
                Equal(Verdict.Waiting, proof.Verdict); True(proof.Next.StartsWith("Vous avez changé la règle depuis."), proof.Sentence);
            }
            proof = seen(5, RuleStore.LockLate, 0xFFFC);
            Equal("Sans verrou", proof.Word); True(proof.Next.Contains("BSG était déjà ouvert quand vous avez demandé le verrou"), proof.Sentence);
            // Né hors du groupe : ses cœurs sont inconnus, et le programme qui l'a démarré est nommé, espaces compris.
            proof = seen(5, RuleStore.LockOutside + " Service du jeu.exe", 0);
            Equal("Sans verrou", proof.Word); Equal(Verdict.Problem, proof.Verdict); Equal("Rien", proof.Seen); True(proof.How.Contains("par Service du jeu.exe, hors du verrou de BSG"), proof.How);
            proof = seen(5, RuleStore.LockOutside, 0);
            Equal("Sans verrou", proof.Word); True(proof.How.Contains("hors du verrou de BSG") && !proof.How.Contains(" par "), proof.How);
            proof = seen(5, RuleStore.LockOutside + " explorer.exe", 0);
            True(proof.Next.StartsWith("Lancez-le depuis BSG"), proof.Sentence);
            Equal(Verdict.Waiting, seen(-60, RuleStore.LockOutside + " a.exe", 0).Verdict); // règle changée depuis
            True(seen(5, RuleStore.LockMissed + " 100740", 0).Next.EndsWith("le verrou ne peut pas fonctionner ici."), "raison gardée sans les cœurs");
            // Partie finie sans le verrou : elle ne compte pas comme une réussite, et on voit encore pourquoi.
            foreach (string locked in new[] { null, RuleStore.LockLate, RuleStore.LockMissed + " 5" })
            {
                game.Count = 1; proof = seen(5, locked, 0xFFFC); game.Count = 0;
                Equal("Sans verrou", proof.Word); Equal(proof.Sentence, Check(s, t, game, new LauncherStatus()).Sentence);
                var ready = new LauncherStatus { State = LauncherState.Applied, ReadAt = DateTime.Now, Masks = new List<ulong> { 0xFFFC }, Held = 0xFFFC };
                Equal(Verdict.Waiting, Check(s, t, game, ready).Verdict); // rouvert avec le raccourci : la partie d'avant ne compte plus
            }
            seen(5, RuleStore.LockTaken, 0xFFFC); Equal(Verdict.Same, Check(s, t, game, new LauncherStatus()).Verdict); game.Count = 1;

            // Option éteinte : comme avant. Si le raccourci d'un autre jeu l'a verrouillé, les cœurs sont bons et le verrou est dit.
            save(false);
            proof = seen(5, null, 0xFFFC);
            Equal("Identique au lancement", proof.Word); True(proof.How.StartsWith("Hérité de BSG") && !proof.How.Contains("verrou"), proof.How);
            proof = seen(5, RuleStore.LockTaken, 0xFFFC);
            Equal("Identique au lancement", proof.Word); True(proof.How.Contains("avec le verrou"), proof.How);
            Equal(Verdict.Waiting, seen(-60, RuleStore.LockTaken, 0xFFFC).Verdict); // éteinte pendant la partie : il le garde jusqu'à sa fermeture
        }

        private static void Test_verrou_launcher_page()
        {
            Topology t = Topology.Detect();
            RuleStore s = Store("verrou-page-launcher");
            var engine = new Engine(s, t);
            Watch watch = Watching(s, engine, new SteamLink(s, s.DataDirectory, FakeSteam("steam-verrou-page-l", Config), () => true, id => true), t);
            MainWindow ui = Ui(watch, Short("verrou-page-launcher", new FakePower()));
            var programs = new List<ProgramEntry> { new ProgramEntry { Exe = "jeupage.exe", Title = "Jeu page", Kind = Kind.Protected, Locked = true, Count = 1, HasWindow = true }, new ProgramEntry { Exe = "Discord.exe", Title = "Discord", Count = 1, HasWindow = true } };
            CheckBox option = Part<CheckBox>(ui, "CoreLock");
            Func<string, bool> shown = part => Part<FrameworkElement>(ui, part).Visibility == Visibility.Visible;
            Func<string, string> text = part => Part<TextBlock>(ui, part).Text;
            Action<string> press = name => Press(Part<WrapPanel>(ui, "Presets").Children.OfType<Button>().Concat(Part<WrapPanel>(ui, "LauncherChoices").Children.OfType<Button>()).Single(b => (string)b.Content == name));
            Action again = delegate { ui.Update(programs); ui.Select("Discord.exe"); ui.Select("jeupage.exe"); };
            again(); press("Sans cœur 0"); Part<RadioButton>(ui, "ViaLauncher").IsChecked = true;
            Equal(false, shown("LockPane")); // aucun launcher choisi : rien à verrouiller

            foreach (LauncherFamily family in Catalog.Families.Where(f => f.Adjustable))
            {
                press(family.Name); Equal(true, shown("LockPane")); Equal(false, option.IsChecked);
                True(text("LockNote").Contains("tous les jeux lancés depuis " + family.Name) && text("LockNote").Contains("navigateur compris"), text("LockNote"));
            }
            foreach (string id in new[] { "riot", "xbox" }) programs.Add(new ProgramEntry { Exe = "jeu" + id + ".exe", Title = "Jeu " + id, Kind = Kind.Protected, Locked = true, Family = id, Count = 1, HasWindow = true });
            ui.Update(programs);
            foreach (string id in new[] { "riot", "xbox" }) { ui.Select("jeu" + id + ".exe"); press("Sans cœur 0"); Equal(true, Part<RadioButton>(ui, "ViaLauncher").IsChecked); Equal(false, shown("LockPane")); }
            ui.Select("jeupage.exe"); press("Sans cœur 0"); Part<RadioButton>(ui, "ViaLauncher").IsChecked = true;
            press("BSG"); True(text("LauncherText").StartsWith("Enregistrez : ProcessLight réglera BSG"), text("LauncherText"));
            option.IsChecked = true; True(text("LauncherText").StartsWith("Enregistrez, puis ouvrez BSG depuis cette page"), text("LauncherText")); Equal(false, shown("OpenLauncher")); Equal(false, shown("MakeShortcut"));
            Equal(0, s.All().Count); // rien n'est enregistré, et aucun vrai launcher n'a été touché

            // Règle verrouillée d'un faux launcher : un bouton l'ouvre, et aucun raccourci n'est proposé ni créé.
            Action offered = delegate { Equal(true, shown("OpenLauncher")); Equal("Ouvrir launcherpage avec le verrou", (string)Part<Button>(ui, "OpenLauncher").Content); Equal(false, shown("MakeShortcut")); Equal(false, shown("UseLauncher")); };
            Func<bool> ready = () => Part<Button>(ui, "OpenLauncher").IsEnabled;
            s.Save(LauncherRule("jeupage.exe", "Jeu page", t.WithoutCore0, "launcherpage.exe")); engine.Tick(); again();
            Equal(true, option.IsChecked); offered(); Equal(true, ready());
            True(text("LauncherText").StartsWith("Ouvrez launcherpage avec ce bouton"), text("LauncherText"));
            Role("launcherpage.exe", "--dormir", "20");

            // Ouvert normalement : pas de verrou, et la page le dit encore.
            Process plain = Fake("launcherpage.exe", "--dormir 20"); engine.Tick(); again();
            offered(); Equal(false, ready()); True(text("LauncherText").Contains("Fermez-le complètement, y compris dans la zone de notification"), text("LauncherText")); Equal(false, watch.Launchers.Single().Ready); plain.Kill(); plain.WaitForExit(2000);

            // Il réclame les droits administrateur : le rouvrir n'y changera rien, la page ne le propose donc plus, même une fois tout fermé.
            Action admin = delegate
            {
                engine.Tick(); again();
                Equal(false, shown("OpenLauncher")); Equal(false, shown("MakeShortcut")); Equal(false, shown("UseLauncher")); Equal(false, watch.Launchers.Single().Ready);
                True(text("LauncherText").StartsWith("launcherpage réclame les droits administrateur, que ProcessLight ne demande jamais") && text("LauncherText").EndsWith("Désactivez « Verrouiller ces cœurs », puis enregistrez."), text("LauncherText"));
                True(text("ProofWord") != "Identique" && text("ProofWord") != "Identique au lancement", text("ProofWord"));
            };
            string note = Path.ChangeExtension(s.LaunchFile("jeupage.exe"), ".lance");
            Thread.Sleep(50); File.WriteAllText(note, Topology.Hex(t.WithoutCore0) + " echec 100740");
            plain = Fake("launcherpage.exe", "--dormir 20"); admin(); Equal("Sans verrou", text("ProofWord"));
            plain.Kill(); plain.WaitForExit(2000); admin();
            File.Delete(note); engine.Tick(); again(); offered(); Equal(true, ready()); Equal(true, watch.Launchers.Single().Ready);
            Press(Part<Button>(ui, "OpenLauncher"));
            Equal(false, ready()); ui.Update(programs); Equal(false, ready()); // un second clic ouvrirait un second launcher
            True(text("Status").StartsWith("launcherpage s'ouvre."), text("Status"));
            Process opened = WaitFor("launcherpage", 1); engine.Tick(); again();
            Equal(t.WithoutCore0, engine.LauncherOf("jeupage.exe").Held); Equal(1, Mine("launcherpage").Count);
            Equal(0, Directory.GetFiles(Desktop(watch)).Length); // le Bureau n'a rien reçu
            Equal(false, shown("OpenLauncher")); Equal(false, shown("MakeShortcut")); Equal(false, shown("UseLauncher")); Equal("Lancez le jeu depuis launcherpage, comme d'habitude.", text("LauncherText"));

            // Cœurs changés pendant qu'il est verrouillé : le réglage n'est pas proposé, il ne pourrait pas tenir.
            s.Save(LauncherRule("jeupage.exe", "Jeu page", t.WithoutSmt, "launcherpage.exe", false)); engine.Tick(); again();
            Equal(false, shown("UseLauncher")); Equal("launcherpage est verrouillé sur d'autres cœurs. Fermez-le complètement, puis rouvrez-le comme d'habitude.", text("LauncherText"));
            KillAll("launcherpage"); engine.Locks.Dispose(); ui.Window.Close();
        }

        /// <summary>Un PC d'essai : ses programmes installés et ses icônes sont ceux qu'on y met, jamais ceux de l'utilisateur.</summary>
        private static LauncherFiles FakePc(RuleStore s, string name)
        {
            return new LauncherFiles(s) { Hives = new[] { Registry.CurrentUser }, Installed = new[] { RunKey + "\\absent", RunKey + "\\" + name }, Icons = new[] { Path.Combine(work, name + " bureau"), Path.Combine(work, name + " menu"), Path.Combine(work, name + " absent") } };
        }
        private static void Install(string name, string id, string value, string text) { using (RegistryKey program = Registry.CurrentUser.CreateSubKey(RunKey + "\\" + name + "\\" + id)) program.SetValue(value, text); }
        private static string Empty(string folder, string exe) { string path = Path.Combine(Directory.CreateDirectory(Path.Combine(work, folder)).FullName, exe); File.WriteAllText(path, ""); return path; }

        private static void Test_launcher_trouve_sans_le_demander()
        {
            RuleStore s = Store("trouve");
            string note = Path.Combine(s.DataDirectory, "launchers.json");
            Func<string, string> find = family => FakePc(s, "trouve").Find(family);
            Equal(null, find("bsg")); Equal(null, find("absent")); Equal(null, find(null)); Equal(false, File.Exists(note));

            // Comme l'installateur de BSG : un dossier, « \ » à la fin, et pas d'icône.
            string bsg = Empty(@"trouve\Battlestate Games\BsgLauncher", "BsgLauncher.exe");
            Install("trouve", "Autre logiciel", "InstallLocation", Path.Combine(work, "trouve"));
            Install("trouve", "Reste d'une désinstallation", "InstallLocation", Path.Combine(work, @"trouve\parti"));
            Install("trouve", "Réseau", "InstallLocation", @"\\absent\jeux");
            Install("trouve", "Abîmé", "DisplayIcon", "C:\\a|b<c>.exe,0");
            Equal(null, find("bsg"));
            Install("trouve", "{B0FDA062-7581-4D67-B085-C4E7C358037F}_is1", "InstallLocation", Path.GetDirectoryName(bsg) + "\\");
            Equal(bsg, find("bsg")); Equal(null, find("epic")); Equal(null, find("rockstar"));

            // Retenu : plus besoin de chercher. Déplacé, il est cherché à nouveau.
            Registry.CurrentUser.DeleteSubKeyTree(RunKey + "\\trouve"); Equal(bsg, find("bsg"));
            string moved = Empty(@"trouve\ailleurs", "BsgLauncher.exe"); File.Delete(bsg); Equal(null, find("bsg"));
            Install("trouve", "BSG", "DisplayIcon", "\"" + moved + "\",0"); Equal(moved, find("bsg"));
            Registry.CurrentUser.DeleteSubKeyTree(RunKey + "\\trouve"); File.Delete(note);

            // Seulement une icône, rangée dans un dossier du menu Démarrer, au milieu d'autres et d'une abîmée.
            string menu = Directory.CreateDirectory(Path.Combine(work, @"trouve menu\Epic")).FullName, epic = Empty(@"trouve\epic", "EpicGamesLauncher.exe");
            File.WriteAllText(Path.Combine(menu, "abîmé.lnk"), "x"); Shortcut.Create(menu, "Absent", Path.Combine(work, @"trouve\parti\EpicGamesLauncher.exe"), moved); Equal(null, find("epic"));
            Shortcut.Create(menu, "Epic", epic, epic); Equal(epic, find("epic"));
            // Le raccourci d'une version d'avant : le launcher montré à l'époque ne sera pas redemandé.
            Shortcut.Create(Directory.CreateDirectory(Path.Combine(work, "trouve bureau")).FullName, "Escape from Tarkov", s.LaunchFile("EscapeFromTarkov.exe"), moved); Equal(moved, find("bsg"));

            // « Launcher.exe » n'est celui de Rockstar que dans son dossier.
            Install("trouve", "R", "InstallLocation", Path.GetDirectoryName(Empty(@"trouve\faux", "Launcher.exe"))); Equal(null, find("rockstar"));
            string rockstar = Empty(@"trouve\Rockstar Games\Launcher", "Launcher.exe"); Install("trouve", "R2", "InstallLocation", Path.GetDirectoryName(rockstar)); Equal(rockstar, find("rockstar"));

            // La note est abîmée : tout est retrouvé.
            File.WriteAllText(note, "{"); Equal(epic, find("epic")); Equal(moved, find("bsg"));
        }

        private static void Test_launcher_vu_ouvert_puis_rouvert_avec_le_verrou()
        {
            Topology t = Topology.Detect();
            LauncherFamily family = FreeFamily(true);
            string name = family.Exes[0].TrimEnd('*'), launcher = Role(name + ".exe", "--dormir", "20");
            foreach (bool seen in new[] { true, false }) // vu ouvert par le passé, ou seulement installé
            {
                string id = "rouvert-" + seen;
                RuleStore s = Store(id);
                var engine = new Engine(s, t, null, null, FakePc(s, id));
                Watch watch = Watching(s, engine, new SteamLink(s, s.DataDirectory, null, () => false, x => false), t);
                MainWindow ui = Ui(watch, Short(id, new FakePower()));
                s.Save(new Rule { Exe = "jeurouvert.exe", Title = "Jeu rouvert", Protected = true, MaskValue = t.WithoutCore0, CoreLock = true, Launcher = family.Id });
                s.Save(new Rule { Exe = "cs2.exe", Title = "Counter-Strike 2", Protected = true, MaskValue = t.WithoutCore0, CoreLock = true, AppId = 730 }); // par Steam : rien à ouvrir d'ici
                if (seen) { Process before = Fake(name + ".exe", "--dormir 20"); engine.Tick(); before.Kill(); before.WaitForExit(2000); }
                ui.Update(engine.Tick()); ui.Select("Discord.exe");

                // Introuvable : rien ne s'ouvre, et la page du jeu dit quoi faire.
                if (!seen)
                {
                    Equal(false, ui.OpenLauncher("jeurouvert.exe"));
                    Equal("jeurouvert.exe", Part<TextBlock>(ui, "DExe").Text.Split(' ')[0]); True(Part<TextBlock>(ui, "Status").Text.StartsWith("ProcessLight n'a pas trouvé " + family.Name), Part<TextBlock>(ui, "Status").Text);
                    Equal(0, Mine(name).Count); Install(id, "Launcher", "InstallLocation", Path.GetDirectoryName(launcher));
                }

                // Depuis le menu de l'icône, sans la fenêtre : aucun fichier demandé, aucun raccourci créé.
                using (var menu = new System.Windows.Forms.ContextMenuStrip())
                {
                    menu.Items.Add("Ouvrir ProcessLight"); menu.Items.Add("Quitter");
                    bool opened = false;
                    for (int i = 0; i < 2; i++) Tray.List(menu.Items, watch.Launchers, exe => opened = ui.OpenLauncher(exe)); // rouvert, le menu ne répète rien
                    Equal("Ouvrir ProcessLight, Ouvrir " + family.Name + " avec le verrou, Quitter", string.Join(", ", menu.Items.Cast<System.Windows.Forms.ToolStripItem>().Select(i => i.Text)));
                    menu.Items[1].PerformClick(); Equal(true, opened);
                    Equal(true, ui.OpenLauncher("jeurouvert.exe")); // un second clic trop rapide n'ouvre rien de plus
                    WaitFor(name, 1); Thread.Sleep(500); engine.Tick();
                    Equal(1, Mine(name).Count); Equal(t.WithoutCore0, engine.LauncherOf("jeurouvert.exe").Held);
                    Tray.List(menu.Items, watch.Launchers, delegate { }); Equal(false, menu.Items[1].Enabled);
                }
                True(ProofNow(s, t, engine, "jeurouvert.exe").How.Contains("avec le verrou, jeu fermé"), "verrou constaté");
                Equal(0, Directory.GetFiles(Desktop(watch)).Length);

                // Deux jeux du même launcher : le menu dit lequel.
                s.Save(new Rule { Exe = "jeurouvert2.exe", Title = "Autre jeu", Protected = true, MaskValue = t.WithoutSmt, CoreLock = true, Launcher = family.Id });
                Equal("Ouvrir " + family.Name + " avec le verrou (Autre jeu), Ouvrir " + family.Name + " avec le verrou (Jeu rouvert)", string.Join(", ", watch.Launchers.Select(l => l.Text)));
                KillAll(name); engine.Locks.Dispose(); ui.Window.Close();
            }
        }

        /// <summary>Un launcher ouvre aussi des assistants. En rouvrir un n'ouvrirait pas le launcher : ils ne sont ni retenus ni proposés, même vus seuls ou en premier.</summary>
        private static void Test_assistant_jamais_pris_pour_le_launcher()
        {
            NotOpen(p => Catalog.FamilyOf(p.Name) == Catalog.Family("epic"));
            Topology t = Topology.Detect();
            RuleStore s = Store("assistant");
            var engine = new Engine(s, t, null, null, FakePc(s, "assistant"));
            var rule = new Rule { Exe = "jeuassistant.exe", Title = "Jeu", Protected = true, MaskValue = t.WithoutCore0, Launcher = "epic" };
            s.Save(rule);

            Process helper = Fake("EpicWebHelper.exe", "--dormir 30"); engine.Tick();
            Equal(t.WithoutCore0, Mask(helper)); // il reçoit quand même les cœurs du launcher
            Equal(null, engine.LauncherFile(rule));
            Process main = Fake("EpicGamesLauncher.exe", "--dormir 30"); engine.Tick();
            Equal(Copy("EpicGamesLauncher.exe"), engine.LauncherFile(rule)); // l'assistant est pourtant ouvert depuis plus longtemps
            foreach (Process p in new[] { helper, main }) { p.Kill(); p.WaitForExit(2000); }
            engine.Tick(); Equal(Copy("EpicGamesLauncher.exe"), engine.LauncherFile(rule));

            // Retenu à tort par la 1.5.1 : la note est corrigée dès que le vrai launcher est vu.
            string note = Path.Combine(s.DataDirectory, "launchers.json");
            File.WriteAllText(note, new System.Web.Script.Serialization.JavaScriptSerializer().Serialize(new Dictionary<string, string> { { "epic", Copy("EpicWebHelper.exe") } }));
            LauncherFiles files = FakePc(s, "assistant"); Equal(null, files.Find("epic"));
            files.Note("epic", Copy("EpicGamesLauncher.exe")); Equal(Copy("EpicGamesLauncher.exe"), FakePc(s, "assistant").Find("epic"));

            // Les autres launchers, d'après leurs noms de fichiers.
            foreach (string other in new[] { "ea|EALaunchHelper", "ea|EABackgroundService", "ubisoft|UplayWebCore", "gog|GalaxyClient Helper", "gog|GalaxyClientService" })
            {
                files.Note(other.Split('|')[0], Empty(@"assistant\faux", other.Split('|')[1] + ".exe")); Equal(null, files.Find(other.Split('|')[0]));
            }
            foreach (string real in new[] { "bsg|BsgLauncher", "ea|EADesktop", "ubisoft|UbisoftConnect", "battlenet|Battle.net", "gog|GalaxyClient", "rockstar|RockstarGamesLauncher" })
            {
                string file = Empty(@"assistant\vrais", real.Split('|')[1] + ".exe"); files.Note(real.Split('|')[0], file); Equal(file, files.Find(real.Split('|')[0]));
            }
        }

        private static void Test_alerte_des_launchers_partie_une_fois_reglee()
        {
            Topology t = Topology.Detect();
            LauncherFamily family = FreeFamily();
            string launcher = Empty("alerte launchers", family.Exes[0].TrimEnd('*') + ".exe");
            foreach (bool deleted in new[] { false, true }) // le fichier se libère, ou plus aucune règle n'a besoin de ce launcher
            {
                string id = "alerte-launchers-" + deleted;
                DateTime now = DateTime.UtcNow;
                RuleStore s = Store(id);
                Watch watch = Watching(s, new Engine(s, t, null, null, FakePc(s, id)), new SteamLink(s, s.DataDirectory, null, () => false, x => false), t, () => now);
                Func<int> alerts = () => watch.Troubles.Count(a => a.Text.StartsWith("ProcessLight n'arrive pas à retenir où sont vos launchers : "));
                Action later = delegate { now = now.AddSeconds(31); watch.Pass(false); };
                s.Save(new Rule { Exe = "jeualerte.exe", Title = "Jeu", Protected = true, MaskValue = t.WithoutCore0, Launcher = family.Id });
                string note = Path.Combine(s.DataDirectory, "launchers.json");
                File.WriteAllText(note, "{}"); File.SetAttributes(note, FileAttributes.ReadOnly);

                watch.Engine.Files.Note(family.Id, launcher); Equal(1, alerts());
                later(); later(); Equal(1, alerts()); // toujours refusé : ça se voit encore
                if (deleted) s.Delete("jeualerte.exe"); else File.SetAttributes(note, FileAttributes.Normal);
                later(); Equal(0, alerts()); // le launcher est fermé depuis longtemps
                File.SetAttributes(note, FileAttributes.Normal);
                Equal(deleted ? null : launcher, FakePc(s, id).Find(family.Id));
            }
        }

        // ---- Demandé / Constaté ----

        private static Proof Check(RuleStore s, Topology t, ProgramEntry e, LauncherStatus launcher = null, SteamLinkState steam = SteamLinkState.Ready)
        {
            Rule rule = s.Get(e.Exe);
            return Proof.Of(rule, e, s.LastTrace(rule), launcher, steam, t);
        }

        private static void Test_numeros_de_threads_lisibles()
        {
            Equal("2 à 15", Topology.List(0xFFFC));
            Equal("14 et 15", Topology.List(0xC000));
            Equal("0, 2, 4 et 6", Topology.List(0x55));
            Equal("0, 4 à 7 et 63", Topology.List(0x80000000000000F1));
            Equal("5", Topology.List(0x20));
        }

        private static void Test_constat_d_une_appli()
        {
            Topology t = X3D();
            RuleStore s = Store("constat-appli", t);
            s.Save(new Rule { Exe = "a.exe", Title = "Appli", MaskValue = 0xFFFC });
            var e = new ProgramEntry { Exe = "a.exe", Title = "Appli", ReadAt = DateTime.Now };
            Equal(Verdict.Waiting, Check(s, t, e).Verdict); // fermée
            e.Count = 3;
            Equal(Verdict.Waiting, Check(s, t, e).Verdict); // ouverte, pas encore relue
            e.Applied = ApplyResult.Applied; e.Masks = new List<ulong> { 0xFFFC, 0xFFFC, 0xFFFC };
            Equal(Verdict.Same, Check(s, t, e).Verdict);
            Equal("Identique", Check(s, t, e).Word); // relue sans cesse : pas de réserve
            Equal("2 à 15", Check(s, t, e).Seen);
            e.Applied = ApplyResult.Denied; e.Masks = new List<ulong> { 0xFFFC, 0xFFFC, 0 }; // un seul processus illisible suffit
            Equal(Verdict.Problem, Check(s, t, e).Verdict);
            Equal("2 à 15 (2 processus), illisible (1 processus)", Check(s, t, e).Seen);
            // Processeur changé depuis : aucun constat ne vaut.
            Equal("Suspendue", Check(s, new Topology(Enumerable.Range(0, 8).Select(i => 1UL << i)), e).Word);
        }

        private static void Test_constat_d_un_jeu_Steam()
        {
            Topology t = X3D();
            RuleStore s = Store("constat-steam", t);
            s.Save(new Rule { Exe = "jeu.exe", Title = "Jeu", Protected = true, MaskValue = 0xFFFC, AppId = 1 });
            string done = Path.ChangeExtension(s.LaunchFile("jeu.exe"), ".lance"), refused = Path.ChangeExtension(s.LaunchFile("jeu.exe"), ".refus");
            Action<string, string, DateTime> trace = delegate(string path, string text, DateTime when) { File.WriteAllText(path, text); File.SetLastWriteTime(path, when); };
            var game = new ProgramEntry { Exe = "jeu.exe", Title = "Jeu" };

            // Enregistrer ne prouve rien, même avec Steam réglé.
            Equal(Verdict.Waiting, Check(s, t, game).Verdict);
            Equal("Rien", Check(s, t, game).Seen);
            game.Count = 1; game.Started = DateTime.Now;
            Equal(Verdict.Waiting, Check(s, t, game).Verdict);

            DateTime launch = DateTime.Now.AddSeconds(2);
            trace(done, "FFFC", launch);
            game.Started = launch.AddSeconds(1);
            Equal(Verdict.Same, Check(s, t, game).Verdict);
            Equal("2 à 15", Check(s, t, game).Seen);
            Equal("Identique au lancement", Check(s, t, game).Word); // le jeu n'est pas relu : rien n'est dit de la partie
            True(Check(s, t, game).How.EndsWith("pas relu pendant la partie"), Check(s, t, game).How);
            game.Started = launch.AddHours(-1); // la partie ouverte n'est pas celle qui a été notée
            Equal(Verdict.Waiting, Check(s, t, game).Verdict);
            Equal("Rien", Check(s, t, game).Seen);
            game.Count = 0;
            Equal(Verdict.Same, Check(s, t, game).Verdict);
            Equal(Verdict.Same, Check(s, t, game, null, SteamLinkState.Manual).Verdict); // ligne collée à la main

            // Cœurs changés après la partie : à relancer. Cœurs différents sans raison : problème.
            trace(done, "FF", DateTime.Now.AddMinutes(-5));
            Equal(Verdict.Waiting, Check(s, t, game).Verdict);
            Equal("0 à 7", Check(s, t, game).Seen);
            trace(done, "FF", launch);
            Equal(Verdict.Problem, Check(s, t, game).Verdict);
            trace(refused, "FFFC", launch.AddSeconds(5));
            Equal("Refusé", Check(s, t, game).Word);
            Equal("0 à 15", Check(s, t, game).Seen);
        }

        /// <summary>D'où vient le jeu, quand son fichier de lancement vient de noter quelque chose.</summary>
        private static void Test_origine_d_un_jeu_Steam()
        {
            var trace = new LaunchTrace { When = DateTime.Now };
            Func<double, long> at = seconds => trace.When.AddSeconds(seconds).ToFileTime();
            ProcInfo steam = Proc(1, 0, "steam.exe", at(-900)), file = Proc(2, 1, "cmd.exe", at(-0.2)), anticheat = Proc(3, 2, "start_protected_game.exe", at(-0.1));
            ProcInfo direct = Proc(4, 2, "jeu.exe", at(-0.1)), later = Proc(5, 3, "jeu.exe", at(20));
            Seen(new List<ProcInfo>(), steam, file, anticheat, direct, later);
            Equal(null, trace.StarterOf(direct)); Equal(null, trace.StarterOf(later));

            // Le fichier de lancement est déjà fermé, comme presque toujours : pas d'accusation.
            Seen(new List<ProcInfo>(), steam, anticheat, direct = Proc(4, 2, "jeu.exe", at(-0.1)), later = Proc(5, 3, "jeu.exe", at(20)));
            Equal(null, trace.StarterOf(direct)); Equal(null, trace.StarterOf(later));

            // Déjà ouverts avant le lancement : le jeu ne vient pas du fichier.
            ProcInfo service = Proc(6, 0, "EasyAntiCheat_EOS.exe", at(-900)), byService = Proc(7, 6, "jeu.exe", at(20)), bySteam = Proc(8, 1, "jeu.exe", at(1));
            Seen(new List<ProcInfo>(), steam, service, byService, bySteam);
            Equal("EasyAntiCheat_EOS.exe", trace.StarterOf(byService)); Equal("steam.exe", trace.StarterOf(bySteam));

            // Vu il y a longtemps puis fermé : le numéro 6 a pu être repris par le fichier de lancement.
            Seen(new List<ProcInfo> { service }, steam, byService = Proc(7, 6, "jeu.exe", at(20)));
            Equal(service, byService.Parent); Equal(null, trace.StarterOf(byService));
        }

        private static void Test_constat_d_un_jeu_d_un_autre_launcher()
        {
            Topology t = X3D();
            RuleStore s = Store("constat-launcher", t);
            s.Save(new Rule { Exe = "jeu.exe", Title = "Jeu", Protected = true, MaskValue = 0xFFFC, Launcher = "bsg" });
            s.Save(new Rule { Exe = "riot.exe", Title = "Riot", Protected = true, MaskValue = 0xFFFC, Launcher = "riot" });
            var game = new ProgramEntry { Exe = "jeu.exe", Title = "Jeu", Started = DateTime.Now };
            Equal(Verdict.Waiting, Check(s, t, game).Verdict);
            Equal(Verdict.Waiting, Check(s, t, game, new LauncherStatus()).Verdict); // launcher fermé

            var bsg = new LauncherStatus { State = LauncherState.Applied, ReadAt = DateTime.Now, Masks = new List<ulong> { 0xFFFC } };
            Equal(Verdict.Waiting, Check(s, t, game, bsg).Verdict); // jeu fermé
            game.Count = 1; bsg.GameIsOlder = true;
            Equal(Verdict.Waiting, Check(s, t, game, bsg).Verdict);
            bsg.GameIsOlder = false;
            Equal("Pas de preuve", Check(s, t, game, bsg).Word); // lien non vu : jamais « Identique »

            // Une fois l'héritage noté, il vaut pour cette partie, launcher ouvert ou fermé, et reste affiché après.
            game.Started = DateTime.Now.AddSeconds(5);
            s.NoteHeritage("jeu.exe", 0xFFFC, game.Started);
            Equal(Verdict.Same, Check(s, t, game, bsg).Verdict);
            Equal("Identique au lancement", Check(s, t, game, bsg).Word);
            True(Check(s, t, game, bsg).How.EndsWith("pas relu pendant la partie"), Check(s, t, game, bsg).How);
            Equal(Verdict.Same, Check(s, t, game, new LauncherStatus()).Verdict);
            game.Count = 0;
            Equal(Verdict.Same, Check(s, t, game, new LauncherStatus()).Verdict);
            game.Count = 1;
            s.NoteHeritage("jeu.exe", 0xFF, game.Started); // le launcher avait d'autres cœurs
            Equal("Différent", Check(s, t, game, new LauncherStatus()).Word);
            Equal("0 à 7", Check(s, t, game, new LauncherStatus()).Seen);
            s.NoteHeritage("jeu.exe", 0xFFFC, game.Started);
            Equal(Verdict.Same, Check(s, t, game, new LauncherStatus()).Verdict);
            Equal("Rien", Check(s, t, game, new LauncherStatus { GameFromElsewhere = true }).Seen); // une autre copie du jeu, sans preuve
            game.Started = game.Started.AddMilliseconds(20); // autre partie, relancée aussitôt : l'ancienne note ne compte plus
            Equal("Rien", Check(s, t, game, new LauncherStatus()).Seen);
            s.Save(new Rule { Exe = "jeu.exe", Title = "Jeu", Protected = true, MaskValue = 0xFFFC, Launcher = "epic" });
            True(s.LastTrace(s.Get("jeu.exe")) == null, "note effacée quand on change de launcher");
            s.Save(new Rule { Exe = "jeu.exe", Title = "Jeu", Protected = true, MaskValue = 0xFFFC, Launcher = "bsg" });

            bsg.State = LauncherState.Denied; bsg.Masks = new List<ulong> { 0xFFFF };
            Equal("Refusé", Check(s, t, game, bsg).Word);
            Equal("0 à 15", Check(s, t, game, bsg).Seen);
            bsg.State = LauncherState.UsedByOtherGame; bsg.OtherGame = "Jeu B";
            Equal("Différent", Check(s, t, game, bsg).Word);
            bsg.Masks = new List<ulong>();
            Equal(Verdict.Waiting, Check(s, t, game, bsg).Verdict);
            Equal("Sans effet", Check(s, t, new ProgramEntry { Exe = "riot.exe", Title = "Riot" }).Word);
        }

        private static void Test_regle_suspendue_si_le_processeur_change()
        {
            Topology now = Topology.Detect();
            string dir = "bios";
            RuleStore before = Store(dir, new Topology(Enumerable.Range(0, 32).Select(i => 1UL << i)));
            before.Save(new Rule { Exe = "applibios.exe", Title = "Appli", MaskValue = 2 });
            before.Save(new Rule { Exe = "jeubios.exe", Title = "Jeu", Protected = true, MaskValue = 2 });
            Process app = Fake("applibios.exe", "--dormir 20");
            RuleStore after = Store(dir, now);
            True(after.Outdated(after.Get("applibios.exe")), "règle périmée");
            new Engine(after, now).Tick();
            Equal(now.All, Mask(app));
            LaunchLikeSteam(after, "jeubios.exe", "\"" + Copy("jeubios.exe") + "\" --dormir 20");
            Equal(now.All, Mask(WaitFor("jeubios", 1)));
            Equal(true, after.LastLaunch("jeubios.exe").Refused);
            KillAll("jeubios");
            after.Save(new Rule { Exe = "applibios.exe", Title = "Appli", MaskValue = 2 });
            new Engine(after, now).Tick();
            Equal(2UL, Mask(app));
        }

        private static void Test_refus_signale_et_jeu_lance_une_seule_fois()
        {
            Topology t = Topology.Detect();
            RuleStore s = Store("refus");
            string game = Copy("jeurefuse.exe");
            s.Save(new Rule { Exe = "jeurefuse.exe", Title = "Jeu", Protected = true, MaskValue = 1 });
            File.WriteAllText(s.LaunchFile("jeurefuse.exe"), RuleStore.LaunchScript(1, 99)); // fichier écrit pour un autre processeur
            LaunchLikeSteam(s, "jeurefuse.exe", "\"" + game + "\" --dormir 20");
            Equal(t.All, Mask(WaitFor("jeurefuse", 1)));
            Equal(1, Mine("jeurefuse").Count);
            Equal(true, s.LastLaunch("jeurefuse.exe").Refused);
            KillAll("jeurefuse");
        }

        // ---- Réglage automatique de Steam ----

        private const string Line = "\"C:\\D\\lancement\\cs2.cmd\" %command%";

        private static void Test_options_Steam_combinees_avec_celles_du_joueur()
        {
            const string file = "C:\\D\\lancement\\cs2.cmd";
            Equal(Line, LaunchOptions.Merge("", file));
            Equal(Line + " -novid +exec moi", LaunchOptions.Merge("-novid +exec moi", file));
            Equal(Line + " -novid", LaunchOptions.Merge("%command% -novid", file));
            Equal("outil.exe " + Line + " -novid", LaunchOptions.Merge("outil.exe %command% -novid", file));
            Equal(Line + " -novid", LaunchOptions.Merge("cmd /c start \"\" /affinity FFFC %command% -novid", file));
            Equal(Line, LaunchOptions.Merge("\"C:\\Ancien dossier\\lancement\\cs2.cmd\" %command%", file));
            Equal(null, LaunchOptions.Merge("cmd /c start \"\" /high %command%", file));
            foreach (string s in new[] { "", "-novid", "outil.exe %command% -novid" })
                Equal(LaunchOptions.Merge(s, file), LaunchOptions.Merge(LaunchOptions.Merge(s, file), file));
            Equal("-novid", LaunchOptions.Remove(Line + " -novid"));
            Equal("", LaunchOptions.Remove(Line));
        }

        private const string Config = "\"UserLocalConfigStore\"\n{\n\t\"friends\"\n\t{\n\t\t\"PersonaName\"\t\t\"Élo \\\"x\\\" {\"\n\t\t\"apps\"\t\t\"piège\"\n\t}\n\t\"Software\"\n\t{\n\t\t\"Valve\"\n\t\t{\n\t\t\t\"Steam\"\n\t\t\t{\n\t\t\t\t\"apps\"\n\t\t\t\t{\n"
            + "\t\t\t\t\t\"730\"\n\t\t\t\t\t{\n\t\t\t\t\t\t\"LastPlayed\"\t\t\"1\"\n\t\t\t\t\t\t\"LaunchOptions\"\t\t\"-novid\"\n\t\t\t\t\t}\n\t\t\t\t\t\"440\"\n\t\t\t\t\t{\n\t\t\t\t\t\t\"LaunchOptions\"\t\t\"\\\"C:\\\\a.exe\\\" %command%\"\n\t\t\t\t\t}\n\t\t\t\t}\n\t\t\t}\n\t\t}\n\t}\n}\n";

        private static void Test_fichier_Steam_modifie_uniquement_ou_il_faut()
        {
            var parsed = new SteamConfigText(Config);
            Equal("-novid", parsed.Get(730));
            Equal("\"C:\\a.exe\" %command%", parsed.Get(440));
            string updated = parsed.With(new Dictionary<int, string> { { 730, Line }, { 1808500, Line } });
            Equal(Line, new SteamConfigText(updated).Get(730));
            Equal(Line, new SteamConfigText(updated).Get(1808500));
            // Revenir à l'ancienne valeur redonne exactement le même fichier.
            Equal(Config, new SteamConfigText(parsed.With(new Dictionary<int, string> { { 730, Line } })).With(new Dictionary<int, string> { { 730, "-novid" } }));
            Throws<FormatException>(delegate { new SteamConfigText(Config.Substring(0, Config.Length - 4)); });
        }

        private static string FakeSteam(string name, params string[] configs)
        {
            string root = Path.Combine(work, name);
            for (int i = 0; i < configs.Length; i++)
            {
                Directory.CreateDirectory(Path.Combine(root, "userdata", "10" + i, "config"));
                File.WriteAllText(Account(root, i), configs[i]);
            }
            return root;
        }

        private static string Account(string root, int i) { return Path.Combine(root, "userdata", "10" + i, "config", "localconfig.vdf"); }

        private static void Test_Steam_regle_seulement_une_fois_ferme_puis_nettoye()
        {
            string root = FakeSteam("steam-auto", Config, Config.Replace("\"730\"", "\"10\""));
            string data = Path.Combine(work, "auto");
            RuleStore s = Store("auto");
            bool running = true;
            var link = new SteamLink(s, data, root, () => running, id => true);
            var rule = new Rule { Exe = "cs2.exe", Title = "Counter-Strike 2", Protected = true, MaskValue = 1, AppId = 730 };
            s.Save(rule);
            Equal(SteamLinkState.Waiting, link.StateOf(rule));
            Equal(false, link.Sync());
            Equal(Config, File.ReadAllText(Account(root, 0)));

            running = false;
            Equal(true, link.Sync());
            Equal(SteamLinkState.Ready, link.StateOf(rule));
            Equal(s.SteamLine("cs2.exe") + " -novid", new SteamConfigText(File.ReadAllText(Account(root, 0))).Get(730));
            Equal(false, new SteamConfigText(File.ReadAllText(Account(root, 1))).Has(730)); // compte sans ce jeu : intact
            Equal(Config, File.ReadAllText(Directory.GetFiles(Path.Combine(data, "sauvegarde-steam")).Single()));

            s.Save(new Rule { Exe = "cs2.exe", Title = "Counter-Strike 2", Protected = true, MaskValue = 2, AppId = 730 });
            Equal(false, link.HasWork); // changer les cœurs ne redemande rien à Steam

            s.Delete("cs2.exe");
            Equal(true, link.Sync());
            Equal(Config, File.ReadAllText(Account(root, 0)));
        }

        private static void Test_octets_de_Steam_gardes_meme_mal_encodes()
        {
            // Un caractère par octet, pour écrire et comparer des octets qu'UTF-8 ne sait pas lire.
            System.Text.Encoding bytes = System.Text.Encoding.GetEncoding(28591);
            Func<string, string> utf8 = text => bytes.GetString(System.Text.Encoding.UTF8.GetBytes(text));
            const string played = "\"LastPlayed\"\t\t\"1\"";
            string good = utf8(Config);
            int n = 0;
            foreach (string before in new[]
            {
                good.Replace(played, "\"Nom\"\t\t\"Zo\u00C3\""),             // lettre coupée au milieu
                good.Replace(played, "\"Nom\"\t\t\"Zo\u00E9 \u00FF\u0085\""), // vieux codage
                "\u00EF\u00BB\u00BF" + good,                                 // marque de début de fichier
                good.Replace("-novid", utf8("+name Voilà"))                  // le dernier octet de « à » ressemble à une espace
            })
            {
                string name = "steam-octets-" + n++, file = Account(FakeSteam(name, ""), 0);
                File.WriteAllBytes(file, bytes.GetBytes(before));
                RuleStore s = Store(name + "-donnees");
                var link = new SteamLink(s, s.DataDirectory, Path.Combine(work, name), () => false, id => true);
                s.Save(new Rule { Exe = "cs2.exe", Title = "Counter-Strike 2", Protected = true, MaskValue = 1, AppId = 730 });
                Equal(true, link.Sync());
                string options = new SteamConfigText(before).Get(730), line = utf8(s.SteamLine("cs2.exe")).Replace("\\", "\\\\").Replace("\"", "\\\"");
                Equal(before.Replace("\"" + options + "\"", "\"" + line + " " + options + "\""), bytes.GetString(File.ReadAllBytes(file)));
                s.Delete("cs2.exe");
                Equal(true, link.Sync());
                Equal(before, bytes.GetString(File.ReadAllBytes(file)));
            }

            // Les options du jeu elles-mêmes sont mal encodées : les réécrire les abîmerait, on ne touche à rien et on le dit.
            string damaged = good.Replace("-novid", "+name Zo\u00C3"), account = Account(FakeSteam("steam-options-abimees", ""), 0);
            File.WriteAllBytes(account, bytes.GetBytes(damaged));
            RuleStore store = Store("steam-options-abimees-donnees");
            var other = new SteamLink(store, store.DataDirectory, Path.Combine(work, "steam-options-abimees"), () => false, id => true);
            var rule = new Rule { Exe = "cs2.exe", Title = "Counter-Strike 2", Protected = true, MaskValue = 1, AppId = 730 };
            store.Save(rule);
            other.Sync();
            Equal(SteamLinkState.Manual, other.StateOf(rule)); Equal(damaged, bytes.GetString(File.ReadAllBytes(account)));
            // Ligne collée à la main devant ces options, puis règle supprimée : à effacer à la main aussi.
            damaged = damaged.Replace("+name Zo", utf8(store.SteamLine("cs2.exe")).Replace("\\", "\\\\").Replace("\"", "\\\"") + " +name Zo");
            File.WriteAllBytes(account, bytes.GetBytes(damaged));
            Equal(SteamLinkState.Ready, other.StateOf(rule));
            store.Delete("cs2.exe");
            other.Sync();
            Equal(730, other.Stuck.Single()); Equal(damaged, bytes.GetString(File.ReadAllBytes(account)));
        }

        private static void Test_reglages_de_Winlight_repris()
        {
            string former = Path.Combine(work, "Winlight"), data = Path.Combine(work, "repris");
            var rule = new Rule { Exe = "cs2.exe", Title = "Counter-Strike 2", Protected = true, MaskValue = 1, AppId = 730 };
            RuleStore old = Store("Winlight");
            old.Save(rule);
            string root = FakeSteam("steam-winlight", Config);
            Equal(true, new SteamLink(old, former, root, () => false, id => true).Sync());

            FormerName.ImportRules(former, data);
            RuleStore s = Store("repris");
            Equal(1UL, s.Get("cs2.exe").MaskValue);
            True(File.Exists(old.LaunchFile("cs2.exe")), "l'ancien fichier de lancement reste pour Steam");
            var link = new SteamLink(s, data, root, () => false, id => true);
            Equal(SteamLinkState.Waiting, link.StateOf(rule));
            Equal(true, link.Sync());
            Equal(s.SteamLine("cs2.exe") + " -novid", new SteamConfigText(File.ReadAllText(Account(root, 0))).Get(730));

            // Une fois repris, les règles de l'ancien nom ne reviennent plus.
            s.Delete("cs2.exe");
            FormerName.ImportRules(former, data);
            Equal(0, Store("repris").All().Count);

            // Règle supprimée avant que Steam ait été fermé : sa ligne d'origine s'en va aussi.
            root = FakeSteam("steam-winlight-2", Config);
            Equal(true, new SteamLink(old, former, root, () => false, id => true).Sync());
            Equal(true, new SteamLink(s, data, root, () => false, id => true).Sync());
            Equal(Config, File.ReadAllText(Account(root, 0)));
        }

        private static void Test_Steam_illisible_ou_verrouille_laisse_intact()
        {
            string broken = Config.Substring(0, Config.Length - 4);
            string root = FakeSteam("steam-casse", broken);
            RuleStore s = Store("casse");
            var rule = new Rule { Exe = "cs2.exe", Title = "Counter-Strike 2", Protected = true, MaskValue = 1, AppId = 730 };
            s.Save(rule);
            var link = new SteamLink(s, Path.Combine(work, "casse"), root, () => false, id => true);
            link.Sync();
            Equal(SteamLinkState.Failed, link.StateOf(rule)); True(link.LastError != null, "raison donnée");
            Equal(broken, File.ReadAllText(Account(root, 0)));

            root = FakeSteam("steam-verrou", Config);
            link = new SteamLink(s, Path.Combine(work, "casse"), root, () => false, id => true);
            True(link.HasWork, "travail prévu");
            File.SetAttributes(Account(root, 0), FileAttributes.ReadOnly);
            for (int i = 0; i < 3; i++) link.Sync();
            File.SetAttributes(Account(root, 0), FileAttributes.Normal);
            True(link.LastError != null || File.ReadAllText(Account(root, 0)) != Config, "erreur signalée ou réglage fait");
            True(Directory.GetFiles(Path.Combine(work, "casse", "sauvegarde-steam")).Length <= 1, "pas d'essais en boucle");
        }

        // ---- Erreurs ----

        /// <summary>Interdit ou permet à nouveau la lecture d'un fichier, comme le ferait un mauvais réglage de droits.</summary>
        private static void Deny(string path, bool deny)
        {
            FileSecurity rights = File.GetAccessControl(path);
            var rule = new FileSystemAccessRule(WindowsIdentity.GetCurrent().User, FileSystemRights.ReadData, AccessControlType.Deny);
            if (deny) rights.AddAccessRule(rule); else rights.RemoveAccessRule(rule);
            File.SetAccessControl(path, rights);
        }

        /// <summary>
        /// Rôle du vrai ProcessLight. Des fichiers signal le commandent : « .panne » provoque une erreur dans la fenêtre, « .grave » une erreur
        /// hors de portée, « .fenetre » agit sur la fenêtre (voir OnWindow), et le signal lui-même le ferme comme « Quitter ».
        /// Ses messages vont dans « .messages » au lieu de bloquer.
        /// </summary>
        private static int RunRealApp(string signal, string[] args)
        {
            Program.Tell = delegate(string text, bool retry) { File.AppendAllText(signal + ".messages", text + "\r\n"); return false; };
            new Thread(delegate()
            {
                for (bool broken = false; !File.Exists(signal); Thread.Sleep(50))
                {
                    if (File.Exists(signal + ".grave")) throw new InvalidOperationException("panne grave");
                    if (File.Exists(signal + ".fenetre"))
                    {
                        string order = ReadMoved(signal + ".fenetre"), answer = null;
                        Application.Current.Dispatcher.Invoke(new Action(delegate { answer = OnWindow(order); }));
                        File.Delete(signal + ".fenetre");
                        File.WriteAllText(signal + ".reponse.tmp", answer);
                        File.Move(signal + ".reponse.tmp", signal + ".reponse");
                    }
                    if (broken || !File.Exists(signal + ".panne")) continue;
                    broken = true;
                    Application.Current.Dispatcher.BeginInvoke(new Action(delegate { throw new InvalidOperationException("panne d'essai"); }));
                }
                Application.Current.Dispatcher.Invoke(new Action(Application.Current.Shutdown));
            }) { IsBackground = true }.Start();
            return Program.Main(args);
        }

        /// <summary>Dans le vrai ProcessLight : réduit, rétablit ou ferme sa fenêtre, puis dit où elle en est et si sa liste montre l'appli réglée.</summary>
        private static string OnWindow(string order)
        {
            Window window = Application.Current.Windows.Cast<Window>().FirstOrDefault(w => w.Title == "ProcessLight");
            if (window == null) return "aucune";
            if (order == "reduire") window.WindowState = WindowState.Minimized;
            if (order == "retablir") window.WindowState = WindowState.Normal;
            if (order == "fermer") window.Close();
            bool running = ((ListBox)window.FindName("List")).Items.Cast<Row>().Any(r => r.HasRule); // l'onglet « Ouverts » ne garde pas un programme fermé
            return (!window.IsVisible ? "fermée" : window.WindowState == WindowState.Minimized ? "réduite" : "ouverte") + ", " + (running ? "appli en marche" : "appli fermée");
        }

        /// <summary>Lit un fichier qui vient d'être renommé : Windows le garde parfois occupé un court instant.</summary>
        private static string ReadMoved(string path)
        {
            for (int i = 0; ; i++)
                try { return File.ReadAllText(path); }
                catch (IOException) { if (i == 40) throw; Thread.Sleep(50); }
        }

        private static string Ask(Process light, string signal, string order)
        {
            File.WriteAllText(signal + ".ordre", order);
            File.Move(signal + ".ordre", signal + ".fenetre");
            for (int i = 0; i < 200 && !File.Exists(signal + ".reponse"); i++) if (light.WaitForExit(50)) throw new Exception("ProcessLight s'est fermé tout seul, code 0x" + light.ExitCode.ToString("X8"));
            string answer = ReadMoved(signal + ".reponse");
            File.Delete(signal + ".reponse");
            return answer;
        }

        private static void WaitWindow(Process light, string signal, string wanted)
        {
            string seen = null;
            for (int i = 0; i < 100 && (seen = Ask(light, signal, "voir")) != wanted; i++) Thread.Sleep(50);
            Equal(wanted, seen);
        }

        /// <summary>Le vrai ProcessLight, sans fenêtre, sur les dossiers d'essai de ce test.</summary>
        private static Process RealApp(string data, string steam, out string signal)
        {
            signal = Path.Combine(work, "signal-" + Path.GetFileName(data));
            Process p = Spawn(self, "--appli \"" + signal + "\" --fond --donnees \"" + data + "\" --steam \"" + steam + "\" --maj http://127.0.0.1:9/");
            started.Add(p);
            return p;
        }

        private static void Quit(Process light, string signal)
        {
            File.WriteAllText(signal, "");
            True(light.WaitForExit(10000), "ProcessLight se ferme quand on le lui demande");
            Equal(0, light.ExitCode);
        }

        /// <summary>Attend que ce ProcessLight ait donné ces cœurs à l'appli ; échoue tout de suite s'il s'est fermé.</summary>
        private static void WaitMask(Process app, ulong mask, Process light)
        {
            for (int i = 0; i < 300 && Mask(app) != mask; i++)
            {
                if (light.WaitForExit(50)) throw new Exception("ProcessLight s'est fermé tout seul, code 0x" + light.ExitCode.ToString("X8"));
            }
            Equal(mask, Mask(app));
        }

        private static void Test_fichier_Steam_refuse_n_arrete_pas_ProcessLight()
        {
            string data = Path.Combine(work, "steam-refuse-donnees"), root = FakeSteam("steam-refuse", Config), stop;
            RuleStore s = Store("steam-refuse-donnees");
            s.Save(new Rule { Exe = "cs2.exe", Title = "Counter-Strike 2", Protected = true, MaskValue = 1, AppId = 730 });
            s.Save(new Rule { Exe = "applisurvie.exe", Title = "Appli", MaskValue = 3 });
            Deny(Account(root, 0), true);
            Process app = Fake("applisurvie.exe", "--dormir 60"), light = RealApp(data, root, out stop);
            for (int pass = 0; pass < 2; pass++)
            {
                // Réglée au premier passage, puis corrigée aux suivants : la surveillance continue.
                WaitMask(app, 3, light);
                app.ProcessorAffinity = new IntPtr((long)Topology.Detect().All);
            }
            WaitMask(app, 3, light);
            Quit(light, stop);
            Equal(false, File.Exists(Path.Combine(data, "journal.txt"))); // prévu, donc montré à l'écran, pas noté comme imprévu
        }

        private static void Test_erreur_imprevue_notee_sans_fermer_ProcessLight()
        {
            string data = Path.Combine(work, "imprevu-donnees"), journal = Path.Combine(data, "journal.txt"), signal;
            RuleStore s = Store("imprevu-donnees");
            s.Save(new Rule { Exe = "appliimprevu.exe", Title = "Appli", MaskValue = 3 });
            Process app = Fake("appliimprevu.exe", "--dormir 60"), light = RealApp(data, work, out signal);
            WaitMask(app, 3, light);
            File.WriteAllText(signal + ".panne", "");
            for (int i = 0; i < 100 && !File.Exists(journal); i++) Thread.Sleep(50);
            True(File.ReadAllText(journal).Contains("Erreur imprévue pendant l'affichage : panne d'essai"), "erreur notée");
            app.ProcessorAffinity = new IntPtr((long)Topology.Detect().All);
            WaitMask(app, 3, light); // la surveillance continue
            Equal(false, File.Exists(signal + ".messages"));

            // Une erreur qui l'oblige à se fermer : il dit pourquoi, au lieu de disparaître.
            File.WriteAllText(signal + ".grave", "");
            True(light.WaitForExit(10000), "fermé");
            Equal(1, light.ExitCode);
            True(File.ReadAllText(signal + ".messages").Contains("ProcessLight doit se fermer. Erreur imprévue pendant l'exécution : panne grave"), "raison donnée");
            True(File.ReadAllText(journal).Contains("panne grave"), "notée aussi");
        }

        private static void Test_fenetre_creee_a_sa_premiere_ouverture_et_au_repos_une_fois_reduite()
        {
            string data = Path.Combine(work, "fenetre-donnees"), signal;
            RuleStore s = Store("fenetre-donnees");
            s.Save(new Rule { Exe = "applifenetre.exe", Title = "Appli", MaskValue = 3 });
            Process app = Fake("applifenetre.exe", "--dormir 60"), light = RealApp(data, work, out signal);
            WaitMask(app, 3, light);
            Equal("aucune", Ask(light, signal, "voir")); // la surveillance n'a pas besoin d'elle

            using (EventWaitHandle wake = EventWaitHandle.OpenExisting(@"Local\ProcessLight.Ouvrir." + data.ToLowerInvariant().Replace('\\', '/'))) wake.Set(); // ProcessLight.exe ouvert une seconde fois
            WaitWindow(light, signal, "ouverte, appli en marche");

            // Réduite, elle ne se met plus à jour, mais les règles s'appliquent toujours.
            Equal("réduite, appli en marche", Ask(light, signal, "reduire"));
            app.ProcessorAffinity = new IntPtr((long)Topology.Detect().All);
            WaitMask(app, 3, light);
            app.Kill(); app.WaitForExit();
            Thread.Sleep(3500);
            Equal("réduite, appli en marche", Ask(light, signal, "voir"));
            Ask(light, signal, "retablir");
            WaitWindow(light, signal, "ouverte, appli fermée");

            Equal("fermée, appli fermée", Ask(light, signal, "fermer"));
            app = Fake("applifenetre.exe", "--dormir 60");
            WaitMask(app, 3, light);
            Equal("fermée, appli fermée", Ask(light, signal, "voir"));
            Quit(light, signal);
        }

        private static void Test_regles_interdites_au_demarrage_ProcessLight_dit_pourquoi()
        {
            string data = Path.Combine(work, "interdites-donnees"), signal;
            Store("interdites-donnees").Save(new Rule { Exe = "appli.exe", Title = "Appli", MaskValue = 3 });
            string rules = Path.Combine(data, "regles.json"), before = File.ReadAllText(rules);
            Deny(rules, true);
            Process light = RealApp(data, work, out signal);
            True(light.WaitForExit(15000), "ProcessLight ne tourne pas sans règles");
            Equal(1, light.ExitCode);
            True(File.ReadAllText(signal + ".messages").StartsWith("ProcessLight ne peut pas démarrer sans vos règles"), "raison donnée");
            Deny(rules, false);
            Equal(before, File.ReadAllText(rules)); // rien d'écrasé
        }

        private static void Test_un_passage_rate_n_arrete_pas_la_surveillance()
        {
            Topology t = Topology.Detect();
            RuleStore s = Store("passage");
            s.Save(new Rule { Exe = "applipassage.exe", Title = "Appli", MaskValue = 3 });
            s.Save(new Rule { Exe = "cs2.exe", Title = "Counter-Strike 2", Protected = true, MaskValue = 1, AppId = 730 });
            Process app = Fake("applipassage.exe", "--dormir 30");
            bool broken = true;
            var link = new SteamLink(s, s.DataDirectory, FakeSteam("steam-passage", Config), delegate { if (broken) throw new InvalidOperationException("imprévu"); return false; }, id => true);
            Watch watch = Watching(s, new Engine(s, t), link, t);

            List<ProgramEntry> programs = watch.Pass(false);
            Equal(3UL, Mask(app)); // Steam a échoué, les applis sont quand même réglées
            True(programs.Any(p => p.Exe == "applipassage.exe"), "programmes lus");
            Alert error = watch.News.Single();
            True(error.Text.StartsWith("Erreur imprévue pendant le réglage de Steam : imprévu"), error.Text);
            True(File.ReadAllText(watch.Journal.File).Contains("InvalidOperationException"), "détail dans le journal");

            watch.Pass(false);
            Equal(0, watch.News.Count); Equal(2, watch.Journal.Entries.Single().Count); // la même erreur ne prévient qu'une fois
            Equal(1, watch.Current.Count);
            broken = false;
            watch.Journal.Clear();
            watch.Pass(false);
            Equal(SteamLinkState.Ready, link.StateOf(s.Get("cs2.exe"))); Equal(0, watch.Current.Count);
        }

        private static void Test_journal_limite_et_sans_echec()
        {
            string folder = Path.Combine(work, "journal");
            var journal = new Journal(folder);
            Equal(false, Directory.Exists(folder)); // rien à noter, rien d'écrit
            for (int i = 0; i < 100; i++) journal.Add("un essai", new InvalidOperationException("erreur " + i)); // même endroit, même type : une seule erreur
            Equal(1, journal.Entries.Count); Equal(100, journal.Entries[0].Count); Equal("Erreur imprévue pendant un essai : erreur 99", journal.Entries[0].Text);
            True(File.ReadAllText(journal.File).Length < 2000, "les répétitions ne remplissent pas le fichier");

            for (int i = 0; i < 120; i++) journal.Add("l'essai " + i, new InvalidOperationException(new string('é', 3000)));
            True(new FileInfo(journal.File).Length <= Journal.MaxBytes, "taille limitée");
            string text = File.ReadAllText(journal.File);
            True(text.Contains("l'essai 119 ") && !text.Contains("l'essai 0 "), "les plus récentes sont gardées");
            True(Regex.IsMatch(text, @"^\d\d/\d\d/\d{4} "), "commence par une erreur entière");
            True(journal.Entries.Count <= 20, "mémoire limitée");

            // Impossible d'écrire : l'erreur reste à l'écran, et le problème du journal s'y ajoute.
            Deny(journal.File, true);
            journal.Add("la suite", new InvalidOperationException("après"));
            True(journal.WriteError != null, "échec d'écriture signalé"); Equal("Erreur imprévue pendant la suite : après", journal.Entries.Last().Text);
            Deny(journal.File, false);
        }

        private static void Test_fichier_Steam_refuse_puis_rendu()
        {
            string root = FakeSteam("steam-rendu", Config);
            RuleStore s = Store("steam-rendu-donnees");
            var rule = new Rule { Exe = "cs2.exe", Title = "Counter-Strike 2", Protected = true, MaskValue = 1, AppId = 730 };
            Deny(Account(root, 0), true);
            var link = new SteamLink(s, s.DataDirectory, root, () => false, id => true);
            Equal(false, link.HasWork); Equal(null, link.LastError); // aucune règle Steam : ses fichiers ne sont même pas lus
            s.Save(rule);
            Equal(false, link.Sync());
            Equal(SteamLinkState.Failed, link.StateOf(rule));
            True(link.LastError.Contains("localconfig.vdf"), "raison : " + link.LastError);
            Proof proof = Proof.Of(rule, new ProgramEntry { Exe = "cs2.exe" }, null, null, link.StateOf(rule), Topology.Detect());
            Equal(Verdict.Problem, proof.Verdict); Equal("Bloqué", proof.Word);

            // Droits rendus : la date du fichier n'a pas changé, mais ProcessLight réessaie tout seul.
            Deny(Account(root, 0), false);
            for (int i = 0; i < 60 && !link.Sync(); i++) Thread.Sleep(100);
            Equal(SteamLinkState.Ready, link.StateOf(rule)); Equal(null, link.LastError);

            // Lisible, mais Windows refuse de l'écrire.
            s.Delete("cs2.exe");
            File.SetAttributes(Account(root, 0), FileAttributes.ReadOnly);
            Equal(false, link.Sync()); True(link.LastError != null && link.HasWork, "refus d'écriture signalé");
            File.SetAttributes(Account(root, 0), FileAttributes.Normal);
        }

        private static void Test_regle_refusee_par_le_disque_ne_change_rien()
        {
            RuleStore s = Store("tout-ou-rien");
            s.Save(new Rule { Exe = "cs2.exe", Title = "Counter-Strike 2", Protected = true, MaskValue = 1, AppId = 730 });
            string script = File.ReadAllText(s.LaunchFile("cs2.exe")), rules = Path.Combine(s.DataDirectory, "regles.json");
            File.SetAttributes(rules, FileAttributes.ReadOnly);
            Throws<UnauthorizedAccessException>(() => s.Save(new Rule { Exe = "cs2.exe", Title = "Counter-Strike 2", Protected = true, MaskValue = 2, AppId = 730 }));
            Throws<UnauthorizedAccessException>(() => s.Delete("cs2.exe"));
            Throws<UnauthorizedAccessException>(() => s.Save(new Rule { Exe = "autre.exe", Title = "Autre", MaskValue = 2 }));
            Equal(1UL, s.Get("cs2.exe").MaskValue); Equal(1, s.All().Count); Equal(script, File.ReadAllText(s.LaunchFile("cs2.exe")));
            File.SetAttributes(rules, FileAttributes.Normal);

            // Au démarrage, un fichier de lancement refusé n'empêche rien : il est signalé, puis réécrit dès que possible.
            File.WriteAllText(s.LaunchFile("cs2.exe"), "vieux");
            File.SetAttributes(s.LaunchFile("cs2.exe"), FileAttributes.ReadOnly);
            s = Store("tout-ou-rien");
            Equal("cs2.exe", s.LaunchErrors.Single().Key);
            File.SetAttributes(s.LaunchFile("cs2.exe"), FileAttributes.Normal);
            s.RetryLaunchFiles();
            Equal(0, s.LaunchErrors.Count); Equal(script, File.ReadAllText(s.LaunchFile("cs2.exe")));
        }

        private static void Test_fichiers_prives_interdits_rien_d_ecrase()
        {
            // Cœurs d'origine : illisibles au démarrage, retrouvés dès que le fichier se rouvre.
            string folder = Path.Combine(work, "prives");
            Directory.CreateDirectory(folder);
            var a = new ProcInfo { Pid = 4, CreateTime = 10, Name = "a.exe" };
            var b = new ProcInfo { Pid = 8, CreateTime = 20, Name = "b.exe" };
            var notes = new Originals(folder);
            notes.Add(a, 0xF0, 3); notes.Save();
            string file = Path.Combine(folder, "coeurs-origine.json");
            Deny(file, true);
            notes = new Originals(folder);
            True(notes.LastError != null && notes.Of(a) == null, "refus signalé");
            notes.Add(b, 0xF, 3); notes.Add(a, 0, 3); notes.Save();
            Deny(file, false);
            notes.Save();
            Equal(null, notes.LastError);
            Equal(0xF0UL, new Originals(folder).Of(a).OriginalMask); Equal(0xFUL, new Originals(folder).Of(b).OriginalMask);

            // Threads courts : la valeur d'origine n'est jamais remplacée par la valeur en cours.
            var power = new FakePower();
            Short("prives", power).Apply(0);
            file = Path.Combine(folder, "threads-courts.json");
            Deny(file, true);
            ShortThreads s = Short("prives", power);
            Equal("Illisible", Proof.OfShortThreads(s).Word); Equal(false, s.CanRestore);
            Throws<UnauthorizedAccessException>(() => s.Apply(1));
            Equal("0 0", string.Join(" ", power.Plans[FakePower.Balanced]));
            Deny(file, false);
            s.Apply(1); s.Restore();
            Equal("5 4", string.Join(" ", power.Plans[FakePower.Balanced]));

            power.Refusal = "Accès refusé"; // Windows connaît le réglage mais ne le donne pas : ce n'est pas « Absent »
            Equal("Illisible", Proof.OfShortThreads(s).Word); Equal("Accès refusé", Proof.OfShortThreads(s).Next);
        }

        private static void Test_problemes_visibles_dans_les_reglages()
        {
            Topology t = X3D();
            RuleStore store = new RuleStore(Path.Combine(work, "problemes"), t);
            var rule = new Rule { Exe = "cs2.exe", Title = "Counter-Strike 2", Protected = true, MaskValue = 1, AppId = 730 };
            store.Save(rule);
            string root = FakeSteam("steam-problemes", Config);
            Deny(Account(root, 0), true);
            var link = new SteamLink(store, store.DataDirectory, root, () => false, id => true);
            Watch watch = Watching(store, new Engine(store, t), link, t);
            MainWindow ui = Ui(watch, Short("problemes", new FakePower()));
            Func<List<string>> shown = () => ((IEnumerable<string>)Part<ItemsControl>(ui, "ProblemList").ItemsSource).ToList();
            var none = new List<ProgramEntry>();
            link.Sync();
            ui.Update(none);
            Equal(Visibility.Visible, Part<FrameworkElement>(ui, "SettingsAlert").Visibility); Equal(Visibility.Visible, Part<FrameworkElement>(ui, "ProblemCard").Visibility);
            True(shown().Single().StartsWith("ProcessLight n'arrive pas à régler Steam : "), shown().Single());
            Equal(Visibility.Collapsed, Part<FrameworkElement>(ui, "JournalPane").Visibility); // rien d'imprévu, donc rien dans le journal

            // La page du jeu dit la même chose, et donne la marche à suivre.
            Part<RadioButton>(ui, "TabRules").IsChecked = true;
            ui.Select("cs2.exe");
            Equal("Bloqué", Part<TextBlock>(ui, "ProofWord").Text); Equal(Visibility.Visible, Part<FrameworkElement>(ui, "ManualPane").Visibility);
            True(Part<TextBlock>(ui, "SteamState").Text.Contains(link.LastError), "raison affichée");

            watch.Journal.Add("un essai", new InvalidOperationException("panne"));
            ui.Update(null); // lecture des programmes ratée : l'écran garde les derniers connus
            Equal(2, shown().Count); Equal(Visibility.Visible, Part<FrameworkElement>(ui, "JournalPane").Visibility);
            Press(Part<Button>(ui, "JournalSeen"));
            Equal(1, shown().Count); // vu, l'imprévu s'en va ; ce qui ne marche toujours pas reste
            Deny(Account(root, 0), false);
            for (int i = 0; i < 60 && !link.Sync(); i++) Thread.Sleep(100);
            ui.Update(none);
            Equal(Visibility.Collapsed, Part<FrameworkElement>(ui, "SettingsAlert").Visibility); Equal(Visibility.Collapsed, Part<FrameworkElement>(ui, "ProblemCard").Visibility);
            ui.Window.Close();
        }

        private static void Test_demarrage_avec_Windows_refuse_ou_repris()
        {
            string path = RunKey + "\\demarrage";
            var startup = new AutoStart("ProcessLight", "\"essai.exe\" --fond", path);
            var trial = new AutoStart("ProcessLight.essai", "\"essai.exe\" --fond \"--donnees\" \"x\"", path);
            Equal(false, startup.Enabled);
            using (RegistryKey key = Registry.CurrentUser.CreateSubKey(path)) key.SetValue("Winlight", "vieux");
            startup.TakeOver("Winlight");
            Equal(true, startup.Enabled); Equal(false, trial.Enabled);
            trial.Enabled = true; trial.Enabled = false;
            Equal(true, startup.Enabled); // une copie d'essai ne touche pas à l'inscription habituelle
            using (RegistryKey key = Registry.CurrentUser.OpenSubKey(path)) Equal("ProcessLight", string.Join(",", key.GetValueNames()));

            // Refusé par Windows : l'interrupteur montre ce qui est vraiment en place, et la raison.
            Topology t = X3D();
            RuleStore store = new RuleStore(Path.Combine(work, "demarrage"), t);
            MainWindow ui = Ui(Watching(store, new Engine(store, t), new SteamLink(store, work, null, () => false, id => false), t), Short("demarrage", new FakePower()));
            CheckBox toggle = Part<CheckBox>(ui, "AutoStart");
            Action<bool> refuse = delegate(bool deny)
            {
                var rule = new RegistryAccessRule(WindowsIdentity.GetCurrent().User, RegistryRights.SetValue, AccessControlType.Deny);
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(path, RegistryKeyPermissionCheck.ReadWriteSubTree, RegistryRights.ChangePermissions | RegistryRights.ReadPermissions))
                {
                    RegistrySecurity rights = key.GetAccessControl();
                    if (deny) rights.AddAccessRule(rule); else rights.RemoveAccessRule(rule);
                    key.SetAccessControl(rights);
                }
            };
            refuse(true);
            toggle.IsChecked = false;
            Equal(true, toggle.IsChecked == true); Equal(Visibility.Visible, Part<TextBlock>(ui, "AutoStartProblem").Visibility);
            refuse(false);
            toggle.IsChecked = false;
            Equal(false, toggle.IsChecked == true); Equal(Visibility.Collapsed, Part<TextBlock>(ui, "AutoStartProblem").Visibility); Equal(false, startup.Enabled);
            ui.Window.Close();
        }

        // ---- Alertes ----

        private static void Test_alerte_une_seule_fois_par_probleme()
        {
            Directory.CreateDirectory(Path.Combine(work, "alertes"));
            var alerts = new Alerts(Path.Combine(work, "alertes"));
            DateTime start = new DateTime(2026, 1, 1);
            var state = new List<Alert> { new Alert { Key = "sujet|souci" } };
            var none = new List<Alert>();
            var unknown = new string[0];
            Func<double, List<Alert>, int> look = (seconds, now) => alerts.Look(now, unknown, start.AddSeconds(seconds)).Count;
            Equal(0, look(0, state)); Equal(0, look(3, none)); // passager : pas annoncé
            Equal(0, look(10, state)); Equal(1, look(16, state));
            for (int i = 0; i < 50; i++) Equal(0, look(20 + i * 3, state)); // il dure : pas répété
            Equal(0, look(200, none)); Equal(0, look(210, state)); Equal(0, look(220, state)); // il va et vient : le même
            unknown = new[] { "sujet|" };
            Equal(0, look(300, none)); Equal(0, look(3000, none)); // programme fermé : rien ne dit que c'est réglé
            unknown = new string[0];
            Equal(0, look(3010, state)); Equal(0, look(3020, state));
            alerts = new Alerts(Path.Combine(work, "alertes"));
            Equal(0, look(3030, state)); Equal(0, look(3040, state)); // ProcessLight relancé : déjà annoncé
            Equal(0, look(3050, none)); Equal(0, look(3050 + Alerts.Settled.TotalSeconds, none));
            Equal(0, look(3500, state)); Equal(1, look(3506, state)); // réglé, puis revenu : nouveau
            Equal(1, look(3507, new List<Alert> { new Alert { Key = "erreur|x", Certain = true } })); // déjà arrivé : annoncé tout de suite

            // Windows refuse les textes trop longs pour l'icône.
            var many = Enumerable.Range(0, 12).Select(i => new Alert { Title = "Programme " + i, Text = new string('x', 100) }).ToList();
            Equal("ProcessLight : 12 problèmes", Tray.Hint(many)); Equal("ProcessLight", Tray.Hint(none));
            True(Tray.BalloonTitle(many).Length <= 63 && Tray.BalloonText(many).Length <= 255, "textes assez courts");

            // Le point rouge, à toutes les tailles que Windows peut demander : seul un coin de l'icône change.
            foreach (int size in new[] { 16, 20, 24, 28, 32, 40, 48 })
                using (System.Drawing.Icon plain = Tray.Draw(size, false), dotted = Tray.Draw(size, true))
                using (System.Drawing.Bitmap a = plain.ToBitmap(), b = dotted.ToBitmap())
                {
                    int w = a.Width;
                    Equal(System.Drawing.Color.FromArgb(28, 31, 37).ToArgb(), a.GetPixel(w * 7 / 8, w / 8 + 1).ToArgb());
                    Equal(System.Drawing.Color.FromArgb(0xFF, 0x4D, 0x3A).ToArgb(), b.GetPixel(w * 11 / 16, w * 5 / 16).ToArgb());
                    Equal(a.GetPixel(w / 4, w / 2).ToArgb(), b.GetPixel(w / 4, w / 2).ToArgb()); Equal(a.GetPixel(w * 3 / 4, w * 11 / 16).ToArgb(), b.GetPixel(w * 3 / 4, w * 11 / 16).ToArgb());
                }
        }

        private static void Test_regle_suspendue_signalee_fenetre_fermee()
        {
            Topology t = Topology.Detect();
            RuleStore s = Store("alerte-steam");
            s.Save(new Rule { Exe = "cs2.exe", Title = "Counter-Strike 2", Protected = true, MaskValue = 1, AppId = 730 });
            s.Import(new[] { new Rule { Exe = "RustClient.exe", Title = "Rust", Protected = true, MaskValue = 1, AppId = 252490, Threads = 999 } });
            var link = new SteamLink(s, s.DataDirectory, FakeSteam("steam-alerte", Config), () => false, id => true);
            link.Sync();
            Equal(false, s.NeedsWatching); Equal(false, link.HasWork); // le cas où la boucle ne faisait rien
            DateTime now = new DateTime(2026, 1, 1);
            Watch watch = Watching(s, new Engine(s, t), link, t, () => now);

            Equal(null, watch.Pass(false)); // toujours sans lire la liste des programmes
            Alert alert = watch.Current.Single();
            Equal("RustClient.exe", alert.Exe); Equal("Rust : Suspendue", alert.Title);
            Equal("Règle faite pour 999 threads, il y en a " + Environment.ProcessorCount + ". Vérifiez les cœurs et enregistrez à nouveau.", alert.Text);
            int told = watch.News.Count;
            for (int i = 0; i < 30; i++) { now = now.AddSeconds(3); watch.Pass(false); told += watch.News.Count; }
            Equal(1, told); // une seule notification, l'icône garde son point rouge
            Equal(1, watch.Current.Count);

            // Relancé : déjà annoncée. Lancement refusé noté par le fichier .cmd : un autre problème, donc une autre notification.
            watch = Watching(s, new Engine(s, t), link, t, () => now);
            File.WriteAllText(Path.ChangeExtension(s.LaunchFile("cs2.exe"), ".refus"), "1");
            var titles = new List<string>();
            for (int i = 0; i < 5; i++) { now = now.AddSeconds(3); watch.Pass(false); titles.AddRange(watch.News.Select(a => a.Title)); }
            Equal("Counter-Strike 2 : Refusé", titles.Single());

            // Enregistrée à nouveau : plus rien à signaler.
            s.Save(new Rule { Exe = "RustClient.exe", Title = "Rust", Protected = true, MaskValue = 1, AppId = 252490 });
            s.Delete("cs2.exe");
            watch.Pass(false);
            Equal(0, watch.Current.Count);
        }

        private static void Test_appli_refusee_annoncee_une_fois_meme_rouverte()
        {
            Topology t = Topology.Detect();
            RuleStore s = Store("alerte-appli");
            s.Save(new Rule { Exe = "applialerte.exe", Title = "Appli", MaskValue = 3 });
            DateTime now = new DateTime(2026, 1, 1);
            Watch watch = Watching(s, new Engine(s, t), new SteamLink(s, s.DataDirectory, null, () => false, id => false), t, () => now);
            Func<int, int> pass = delegate(int minutes)
            {
                int told = 0;
                for (int i = 0; i < 3; i++) { now = now.AddMinutes(minutes).AddSeconds(3); watch.Pass(false); told += watch.News.Count; }
                return told;
            };
            Process app = Fake("applialerte.exe", "--dormir 30");
            Refuse(app, true);
            Equal(1, pass(0)); Equal("Appli : Refusé", watch.Current.Single().Title);
            app.Kill(); app.WaitForExit(2000);
            Equal(0, pass(10)); Equal(0, watch.Current.Count); // fermée : plus de point rouge, mais rien ne prouve que c'est réglé
            app = Fake("applialerte.exe", "--dormir 30");
            Refuse(app, true);
            Equal(0, pass(0)); Equal(1, watch.Current.Count); // rouverte : le même problème, déjà annoncé
            app.Kill(); app.WaitForExit(2000);
            app = Fake("applialerte.exe", "--dormir 30");
            Equal(0, pass(2)); Equal(3UL, Mask(app)); // ses cœurs sont les bons depuis plusieurs minutes : réglé
            app.Kill(); app.WaitForExit(2000);
            app = Fake("applialerte.exe", "--dormir 30");
            Refuse(app, true);
            Equal(1, pass(0)); // cette fois, c'est nouveau
        }

        private static void Test_regle_en_echec_visible_dans_la_liste()
        {
            Topology t = X3D();
            var s = new RuleStore(Path.Combine(work, "echecs"), t);
            Action<string, bool, string> rule = (exe, game, launcher) => s.Save(new Rule { Exe = exe, Title = exe, Protected = game, MaskValue = 3, Launcher = launcher, AppId = game && launcher == null ? 730 : 0 });
            rule("refusee.exe", false, null); rule("differente.exe", false, null); rule("identique.exe", false, null); rule("fermee.exe", false, null);
            rule("cs2.exe", true, null); rule("jeuriot.exe", true, "riot");
            s.Import(new[] { new Rule { Exe = "suspendue.exe", Title = "suspendue.exe", MaskValue = 3, Threads = 12 } });
            Func<string, ApplyResult, ulong, ProgramEntry> open = (exe, result, mask) => new ProgramEntry { Exe = exe, Title = exe, Count = 1, HasWindow = true, Applied = result, Masks = new List<ulong> { mask }, ReadAt = DateTime.Now };
            var programs = new List<ProgramEntry> { open("refusee.exe", ApplyResult.Denied, 0xFFFF), open("differente.exe", ApplyResult.Overridden, 0xFFFF), open("identique.exe", ApplyResult.Applied, 3), new ProgramEntry { Exe = "sansregle.exe", Title = "sansregle.exe", Count = 1, HasWindow = true } };
            var link = new SteamLink(s, s.DataDirectory, FakeSteam("steam-echecs", Config), () => true, id => true);
            MainWindow ui = Ui(Watching(s, new Engine(s, t), link, t), Short("echecs", new FakePower()));
            Func<Dictionary<string, Row>> rows = () => Part<ListBox>(ui, "List").Items.Cast<Row>().ToDictionary(r => r.Exe);
            Part<RadioButton>(ui, "TabRules").IsChecked = true;
            ui.Update(programs);

            var expected = new Dictionary<string, string> { { "refusee.exe", "Refusé" }, { "differente.exe", "Différent" }, { "suspendue.exe", "Suspendue" }, { "jeuriot.exe", "Sans effet" }, { "identique.exe", null }, { "fermee.exe", null }, { "cs2.exe", null } };
            Equal(expected.Count, rows().Count);
            foreach (var e in expected)
            {
                Row row = rows()[e.Key];
                Equal(e.Value, row.Problem); Equal(e.Value != null, row.Failing);
                Equal(e.Value == null ? e.Key : e.Key + ", " + e.Value, row.Spoken); // dit aussi par un lecteur d'écran
                ui.Select(e.Key);
                string word = Part<TextBlock>(ui, "ProofWord").Text;
                if (e.Value != null) Equal(e.Value, word); else True(word == "Identique" || word == "En attente", word); // la page du programme dit la même chose
            }

            // Une règle en échec absente de la liste affichée se voit quand même, depuis n'importe quelle page.
            Part<RadioButton>(ui, "TabOpen").IsChecked = true;
            Equal("differente.exe identique.exe refusee.exe sansregle.exe", string.Join(" ", rows().Keys.OrderBy(k => k)));
            Equal(false, rows()["sansregle.exe"].Failing);
            Equal(Visibility.Visible, Part<FrameworkElement>(ui, "RulesAlert").Visibility); Equal(Visibility.Visible, Part<FrameworkElement>(ui, "CoresAlert").Visibility);

            // Un clic sur la notification mène à la règle.
            Part<RadioButton>(ui, "NavSettings").IsChecked = true;
            Part<TextBox>(ui, "Search").Text = "introuvable";
            ui.Open(new Alert { Exe = "suspendue.exe" });
            Equal(Visibility.Visible, Part<Grid>(ui, "CoresPage").Visibility); Equal("Suspendue", Part<TextBlock>(ui, "ProofWord").Text);
            Equal("suspendue.exe", ((Row)Part<ListBox>(ui, "List").SelectedItem).Exe);
            ui.Open(new Alert());
            Equal(Visibility.Visible, Part<FrameworkElement>(ui, "SettingsPane").Visibility);

            foreach (var e in expected.Where(e => e.Value != null)) s.Delete(e.Key);
            ui.Update(programs);
            Equal(Visibility.Collapsed, Part<FrameworkElement>(ui, "RulesAlert").Visibility); Equal(Visibility.Collapsed, Part<FrameworkElement>(ui, "CoresAlert").Visibility);
            ui.Window.Close();
        }

        /// <summary>Contrôle en mémoire sur une vraie configuration : lecture seule, rien d'affiché de son contenu.</summary>
        private static int CheckRealConfig(string path)
        {
            string text = File.ReadAllText(path);
            var parsed = new SteamConfigText(text);
            int known = parsed.AppIds.First();
            string added = parsed.With(new Dictionary<int, string> { { known, Line }, { 999999999, Line } });
            string[] before = text.Split('\n'), after = added.Split('\n');
            var remaining = new HashSet<string>(before);
            Console.WriteLine(parsed.AppIds.Count() + " jeux lus, " + (after.Length - before.Length) + " lignes ajoutees, lignes d'origine perdues : " + before.Count(l => !after.Contains(l)));
            Console.WriteLine("relecture : " + (new SteamConfigText(added).Get(known) == Line && new SteamConfigText(added).Get(999999999) == Line));
            return 0;
        }

        // ---- Moteur sur de vrais processus ----

        private static void Test_moteur_applique_aux_applis_et_jamais_au_jeu()
        {
            Topology t = Topology.Detect();
            RuleStore s = Store("moteur");
            var engine = new Engine(s, t);
            Process app = Fake("monappli.exe", "--dormir 20"), game = Fake("cs2.exe", "--dormir 20");
            s.Save(new Rule { Exe = "monappli.exe", Title = "Mon appli", MaskValue = t.WithoutCore0 });
            s.Save(new Rule { Exe = "cs2.exe", Title = "Counter-Strike 2", Protected = true, MaskValue = t.WithoutCore0 });

            List<ProgramEntry> seen = engine.Tick();
            Equal(ApplyResult.Applied, seen.Single(e => e.Exe == "monappli.exe").Applied.Value);
            Equal(Kind.Protected, seen.Single(e => e.Exe == "cs2.exe").Kind);
            True(!seen.Single(e => e.Exe == "cs2.exe").Applied.HasValue, "rien tenté sur le jeu");
            Equal(t.WithoutCore0, Mask(app));
            Equal(t.All, Mask(game));

            Process second = Fake("monappli.exe", "--dormir 20");
            engine.Tick();
            Equal(t.WithoutCore0, Mask(second));

            s.Delete("monappli.exe");
            engine.Tick();
            Equal(t.All, Mask(app));
            Equal(t.All, Mask(second));
        }

        // ---- Cœurs d'origine ----

        /// <summary>ProcessLight fermé puis rouvert, ou mis à jour : tout est relu depuis le disque.</summary>
        private static Engine Reopen(string name, out RuleStore s) { s = Store(name); return new Engine(s, Topology.Detect()); }

        private static void Test_coeurs_d_origine_rendus_meme_apres_un_redemarrage()
        {
            Topology t = Topology.Detect();
            RuleStore s;
            Engine engine = Reopen("origine", out s);
            Process whole = Fake("applientiere.exe", "--dormir 30"), partial = Fake("applipartielle.exe", "--dormir 30");
            partial.ProcessorAffinity = new IntPtr((long)t.WithoutSmt); // réglée par l'utilisateur avant ProcessLight
            foreach (string exe in new[] { "applientiere.exe", "applipartielle.exe" }) s.Save(new Rule { Exe = exe, Title = exe, MaskValue = 3 });
            engine.Tick();
            Equal(3UL, Mask(whole)); Equal(3UL, Mask(partial));

            Reopen("origine", out s).Tick();
            engine = Reopen("origine", out s); // deux fois de suite, et les cœurs demandés changent entre-temps
            foreach (string exe in new[] { "applientiere.exe", "applipartielle.exe" }) s.Save(new Rule { Exe = exe, Title = exe, MaskValue = 0xC });
            engine.Tick();
            Equal(0xCUL, Mask(whole)); Equal(0xCUL, Mask(partial));

            engine = Reopen("origine", out s);
            engine.Tick();
            foreach (string exe in new[] { "applientiere.exe", "applipartielle.exe" }) s.Delete(exe);
            engine.Tick();
            Equal(t.All, Mask(whole)); Equal(t.WithoutSmt, Mask(partial));
        }

        private static void Test_coeurs_d_origine_inconnus_tous_rendus()
        {
            // Appli réglée par une version qui ne notait rien : elle a déjà les cœurs de sa règle.
            Topology t = Topology.Detect();
            RuleStore s = Store("origine-inconnue");
            s.Save(new Rule { Exe = "applidavant.exe", Title = "Appli", MaskValue = 3 });
            Process app = Fake("applidavant.exe", "--dormir 20");
            app.ProcessorAffinity = new IntPtr(3);
            Engine engine = Reopen("origine-inconnue", out s);
            engine.Tick();
            s.Save(new Rule { Exe = "applidavant.exe", Title = "Appli", MaskValue = 0xC }); // l'origine reste inconnue après un changement
            engine.Tick();
            engine = Reopen("origine-inconnue", out s);
            s.Delete("applidavant.exe");
            engine.Tick();
            Equal(t.All, Mask(app));

            // Notes abîmées : mises de côté, et tous les cœurs reviennent.
            s.Save(new Rule { Exe = "applidavant.exe", Title = "Appli", MaskValue = 3 });
            engine.Tick();
            File.WriteAllText(Path.Combine(work, @"origine-inconnue\coeurs-origine.json"), "[{\"Pid\":");
            engine = Reopen("origine-inconnue", out s);
            True(File.Exists(engine.OriginalsAside), "notes abîmées mises de côté");
            engine.Tick();
            s.Delete("applidavant.exe");
            engine.Tick();
            Equal(t.All, Mask(app));
        }

        private static void Test_coeurs_d_origine_choisis_a_la_main_avant_la_regle()
        {
            RuleStore s;
            Engine engine = Reopen("origine-main", out s);
            Process app = Fake("applimain.exe", "--dormir 20");
            app.ProcessorAffinity = new IntPtr(3);
            engine.Tick();
            s.Save(new Rule { Exe = "applimain.exe", Title = "Appli", MaskValue = 3 }); // la règle demande justement les mêmes
            engine.Tick();
            engine = Reopen("origine-main", out s);
            s.Delete("applimain.exe");
            engine.Tick(); // plus de règle dès le premier passage : la note suffit
            Equal(3UL, Mask(app));
            Equal(false, engine.HasOriginals);
        }

        /// <summary>Un logiciel connu né d'un launcher est classé « jeu protégé » dès que sa règle disparaît : il doit être rendu avant.</summary>
        private static void Test_coeurs_d_origine_quand_le_classement_change()
        {
            Topology t = Topology.Detect();
            LauncherFamily family = FreeFamily();
            RuleStore s;
            Engine engine = Reopen("origine-classement", out s);
            string signal = Path.Combine(work, "signal-k-");
            Process launcher = Fake(family.Exes[0].TrimEnd('*') + ".exe", "--lancer-quand \"" + signal + "\" \"" + Copy("wallpaper32.exe") + "\" 20");
            File.WriteAllText(signal + 1, "");
            Process tool = WaitFor("wallpaper32", 1);
            Func<Kind> kind = () => engine.Tick().Single(e => e.Exe == "wallpaper32.exe").Kind;
            Equal(Kind.Protected, kind());
            s.Save(new Rule { Exe = "wallpaper32.exe", Title = "Outil", MaskValue = 3 });
            Equal(Kind.Normal, kind()); Equal(3UL, Mask(tool));
            s.Delete("wallpaper32.exe");
            Equal(Kind.Protected, kind()); Equal(t.All, Mask(tool));

            // L'utilisateur corrige : c'est bien un jeu. ProcessLight ne l'ouvre plus, ni maintenant ni à la suppression.
            s.Save(new Rule { Exe = "wallpaper32.exe", Title = "Outil", MaskValue = 3 });
            Equal(Kind.Normal, kind()); Equal(3UL, Mask(tool));
            s.Save(new Rule { Exe = "wallpaper32.exe", Title = "Outil", MaskValue = 0xC, Protected = true, Launcher = family.Id });
            Equal(Kind.Protected, kind()); Equal(3UL, Mask(tool));
            engine = Reopen("origine-classement", out s);
            s.Delete("wallpaper32.exe");
            Equal(Kind.Protected, kind()); Equal(3UL, Mask(tool));
            KillAll("wallpaper32"); launcher.Kill();
        }

        private static void Test_message_de_suppression_dit_ce_qui_a_ete_rendu()
        {
            Topology t = Topology.Detect();
            LauncherFamily family = FreeFamily();
            string name = family.Exes[0].TrimEnd('*') + ".exe";
            RuleStore s = Store("message");
            var link = new SteamLink(s, work, null, () => false, id => false);
            ShortThreads shortThreads = Short("message", new FakePower());
            s.Save(new Rule { Exe = "messagevieux.exe", Title = "Vieux", MaskValue = 3 });
            Process old = Fake("messagevieux.exe", "--dormir 30"), known = Fake("messageconnu.exe", "--dormir 30"), launcher = Fake(name, "--dormir 30"), stubborn = Fake("messagerefus.exe", "--dormir 30");
            old.ProcessorAffinity = new IntPtr(3);
            var engine = new Engine(s, t);
            var ui = Ui(Watching(s, engine, link, t), shortThreads);
            s.Save(new Rule { Exe = "messageconnu.exe", Title = "Connu", MaskValue = 3 });
            s.Save(new Rule { Exe = "messageferme.exe", Title = "Fermé", MaskValue = 3 });
            s.Save(new Rule { Exe = "messagerefus.exe", Title = "Refus", MaskValue = 3 });
            s.Save(new Rule { Exe = "messagejeu.exe", Title = "Jeu", MaskValue = 3, Protected = true, Launcher = family.Id });
            ui.Update(engine.Tick());

            Func<string, string> delete = delegate(string exe)
            {
                ui.Update(engine.Tick()); ui.Select(exe);
                DeleteRule(ui);
                return Part<TextBlock>(ui, "EmptyNote").Text;
            };
            Part<RadioButton>(ui, "TabRules").IsChecked = true;
            Equal("Règle supprimée, cœurs d'origine rendus.", delete("messageconnu.exe")); Equal(t.All, Mask(known));
            Equal("Règle supprimée. Cœurs d'origine inconnus : tous les cœurs sont rendus.", delete("messagevieux.exe")); Equal(t.All, Mask(old));
            Equal("Règle supprimée.", delete("messageferme.exe"));
            Equal("Règle supprimée, cœurs d'origine rendus à " + family.Name + ".", delete("messagejeu.exe")); Equal(t.All, Mask(launcher));
            Refuse(stubborn, true);
            Equal("Règle supprimée, mais Windows refuse de rendre ses cœurs à Refus. Fermez-le, puis rouvrez-le.", delete("messagerefus.exe")); Equal(3UL, Mask(stubborn));
            ui.Window.Close();
            launcher.Kill();

            // La note est restée : ProcessLight réessaie, même relancé et sans plus aucune règle.
            Refuse(stubborn, false);
            engine = new Engine(Store("message"), t);
            Equal(true, engine.HasOriginals);
            engine.Tick();
            Equal(t.All, Mask(stubborn)); Equal(false, engine.HasOriginals);
        }

        private static void Test_programme_qui_refuse_ses_coeurs_n_est_pas_note()
        {
            Topology t = Topology.Detect();
            RuleStore s;
            Engine engine = Reopen("refuse", out s);
            Process app = Fake("applirefuse.exe", "--dormir 20");
            Refuse(app, true);
            s.Save(new Rule { Exe = "applirefuse.exe", Title = "Appli", MaskValue = 3 });
            for (int i = 0; i < 2; i++)
            {
                ProgramEntry seen = engine.Tick().Single(e => e.Exe == "applirefuse.exe");
                Equal(ApplyResult.Denied, seen.Applied.Value); Equal(t.All, seen.Masks.Single());
                Equal(false, engine.HasOriginals); // rien n'a changé : rien à rendre
            }
        }

        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool SetKernelObjectSecurity(IntPtr handle, int what, byte[] descriptor);

        /// <summary>Comme un programme ouvert en administrateur : ses cœurs se lisent, mais Windows refuse qu'on y touche.</summary>
        /// <param name="all">Refuse même d'être ouvert, comme un anticheat.</param>
        private static void Refuse(Process p, bool refuse, bool all = false) { Permit(p, (refuse ? "(D;;" + (all ? "GA" : "0x0200") + ";;;WD)" : "") + "(A;;GA;;;WD)"); }

        /// <param name="rules">Qui a le droit de faire quoi sur ce faux programme, dans l'écriture de Windows (SDDL).</param>
        private static void Permit(Process p, string rules)
        {
            var rights = new RawSecurityDescriptor("D:" + rules);
            var bytes = new byte[rights.BinaryLength];
            rights.GetBinaryForm(bytes, 0);
            True(SetKernelObjectSecurity(p.Handle, 4, bytes), "droits du faux programme");
        }

        /// <summary>Un navigateur ouvre sans cesse de nouveaux processus : ils naissent avec les cœurs de la règle.</summary>
        private static void Test_processus_nes_pendant_la_regle_retrouvent_aussi_leurs_coeurs()
        {
            Topology t = Topology.Detect();
            RuleStore s;
            Engine engine = Reopen("origine-enfants", out s);
            string signal = Path.Combine(work, "signal-o-");
            Process parent = Fake("applifamille.exe", "--lancer-quand \"" + signal + "\" \"" + Copy("applifamille.exe") + "\" 20");
            parent.ProcessorAffinity = new IntPtr((long)t.WithoutSmt);
            s.Save(new Rule { Exe = "applifamille.exe", Title = "Appli", MaskValue = 3 });
            engine.Tick();
            File.WriteAllText(signal + 1, "");
            WaitFor("applifamille", 2);
            Process child = Mine("applifamille").Single(p => p.Id != parent.Id);
            Equal(3UL, Mask(child));
            engine.Tick();
            s.Delete("applifamille.exe");
            engine.Tick();
            Equal(t.WithoutSmt, Mask(parent)); Equal(t.WithoutSmt, Mask(child));
            KillAll("applifamille");
        }

        // ---- Applis limitées seulement quand un jeu est ouvert ----

        private static Rule YieldRule(string exe, Topology t) { return new Rule { Exe = exe, Title = "Appli lourde", MaskValue = t.All, OnlyInGame = true }; }
        private static Rule GameRule(string exe, string title, ulong mask) { return new Rule { Exe = exe, Title = title, Protected = true, MaskValue = mask }; }
        private static ProgramEntry Entry(List<ProgramEntry> seen, string exe) { return seen.Single(e => e.Exe.Equals(exe, StringComparison.OrdinalIgnoreCase)); }

        private static void Test_cede_la_place_seulement_pendant_une_partie()
        {
            Topology t = Topology.Detect();
            RuleStore s;
            Engine engine = Reopen("cede-partie", out s);
            string signal = Path.Combine(work, "signal-cede-");
            // Ses cœurs à lui ne sont pas « tous » : ce sont bien les siens qu'il doit retrouver, à chaque fois.
            Process app = Fake("cedelourd.exe", "--lancer-quand \"" + signal + "\" \"" + Copy("cedeenfant.exe") + "\" 60");
            app.ProcessorAffinity = new IntPtr((long)t.WithoutSmt);
            File.WriteAllText(signal + 1, ""); WaitFor("cedeenfant", 1); // ouvert avant la partie : jamais touché
            Process before = Mine("cedeenfant").Single();
            s.Save(YieldRule("cedelourd.exe", t));
            s.Save(GameRule("cedejeu.exe", "Jeu", t.WithoutCore0));

            List<ProgramEntry> seen = engine.Tick();
            Equal(t.WithoutSmt, Mask(app)); Equal(false, engine.HasOriginals);
            Proof idle = Check(s, t, Entry(seen, "cedelourd.exe"));
            Equal(Verdict.Waiting, idle.Verdict); Equal(Topology.List(t.WithoutSmt), idle.Seen); True(idle.How.EndsWith("aucun jeu réglé ouvert"), idle.How);

            Process born = null;
            for (int part = 0; part < 2; part++)
            {
                Process game = Fake("cedejeu.exe", "--dormir 60");
                seen = engine.Tick();
                Equal(t.Cores[0], Mask(app)); Equal(t.WithoutSmt, Mask(before)); Equal(t.All, Mask(game));
                Proof played = Check(s, t, Entry(seen, "cedelourd.exe"));
                Equal(Verdict.Same, played.Verdict); Equal(Topology.List(t.Cores[0]), played.Seen); Equal("Jeu", Entry(seen, "cedelourd.exe").Playing.Games);
                Process second = Fake("cedelourd.exe", "--dormir 60");
                if (part == 0)
                {
                    // Un programme d'un autre nom, ouvert par l'appli pendant la partie : né avec ses cœurs réduits, il ne doit pas les garder.
                    File.WriteAllText(signal + 2, ""); WaitFor("cedeenfant", 2);
                    born = Mine("cedeenfant").Single(p => p.Id != before.Id);
                    Equal(t.Cores[0], Mask(born));
                }
                engine.Tick();
                Equal(t.Cores[0], Mask(second)); Equal(part == 0 ? t.Cores[0] : t.WithoutSmt, Mask(born));
                Close(game);
                seen = engine.Tick();
                Equal(t.WithoutSmt, Mask(app)); Equal(t.WithoutSmt, Mask(born)); Equal(t.WithoutSmt, Mask(before)); Equal(t.All, Mask(second));
                Equal(false, engine.HasOriginals); Equal(Verdict.Waiting, Check(s, t, Entry(seen, "cedelourd.exe")).Verdict);
                Close(second);
            }
        }

        private static void Test_cede_la_place_puis_regle_supprimee_ou_ProcessLight_relance()
        {
            Topology t = Topology.Detect();
            RuleStore s;
            Engine engine = Reopen("cede-relance", out s);
            string signal = Path.Combine(work, "signal-cede2-");
            string opener = FreeFamily().Exes[0].TrimEnd('*');
            Process app = Fake("cedelourd2.exe", "--lancer-quand \"" + signal + "\" \"" + Copy(opener + ".exe") + "\" 60"), game = Fake("cedejeu2.exe", "--dormir 60");
            app.ProcessorAffinity = new IntPtr((long)t.WithoutSmt);
            s.Save(YieldRule("cedelourd2.exe", t));
            s.Save(GameRule("cedejeu2.exe", "Jeu", t.WithoutCore0));
            engine.Tick(); Equal(t.Cores[0], Mask(app));
            // Un launcher ouvert par cette appli : s'il gardait ses cœurs réduits, tous ses jeux en hériteraient ensuite.
            File.WriteAllText(signal + 1, ""); Process launcher = WaitFor(opener, 1);
            engine.Tick(); Equal(t.Cores[0], Mask(launcher));

            // ProcessLight est relancé en pleine partie : il ne prend pas les cœurs réduits pour ceux d'origine.
            engine = Reopen("cede-relance", out s); engine.Tick(); Equal(t.Cores[0], Mask(app));
            // Fermé net pendant la partie, rouvert après elle.
            Close(game);
            engine = Reopen("cede-relance", out s); engine.Tick();
            Equal(t.WithoutSmt, Mask(app)); Equal(t.WithoutSmt, Mask(launcher)); Equal(false, engine.HasOriginals);

            // Règle supprimée pendant une partie : tout est rendu dans le même passage.
            Process again = Fake("cedejeu2.exe", "--dormir 60");
            engine.Tick(); Equal(t.Cores[0], Mask(app));
            List<Returned> back;
            engine.Delete(new[] { "cedelourd2.exe" }, out back);
            Equal(ApplyResult.Applied, back.Single().Result); Equal(false, back.Single().Unknown); Equal(t.WithoutSmt, Mask(app)); Equal(false, engine.HasOriginals);

            // Une règle permanente devient « seulement quand un jeu est ouvert » : hors partie, il est rendu.
            Close(again);
            s.Save(new Rule { Exe = "cedelourd2.exe", Title = "Appli lourde", MaskValue = t.WithoutCore0 }); engine.Tick(); Equal(t.WithoutCore0, Mask(app));
            s.Save(YieldRule("cedelourd2.exe", t)); engine.Tick(); Equal(t.WithoutSmt, Mask(app));
            KillAll(opener);
        }

        private static void Test_cede_la_place_selon_les_jeux_ouverts()
        {
            Topology t = Topology.Detect();
            RuleStore s;
            Engine engine = Reopen("cede-jeux", out s);
            Process app = Fake("cedelourd3.exe", "--dormir 90"), first = Fake("cedejeu3.exe", "--dormir 90");
            s.Save(YieldRule("cedelourd3.exe", t));
            Func<Proof> now = () => Check(s, t, Entry(engine.Tick(), "cedelourd3.exe"));

            // Un jeu sans règle prend tous les cœurs : rien à lui laisser, et il ne compte pas comme une partie.
            True(now().How.EndsWith("aucun jeu réglé ouvert"), now().How); Equal(t.All, Mask(app));
            s.Save(GameRule("cedejeu3.exe", "Premier", t.All));
            Proof full = now();
            Equal(Verdict.Waiting, full.Verdict); True(full.How.EndsWith(", Premier a tous les cœurs"), full.How); Equal(t.All, Mask(app));
            // La règle du jeu change pendant la partie : l'appli suit.
            s.Save(GameRule("cedejeu3.exe", "Premier", t.WithoutCore0));
            Equal(Verdict.Same, now().Verdict); Equal(t.Cores[0], Mask(app));
            if (t.Cores.Count > 2)
            {
                ulong two = t.Cores[0] | t.Cores[1];
                s.Save(GameRule("cedejeu3.exe", "Premier", t.All & ~two));
                Equal(Verdict.Same, now().Verdict); Equal(two, Mask(app));
                // Deux jeux : seuls les cœurs qu'aucun des deux n'utilise.
                Fake("cedejeu4.exe", "--dormir 90"); s.Save(GameRule("cedejeu4.exe", "Second", t.WithoutCore0));
                Proof both = now();
                Equal(Verdict.Same, both.Verdict); Equal(t.Cores[0], Mask(app)); Equal("Premier et Second", Entry(engine.Tick(), "cedelourd3.exe").Playing.Games);
            }
            // Enregistrée ensuite comme un jeu protégé : ProcessLight ne l'ouvre plus.
            Equal(true, s.Get("cedelourd3.exe").Yields); Equal(false, new Rule { OnlyInGame = true, Protected = true }.Yields);
        }

        private static void Test_cede_la_place_refus_visible()
        {
            Topology t = Topology.Detect();
            RuleStore s;
            Engine engine = Reopen("cede-refus", out s);
            Process app = Fake("cedelourd5.exe", "--dormir 60"), game = Fake("cedejeu5.exe", "--dormir 60");
            s.Save(YieldRule("cedelourd5.exe", t)); s.Save(GameRule("cedejeu5.exe", "Jeu", t.WithoutCore0));
            engine.Tick(); Equal(t.Cores[0], Mask(app));
            Refuse(app, true);
            Close(game);
            for (int pass = 0; pass < 2; pass++) // le second passage n'insiste pas, mais le dit toujours
            {
                Proof stuck = Check(s, t, Entry(engine.Tick(), "cedelourd5.exe"));
                Equal("Refusé", stuck.Word); Equal(Verdict.Problem, stuck.Verdict); True(stuck.Next.Contains("refuse de lui rendre ses cœurs"), stuck.Next);
            }
            Equal(true, engine.HasOriginals); // on réessaiera
            Refuse(app, false);
        }

        /// <summary>Le vrai ProcessLight : fermé pendant une partie, il ne laisse pas l'appli enfermée. Une règle permanente, elle, reste.</summary>
        private static void Test_cede_la_place_rendu_quand_ProcessLight_se_ferme()
        {
            Topology t = Topology.Detect();
            string data = Path.Combine(work, "cede-quitte"), stop;
            RuleStore s = Store("cede-quitte");
            s.Save(YieldRule("cedelourd6.exe", t)); s.Save(GameRule("cedejeu6.exe", "Jeu", t.WithoutCore0));
            s.Save(new Rule { Exe = "cedefixe6.exe", Title = "Appli réglée", MaskValue = t.WithoutCore0 });
            Process app = Fake("cedelourd6.exe", "--dormir 90"), other = Fake("cedefixe6.exe", "--dormir 90"), game = Fake("cedejeu6.exe", "--dormir 90"), light = RealApp(data, FakeSteam("steam-cede", Config), out stop);
            WaitMask(app, t.Cores[0], light); WaitMask(other, t.WithoutCore0, light);
            Quit(light, stop);
            Equal(t.All, Mask(app)); Equal(t.WithoutCore0, Mask(other)); Equal(false, game.HasExited);
            Equal(false, File.Exists(Path.Combine(data, "journal.txt")));
        }

        private static void Test_cede_la_place_exports_et_anciennes_regles()
        {
            Topology t = X3D(), laptop = Laptop();
            RuleStore a = Store("cede-export", t), other = Store("cede-portable", laptop);
            a.Save(YieldRule("lourd.exe", t));
            Rule read = Store("cede-export", t).Get("lourd.exe");
            Equal(true, read.Yields); Equal(t.All, read.MaskValue); // une ancienne version y lirait « tous les cœurs », sans danger
            string path = Path.Combine(work, "cede.json");
            RuleFile.Export(path, a.All(), t);
            Equal(false, PlanFor(a, t, path).Single().Selectable);

            // Autre processeur : ses cœurs dépendent du jeu, la règle n'est donc jamais suspendue ni à vérifier.
            ImportItem item = PlanFor(other, laptop, path).Single();
            Equal("Seulement quand un jeu est ouvert : les cœurs que le jeu n'utilise pas, appli", item.Sub); Equal("Nouvelle", item.Note); Equal(null, item.Warning); Equal(true, item.Chosen);
            other.Import(new[] { item.Rule });
            Equal(true, other.Get("lourd.exe").Yields); Equal(laptop.All, other.Get("lourd.exe").MaskValue); Equal(false, other.Outdated(other.Get("lourd.exe")));
            Equal("En attente", Check(other, laptop, new ProgramEntry { Exe = "lourd.exe", Title = "Lourd" }).Word);

            // Fichier d'une version d'avant : l'importer rend la règle permanente, et le dit. Sans effet pour un jeu protégé.
            string former = Handmade("cede-avant", "{\"Exe\":\"lourd.exe\",\"Mask\":\"FFFC\",\"Threads\":16}");
            item = PlanFor(a, t, former).Single();
            Equal("Sans cœur 0 (2 à 15), appli", item.Sub); Equal("Remplace : Seulement quand un jeu est ouvert : les cœurs que le jeu n'utilise pas, appli", item.Note); Equal(false, item.Rule.Yields);
            Equal(false, PlanFor(a, t, Handmade("cede-jeu", "{\"Exe\":\"jeu.exe\",\"Protected\":true,\"Mask\":\"FFFC\",\"OnlyInGame\":true,\"Threads\":16}")).Single().Rule.OnlyInGame);
        }

        private static void Test_page_cede_la_place()
        {
            var b = new AskBench("cede-page");
            b.Programs.Add(new ProgramEntry { Exe = "cedepage.exe", Title = "Appli lourde", Count = 1, HasWindow = true }); b.Ui.Update(b.Programs); // nom inventé : cette règle est vraiment appliquée
            Func<string, string> text = name => Part<TextBlock>(b.Ui, name).Text.Replace('\u00A0', ' ');
            Func<string, bool> shown = name => Part<FrameworkElement>(b.Ui, name).Visibility == Visibility.Visible;
            CheckBox option = Part<CheckBox>(b.Ui, "OnlyInGame");
            b.Ui.Select("PioneerGame.exe"); Equal(false, shown("YieldPane")); // un jeu ne cède pas la place à un autre
            b.Ui.Select("cedepage.exe"); Equal(true, shown("YieldPane")); Equal(false, option.IsChecked.Value); Equal(true, shown("CoreGrid"));

            b.Preset("Sans SMT"); option.IsChecked = true;
            Equal(false, shown("CoreGrid")); Equal(false, shown("Presets")); Equal("Selon le jeu ouvert", text("CoresCount")); True(text("YieldNote").Contains("Aucun de vos jeux n'a de cœur décoché"), text("YieldNote"));
            option.IsChecked = false; Equal(true, shown("CoreGrid")); Equal("8 threads sur 16", text("CoresCount")); // le choix d'avant est resté
            option.IsChecked = true; b.Click("Save");
            Equal("Ajouter une règle pour « Appli lourde » ? | cedepage.exe | Aucune règle | Seulement quand un jeu est ouvert : les cœurs que le jeu n'utilise pas, appli | Le réglage s'appliquera quand un jeu qui a une règle sera ouvert. À la fermeture du jeu, ce programme retrouvera ses cœurs. | Ajouter la règle", b.Message);
            Equal(0, b.Store.All().Count); b.Click("AskConfirm");
            Equal(true, b.Store.Get("cedepage.exe").Yields); Equal(b.T.All, b.Store.Get("cedepage.exe").MaskValue);

            // Relue : tout est comme enregistré, et rien n'est à enregistrer.
            ProgramEntry app = b.Programs[2];
            app.Count = 1; app.Masks = new List<ulong> { b.T.All }; app.ReadAt = DateTime.Now;
            b.Ui.Update(b.Programs); b.Ui.Select("PioneerGame.exe"); b.Ui.Select("cedepage.exe");
            Equal(true, option.IsChecked.Value); Equal(false, Part<Button>(b.Ui, "Save").IsEnabled); Equal("Règle enregistrée", text("Status"));
            Equal("Pendant un jeu", Part<ListBox>(b.Ui, "List").Items.Cast<Row>().Single(r => r.Exe == "cedepage.exe").Sub);
            Equal("Les cœurs que le jeu n'utilise pas", Part<System.Windows.Documents.Run>(b.Ui, "ProofWanted").Text); Equal("En attente", text("ProofWord"));

            // Une partie est en cours : les vrais numéros, et le nom du jeu.
            b.Store.Save(new Rule { Exe = "PioneerGame.exe", Title = "ARC Raiders", Protected = true, MaskValue = b.T.WithoutCore0, AppId = 1808500 });
            app.Count = 1; app.Playing = new Playing { Games = "ARC Raiders", Free = 3 }; app.Masks = new List<ulong> { 3 }; app.Applied = ApplyResult.Applied;
            b.Ui.Update(b.Programs);
            Equal("0 et 1", Part<System.Windows.Documents.Run>(b.Ui, "ProofWanted").Text); Equal("Laissés libres par ARC Raiders", Part<System.Windows.Documents.Run>(b.Ui, "ProofPreset").Text);
            Equal("Identique", text("ProofWord")); Equal(false, text("YieldNote").Contains("Aucun de vos jeux"));

            // Éteinte : une règle permanente, seulement après confirmation.
            option.IsChecked = false; Equal(true, Part<Button>(b.Ui, "Save").IsEnabled); b.Preset("Sans cœur 0"); b.Click("Save");
            True(b.Message.Contains("| Seulement quand un jeu est ouvert : les cœurs que le jeu n'utilise pas, appli | Sans cœur 0 (2 à 15), appli | Le réglage s'appliquera tout de suite. |"), b.Message);
            b.Click("AskConfirm"); Equal(false, b.Store.Get("cedepage.exe").Yields); Equal(b.T.WithoutCore0, b.Store.Get("cedepage.exe").MaskValue);
            // Passée en « Jeu protégé » : l'option disparaît et n'est pas enregistrée.
            b.Ui.Update(b.Programs); option.IsChecked = true; Part<RadioButton>(b.Ui, "ModeProtected").IsChecked = true; Equal(false, shown("YieldPane")); Equal(true, shown("CoreGrid"));
            b.Click("Save"); b.Click("AskConfirm"); Equal(false, b.Store.Get("cedepage.exe").OnlyInGame);
            b.Ui.Window.Close();
        }

        private static void Test_launcher_retrouve_ses_coeurs_apres_un_redemarrage()
        {
            Topology t = Topology.Detect();
            LauncherFamily family = FreeFamily();
            RuleStore s;
            Engine engine = Reopen("origine-launcher", out s);
            Process known = Fake(family.Exes[0].TrimEnd('*') + ".exe", "--dormir 30"), chosen = Fake("launcheramoi.exe", "--dormir 30");
            chosen.ProcessorAffinity = new IntPtr((long)t.WithoutSmt);
            s.Save(new Rule { Exe = "jeu1.exe", Title = "Jeu 1", Protected = true, MaskValue = t.WithoutCore0, Launcher = family.Id });
            s.Save(new Rule { Exe = "jeu2.exe", Title = "Jeu 2", Protected = true, MaskValue = 3, LauncherPath = Copy("launcheramoi.exe") });
            engine.Tick();
            Equal(t.WithoutCore0, Mask(known)); Equal(3UL, Mask(chosen));

            engine = Reopen("origine-launcher", out s);
            // Un deuxième jeu prend le launcher, puis tout est supprimé.
            s.Save(new Rule { Exe = "jeu3.exe", Title = "Jeu 3", Protected = true, MaskValue = 3, Launcher = family.Id });
            engine.Tick();
            Equal(3UL, Mask(known));
            engine = Reopen("origine-launcher", out s);
            engine.Tick();
            s.Delete("jeu3.exe"); engine.Tick();
            Equal(t.WithoutCore0, Mask(known)); // il reste la règle du premier jeu
            s.Delete("jeu1.exe"); s.Delete("jeu2.exe"); engine.Tick();
            Equal(t.All, Mask(known)); Equal(t.WithoutSmt, Mask(chosen));
            known.Kill(); chosen.Kill();
        }

        /// <summary>Un launcher réglable qui n'est pas ouvert sur ce PC : les tests ne doivent jamais toucher au vrai.</summary>
        /// <param name="last">La dernière de la liste plutôt que la première : deux tests lancés en même temps n'ont alors pas la même.</param>
        private static LauncherFamily FreeFamily(bool last = false)
        {
            List<ProcInfo> open = ProcessScanner.Snapshot();
            List<LauncherFamily> free = Catalog.Families.Where(f => f.Adjustable && !open.Any(p => Catalog.FamilyOf(p.Name) == f)).ToList();
            return last ? free.Last(f => f.Id != "rockstar") : free.First(); // Launcher.exe n'est celui de Rockstar que dans son dossier
        }

        private static void Test_jeu_herite_des_coeurs_de_son_launcher()
        {
            Topology t = Topology.Detect();
            RuleStore s = Store("launcher");
            var engine = new Engine(s, t);
            LauncherFamily family = FreeFamily();
            string game = Copy("jeulauncher.exe"), signal = Path.Combine(work, "signal-a-");
            Process launcher = Fake(family.Exes[0].TrimEnd('*') + ".exe", "--lancer-quand \"" + signal + "\" \"" + game + "\" 20");
            File.WriteAllText(signal + 1, "");
            Process first = WaitFor("jeulauncher", 1);
            ProgramEntry seen = engine.Tick().Single(e => e.Exe == "jeulauncher.exe");
            Equal(Kind.Protected, seen.Kind);
            Equal(family.Id, seen.Family);

            var a = new Rule { Exe = "jeulauncher.exe", Title = "Jeu A", Protected = true, MaskValue = t.WithoutCore0, Launcher = family.Id };
            s.Save(a);
            engine.Tick();
            Equal(LauncherState.Applied, engine.LauncherOf(a.Exe).State);
            Equal(true, engine.LauncherOf(a.Exe).GameIsOlder);
            Equal(t.WithoutCore0, Mask(launcher));
            Equal(t.All, Mask(first)); // le jeu ouvert n'est pas touché
            KillAll("jeulauncher");
            File.WriteAllText(signal + 2, "");
            Equal(t.WithoutCore0, Mask(WaitFor("jeulauncher", 1)));
            seen = engine.Tick().Single(e => e.Exe == "jeulauncher.exe");
            Equal(false, engine.LauncherOf(a.Exe).GameIsOlder);
            Equal(Verdict.Same, Check(s, t, seen, engine.LauncherOf(a.Exe)).Verdict);

            // Un deuxième jeu du même launcher : le dernier choisi gagne, et on peut revenir au premier.
            var b = new Rule { Exe = "autrejeu.exe", Title = "Jeu B", Protected = true, MaskValue = t.WithoutSmt, Launcher = family.Id };
            s.Save(b); engine.Tick();
            Equal(t.WithoutSmt, Mask(launcher));
            Equal(LauncherState.UsedByOtherGame, engine.LauncherOf(a.Exe).State);
            Equal("Jeu B", engine.LauncherOf(a.Exe).OtherGame);
            s.Save(a); engine.Tick();
            Equal(t.WithoutCore0, Mask(launcher));

            s.Delete(a.Exe); s.Delete(b.Exe); engine.Tick();
            Equal(t.All, Mask(launcher));
            KillAll("jeulauncher"); launcher.Kill();
        }

        private static void Test_launcher_choisi_a_la_main()
        {
            Topology t = Topology.Detect();
            RuleStore s = Store("autrelauncher");
            var engine = new Engine(s, t);
            string game = Copy("jeux.exe"), signal = Path.Combine(work, "signal-b-");
            Process launcher = Fake("monlauncher.exe", "--lancer-quand \"" + signal + "\" \"" + game + "\" 20");
            var r = new Rule { Exe = "jeux.exe", Title = "Jeu", Protected = true, MaskValue = t.WithoutCore0, LauncherPath = Copy("monlauncher.exe") };
            s.Save(r); engine.Tick();
            Equal(t.WithoutCore0, Mask(launcher));
            Equal(false, r.UsesSteam);

            // Son jeu est reconnu comme venant de lui ; le même jeu lancé d'ailleurs ne l'est pas.
            File.WriteAllText(signal + 1, "");
            WaitFor("jeux", 1);
            ProgramEntry seen = engine.Tick().Single(e => e.Exe == "jeux.exe");
            Equal(Verdict.Same, Check(s, t, seen, engine.LauncherOf(r.Exe)).Verdict);
            Fake("jeux.exe", "--dormir 20"); // deuxième copie, sans le launcher
            seen = engine.Tick().Single(e => e.Exe == "jeux.exe");
            Equal("Pas de preuve", Check(s, t, seen, engine.LauncherOf(r.Exe)).Word);
            KillAll("jeux");
            Fake("jeux.exe", "--dormir 20");
            seen = engine.Tick().Single(e => e.Exe == "jeux.exe");
            Equal("Pas de preuve", Check(s, t, seen, engine.LauncherOf(r.Exe)).Word);
            KillAll("jeux"); launcher.Kill();
        }

        /// <summary>Launcher réglé pour se fermer dès que le jeu démarre, comme on peut le demander à celui de BSG.</summary>
        private static void Test_launcher_ferme_des_que_le_jeu_demarre()
        {
            Topology t = Topology.Detect();
            RuleStore s = Store("coupe");
            var engine = new Engine(s, t);
            string game = Copy("jeucoupe.exe"), signal = Path.Combine(work, "signal-c-");
            Process launcher = Fake("launchercoupe.exe", "--lancer-quand \"" + signal + "\" \"" + game + "\" 20");
            s.Save(new Rule { Exe = "jeucoupe.exe", Title = "Jeu", Protected = true, MaskValue = t.WithoutCore0, LauncherPath = Copy("launchercoupe.exe") });
            engine.Tick();
            File.WriteAllText(signal + 1, "");
            Process p = WaitFor("jeucoupe", 1);
            launcher.Kill(); launcher.WaitForExit();
            Equal(t.WithoutCore0, Mask(p)); // le jeu garde ses cœurs sans le launcher
            for (int i = 0; i < 2; i++)
            {
                ProgramEntry seen = engine.Tick().Single(e => e.Exe == "jeucoupe.exe");
                Equal(LauncherState.Closed, engine.LauncherOf(seen.Exe).State);
                Equal("Identique au lancement", Check(s, t, seen, engine.LauncherOf(seen.Exe)).Word);
            }
            // ProcessLight rouvert pendant la partie : la note est toujours là.
            RuleStore again = Store("coupe");
            Equal("Identique au lancement", Check(again, t, new Engine(again, t).Tick().Single(e => e.Exe == "jeucoupe.exe")).Word);
            KillAll("jeucoupe");
        }

        /// <summary>Launcher, puis lanceur d'anticheat, puis jeu : les deux premiers se ferment.</summary>
        private static void Test_launcher_et_anticheat_fermes_avant_le_jeu()
        {
            Topology t = Topology.Detect();
            RuleStore s = Store("chaine-coupee");
            var engine = new Engine(s, t);
            string game = Copy("jeuchaine.exe"), signal = Path.Combine(work, "signal-d-");
            Process launcher = Fake("launcherchaine.exe", "--lancer-quand \"" + signal + "\" \"" + Copy("lanceurchaine.exe") + "\" 20 \"--lancer \\\"" + game + "\\\" 20\"");
            s.Save(new Rule { Exe = "jeuchaine.exe", Title = "Jeu", Protected = true, MaskValue = t.WithoutCore0, LauncherPath = Copy("launcherchaine.exe") });
            engine.Tick();
            Equal(true, engine.AwaitingGame);
            File.WriteAllText(signal + 1, "");
            Process p = WaitFor("jeuchaine", 1);
            launcher.Kill(); launcher.WaitForExit();
            engine.Tick(); // le lanceur est vu une fois, launcher déjà fermé
            KillAll("lanceurchaine");
            ProgramEntry seen = engine.Tick().Single(e => e.Exe == "jeuchaine.exe");
            Equal(t.WithoutCore0, Mask(p));
            Equal("Identique au lancement", Check(s, t, seen, engine.LauncherOf(seen.Exe)).Word);
            Equal(false, engine.AwaitingGame);
            KillAll("jeuchaine");

            // Même jeu lancé d'ailleurs, launcher fermé : on ne prétend rien.
            Fake("jeuchaine.exe", "--dormir 20");
            seen = engine.Tick().Single(e => e.Exe == "jeuchaine.exe");
            Equal("En attente", Check(s, t, seen, engine.LauncherOf(seen.Exe)).Word);
            Equal("Rien", Check(s, t, seen, engine.LauncherOf(seen.Exe)).Seen);
            KillAll("jeuchaine");
        }

        /// <summary>Jeu inconnu, sans règle : son launcher fermé ne doit pas en faire une simple appli que ProcessLight modifierait.</summary>
        private static void Test_jeu_inconnu_reste_protege_quand_son_launcher_se_ferme()
        {
            Topology t = Topology.Detect();
            LauncherFamily family = FreeFamily();
            string game = Copy("jeuorphelin.exe"), launcherExe = family.Exes[0].TrimEnd('*') + ".exe";
            foreach (bool seenTogether in new[] { true, false })
            {
                RuleStore s = Store("orphelin-" + seenTogether);
                var engine = new Engine(s, t);
                string signal = Path.Combine(work, "signal-e-" + seenTogether + "-");
                Process launcher = Fake(launcherExe, "--lancer-quand \"" + signal + "\" \"" + game + "\" 20");
                engine.Tick();
                File.WriteAllText(signal + 1, "");
                Process p = WaitFor("jeuorphelin", 1);
                if (seenTogether) engine.Tick(); // sinon, le launcher se ferme avant qu'on ait vu le jeu
                launcher.Kill(); launcher.WaitForExit();
                ProgramEntry seen = null;
                for (int i = 0; i < 3; i++)
                {
                    seen = engine.Tick().Single(e => e.Exe == "jeuorphelin.exe");
                    Equal(Kind.Protected, seen.Kind);
                    Equal(family.Id, seen.Family);
                }
                // La règle que la fenêtre propose alors ne touche pas au jeu ouvert.
                s.Save(new Rule { Exe = seen.Exe, Title = "Jeu", Protected = seen.Kind == Kind.Protected, MaskValue = t.WithoutCore0, Launcher = seen.Family });
                engine.Tick();
                Equal(t.All, Mask(p));
                KillAll("jeuorphelin");
            }
        }

        private static void Test_Steam_Riot_et_explorateur_jamais_modifies()
        {
            foreach (string exe in new[] { "steam.exe", "RiotClientServices.exe", "explorer.exe", "XboxPcApp.exe", "EscapeFromTarkov.exe", "BEService.exe" })
                foreach (Kind kind in Enum.GetValues(typeof(Kind))) Equal(false, Affinity.Allowed(exe, kind));
            Equal(true, Affinity.Allowed("BsgLauncher.exe", Kind.Launcher));
            Equal(null, new Rule { Protected = true, Launcher = "riot" }.LauncherKey);
        }

        private static void Test_anciennes_regles_toujours_lues()
        {
            string dir = Path.Combine(work, "ancien");
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, "regles.json"), "[{\"Exe\":\"claude.exe\",\"Title\":\"Claude\",\"Protected\":true,\"Mask\":\"FFE\",\"AppId\":0,\"LauncherPath\":null}]");
            Rule r = Store("ancien").Get("claude.exe");
            Equal(0xFFEUL, r.MaskValue);
            Equal(null, r.LauncherKey);
        }

        private static void Test_jeu_inconnu_lance_par_un_faux_Steam_reconnu()
        {
            string game = Copy("jeumystere.exe");
            Fake("steam.exe", "--lancer \"" + game + "\" 20");
            WaitFor("jeumystere", 1);
            List<ProgramEntry> seen = new Engine(Store("mystere"), Topology.Detect()).Tick();
            Equal(Kind.Protected, seen.Single(e => e.Exe == "jeumystere.exe").Kind);
            KillAll("jeumystere");
        }

        // ---- Threads courts : tout ce qui écrit passe par un faux Windows, le réglage du PC ne bouge pas ----

        private sealed class FakePower : IPowerPlan, IPowerModes
        {
            public static readonly Guid Balanced = new Guid("381b4222-f694-41f0-9685-ff5bb260df2e"), High = new Guid("8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c");
            public readonly Dictionary<Guid, int[]> Plans = new Dictionary<Guid, int[]> { { Balanced, new[] { 5, 4 } }, { High, new[] { 5, 5 } } };
            public Guid Current = Balanced;
            public bool Known = true, Refuses, Silent;

            // Choix du mode : ce que Windows garde pour le secteur, puis pour la batterie.
            public readonly Guid[] Modes = { PowerModes.Normal, PowerModes.Efficiency };
            public bool Ignores;
            public int Writes;
            public bool HasModes { get; set; }
            public bool HasBattery { get; set; }
            public bool OnBattery { get; set; }
            public bool SaverOn { get; set; }
            public FakePower() { HasModes = HasBattery = true; }
            List<Guid> IPowerModes.Plans() { return Plans.Keys.ToList(); }
            public void Activate(Guid plan) { Set(delegate { Current = plan; }); }
            public void Import(Guid plan) { if (!Plans.ContainsKey(plan)) Set(delegate { Plans.Add(plan, new[] { 0, 0 }); }); }
            public void Delete(Guid plan) { Equal(true, Plans.ContainsKey(plan)); True(Current != plan, "un mode actif n'est pas retiré"); Set(delegate { Plans.Remove(plan); }); }
            public Guid ModeOf(bool battery) { return Modes[battery ? 1 : 0]; }
            public void SetMode(bool battery, Guid mode) { Set(delegate { Modes[battery ? 1 : 0] = mode; }); }
            private void Set(Action change)
            {
                if (Refuses) throw new System.ComponentModel.Win32Exception(5);
                Writes++;
                if (!Ignores) change();
            }

            public event Action Announced;
            public bool Supported { get { return Known; } }
            public string Refusal { get; set; }
            public int? InForce { get { return Known && !Silent ? Plans[Current][0] : (int?)null; } }
            public DateTime AnnouncedAt { get { return DateTime.Now; } }
            public Guid Active() { return Current; }
            public string NameOf(Guid plan) { return !Plans.ContainsKey(plan) ? null : plan == Balanced ? "Utilisation normale" : plan == High ? "Performances élevées" : PowerModes.OwnName; }
            public void Read(Guid plan, out int ac, out int dc) { ac = Plans[plan][0]; dc = Plans[plan][1]; }
            public void Write(Guid plan, int ac, int dc)
            {
                if (Refuses) throw new System.ComponentModel.Win32Exception(5);
                Plans[plan] = new[] { ac, dc };
                if (Announced != null) Announced();
            }
        }

        private static ShortThreads Short(string name, FakePower power) { return new ShortThreads(Path.Combine(work, name), power); }

        private static void Test_threads_courts_appliques_puis_origine_remise()
        {
            var power = new FakePower();
            ShortThreads s = Short("courts", power);
            Equal(false, s.CanRestore); Equal(null, s.Asked);
            s.Apply(0);
            s.Apply(2);
            Equal("2 2", string.Join(" ", power.Plans[FakePower.Balanced]));
            Equal("5 5", string.Join(" ", power.Plans[FakePower.High])); // l'autre mode n'a pas bougé
            Equal("Automatique sur secteur, Préférer les processeurs efficaces sur batterie", s.Original.Text);

            // Deux modes modifiés, ProcessLight rouvert : chacun retrouve ses propres valeurs.
            power.Current = FakePower.High;
            s.Apply(1);
            s = Short("courts", power);
            Equal(1, s.Asked.Value);
            Equal("Automatique", s.Original.Text);
            s.Restore();
            Equal("5 4", string.Join(" ", power.Plans[FakePower.Balanced]));
            Equal("5 5", string.Join(" ", power.Plans[FakePower.High]));
            Equal(false, Short("courts", power).CanRestore); Equal(null, Short("courts", power).Asked);

            // Mode supprimé depuis : le reste est quand même remis.
            s.Apply(0); power.Current = FakePower.Balanced; s.Apply(0);
            power.Plans.Remove(FakePower.High);
            s.Restore();
            Equal("5 4", string.Join(" ", power.Plans[FakePower.Balanced])); Equal(false, s.CanRestore);
        }

        private static void Test_threads_courts_refuses_par_Windows()
        {
            var power = new FakePower { Refuses = true };
            ShortThreads s = Short("courts-refus", power);
            Throws<System.ComponentModel.Win32Exception>(delegate { s.Apply(0); });
            Equal(null, s.Asked);
            Equal(true, Short("courts-refus", power).CanRestore); // origine notée avant d'écrire, au cas où ce serait coupé au milieu
            power.Refuses = false; s.Apply(0); power.Refuses = true;
            Throws<System.ComponentModel.Win32Exception>(s.Restore);
            Equal(true, s.CanRestore); // rien n'est oublié tant que ce n'est pas remis
        }

        private static void Test_verdict_des_threads_courts()
        {
            var power = new FakePower();
            ShortThreads s = Short("courts-constat", power);
            Equal("Rien demandé", Proof.OfShortThreads(s).Word); Equal("Automatique", Proof.OfShortThreads(s).Seen);
            s.Apply(0);
            Equal(Verdict.Same, Proof.OfShortThreads(s).Verdict);
            power.Plans[FakePower.Balanced] = new[] { 3, 3 }; // un autre outil est passé par là
            Equal("Différent", Proof.OfShortThreads(s).Word); Equal("Processeurs efficaces", Proof.OfShortThreads(s).Seen);
            power.Current = FakePower.High;
            Equal("Différent", Proof.OfShortThreads(s).Word);
            True(Proof.OfShortThreads(s).Next.Replace('\u00A0', ' ').Contains("« Utilisation normale », le mode actif est « Performances élevées »"), Proof.OfShortThreads(s).Next);
            power.Silent = true; // écrit mais jamais annoncé : aucune preuve
            Equal(Verdict.Waiting, Proof.OfShortThreads(s).Verdict); Equal("Rien", Proof.OfShortThreads(s).Seen);
            power.Known = false;
            Equal("Absent", Proof.OfShortThreads(s).Word);
        }

        private static void Test_threads_courts_fichier_illisible_ou_trafique()
        {
            string file = Path.Combine(work, "courts-abime", "threads-courts.json");
            Directory.CreateDirectory(Path.GetDirectoryName(file));
            File.WriteAllText(file, "{ pas du json");
            ShortThreads s = Short("courts-abime", new FakePower());
            True(File.Exists(s.RecoveredFrom), "copie de l'ancien fichier"); Equal(null, s.Asked);
            File.WriteAllText(file, "{\"Asked\":42,\"Plan\":\"x\",\"Originals\":[null,{\"Plan\":\"x\",\"Ac\":0,\"Dc\":0},{\"Plan\":\"" + FakePower.Balanced + "\",\"Ac\":99,\"Dc\":0}]}");
            s = Short("courts-abime", new FakePower());
            Equal(null, s.Asked); Equal(false, s.CanRestore);
        }

        // ---- Ce PC : processeur et mode d'alimentation. Tout ce qui écrit passe par le même faux Windows ----

        private static void Test_nom_du_processeur_lisible()
        {
            Equal("Intel Core i7-9750H", Processor.Clean("Intel(R) Core(TM) i7-9750H CPU @ 2.60GHz"));
            Equal("AMD Ryzen 7 9800X3D", Processor.Clean("AMD Ryzen 7 9800X3D 8-Core Processor             "));
            Equal("AMD Ryzen 5 5600G", Processor.Clean("AMD Ryzen 5 5600G with Radeon Graphics"));
            Equal("AMD Ryzen 7 7840HS", Processor.Clean("AMD Ryzen 7 7840HS w/ Radeon 780M Graphics"));
            Equal("AMD Ryzen Threadripper PRO 5975WX", Processor.Clean("AMD Ryzen Threadripper PRO 5975WX 32-Cores"));
            Equal("Intel Core i9-14900K", Processor.Clean("Intel(R) Core(TM) i9-14900K"));
            Equal("Intel Core Ultra 7 265K", Processor.Clean("Intel(R) Core(TM) Ultra 7 265K"));
            Equal(null, Processor.Clean(null)); Equal(null, Processor.Clean("  "));
            Equal("8 cœurs, 16 threads", Processor.Describe(X3D())); Equal("1 cœur, 1 thread", Processor.Describe(new Topology(new[] { 1UL })));
            True(!string.IsNullOrEmpty(Processor.Name), "le processeur de ce PC a un nom");
        }

        private static PowerModes Modes(string name, FakePower power) { return new PowerModes(Path.Combine(work, name), power); }
        private static PowerChoice ModeLine(PowerModes modes, string name) { return modes.Choices.Single(c => c.Name == name); }

        private static void Test_mode_d_alimentation_change_puis_origine_remise()
        {
            var power = new FakePower();
            string file = Path.Combine(work, "alim", "alimentation.json");
            PowerModes m = Modes("alim", power);
            Equal("Meilleure efficacité d'alimentation, Équilibre, Performances élevées, Performances élevées (mode de gestion), ProcessLight PowerPlan", string.Join(", ", m.Choices.Select(c => c.Name)));
            Equal(5, m.Choices.Select(c => c.Name).Distinct().Count()); power.HasModes = false; Equal("Utilisation normale, Performances élevées, ProcessLight PowerPlan", string.Join(", ", m.Choices.Select(c => c.Name))); power.HasModes = true; // Windows 10 : rien à distinguer
            Equal("Équilibre", m.Current.Name); Equal("Meilleure efficacité d'alimentation", m.OtherSource); Equal(false, m.CanRestore); Equal(0, power.Writes); Equal(false, File.Exists(file));

            // Sur secteur : la batterie garde son mode.
            m.Apply(ModeLine(m, "Performances élevées"));
            Equal("Performances élevées", m.Current.Name); Equal(PowerModes.Efficiency, power.Modes[1]); Equal(1, power.Writes);
            // Puis un autre mode de gestion, et sur batterie : l'origine reste celle du tout début, même après une relance.
            m.Apply(ModeLine(m, "Performances élevées")); Equal("Performances élevées", m.Current.Name);
            power.OnBattery = true; m = Modes("alim", power);
            m.Apply(ModeLine(m, "Équilibre")); Equal("Équilibre", m.Current.Name); Equal(PowerModes.Balanced, power.Current); Equal(PowerModes.Performance, power.Modes[0]);
            Equal("Équilibre sur secteur, Meilleure efficacité d'alimentation sur batterie", m.ToRestore);
            m.Restore();
            Equal(PowerModes.Normal, power.Modes[0]); Equal(PowerModes.Efficiency, power.Modes[1]); Equal(PowerModes.Balanced, power.Current);
            Equal(false, m.CanRestore); Equal(false, File.Exists(file));

            // Revenu au départ en choisissant dans la liste : plus rien à remettre.
            power.OnBattery = false;
            m.Apply(ModeLine(m, "Performances élevées")); Equal(true, m.CanRestore);
            m.Apply(ModeLine(m, "Équilibre")); Equal(false, m.CanRestore); Equal(false, File.Exists(file));

            // Mode de gestion d'origine supprimé depuis : le reste est quand même remis.
            power.Current = FakePower.High; m.Apply(ModeLine(m, "Performances élevées")); power.Plans.Remove(FakePower.High);
            m.Restore(); Equal(PowerModes.Balanced, power.Current); Equal(PowerModes.Normal, power.Modes[0]); Equal(false, m.CanRestore);

            // Windows 10 : pas de variantes, seulement les modes de gestion, sous leur nom Windows.
            var old = new FakePower { HasModes = false };
            m = Modes("alim-10", old);
            Equal("Utilisation normale, Performances élevées, ProcessLight PowerPlan", string.Join(", ", m.Choices.Select(c => c.Name))); Equal("Utilisation normale", m.Current.Name); Equal(null, m.OtherSource);
            m.Apply(ModeLine(m, "Performances élevées")); Equal("Utilisation normale", m.ToRestore); m.Restore(); Equal(FakePower.Balanced, old.Current);
        }

        /// <summary>Le profil livré avec ProcessLight n'entre dans Windows que si on le choisit, et en repart avec l'origine.</summary>
        private static void Test_profil_ProcessLight_ajoute_au_choix_puis_retire()
        {
            var power = new FakePower();
            PowerModes m = Modes("profil", power);
            Equal(false, m.Installed); Equal(2, power.Plans.Count); // seulement proposé
            m.Apply(ModeLine(m, PowerModes.OwnName));
            Equal(PowerModes.Own, power.Current); Equal(PowerModes.OwnName, m.Current.Name); Equal(true, m.Installed); Equal(1, m.Choices.Count(c => c.IsOwn));

            // Un autre mode, puis à nouveau le profil : ajouté une seule fois. Revenu à l'origine, il reste à le retirer.
            m = Modes("profil", power);
            m.Apply(ModeLine(m, "Équilibre")); Equal(true, m.Installed); Equal("Équilibre sur secteur, Meilleure efficacité d'alimentation sur batterie", m.ToRestore);
            int writes = power.Writes; m.Apply(ModeLine(m, PowerModes.OwnName)); Equal(writes + 1, power.Writes);
            m.Restore(); Equal(FakePower.Balanced, power.Current); Equal(2, power.Plans.Count); Equal(false, m.CanRestore);

            // Choisi hors de ProcessLight, ou mode d'origine supprimé depuis : il n'est jamais pris pour l'origine.
            power.Plans.Add(PowerModes.Own, new[] { 0, 0 }); power.Current = PowerModes.Own;
            m.Apply(ModeLine(m, "Performances élevées (mode de gestion)")); m.Restore(); Equal(FakePower.Balanced, power.Current); Equal(false, m.Installed);
            power.Current = FakePower.High; m.Apply(ModeLine(m, PowerModes.OwnName)); power.Plans.Remove(FakePower.High);
            m.Restore(); Equal(FakePower.Balanced, power.Current); Equal(false, m.Installed);

            // Ajouté à la main par l'utilisateur, sous un autre numéro : pas de doublon, et ProcessLight ne le retire pas.
            Guid his = Guid.NewGuid(); power.Plans.Add(his, new[] { 0, 0 });
            m.Apply(ModeLine(m, PowerModes.OwnName)); Equal(his, power.Current); Equal(false, m.Installed);
            m.Restore(); Equal(FakePower.Balanced, power.Current); Equal(true, power.Plans.ContainsKey(his));

            // Refusé par Windows : rien n'est ajouté.
            power.Plans.Remove(his); power.Refuses = true;
            Throws<System.ComponentModel.Win32Exception>(delegate { m.Apply(ModeLine(m, PowerModes.OwnName)); });
            Equal(false, m.Installed); Equal(false, m.CanRestore);

            // Le fichier rangé dans le programme est bien un profil d'alimentation, et porte ce nom.
            using (Stream profile = typeof(PowerModes).Assembly.GetManifestResourceStream("ProcessLight.pow"))
            using (var copy = new MemoryStream())
            {
                profile.CopyTo(copy);
                Equal("regf", System.Text.Encoding.ASCII.GetString(copy.ToArray(), 0, 4)); True(System.Text.Encoding.Unicode.GetString(copy.ToArray()).Contains(PowerModes.OwnName), "nom du profil");
            }
        }

        private static void Test_mode_d_alimentation_refuse_ou_illisible()
        {
            var power = new FakePower { Refuses = true };
            PowerModes m = Modes("alim-refus", power);
            Throws<System.ComponentModel.Win32Exception>(delegate { m.Apply(ModeLine(m, "Performances élevées")); });
            Equal(false, m.CanRestore); // rien n'a changé
            power.Refuses = false; power.Ignores = true;
            Throws<IOException>(delegate { m.Apply(ModeLine(m, "Performances élevées")); }); // Windows dit oui, mais garde l'ancien
            power.Ignores = false; m.Apply(ModeLine(m, "Performances élevées")); power.Refuses = true;
            Throws<System.ComponentModel.Win32Exception>(m.Restore);
            Equal(true, Modes("alim-refus", power).CanRestore); // l'origine n'est pas oubliée tant qu'elle n'est pas remise

            string file = Path.Combine(work, "alim-refus", "alimentation.json");
            foreach (string content in new[] { "{ pas du json", "", "{\"Plan\":\"x\"}", "{\"Plan\":\"" + FakePower.Balanced + "\",\"Mains\":\"x\"}" })
            {
                foreach (string aside in Directory.GetFiles(Path.GetDirectoryName(file), "*.illisible")) File.Delete(aside);
                File.WriteAllText(file, content);
                m = Modes("alim-refus", power);
                Equal(content, File.ReadAllText(m.RecoveredFrom)); Equal(false, m.CanRestore); Equal(true, m.Lost); Equal(true, Modes("alim-refus", power).Lost);
            }
        }

        private static RadioButton PowerLine(MainWindow ui, string name) { return Part<StackPanel>(ui, "PowerChoices").Children.OfType<RadioButton>().Single(b => ((PowerChoice)b.DataContext).Name == name); }

        private static void Test_page_Ce_PC()
        {
            Topology t = X3D();
            RuleStore s = Store("ce-pc", t);
            var power = new FakePower();
            MainWindow ui = Ui(Watching(s, new Engine(s, t), new SteamLink(s, s.DataDirectory, null, () => false, x => false), t), Short("ce-pc", power), null, new PowerModes(s.DataDirectory, power));
            ui.Window.WindowStartupLocation = WindowStartupLocation.Manual; ui.Window.Left = -4000; ui.Window.ShowActivated = false; ui.Window.ShowInTaskbar = false; ui.Window.Show();
            Func<string, string> text = name => Part<TextBlock>(ui, name).Text.Replace('\u00A0', ' ');
            Func<string> ticked = () => string.Join(", ", Part<StackPanel>(ui, "PowerChoices").Children.OfType<RadioButton>().Where(b => b.IsChecked == true).Select(b => ((PowerChoice)b.DataContext).Name));
            Button apply = Part<Button>(ui, "PowerApply"), restore = Part<Button>(ui, "PowerRestore");
            var none = new List<ProgramEntry>();

            Part<RadioButton>(ui, "NavPc").IsChecked = true;
            Equal(Processor.Name, text("ProcessorName")); Equal("8 cœurs, 16 threads", text("ProcessorCores"));
            Equal("Choisi dans Windows, sur secteur : Équilibre", text("PowerNow")); Equal("Équilibre", ticked()); Equal("ProcessLight n'a rien changé", text("PowerStatus"));
            Equal("Vaut sur secteur. Sur batterie, Windows garde « Meilleure efficacité d'alimentation ».", text("PowerNote"));
            Equal(false, apply.IsEnabled); Equal(Visibility.Collapsed, restore.Visibility);

            // Un choix attend « Appliquer », même quand l'état est relu.
            PowerLine(ui, "Performances élevées").IsChecked = true; ui.Update(none);
            Equal("Performances élevées", ticked()); Equal("Choix non appliqué", text("PowerStatus")); Equal(0, power.Writes); Equal(true, apply.IsEnabled);
            Press(apply);
            Equal(PowerModes.Performance, power.Modes[0]); Equal("Choisi dans Windows, sur secteur : Performances élevées", text("PowerNow")); Equal(false, apply.IsEnabled); Equal(Visibility.Visible, restore.Visibility);

            // Changé dans Windows pendant que la page est affichée, puis un refus.
            power.Current = FakePower.High; ui.Update(none);
            Equal("Performances élevées (mode de gestion)", ticked()); Equal("Ce mode vaut sur secteur et sur batterie.", text("PowerNote"));
            power.Refuses = true; PowerLine(ui, "Équilibre").IsChecked = true; Press(apply);
            True(text("PowerStatus").StartsWith("Impossible : "), text("PowerStatus")); Equal(true, apply.IsEnabled); Equal("Choisi dans Windows, sur secteur : Performances élevées (mode de gestion)", text("PowerNow"));
            power.Refuses = false; Press(restore);
            Equal(PowerModes.Normal, power.Modes[0]); Equal(FakePower.Balanced, power.Current); Equal("Équilibre", ticked()); Equal("Mode d'origine remis.", text("PowerStatus")); Equal(Visibility.Collapsed, restore.Visibility);

            // Économiseur d'énergie : la page prévient que le mode choisi ne compte pas, puis se tait. Rien n'est changé dans Windows.
            Func<bool> blocked = () => Part<TextBlock>(ui, "PowerBlocked").Visibility == Visibility.Visible;
            int writes = power.Writes;
            Equal(false, blocked()); power.SaverOn = true; ui.Update(none); Equal(true, blocked()); Equal("Équilibre", ticked());
            PowerLine(ui, "Performances élevées (mode de gestion)").IsChecked = true; Equal(false, blocked()); // pas constaté pour un mode de gestion : rien n'est affirmé
            PowerLine(ui, "Performances élevées").IsChecked = true; Equal(true, blocked()); Press(apply); Equal(true, blocked()); Equal("Performances élevées", ticked());
            power.SaverOn = false; ui.Update(none); Equal(false, blocked()); Press(restore); Equal(writes + 2, power.Writes);

            // Le profil de ProcessLight : ajouté au clic, retiré avec l'origine, et la page le dit.
            PowerLine(ui, PowerModes.OwnName).IsChecked = true; Press(apply);
            Equal(PowerModes.Own, power.Current); Equal(PowerModes.OwnName, ticked()); True(text("PowerNote").StartsWith("Profil prévu pour le secteur"), text("PowerNote"));
            Press(restore); Equal("Mode d'origine remis. Profil « ProcessLight PowerPlan » retiré de Windows.", text("PowerStatus")); Equal(false, power.Plans.ContainsKey(PowerModes.Own)); Equal(Visibility.Collapsed, restore.Visibility);

            // Sans batterie, il n'est jamais question de secteur.
            power.HasBattery = false; ui.Update(none);
            Equal("Choisi dans Windows : Équilibre", text("PowerNow")); Equal(Visibility.Collapsed, Part<TextBlock>(ui, "PowerNote").Visibility);
            ui.Window.Close();
        }

        private static void Test_tout_remettre_rend_le_mode_d_alimentation()
        {
            var b = new Bench("remise-alim", Config);
            Equal(false, b.Words.Contains("Mode d'alimentation")); // jamais changé : la ligne n'apparaît pas
            b.Modes.Apply(ModeLine(b.Modes, "Performances élevées (mode de gestion)"));
            Equal("Mode d'origine remis : Équilibre sur secteur, Meilleure efficacité d'alimentation sur batterie.", b.Step("Mode d'alimentation").Text);
            Equal(ResetState.Planned, b.Step("Mode d'alimentation").State); Equal(FakePower.High, b.Power.Current);

            // Refusé, ProcessLight relancé, puis accepté : la demande va jusqu'au bout.
            b.Power.Refuses = true; b.Reset.Start(new ProgramEntry[0]);
            Equal("Bloqué", b.Step("Mode d'alimentation").Word); Equal(false, b.Reset.Finished);
            b.Power.Refuses = false; b.Reopen(); b.Pass();
            Equal(true, b.Reset.Finished); Equal("Fait", b.Step("Mode d'alimentation").Word); Equal(FakePower.Balanced, b.Power.Current);

            // Le profil de ProcessLight part avec le reste, même si un autre mode a été choisi depuis.
            b.Modes.Apply(ModeLine(b.Modes, PowerModes.OwnName)); b.Modes.Apply(ModeLine(b.Modes, "Équilibre"));
            True(b.Step("Mode d'alimentation").Text.Replace('\u00A0', ' ').EndsWith("Profil « ProcessLight PowerPlan » retiré de Windows."), b.Step("Mode d'alimentation").Text);
            b.Reset.Start(new ProgramEntry[0]); b.Pass(); Equal(true, b.Reset.Finished); Equal(false, b.Modes.Installed);

            // Changé à nouveau : ce n'est plus terminé.
            b.Modes.Apply(ModeLine(b.Modes, "Performances élevées")); Equal(ResetState.Planned, b.Step("Mode d'alimentation").State); Equal(false, b.Reset.Finished);
            b.Keys.Dispose();
        }

        /// <summary>Le vrai Windows, en lecture seule.</summary>
        private static void Test_modes_reels_de_Windows_lus_sans_rien_modifier()
        {
            string folder = Path.Combine(work, "alim-reel");
            using (var power = new WindowsPowerPlan())
            {
                var m = new PowerModes(folder, power);
                True(m.Choices.Count > 0 && m.Choices.All(c => !string.IsNullOrEmpty(c.Name) && !string.IsNullOrEmpty(c.Effect)), "des modes, tous nommés");
                True(m.Choices.Any(c => c.Plan == power.Active()), "le mode actif est dans la liste");
                Equal(m.Installed, m.ToRestore != null); Equal(false, Directory.Exists(folder)); // déjà ajouté sur ce PC par le vrai ProcessLight : il propose de le retirer
            }
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string type, string title);
        [DllImport("user32.dll")] private static extern int GetWindowThreadProcessId(IntPtr window, out int pid);
        [DllImport("user32.dll")] private static extern IntPtr SendMessage(IntPtr window, int message, IntPtr w, IntPtr l);

        /// <summary>Fait comme si Windows signalait le raccourci, sans toucher au clavier ni au ProcessLight de l'utilisateur.</summary>
        private static void Press(int id)
        {
            int pid;
            for (IntPtr w = IntPtr.Zero; (w = FindWindowEx(new IntPtr(-3), w, null, "ProcessLight.Raccourcis")) != IntPtr.Zero; )
                if (GetWindowThreadProcessId(w, out pid) != 0 && pid == Process.GetCurrentProcess().Id) { SendMessage(w, 0x0312, new IntPtr(id), IntPtr.Zero); return; }
            throw new Exception("raccourcis pas à l'écoute");
        }

        private static void Test_raccourcis_des_threads_courts()
        {
            var power = new FakePower();
            ShortThreads s = Short("courts-touches", power);
            var beeps = new List<string>();
            using (var keys = new Hotkeys(s, (times, pitch, length) => beeps.Add(times + "x" + pitch)))
            {
                Equal(false, keys.Enabled); // jamais actifs sans qu'on le demande
                keys.Enabled = true;
                for (int i = 0; i < 4; i++) Press(0); // Alt+V
                Equal("1x880 2x880 3x880 1x880", string.Join(" ", beeps));
                beeps.Clear();
                for (int i = 0; i < 6; i++) Press(1); // Alt+X
                Equal("2x880 3x880 4x880 5x880 6x880 1x880", string.Join(" ", beeps));
                Equal(0, power.Plans[FakePower.Balanced][0]);

                beeps.Clear(); power.Refuses = true; Press(0);
                Equal("1x220", beeps.Single()); True(keys.LastError != null, "refus expliqué"); Equal(0, s.Asked.Value);
                power.Refuses = false; Press(0);
                Equal(null, keys.LastError);

                using (var second = new Hotkeys(Short("courts-touches", power), delegate { })) // choix gardé au démarrage suivant
                {
                    Equal(true, second.Enabled);
                    Equal("Alt+V Alt+X", string.Join(" ", second.Taken)); // une combinaison déjà prise est signalée
                }
                keys.Enabled = false;
                Throws<Exception>(delegate { Press(0); });
                Equal(false, Short("courts-touches", power).WantsHotkeys);
            }
        }

        /// <summary>Le vrai Windows, en lecture seule : la valeur annoncée est bien celle du mode actif.</summary>
        private static void Test_valeur_reelle_de_Windows_lue_sans_rien_modifier()
        {
            using (var power = new WindowsPowerPlan())
            {
                True(power.Supported, "réglage présent sur ce Windows");
                for (int i = 0; i < 100 && !power.InForce.HasValue; i++) Thread.Sleep(20);
                int ac, dc;
                power.Read(power.Active(), out ac, out dc);
                Equal(System.Windows.Forms.SystemInformation.PowerStatus.PowerLineStatus == System.Windows.Forms.PowerLineStatus.Offline ? dc : ac, power.InForce.Value);
                True(!string.IsNullOrEmpty(power.NameOf(power.Active())), "nom du mode actif");
                Equal(null, power.NameOf(Guid.NewGuid()));
            }
        }

        // ---- Mises à jour : un faux GitHub sur ce PC, aucune demande ne sort ----

        private sealed class FakeGitHub : IDisposable
        {
            private readonly System.Net.HttpListener listener = new System.Net.HttpListener();
            private readonly string root;
            public string Json;
            public byte[] File = new byte[0];
            public int Status = 200;
            public string Address { get { return root + "latest"; } }

            public FakeGitHub()
            {
                var free = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
                free.Start();
                root = "http://localhost:" + ((System.Net.IPEndPoint)free.LocalEndpoint).Port + "/";
                free.Stop();
                listener.Prefixes.Add(root);
                listener.Start();
                new Thread(Serve) { IsBackground = true }.Start();
            }

            private void Serve()
            {
                try
                {
                    while (true)
                    {
                        System.Net.HttpListenerContext c = listener.GetContext();
                        byte[] data = c.Request.Url.AbsolutePath == "/latest" ? System.Text.Encoding.UTF8.GetBytes(Json) : File;
                        try
                        {
                            c.Response.StatusCode = Status;
                            c.Response.ContentLength64 = data.Length;
                            c.Response.OutputStream.Write(data, 0, data.Length);
                            c.Response.Close();
                        }
                        catch (System.Net.HttpListenerException) { c.Response.Abort(); } // le client a coupé : au suivant
                    }
                }
                catch (System.Net.HttpListenerException) { }
                catch (ObjectDisposedException) { }
            }

            /// <summary>Publie comme publier.ps1 : une étiquette, des nouveautés, un fichier et son empreinte.</summary>
            public void Publish(string tag, string program, string notes = "", string digest = null)
            {
                File = System.IO.File.ReadAllBytes(program);
                using (var sha = System.Security.Cryptography.SHA256.Create())
                    digest = digest ?? BitConverter.ToString(sha.ComputeHash(File)).Replace("-", "").ToLowerInvariant();
                Json = new System.Web.Script.Serialization.JavaScriptSerializer().Serialize(new
                {
                    tag_name = tag, body = notes, draft = false, id = 12345678901L,
                    assets = new[] { new { name = "notes.txt", digest = "sha256:00", size = 1, browser_download_url = root + "notes" }, new { name = "ProcessLight.exe", digest = "sha256:" + digest, size = File.Length, browser_download_url = root + "programme" } }
                });
            }

            public void Dispose() { listener.Close(); }
        }

        /// <summary>
        /// Vrai petit programme avec ce numéro de version. Lancé, il note ses arguments à côté de lui puis attend d'être fermé par le test.
        /// Deux minutes, plus que toutes les attentes d'un test : avec 20 s, sur une machine lente de GitHub, l'ancienne version se fermait avant que la nouvelle soit vue (2026-12-24).
        /// </summary>
        private static string Build(string folder, string version, string name = "ProcessLight")
        {
            string path = Path.Combine(work, folder, name + ".exe");
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            using (var compiler = new Microsoft.CSharp.CSharpCodeProvider())
            {
                var result = compiler.CompileAssemblyFromSource(new System.CodeDom.Compiler.CompilerParameters { GenerateExecutable = true, OutputAssembly = path, CompilerOptions = "/target:winexe" },
                    "[assembly: System.Reflection.AssemblyVersion(\"" + version + "\")] static class P { static void Main(string[] a) { System.IO.File.WriteAllText(System.Reflection.Assembly.GetExecutingAssembly().Location + \".lance\", \"" + version + "|\" + string.Join(\"|\", a)); System.Threading.Thread.Sleep(120000); } }");
                Equal(0, result.Errors.Count);
            }
            return path;
        }

        private static string VersionOf(string path) { return AssemblyName.GetAssemblyName(path).Version.ToString(3); }

        private static void Test_mise_a_jour_proposee_seulement_si_plus_recente()
        {
            string program = Build("maj-numeros", "1.2.0.0");
            using (var hub = new FakeGitHub())
            {
                foreach (var c in new Dictionary<string, string> { { "v1.2.0", null }, { "v1.2", null }, { "v1.1.9", null }, { "v1.2.1", "1.2.1" }, { "1.10.0", "1.10.0" }, { "v2.0", "2.0.0" } })
                {
                    hub.Publish(c.Key, program, "Première ligne\r\n- cœurs");
                    var updater = new Updater(program, new Version(1, 2, 0, 0), hub.Address);
                    updater.Check();
                    Equal(null, updater.LastError);
                    Equal(c.Value, updater.Available == null ? null : updater.Available.Name);
                    if (c.Value != null) Equal("Première ligne\r\n- cœurs", updater.Available.Notes);
                }

                // Version retirée de GitHub : le bouton disparaît.
                hub.Publish("v3.0.0", program);
                var u = new Updater(program, new Version(1, 2, 0, 0), hub.Address);
                Equal(true, u.Due(false));
                u.Check(); True(u.Available != null, "3.0.0 proposée");
                Equal(false, u.Due(true));
                hub.Publish("v1.2.0", program); u.Check(); Equal(null, u.Available);
            }
        }

        private static void Test_mise_a_jour_sans_reseau_ou_reponse_bizarre()
        {
            string program = Build("maj-panne", "1.0.0.0"), dead;
            using (var hub = new FakeGitHub())
            {
                dead = hub.Address;
                hub.Publish("v2.0.0", program);
                var u = new Updater(program, new Version(1, 0), hub.Address);
                u.Check();
                foreach (string json in new[] { "", "null", "[]", "{}", "12", "<html>", "{\"tag_name\":\"demain\"}", "{\"tag_name\":\"v3.0.0\"}", "{\"tag_name\":\"v3.0.0\",\"assets\":[null,{\"name\":\"ProcessLight.exe\"}]}", new string('[', 5000) })
                {
                    hub.Json = json; u.Check();
                    Equal("Réponse de GitHub illisible", u.LastError);
                    Equal("2.0.0", u.Available.Name); // ce qui était trouvé reste proposé
                }
                hub.Json = new string(' ', 2000000); u.Check(); True(u.LastError != null, "réponse démesurée refusée");
                hub.Json = "{}"; hub.Status = 404; u.Check(); Equal("Aucune version publiée", u.LastError);
                hub.Status = 403; u.Check(); Equal("GitHub injoignable", u.LastError);
            }
            var off = new Updater(program, new Version(1, 0), dead);
            off.Check(); Equal("GitHub injoignable", off.LastError); Equal(null, off.Available);
            Equal(false, new Updater(program, new Version(1, 0), null).Due(true)); // aucun dépôt : ne cherche jamais
        }

        /// <summary>Supprime ce fichier dès qu'il existe et que plus personne ne l'écrit.</summary>
        private static bool Gone(string file)
        {
            if (!File.Exists(file)) return false;
            try { File.Delete(file); return true; } catch (IOException) { return false; }
        }

        private static void Test_mise_a_jour_remplace_le_programme_ouvert_et_le_rouvre()
        {
            string program = Build("maj é (x86)", "1.0.0.0"), next = Build("maj-suivante", "1.1.0.0");
            Process old = Spawn(program, ""); started.Add(old); // un programme ouvert ne peut pas être écrasé
            using (var hub = new FakeGitHub())
            {
                hub.Publish("v1.1.0", next);
                var u = new Updater(program, new Version(1, 0), hub.Address);
                u.Check(); u.Install(u.Available);
                Equal(true, u.Installed); Equal(false, u.Due(true));
                Equal("1.1.0", VersionOf(program));
                Equal(false, old.HasExited);

                string trace = program + ".lance";
                for (int i = 0; i < Patience && !Gone(trace); i++) Thread.Sleep(50); // écrit par l'ancienne version à son démarrage
                Equal(null, u.Restart(new[] { "--donnees", @"C:\Mes règles\", "" }));
                WaitFor("ProcessLight", 2);
                for (int i = 0; i < Patience && !File.Exists(trace); i++) Thread.Sleep(50);
                Thread.Sleep(100);
                Equal(@"1.1.0.0|--donnees|C:\Mes règles\|", File.ReadAllText(trace));

                // La nouvelle version efface l'ancienne, une fois celle-ci fermée.
                var after = new Updater(program, new Version(1, 1), hub.Address);
                after.Check(); Equal(null, after.Available);
                True(File.Exists(program + ".ancien"), "encore ouverte, donc gardée");
                old.Kill(); old.WaitForExit();
                after.Check();
                Equal("ProcessLight.exe ProcessLight.exe.lance", string.Join(" ", Directory.GetFiles(Path.GetDirectoryName(program)).Select(Path.GetFileName).OrderBy(f => f)));
            }
            KillAll("ProcessLight");
        }

        private static void Test_mise_a_jour_douteuse_refusee_sans_rien_changer()
        {
            string program = Build("maj-douteuse", "1.0.0.0"), next = Build("maj-bonne", "1.1.0.0"), other = Build("maj-autre", "1.1.0.0", "Autre");
            string text = Path.Combine(work, "maj.txt");
            File.WriteAllText(text, "pas un programme");
            using (var hub = new FakeGitHub())
            {
                var publish = new Action[]
                {
                    delegate { hub.Publish("v1.1.0", next, "", new string('0', 64)); }, // fichier abîmé ou remplacé
                    delegate { hub.Publish("v1.2.0", next); },                          // numéro oublié dans le programme
                    delegate { hub.Publish("v1.1.0", other); },                         // autre programme
                    delegate { hub.Publish("v1.1.0", text); }
                };
                foreach (Action p in publish)
                {
                    p();
                    var u = new Updater(program, new Version(1, 0), hub.Address);
                    u.Check();
                    Throws<IOException>(delegate { u.Install(u.Available); });
                    Equal(false, u.Installed);
                    Equal("1.0.0", VersionOf(program));
                    Equal(1, Directory.GetFiles(Path.GetDirectoryName(program)).Length);
                }
            }
        }

        private static void Test_mise_a_jour_qui_ne_s_ouvre_pas_rend_l_ancienne()
        {
            string program = Build("maj-bloquee", "1.0.0.0");
            using (var hub = new FakeGitHub())
            {
                hub.Publish("v1.1.0", Build("maj-bloquee-suivante", "1.1.0.0"));
                var u = new Updater(program, new Version(1, 0), hub.Address);
                u.Check(); u.Install(u.Available);
                File.Delete(program); // comme un antivirus qui la met en quarantaine
                True(u.Restart(new string[0]) != null, "raison donnée");
                WaitFor("ProcessLight", 1);
                Equal("1.0.0", VersionOf(program));
            }
            KillAll("ProcessLight");
        }

        // ---- Pages ----

        /// <summary>Clé de registre des essais, à la place de celle où Windows lit ce qu'il doit ouvrir au démarrage.</summary>
        private static readonly string RunKey = @"Software\ProcessLight.Tests." + Process.GetCurrentProcess().Id;

        private static Watch Watching(RuleStore s, Engine engine, SteamLink link, Topology t, Func<DateTime> clock = null) { return new Watch(s, engine, link, t, new Journal(s.DataDirectory), clock); }

        private static MainWindow Ui(Watch watch, ShortThreads shortThreads, Updater updater = null, PowerModes powerModes = null)
        {
            var keys = new Hotkeys(shortThreads);
            AutoStart startup = FakeStartup(watch);
            powerModes = powerModes ?? new PowerModes(watch.Store.DataDirectory, new FakePower());
            return new MainWindow(watch, shortThreads, powerModes, keys, updater ?? new Updater(Path.Combine(work, "ProcessLight.exe"), new Version(1, 0), null), startup, new Reset(watch, shortThreads, powerModes, keys, startup, Desktop(watch)));
        }

        /// <summary>Un démarrage avec Windows et un Bureau d'essai par dossier de données : les vrais ne sont pas touchés.</summary>
        private static AutoStart FakeStartup(Watch watch) { return new AutoStart("ProcessLight", "\"essai.exe\" --fond", RunKey + "\\" + Path.GetFileName(watch.Store.DataDirectory)); }
        private static string Desktop(Watch watch) { return Directory.CreateDirectory(watch.Store.DataDirectory + " bureau").FullName; }

        private static T Part<T>(MainWindow ui, string name) where T : class { return (T)ui.Window.FindName(name); }
        private static void Press(Button button) { button.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent)); }
        /// <summary>« Enregistrer », puis oui au message de confirmation.</summary>
        private static void SaveRule(MainWindow ui)
        {
            Press(Part<Button>(ui, "Save"));
            Equal(Visibility.Visible, Part<FrameworkElement>(ui, "AskPane").Visibility);
            Press(Part<Button>(ui, "AskConfirm"));
        }
        /// <summary>« Supprimer la règle », puis oui au message de confirmation.</summary>
        private static void DeleteRule(MainWindow ui)
        {
            Press(Part<Button>(ui, "Delete"));
            Equal(Visibility.Visible, Part<FrameworkElement>(ui, "AskPane").Visibility);
            Press(Part<Button>(ui, "AskConfirm"));
        }
        private static void Settle(MainWindow ui) { ui.Window.Dispatcher.Invoke(new Action(delegate { }), DispatcherPriority.ApplicationIdle); }

        private static void Test_changer_de_page_garde_le_programme_et_les_choix_en_cours()
        {
            Topology t = X3D();
            var store = new RuleStore(Path.Combine(work, "pages"), t);
            var power = new FakePower();
            ShortThreads shortThreads = Short("pages", power);
            var link = new SteamLink(store, work, FakeSteam("steam-pages", Config), () => true, id => true);
            var ui = Ui(Watching(store, new Engine(store, t), link, t), shortThreads);
            var programs = new List<ProgramEntry> { new ProgramEntry { Exe = "Discord.exe", Title = "Discord", Count = 1, HasWindow = true, Masks = new List<ulong> { t.All } } };
            ui.Update(programs);
            ui.Select("Discord.exe");
            Press(Part<WrapPanel>(ui, "Presets").Children.OfType<Button>().Single(b => (string)b.Content == "Sans cœur 0"));

            // La liste se relit sans cesse : elle ne doit pas ramener de force à la page des cœurs.
            ui.OpenShortThreads();
            ui.Update(programs);
            Equal(Visibility.Visible, Part<Grid>(ui, "ShortPane").Visibility); Equal(Visibility.Collapsed, Part<Grid>(ui, "CoresPage").Visibility);
            RadioButton first = Part<StackPanel>(ui, "ShortChoices").Children.OfType<RadioButton>().First();
            first.IsChecked = true;

            Part<RadioButton>(ui, "NavCores").IsChecked = true;
            ui.Update(programs);
            Equal(Visibility.Visible, Part<Grid>(ui, "CoresPage").Visibility); Equal(Visibility.Collapsed, Part<Grid>(ui, "ShortPane").Visibility);
            Equal("Discord", Part<TextBlock>(ui, "DTitle").Text); Equal("14 threads sur 16", Part<TextBlock>(ui, "CoresCount").Text);
            Equal(0, store.All().Count); // gardé à l'écran, pas enregistré

            ui.OpenShortThreads();
            Equal(true, first.IsChecked == true); Equal("Choix non appliqué", Part<TextBlock>(ui, "ShortStatus").Text);
            Equal("5 4", string.Join(" ", power.Plans[FakePower.Balanced]));
            Press(Part<Button>(ui, "ShortApply")); Settle(ui);
            Equal("0 0", string.Join(" ", power.Plans[FakePower.Balanced])); Equal(false, Part<Button>(ui, "ShortApply").IsEnabled);

            // Changé par un autre outil pendant qu'on est ailleurs : le point rouge le signale depuis n'importe quelle page.
            Part<RadioButton>(ui, "NavSettings").IsChecked = true;
            Equal(Visibility.Collapsed, Part<FrameworkElement>(ui, "ShortAlert").Visibility);
            power.Write(FakePower.Balanced, 3, 3); Settle(ui);
            Equal(Visibility.Visible, Part<FrameworkElement>(ui, "ShortAlert").Visibility);
            ui.Window.Close();
        }

        // ---- Mode sombre et mode clair ----

        private static Color ColorOf(Brush brush) { return ((SolidColorBrush)brush).Color; }

        private static MainWindow ThemeUi(string id)
        {
            Topology t = X3D();
            RuleStore s = Store(id, t);
            return Ui(Watching(s, new Engine(s, t), new SteamLink(s, s.DataDirectory, null, () => false, x => false), t), Short(id, new FakePower()));
        }

        private static void Test_mode_clair_applique_tout_de_suite_et_garde()
        {
            string file = Path.Combine(Store("apparence").DataDirectory, "apparence.json");
            Dictionary<string, Color> dark = Theme.Colors(false), light = Theme.Colors(true);
            Store("apparence", X3D()).Save(new Rule { Exe = "cs2.exe", Title = "Counter-Strike 2", Protected = true, MaskValue = 1, AppId = 730 });
            MainWindow ui = ThemeUi("apparence");
            ui.Update(new List<ProgramEntry> { new ProgramEntry { Exe = "cs2.exe", Title = "Counter-Strike 2", Kind = Kind.Protected, Locked = true, AppId = 730, Count = 1 } });
            ui.Select("cs2.exe");
            ui.OpenShortThreads();
            Func<MainWindow, string> shown = w => ColorOf(w.Window.Background) + " " + ColorOf(Part<TextBlock>(w, "DTitle").Foreground) + " " + ColorOf(Part<TextBlock>(w, "Status").Foreground) + " " + ColorOf(Part<TextBlock>(w, "ShortWord").Foreground);
            Func<Dictionary<string, Color>, string> expected = c => c["Back"] + " " + c["Text"] + " " + c["Muted"] + " " + c["Muted"];
            Equal(expected(dark), shown(ui)); Equal(true, Part<RadioButton>(ui, "ThemeDark").IsChecked == true);
            Equal(false, File.Exists(file)); // rien d'écrit tant que rien n'est choisi

            // Tout change d'un coup, y compris les couleurs posées par le code.
            Part<RadioButton>(ui, "ThemeLight").IsChecked = true;
            Equal(expected(light), shown(ui)); Equal(Visibility.Collapsed, Part<TextBlock>(ui, "ThemeProblem").Visibility);
            ui.Window.Close();

            // Gardé à la réouverture, dans un sens comme dans l'autre.
            ui = ThemeUi("apparence");
            Equal(expected(light).Split(' ')[0], ColorOf(ui.Window.Background).ToString()); Equal(true, Part<RadioButton>(ui, "ThemeLight").IsChecked == true);
            Part<RadioButton>(ui, "ThemeDark").IsChecked = true;
            ui.Window.Close();
            ui = ThemeUi("apparence");
            Equal(dark["Back"], ColorOf(ui.Window.Background));

            // Le disque refuse : les couleurs changent, et la page dit que ce choix sera perdu.
            using (new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.None)) Part<RadioButton>(ui, "ThemeLight").IsChecked = true;
            Equal(light["Back"], ColorOf(ui.Window.Background)); Equal(Visibility.Visible, Part<TextBlock>(ui, "ThemeProblem").Visibility);
            Equal(false, new Theme(Path.GetDirectoryName(file)).Light);
            Part<RadioButton>(ui, "ThemeDark").IsChecked = true;
            Equal(Visibility.Collapsed, Part<TextBlock>(ui, "ThemeProblem").Visibility);
            ui.Window.Close();
        }

        private static void Test_choix_du_mode_illisible_signale_et_mis_de_cote()
        {
            string folder = Store("apparence-abimee").DataDirectory, file = Path.Combine(folder, "apparence.json");
            Directory.CreateDirectory(folder);
            File.WriteAllText(file, "{\"Light\":tr");
            MainWindow ui = ThemeUi("apparence-abimee");
            Equal(Theme.Colors(false)["Back"], ColorOf(ui.Window.Background));
            Equal(Visibility.Visible, Part<FrameworkElement>(ui, "ProblemCard").Visibility);
            Equal(1, Directory.GetFiles(folder, "apparence.json.*.illisible").Length);
            ui.Window.Close();
            File.WriteAllText(file, "{\"Light\":true}");
            Deny(file, true);
            var refused = new Theme(folder);
            Equal(false, refused.Light); True(refused.Problem != null, "raison donnée");
            Deny(file, false);
            Equal(true, new Theme(folder).Light);
        }

        private static void Test_couleurs_toutes_definies_et_textes_lisibles_dans_les_deux_modes()
        {
            string xaml;
            using (var reader = new StreamReader(Assembly.GetExecutingAssembly().GetManifestResourceStream("MainWindow.xaml"))) xaml = reader.ReadToEnd();
            List<string> used = Regex.Matches(xaml, @"\{DynamicResource (\w+)\}").Cast<Match>().Select(m => m.Groups[1].Value).Distinct().ToList();
            IEnumerable<string> own = Regex.Matches(xaml, "x:Key=\"(\\w+)\"").Cast<Match>().Select(m => m.Groups[1].Value); // une largeur de colonne, par exemple
            Equal("", string.Join(" ", used.Except(Theme.Colors(false).Keys).Except(own))); // un nom mal écrit ne donnerait aucune erreur, juste un élément sans couleur
            Equal("", string.Join(" ", Regex.Matches(xaml, "\"#[0-9A-Fa-f]{3,8}\"").Cast<Match>().Select(m => m.Value))); // une couleur fixe ne suivrait pas le mode

            Func<byte, double> linear = v => v / 255.0 <= 0.03928 ? v / 255.0 / 12.92 : Math.Pow((v / 255.0 + 0.055) / 1.055, 2.4);
            Func<Color, double> luminance = c => 0.2126 * linear(c.R) + 0.7152 * linear(c.G) + 0.0722 * linear(c.B);
            var pairs = new Dictionary<string, string>
            {
                { "Text", "Back Panel Card Field Hover Selected Raised Heat0 Heat1 Heat2 Heat3 Heat4" }, { "Muted", "Back Panel Card Field Hover Selected" }, { "Good", "Card" },
                { "Bad", "Back Panel Card Hover Selected" }, { "AccentText", "Back Panel Card Hover Selected" }, { "OnAccent", "Accent" }
            };
            foreach (bool light in new[] { false, true })
                foreach (KeyValuePair<string, string> pair in pairs)
                    foreach (string back in pair.Value.Split(' '))
                    {
                        double a = luminance(Theme.Colors(light)[pair.Key]), b = luminance(Theme.Colors(light)[back]), contrast = (Math.Max(a, b) + 0.05) / (Math.Min(a, b) + 0.05);
                        True(contrast >= 4.5, pair.Key + " lisible sur " + back + (light ? " en clair" : " en sombre") + ", contraste " + contrast.ToString("0.0")); // seuil WCAG AA
                    }
        }

        // ---- Processus ----

        private static ProcInfo Busy(int pid, string name, long cpu, long memory, long transferred, long created = 1) { return new ProcInfo { Pid = pid, Name = name, CreateTime = created, CpuTime = cpu, Memory = memory, Transferred = transferred }; }
        private static GpuShare Share(int pid, int gpu, int engine, string type, double percent) { return new GpuShare { Pid = pid, Gpu = gpu, Engine = engine, Type = type, Percent = percent }; }
        private static Dictionary<string, ProcInfo> Earlier(params ProcInfo[] list) { return list.ToDictionary(p => Originals.Id(p.Pid, p.CreateTime)); }

        private static void Test_consommation_calculee_entre_deux_mesures()
        {
            const double Second = 1e7;
            var open = new List<ProcInfo> { Busy(10, "Discord.exe", 3000000, 100, 5000), Busy(11, "discord.exe", 2000000, 50, 0), Busy(12, "neuf.exe", 1000000, 7, 300), Busy(13, "repris.exe", 1000000, 1, 0, 9) };
            var before = Earlier(Busy(10, "Discord.exe", 1000000, 90, 1000), Busy(11, "discord.exe", 1000000, 50, 0), Busy(13, "ancien.exe", 9000000, 1, 900000));
            var gpu = new List<GpuShare>
            {
                Share(10, 0, 0, "3D", 10), Share(10, 0, 7, "Video Encode", 12), Share(11, 0, 0, "3D", 5), // 15 % de 3D à eux deux : c'est plus que l'encodage
                Share(12, 1, 0, "3D", 0), Share(12, 0, 4, "Copy", 0.01), Share(12, 0, 0, "3D", 0)
            };
            UsageReading r = Usage.Read(open, before, 2 * Second, gpu, 10);
            Equal(4, r.Count); Equal(3, r.Programs.Count);
            Consumption discord = r.Programs.Single(p => p.Exe == "Discord.exe"), fresh = r.Programs.Single(p => p.Exe == "neuf.exe"), reused = r.Programs.Single(p => p.Exe == "repris.exe");
            Equal(1.5, Math.Round(discord.Cpu.Value, 3)); Equal(150L, discord.Memory); Equal(2000.0, discord.Transfer.Value);
            Equal(15.0, discord.Gpu.Value); Equal("GPU 0 - 3D", discord.Engine);
            Equal("GPU 0 - Video Encode", discord.Processes.Single(p => p.Pid == 10).Engine); Equal(12.0, discord.Processes.Single(p => p.Pid == 10).Gpu.Value);
            Equal(0.5, Math.Round(fresh.Cpu.Value, 3)); Equal(150.0, fresh.Transfer.Value); // ouvert entre les deux mesures : tout compte
            Equal("GPU 0 - 3D", fresh.Engine); // au repos, toujours le même nom
            Equal(0.5, Math.Round(reused.Cpu.Value, 3)); // même numéro, autre programme : rien à voir avec l'ancien
            Equal(0.0, reused.Gpu.Value); Equal(null, reused.Engine);
            Equal(15.0, r.Gpu.Value); Equal(2150.0, r.Transfer.Value);

            // Première mesure, et Windows muet sur la carte graphique : « inconnu », pas zéro.
            r = Usage.Read(open, null, 0, null, 10);
            Equal(false, r.Gpu.HasValue || r.Transfer.HasValue || r.Programs.Any(p => p.Cpu.HasValue || p.Transfer.HasValue || p.Gpu.HasValue));
            Equal(150L, r.Programs[0].Memory);
        }

        private static void Test_mesures_vraies_meme_sur_un_programme_qui_refuse_d_etre_ouvert()
        {
            // Sa propre mémoire et ses propres lectures, comparées à ce que Windows en dit.
            int me = Process.GetCurrentProcess().Id;
            string file = Path.Combine(work, "lecture.bin");
            File.WriteAllBytes(file, new byte[30 << 20]);
            ProcInfo first = Snap(me);
            var kept = new byte[100 << 20];
            for (int i = 0; i < kept.Length; i += 4096) kept[i] = 1;
            Equal(30 << 20, File.ReadAllBytes(file).Length);
            ProcInfo second = Snap(me);
            True(second.Transferred - first.Transferred >= 30 << 20, "lecture comptée");
            True(second.Memory - first.Memory > 60 << 20, "mémoire comptée, " + (second.Memory - first.Memory));
            GC.KeepAlive(kept);

            Process p = Fake("occupemesure.exe", "--bruler 20 \"" + Path.Combine(work, "occupemesure.txt") + "\"");
            WaitFor("occupemesure", 1);
            Refuse(p, true, true);
            ulong unread;
            Equal(ApplyResult.Denied, Affinity.Read(Snap(p.Id), Kind.Normal, out unread));
            Topology t = Topology.Detect();
            RuleStore s = Store("mesure", t);
            Watch watch = Watching(s, new Engine(s, t), new SteamLink(s, s.DataDirectory, null, () => false, x => false), t);
            watch.Pass(true);
            Equal(null, watch.Usage.Last); // page fermée : rien n'est mesuré
            watch.Usage.Wanted = true;
            watch.Pass(true);
            Equal(false, watch.Usage.Last.Programs.Any(c => c.Cpu.HasValue)); // il en faut deux
            Thread.Sleep(1000);
            watch.Pass(true);
            Equal(0, watch.Errors.Count);
            UsageReading r = watch.Usage.Last;
            Consumption busy = r.Programs.Single(c => c.Exe == "occupemesure.exe");
            True(busy.Cpu.Value > 50.0 / Environment.ProcessorCount, "processeur mesuré, " + busy.Cpu); True(busy.Memory > 1 << 20, "mémoire mesurée");
            True(r.Programs.Any(c => c.Exe == "svchost.exe" && c.Processes.Count > 1), "Windows compris");
            True(r.Memory > 0 && r.Memory <= 100 && r.Installed > 1L << 30, "mémoire du PC");
            True(r.GpuProblem != null || r.Gpu.HasValue, "carte graphique lue, ou raison donnée");
            watch.Usage.Wanted = false;
            watch.Pass(true);
            Equal(null, watch.Usage.Last);
            p.Kill(); p.WaitForExit(2000); // tenu depuis son démarrage : le refus ne vaut que pour ceux qui l'ouvrent après
        }

        private static void Test_moteurs_de_carte_graphique_bien_nommes()
        {
            Equal("3D", Counters.TypeOf("3D")); Equal("Video Encode", Counters.TypeOf("VideoEncode")); Equal("Compute 0", Counters.TypeOf("Compute_0")); Equal("Video Decode", Counters.TypeOf("VideoDecode"));
        }

        private static Consumption Using(string exe, double cpu, double memory, double transfer, double gpu, string engine, int count = 1)
        {
            return new Consumption
            {
                Exe = exe, Cpu = cpu, Memory = (long)(memory * 1048576), Transfer = transfer * 1048576, Gpu = gpu, Engine = engine,
                Processes = Enumerable.Range(1, count).Select(i => new Consumption { Exe = exe, Pid = Math.Abs(exe.GetHashCode() % 9000) * 10 + i, Cpu = cpu / count, Memory = (long)(memory * 1048576 * 2 * i / count / (count + 1)), Transfer = transfer * 1048576 / count, Gpu = gpu / count, Engine = engine }).ToList()
            };
        }

        /// <summary>À peu près la capture d'écran qui a servi de modèle.</summary>
        private static UsageReading FakeReading()
        {
            var programs = new List<Consumption>
            {
                Using("vmmemWSL", 2.4, 5268.9, 0.1, 0, null), Using("Discord.exe", 0.3, 1044.9, 0.1, 0, "GPU 0 - 3D", 6), Using("claude.exe", 0.4, 909.5, 0.1, 0, "GPU 0 - 3D", 14),
                Using("cs2.exe", 41.3, 4840.6, 12.7, 87.4, "GPU 0 - 3D"), Using("firefox.exe", 3, 854.1, 0, 2.3, "GPU 0 - 3D", 11), Using("steam.exe", 0.1, 45.6, 0, 0, "GPU 0 - 3D"),
                Using("MsMpEng.exe", 1.8, 361, 1.1, 0, null), Using("explorer.exe", 0.1, 165.4, 0, 0.1, "GPU 0 - 3D"), Using("svchost.exe", 0.6, 612.2, 0.1, 0, null, 74),
                Using("Taskmgr.exe", 2, 73.9, 0.1, 0, "GPU 0 - 3D"), Using("sunshine.exe", 0.8, 70.5, 0, 9.1, "GPU 0 - Video Encode"), Using("dwm.exe", 0.8, 41.2, 0, 0.2, "GPU 0 - 3D"),
                Using("BEService.exe", 0, 15.3, 0, 0, null), Using("lsass.exe", 0, 14, 0, 0, null), Using("ProcessLight.exe", 0.4, 33.8, 0, 0, "GPU 0 - 3D"), Using("audiodg.exe", 0.2, 12.1, 0, 0, null),
                Using("SearchHost.exe", 0.3, 144.9, 0.1, 0, "GPU 0 - 3D"), Using("ctfmon.exe", 0, 119.7, 0, 0, null), Using("RuntimeBroker.exe", 0, 14.6, 0.1, 0, null, 9), Using("node.exe", 0, 15.1, 0, 0, null),
                Using("System", 0.4, 0.1, 0.3, 0, "GPU 0 - 3D"), Using("csrss.exe", 0, 3.2, 0, 0, "GPU 0 - 3D", 2), Using("spoolsv.exe", 0, 6.3, 0, 0, null)
            };
            return new UsageReading { Programs = programs, Count = programs.Sum(p => p.Processes.Count), Memory = 51, Installed = 32L << 30, Transfer = 14.5 * 1048576, Gpu = 87.4, Disk = 2, Network = 14.2e6 / 8 };
        }

        private static void Test_ligne_de_processus_redessinee_seulement_si_elle_change()
        {
            Func<ProcessLine> line = () => new ProcessLine { Exe = "a.exe", Title = "A", Rule = "", Cpu = "0 %", Memory = "1,0 Mo", Transfer = "0 Mo/s", Gpu = "0 %", Engine = "", CpuHeat = "0", MemoryHeat = "0", TransferHeat = "0", GpuHeat = "0", Spoken = "A" };
            var row = new ProcessRow("a.exe", null) { Line = line() };
            int drawn = 0;
            row.PropertyChanged += delegate { drawn++; };
            row.Line = line();
            Equal(0, drawn);
            // Chaque information compte, y compris une qu'on ajouterait plus tard.
            foreach (PropertyInfo part in typeof(ProcessLine).GetProperties().Where(p => p.CanWrite && p.Name != "Spoken"))
            {
                ProcessLine other = line();
                part.SetValue(other, part.PropertyType == typeof(string) ? "autre" : part.PropertyType == typeof(bool) ? (object)true : new DrawingImage(), null);
                int before = drawn;
                row.Line = other;
                True(drawn == before + 1 && row.Line == other, part.Name);
                row.Line = line();
            }
        }

        private static void Test_page_des_processus()
        {
            Topology t = X3D();
            RuleStore s = Store("processus", t);
            s.Save(new Rule { Exe = "Discord.exe", Title = "Discord", MaskValue = t.WithoutCore0 });
            s.Save(new Rule { Exe = "firefox.exe", Title = "Firefox", MaskValue = t.WithoutSmt });
            Watch watch = Watching(s, new Engine(s, t), new SteamLink(s, s.DataDirectory, null, () => false, x => false), t);
            MainWindow ui = Ui(watch, Short("processus", new FakePower()));
            var programs = new List<ProgramEntry>
            {
                new ProgramEntry { Exe = "Discord.exe", Title = "Discord", Count = 6, HasWindow = true, Applied = ApplyResult.Applied, Masks = Enumerable.Repeat(t.WithoutCore0, 6).ToList() },
                new ProgramEntry { Exe = "firefox.exe", Title = "Firefox", Count = 11, HasWindow = true, Applied = ApplyResult.Denied, Masks = new List<ulong> { 0 } },
                new ProgramEntry { Exe = "node.exe", Title = "Node", Count = 1 }
            };
            ui.Update(programs);
            Equal(false, ui.ShowsProcesses);
            int asked = 0;
            ui.MeasureNow += delegate { asked++; };
            Part<RadioButton>(ui, "NavProcesses").IsChecked = true;
            Equal(true, ui.ShowsProcesses); Equal(1, asked); Equal(Visibility.Visible, Part<TextBlock>(ui, "ProcessEmpty").Visibility);

            var list = Part<ListBox>(ui, "ProcessList");
            Func<List<ProcessRow>> rows = () => list.Items.Cast<ProcessRow>().ToList();
            Func<string, ProcessRow> row = key => rows().Single(r => r.Key == key);
            Func<string, Button> head = name => Part<Grid>(ui, "ProcessHeads").Children.OfType<Button>().Single(b => System.Windows.Automation.AutomationProperties.GetName(b).Split(',')[0] == name);
            Func<string, string> plain = text => Regex.Replace(text, @"\s", " "); // le séparateur des milliers est une espace insécable
            watch.Usage.Last = FakeReading();
            ui.Update(programs);
            // Le plus gourmand en mémoire d'abord, Windows et anticheats compris.
            Equal(FakeReading().Programs.Count, rows().Count); Equal("vmmemwsl cs2.exe discord.exe", string.Join(" ", rows().Take(3).Select(r => r.Key)));
            Equal("5 268,9 Mo", plain(row("vmmemwsl").Line.Memory)); Equal("0,3 %", row("discord.exe").Line.Cpu); Equal("0 %", row("node.exe").Line.Cpu); Equal("1,1 Mo/s", row("msmpeng.exe").Line.Transfer);
            Equal("Discord (6)", row("discord.exe").Line.Title); Equal("Hôte de service (74)", row("svchost.exe").Line.Title);
            Equal("3 3 3 4", row("cs2.exe").Line.CpuHeat + " " + row("vmmemwsl").Line.MemoryHeat + " " + row("cs2.exe").Line.TransferHeat + " " + row("cs2.exe").Line.GpuHeat);
            Equal("Mémoire, 51 %", System.Windows.Automation.AutomationProperties.GetName(head("Mémoire"))); True(Part<TextBlock>(ui, "ProcessSummary").Text.EndsWith("Disque 2 %  ·  Réseau 14,2 Mbit/s"), Part<TextBlock>(ui, "ProcessSummary").Text);
            // La règle, telle qu'elle est écrite dans l'onglet « Règles ».
            Equal("Sans cœur 0", row("discord.exe").Line.Rule); Equal(false, row("discord.exe").Line.Failing); Equal("", row("node.exe").Line.Rule);
            Equal("Refusé", row("firefox.exe").Line.Rule); Equal(true, row("firefox.exe").Line.Failing);

            // Tri : le plus chargé d'abord, l'inverse au second clic, et les noms de A à Z.
            Press(head("GPU")); Equal("cs2.exe sunshine.exe firefox.exe", string.Join(" ", rows().Take(3).Select(r => r.Key)));
            Press(head("GPU")); Equal("firefox.exe sunshine.exe cs2.exe", string.Join(" ", rows().Skip(rows().Count - 3).Select(r => r.Key)));
            Press(head("Nom")); Equal("audiodg.exe", rows()[0].Key);

            // Déplié, choisi, trié : tout tient d'une mesure à l'autre.
            ProcessRow discord = row("discord.exe");
            Equal(true, discord.Expandable); Equal(false, row("cs2.exe").Expandable);
            list.SelectedItem = discord;
            typeof(ProcessPage).GetMethod("Toggle", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(typeof(MainWindow).GetField("processes", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(ui), new object[] { discord });
            Equal(6, rows().Count(r => r.Parent == "discord.exe"));
            Press(head("Mémoire"));
            watch.Usage.Last = FakeReading(); ui.Update(programs);
            List<ProcessRow> shown = rows();
            int at = shown.IndexOf(discord);
            True(at >= 0 && ReferenceEquals(discord, list.SelectedItem), "même ligne, toujours choisie"); Equal(true, discord.Expanded);
            Equal(6, shown.Skip(at + 1).Take(6).Count(r => r.Parent == "discord.exe")); True(shown[at + 1].Line.Title.EndsWith("6"), "le plus gros processus d'abord");

            // Vers ses cœurs, même pour un programme en fond ; jamais pour Windows ou un anticheat.
            var choose = Part<Button>(ui, "ProcessCores");
            Equal(true, choose.IsEnabled);
            foreach (string never in new[] { "beservice.exe", "svchost.exe" }) { list.SelectedItem = row(never); Equal(false, choose.IsEnabled); }
            list.SelectedItem = row("node.exe"); Press(choose);
            Equal(Visibility.Visible, Part<Grid>(ui, "CoresPage").Visibility); Equal("Node", Part<TextBlock>(ui, "DTitle").Text); Equal("node.exe", ((Row)Part<ListBox>(ui, "List").SelectedItem).Exe);
            Equal(false, ui.ShowsProcesses);

            // Recherche par nom ou par numéro.
            Part<RadioButton>(ui, "NavProcesses").IsChecked = true;
            var search = Part<TextBox>(ui, "ProcessSearch");
            search.Text = "disc"; Equal("discord.exe", rows().First().Key);
            search.Text = FakeReading().Programs.Single(p => p.Exe == "cs2.exe").Processes[0].Pid.ToString(); Equal("cs2.exe", rows().Single().Key);
            search.Text = "introuvable"; Equal(0, rows().Count); True(Part<TextBlock>(ui, "ProcessEmpty").Text.Contains("introuvable"), "dit pourquoi c'est vide");
            ui.Window.Close();
        }

        // ---- Icônes ----

        /// <summary>L'image que Steam garde d'un jeu : ici, un carré d'une seule couleur.</summary>
        private static string SteamPicture(string root, int id, Color color)
        {
            string folder = Directory.CreateDirectory(Path.Combine(root, "appcache", "librarycache", id.ToString())).FullName, file = Path.Combine(folder, new string('a', 40) + ".jpg");
            var pixels = new byte[32 * 32 * 4];
            for (int i = 0; i < pixels.Length; i += 4) { pixels[i] = color.B; pixels[i + 1] = color.G; pixels[i + 2] = color.R; pixels[i + 3] = 255; }
            var encoder = new JpegBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(BitmapSource.Create(32, 32, 96, 96, PixelFormats.Bgr32, null, pixels, 32 * 4)));
            using (FileStream stream = File.Create(file)) encoder.Save(stream);
            File.WriteAllText(Path.Combine(folder, "library_600x900.jpg"), "une autre image, qui n'est pas l'icône");
            return file;
        }

        /// <summary>Un programme de Windows qui a une icône : les faux programmes des tests n'en ont pas.</summary>
        private static string WithIcon(string name)
        {
            string file = Path.Combine(work, name);
            File.Copy(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"), file, true);
            return file;
        }

        private static void Test_icone_d_un_jeu_prise_chez_Steam_jamais_dans_son_fichier()
        {
            string root = Path.Combine(work, "steam-icones"), game = WithIcon("jeuicone.exe");
            SteamPicture(root, 730, Colors.Red);
            var icons = new Icons(new Steam(root), Store("icones-jeux"));
            var cs2 = new ProgramEntry { Exe = "cs2.exe", Kind = Kind.Protected, Game = true, Program = home + "jeuicone.exe" }; // un chemin donné par erreur
            var unknown = new ProgramEntry { Exe = "jeuicone.exe", Kind = Kind.Protected, Program = home + "jeuicone.exe" };
            var ruled = new ProgramEntry { Exe = "jeuicone.exe", Game = true, Program = home + "jeuicone.exe" };
            var antiCheat = new ProgramEntry { Exe = "BEService.exe", Program = home + "jeuicone.exe" };
            foreach (ProgramEntry e in new[] { cs2, unknown, ruled, antiCheat }) Equal(null, icons.Of(e));
            True(icons.Load(), "image de Steam lue");
            Equal(32, icons.Of(cs2).PixelWidth); // 64 viendrait du fichier
            foreach (ProgramEntry e in new[] { unknown, ruled, antiCheat }) Equal(null, icons.Of(e));
            Equal(false, icons.Load());

            // Le même fichier, pour une appli : c'est bien lui qui a une icône.
            var app = new ProgramEntry { Exe = "jeuicone.exe", Program = home + "jeuicone.exe" };
            Equal(null, icons.Of(app)); True(icons.Load(), "icône de l'appli lue"); Equal(64, icons.Of(app).PixelWidth);
        }

        private static void Test_chemin_d_un_jeu_jamais_donne_pour_son_icone()
        {
            RuleStore s = Store("icones-chemin");
            s.Save(new Rule { Exe = "protegeicone.exe", Title = "Protégé", Protected = true, MaskValue = 3, Launcher = "riot" });
            Fake("protegeicone.exe", "--dormir 20"); Fake("appliicone.exe", "--dormir 20");
            List<ProgramEntry> open = new Engine(s, Topology.Detect()).Tick();
            Equal(null, open.Single(e => e.Exe == "protegeicone.exe").Program);
            Equal(home + "appliicone.exe", open.Single(e => e.Exe == "appliicone.exe").Program);
        }

        private static void Test_image_de_Steam_abimee_ou_absente_laisse_la_lettre()
        {
            string root = Path.Combine(work, "steam-icones-casse");
            File.WriteAllText(SteamPicture(root, 730, Colors.Red), "pas une image");
            var icons = new Icons(new Steam(root), Store("icones-casse"));
            foreach (int id in new[] { 730, 731 }) Equal(null, icons.Of(new ProgramEntry { Exe = "jeu" + id + ".exe", Kind = Kind.Protected, AppId = id }));
            Equal(false, icons.Load());
            Equal(false, icons.Pending); // pas de nouvel essai à chaque passage
            Equal(null, icons.Of(new ProgramEntry { Exe = "jeu730.exe", Kind = Kind.Protected, AppId = 730 })); Equal(false, icons.Pending);
            var none = new Icons(new Steam(null), Store("icones-sans-steam"));
            Equal(null, none.Of(new ProgramEntry { Exe = "cs2.exe", Kind = Kind.Protected })); Equal(false, none.Load());
        }

        private static void Test_icone_d_une_appli_reglee_gardee_puis_effacee_avec_sa_regle()
        {
            WithIcon("applidessin.exe");
            RuleStore s = Store("icones-gardees");
            string folder = Path.Combine(s.DataDirectory, "icones");
            var open = new ProgramEntry { Exe = "applidessin.exe", Program = home + "applidessin.exe" };
            var icons = new Icons(new Steam(null), s);
            icons.Of(open); icons.Load();
            True(icons.Of(open) != null, "montrée"); Equal(false, Directory.Exists(folder)); // sans règle, rien n'est gardé

            s.Save(new Rule { Exe = "applidessin.exe", Title = "Dessin", MaskValue = 3 });
            True(icons.Pending, "règle ajoutée"); icons.Load();
            Equal("applidessin.png", string.Join(" ", Directory.GetFiles(folder).Select(Path.GetFileName)));

            // ProcessLight relancé, appli fermée : son icône est toujours là.
            var later = new Icons(new Steam(null), s);
            var closed = new ProgramEntry { Exe = "applidessin.exe" };
            Equal(null, later.Of(closed)); True(later.Load(), "relue"); Equal(64, later.Of(closed).PixelWidth);

            s.Delete("applidessin.exe");
            True(later.Pending, "règle supprimée"); later.Load();
            Equal(false, Directory.Exists(folder)); Equal(false, later.Pending);
        }

        private static void Test_icone_visible_dans_la_liste_et_sur_la_page()
        {
            Topology t = X3D();
            RuleStore s = new RuleStore(Path.Combine(work, "icones-ecran"), t);
            string root = Path.Combine(work, "steam-icones-ecran");
            SteamPicture(root, 730, Colors.Red);
            var ui = Ui(Watching(s, new Engine(s, t, new Steam(root)), new SteamLink(s, s.DataDirectory, new Steam(root)), t), Short("icones-ecran", new FakePower()));
            var programs = new List<ProgramEntry>
            {
                new ProgramEntry { Exe = "cs2.exe", Title = "Counter-Strike 2", Kind = Kind.Protected, Game = true, Locked = true, AppId = 730, Count = 1, HasWindow = true },
                new ProgramEntry { Exe = "sansicone.exe", Title = "Sans icône", Count = 1, HasWindow = true }
            };
            ui.Update(programs); ui.Select("cs2.exe");
            Func<string, Row> row = exe => Part<ListBox>(ui, "List").Items.Cast<Row>().Single(r => r.Exe == exe);
            for (int i = 0; i < 100 && !row("cs2.exe").HasPicture; i++) { Thread.Sleep(50); ui.Window.Dispatcher.Invoke(new Action(delegate { }), DispatcherPriority.ApplicationIdle); }
            True(row("cs2.exe").HasPicture, "icône dans la liste"); Equal(Visibility.Visible, Part<Image>(ui, "DIcon").Visibility);
            Equal(false, row("sansicone.exe").HasPicture); Equal("S", row("sansicone.exe").Initial);
            ui.Select("sansicone.exe"); Equal(Visibility.Collapsed, Part<Image>(ui, "DIcon").Visibility);
            ui.Window.Close();
        }

        // ---- Aperçu de l'interface ----

        private static void Preview(string folder, bool light)
        {
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext()); // comme dans l'appli, où la boucle de messages s'en charge
            Directory.CreateDirectory(folder);
            Topology t = X3D();
            var store = new RuleStore(Path.Combine(work, "apercu"), t);
            store.Save(new Rule { Exe = "cs2.exe", Title = "Counter-Strike 2", Protected = true, MaskValue = t.WithoutCore0, AppId = 730 });
            store.Save(new Rule { Exe = "Discord.exe", Title = "Discord", MaskValue = 0xC000 });
            store.Save(new Rule { Exe = "firefox.exe", Title = "Firefox", MaskValue = t.WithoutSmtNorCore0 });
            store.Import(new[] { new Rule { Exe = "obs64.exe", Title = "OBS Studio", MaskValue = 0xFFC, Threads = 12 } });
            File.WriteAllText(Path.ChangeExtension(store.LaunchFile("cs2.exe"), ".lance"), "FFFC");
            var programs = new List<ProgramEntry>
            {
                new ProgramEntry { Exe = "cs2.exe", Title = "Counter-Strike 2", Kind = Kind.Protected, Locked = true, AppId = 730, Count = 1, HasWindow = true, Cpu = 41, Started = DateTime.Now },
                new ProgramEntry { Exe = "EscapeFromTarkov.exe", Title = "Escape from Tarkov", Kind = Kind.Protected, Locked = true, Family = "bsg", Count = 1, HasWindow = true, Cpu = 23 },
                new ProgramEntry { Exe = "Discord.exe", Title = "Discord", Count = 6, HasWindow = true, Cpu = 1, Applied = ApplyResult.Applied, ReadAt = DateTime.Now, Masks = Enumerable.Repeat(0xC000UL, 6).ToList() },
                new ProgramEntry { Exe = "firefox.exe", Title = "Firefox", Count = 11, HasWindow = true, Cpu = 3, Applied = ApplyResult.Overridden, ReadAt = DateTime.Now, Masks = Enumerable.Repeat(0x5554UL, 9).Concat(new[] { 0xFFFFUL, 0xFFFFUL }).ToList() },
                new ProgramEntry { Exe = "steam.exe", Title = "Steam", Kind = Kind.Launcher, Locked = true, Count = 1, HasWindow = true }
            };
            bool steamOpen = true;
            var link = new SteamLink(store, work, FakeSteam("steam-apercu", Config), () => steamOpen, id => true);
            var power = new FakePower();
            ShortThreads shortThreads = Short("apercu", power);
            var hub = new FakeGitHub();
            hub.Publish("v1.1.0", self, "- Bouton « Mise à jour disponible » : ProcessLight se met à jour tout seul, sans rien copier à la main.\r\n- Le numéro de version est affiché en bas à gauche.\r\n- Correction : la liste gardait un programme fermé.");
            var updater = new Updater(Path.Combine(work, "ProcessLight.exe"), new Version(1, 0), hub.Address);
            string library = FakeLibraries("steam-apercu");
            Manifest(library, 4242, "Jeu d'essai 2026", "Jeu d'essai");
            Watch watch = Watching(store, new Engine(store, t, new Steam(library)), link, t);
            var ui = Ui(watch, shortThreads, updater, new PowerModes(store.DataDirectory, power));
            Part<RadioButton>(ui, light ? "ThemeLight" : "ThemeDark").IsChecked = true;
            TrayPicture(Path.Combine(folder, "12-icone.png"));
            ui.Window.WindowStartupLocation = WindowStartupLocation.Manual;
            ui.Window.Left = -4000; ui.Window.ShowInTaskbar = false; ui.Window.ShowActivated = false;
            ui.Window.Show();
            ui.Update(programs);
            Capture(ui, folder, "1-accueil");
            ui.Window.Height = 860;
            ui.Select("cs2.exe"); ui.Update(programs);
            ((RadioButton)ui.Window.FindName("ViaLauncher")).IsChecked = true; Capture(ui, folder, "2-jeu-autre-launcher");
            ((RadioButton)ui.Window.FindName("ViaSteam")).IsChecked = true; Capture(ui, folder, "2-jeu-steam-ouvert");
            steamOpen = false; link.Sync(); ui.Update(programs); Capture(ui, folder, "2-jeu");
            ui.Window.Width = ui.Window.MinWidth; ui.Window.Height = ui.Window.MinHeight; Capture(ui, folder, "2-jeu-petite-fenetre");
            var elsewhere = (Dictionary<string, KeyValuePair<DateTime, string>>)typeof(Engine).GetField("elsewhere", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(watch.Engine);
            elsewhere["cs2.exe"] = new KeyValuePair<DateTime, string>(store.LastLaunch("cs2.exe").When, "EasyAntiCheat_EOS.exe");
            ui.Update(programs); Capture(ui, folder, "2-jeu-demarre-ailleurs-petite-fenetre");
            ui.Window.Width = 1060; ui.Window.Height = 860; Capture(ui, folder, "2-jeu-demarre-ailleurs");
            // Le verrou : choisi, constaté, puis refusé.
            elsewhere.Clear();
            string launched = Path.ChangeExtension(store.LaunchFile("cs2.exe"), ".lance");
            Part<CheckBox>(ui, "CoreLock").IsChecked = true; Capture(ui, folder, "14-verrou-choisi");
            store.Save(new Rule { Exe = "cs2.exe", Title = "Counter-Strike 2", Protected = true, MaskValue = t.WithoutCore0, AppId = 730, CoreLock = true });
            ui.Update(programs); Capture(ui, folder, "14-verrou-a-relancer");
            Thread.Sleep(50); File.WriteAllText(launched, "FFFC verrou"); programs[0].Started = DateTime.Now;
            ui.Update(programs); Capture(ui, folder, "14-verrou");
            File.WriteAllText(launched, "FFFC echec 1"); ui.Update(programs); Capture(ui, folder, "14-verrou-absent");
            File.WriteAllText(launched, "FFFC echec 100005"); ui.Update(programs); Capture(ui, folder, "14-verrou-refuse");
            ui.Window.Width = ui.Window.MinWidth; ui.Window.Height = ui.Window.MinHeight; Capture(ui, folder, "14-verrou-refuse-petite-fenetre");
            ui.Window.Width = 1060; ui.Window.Height = 860;
            store.Save(new Rule { Exe = "cs2.exe", Title = "Counter-Strike 2", Protected = true, MaskValue = t.WithoutCore0, AppId = 730 });
            ui.Select("cs2.exe");
            File.Delete(launched);
            ui.Update(programs); Capture(ui, folder, "2-jeu-pas-relance");
            ui.Select("Discord.exe"); ui.Update(programs); Capture(ui, folder, "3-appli");
            ui.Select("firefox.exe"); ui.Update(programs); Capture(ui, folder, "3-appli-differente");
            // Seulement quand un jeu est ouvert : choisi, sans partie, puis pendant une partie.
            ProgramEntry heavy = programs[2];
            Rule fixedRule = store.Get("Discord.exe");
            ui.Select("Discord.exe"); Part<CheckBox>(ui, "OnlyInGame").IsChecked = true; Capture(ui, folder, "20-pendant-un-jeu-choisi");
            store.Save(new Rule { Exe = "Discord.exe", Title = "Discord", MaskValue = t.All, OnlyInGame = true });
            heavy.Masks = Enumerable.Repeat(t.All, 6).ToList(); ui.Select("Discord.exe"); ui.Update(programs); Capture(ui, folder, "20-pendant-un-jeu-sans-partie");
            heavy.Playing = new Playing { Games = "Counter-Strike 2", Free = 3 }; heavy.Masks = Enumerable.Repeat(3UL, 6).ToList(); ui.Update(programs); Capture(ui, folder, "20-pendant-un-jeu-en-partie");
            ui.Window.Width = ui.Window.MinWidth; ui.Window.Height = ui.Window.MinHeight; Capture(ui, folder, "20-pendant-un-jeu-petite-fenetre"); ui.Window.Width = 1060; ui.Window.Height = 860;
            heavy.Playing = null; heavy.Masks = Enumerable.Repeat(0xC000UL, 6).ToList(); store.Save(fixedRule); ui.Update(programs);
            ui.Select("EscapeFromTarkov.exe"); ui.Update(programs); Capture(ui, folder, "4-jeu-sans-regle");
            store.Save(new Rule { Exe = "EscapeFromTarkov.exe", Title = "Escape from Tarkov", Protected = true, MaskValue = t.WithoutCore0, Launcher = "bsg" });
            ui.Select("EscapeFromTarkov.exe"); ui.Update(programs); Capture(ui, folder, "4-jeu-launcher-ferme");
            // Le verrou d'un launcher : choisi, à ouvrir depuis la page, posé, pris par un autre jeu, puis refusé.
            var states = (Dictionary<string, LauncherStatus>)typeof(Engine).GetField("launchers", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(watch.Engine);
            ProgramEntry tarkov = programs[1];
            Action<LauncherStatus, string> showLock = delegate(LauncherStatus status, string name) { if (status == null) states.Remove(tarkov.Exe); else { status.ReadAt = DateTime.Now; states[tarkov.Exe] = status; } ui.Update(programs); Capture(ui, folder, name); };
            ui.Window.Height = 1000;
            Part<CheckBox>(ui, "CoreLock").IsChecked = true; Capture(ui, folder, "15-verrou-launcher-choisi");
            Part<FrameworkElement>(ui, "LaunchCard").BringIntoView(new Rect(0, 400, 10, 200)); Capture(ui, folder, "15-verrou-launcher-choisi-bas"); Part<FrameworkElement>(ui, "DTitle").BringIntoView();
            store.Save(new Rule { Exe = "EscapeFromTarkov.exe", Title = "Escape from Tarkov", Protected = true, MaskValue = t.WithoutCore0, Launcher = "bsg", CoreLock = true });
            tarkov.Count = 0; ui.Select("Discord.exe"); ui.Select("EscapeFromTarkov.exe");
            showLock(null, "15-verrou-launcher-a-ouvrir");
            showLock(new LauncherStatus { State = LauncherState.Applied, Masks = new List<ulong> { t.WithoutCore0 } }, "15-verrou-launcher-ouvert-sans");
            showLock(new LauncherStatus { State = LauncherState.Applied, Masks = new List<ulong> { t.WithoutCore0 }, Held = t.WithoutCore0 }, "15-verrou-launcher-pose");
            showLock(new LauncherStatus { State = LauncherState.UsedByOtherGame, OtherGame = "Arena Breakout", Masks = new List<ulong> { t.WithoutSmt }, Held = t.WithoutSmt }, "15-verrou-launcher-autre-jeu");
            showLock(new LauncherStatus { State = LauncherState.Applied, Masks = new List<ulong> { t.WithoutCore0 }, LockRefusal = 100005 }, "15-verrou-launcher-refuse");
            ui.Window.Width = ui.Window.MinWidth; ui.Window.Height = ui.Window.MinHeight; Capture(ui, folder, "15-verrou-launcher-refuse-petite-fenetre"); ui.Window.Width = 1060; ui.Window.Height = 1000;
            showLock(new LauncherStatus { State = LauncherState.Applied, Masks = new List<ulong> { t.WithoutCore0 }, OpenedBefore = true, Unlocked = true }, "15-verrou-launcher-deja-ouvert");
            ui.Window.Width = ui.Window.MinWidth; ui.Window.Height = ui.Window.MinHeight; Capture(ui, folder, "15-verrou-launcher-deja-ouvert-petite-fenetre"); ui.Window.Width = 1060; ui.Window.Height = 1000;
            showLock(new LauncherStatus { State = LauncherState.Applied, Masks = new List<ulong> { t.WithoutCore0 }, LockRefusal = Proof.NeedsAdmin }, "15-verrou-launcher-administrateur");
            showLock(new LauncherStatus { State = LauncherState.Closed, LockRefusal = Proof.NeedsAdmin }, "15-verrou-launcher-administrateur-ferme");
            tarkov.Count = 1; tarkov.Started = DateTime.Now; store.NoteHeritage(tarkov.Exe, t.WithoutCore0, tarkov.Started, RuleStore.LockTaken);
            showLock(new LauncherStatus { State = LauncherState.Applied, Masks = new List<ulong> { t.WithoutCore0 }, Held = t.WithoutCore0 }, "15-verrou-launcher-en-jeu");
            store.NoteHeritage(tarkov.Exe, t.WithoutCore0, tarkov.Started, RuleStore.LockUnseen);
            showLock(new LauncherStatus { State = LauncherState.Applied, Masks = new List<ulong> { t.WithoutCore0 } }, "15-verrou-launcher-pas-de-preuve");
            store.NoteHeritage(tarkov.Exe, 0, tarkov.Started, RuleStore.LockOutside + " service.exe");
            showLock(new LauncherStatus { State = LauncherState.Applied, Masks = new List<ulong> { t.WithoutCore0 }, Held = t.WithoutCore0 }, "15-verrou-launcher-par-un-service");
            ui.Window.Width = ui.Window.MinWidth; ui.Window.Height = ui.Window.MinHeight; Capture(ui, folder, "15-verrou-launcher-par-un-service-petite-fenetre"); ui.Window.Width = 1060; ui.Window.Height = 1000;
            states.Remove(tarkov.Exe); store.Delete(tarkov.Exe);
            store.Save(new Rule { Exe = "EscapeFromTarkov.exe", Title = "Escape from Tarkov", Protected = true, MaskValue = t.WithoutCore0, Launcher = "bsg" });
            ui.Window.Height = 860;
            ui.Select("steam.exe"); ui.Update(programs); Capture(ui, folder, "5-launcher");
            var found = new ProgramEntry { Exe = "jeuinconnu.exe", Title = "Jeu d'essai 2026", Kind = Kind.Protected, ByPlace = true, Place = new GamePlace { Family = "steam", AppId = 4242, Title = "Jeu d'essai 2026" }, Family = "steam", Game = true, AppId = 4242, Count = 1, HasWindow = true, Cpu = 12 };
            programs.Add(found); ui.Update(programs); ui.Select("jeuinconnu.exe"); ui.Update(programs); Capture(ui, folder, "4-jeu-reconnu-par-son-dossier");
            store.Save(new Rule { Exe = found.Exe, Title = found.Title, MaskValue = t.WithoutCore0 }); ui.Update(programs); ui.Select(found.Exe); Capture(ui, folder, "4-jeu-ancienne-regle-appli");
            store.Delete(found.Exe);
            programs.Remove(found); ui.Update(programs); ui.Select("steam.exe"); ui.Update(programs);
            Part<RadioButton>(ui, "TabRules").IsChecked = true; Capture(ui, folder, "7-regles");
            string laptop = Path.Combine(work, "Règles du portable.json");
            RuleFile.Export(laptop, new[]
            {
                new Rule { Exe = "cs2.exe", Title = "Counter-Strike 2", Protected = true, MaskValue = 0x554, AppId = 730, Threads = 12 },
                new Rule { Exe = "Discord.exe", Title = "Discord", MaskValue = 0xC00, Threads = 12 },
                new Rule { Exe = "obs64.exe", Title = "OBS Studio", MaskValue = 0xFFC, Threads = 12 },
                new Rule { Exe = "EscapeFromTarkov.exe", Title = "Escape from Tarkov", Protected = true, MaskValue = 0xFFC, Launcher = "bsg", Threads = 12 },
                new Rule { Exe = "chrome.exe", Title = "Chrome", MaskValue = 0xF00, Threads = 12 },
                new Rule { Exe = "BEService.exe", Title = "BattlEye", MaskValue = 1, Threads = 12 }
            }, Laptop());
            ui.ShowImport(laptop); ui.Update(programs); Capture(ui, folder, "8-import");
            ui.Window.Width = ui.Window.MinWidth; ui.Window.Height = ui.Window.MinHeight;
            Capture(ui, folder, "8-import-petite-fenetre");
            ui.Select("cs2.exe"); ui.Update(programs); Capture(ui, folder, "6-petite-fenetre");
            // Confirmer une règle modifiée, puis une nouvelle.
            Action<string> preset = name => Press(Part<WrapPanel>(ui, "Presets").Children.OfType<Button>().Single(b => (string)b.Content == name));
            preset("Tous"); Press(Part<Button>(ui, "Save")); Capture(ui, folder, "18-confirmer-changement-petite-fenetre"); Press(Part<Button>(ui, "AskCancel"));
            ui.Window.Width = 1060; ui.Window.Height = 720;
            preset("Sans SMT"); Press(Part<Button>(ui, "Save")); Capture(ui, folder, "18-confirmer-changement"); Press(Part<Button>(ui, "AskCancel"));
            Press(Part<Button>(ui, "Delete")); Capture(ui, folder, "18-confirmer-suppression"); Press(Part<Button>(ui, "AskCancel"));
            Part<RadioButton>(ui, "TabOpen").IsChecked = true; Rule discord = store.Get("Discord.exe"); store.Delete("Discord.exe"); ui.Select("Discord.exe");
            preset("Sans cœur 0"); Press(Part<Button>(ui, "Save")); Capture(ui, folder, "18-confirmer-ajout"); Press(Part<Button>(ui, "AskCancel")); store.Save(discord);
            ui.Window.Width = ui.Window.MinWidth; ui.Window.Height = ui.Window.MinHeight; ui.Select("cs2.exe");
            Part<RadioButton>(ui, "TabOpen").IsChecked = true; Capture(ui, folder, "6-petite-fenetre-ouverts");
            ui.OpenShortThreads(); Capture(ui, folder, "9-threads-courts-petite-fenetre");
            ui.Window.Width = 1060; ui.Window.Height = 720;
            Capture(ui, folder, "9-threads-courts");
            ((StackPanel)ui.Window.FindName("ShortChoices")).Children.OfType<RadioButton>().First().IsChecked = true; Capture(ui, folder, "9-threads-courts-choix");
            shortThreads.Apply(0); Capture(ui, folder, "9-threads-courts-applique");
            power.Current = FakePower.High; ui.Update(programs); Capture(ui, folder, "9-threads-courts-autre-mode");
            ui.Window.Width = 1900; ui.Window.Height = 1000; Capture(ui, folder, "9-threads-courts-grande-fenetre");
            // Ce PC : rien changé, un choix en attente, appliqué, puis en petite fenêtre avec le bouton de mise à jour.
            Part<RadioButton>(ui, "NavPc").IsChecked = true; power.Current = FakePower.Balanced; ui.Update(programs);
            ui.Window.Width = 1060; ui.Window.Height = 720; Capture(ui, folder, "19-ce-pc");
            PowerLine(ui, "Performances élevées").IsChecked = true; Capture(ui, folder, "19-ce-pc-choix");
            power.SaverOn = true; ui.Update(programs); Capture(ui, folder, "19-ce-pc-economiseur"); power.SaverOn = false; ui.Update(programs);
            Press(Part<Button>(ui, "PowerApply")); Capture(ui, folder, "19-ce-pc-applique");
            updater.Check(); Settle(ui); ui.Window.Width = ui.Window.MinWidth; ui.Window.Height = ui.Window.MinHeight; Capture(ui, folder, "19-ce-pc-petite-fenetre");
            // Les processus : mesurés, dépliés, puis en petite et en grande fenêtre.
            Part<RadioButton>(ui, "NavProcesses").IsChecked = true;
            ui.Window.Width = 1060; ui.Window.Height = 720; Capture(ui, folder, "17-processus-premiere-mesure");
            watch.Usage.Last = FakeReading(); ui.Update(programs); Capture(ui, folder, "17-processus");
            var table = Part<ListBox>(ui, "ProcessList");
            table.SelectedItem = table.Items.Cast<ProcessRow>().Single(r => r.Key == "discord.exe");
            table.RaiseEvent(new System.Windows.Input.KeyEventArgs(System.Windows.Input.Keyboard.PrimaryDevice, PresentationSource.FromVisual(table), 0, System.Windows.Input.Key.Right) { RoutedEvent = System.Windows.Input.Keyboard.PreviewKeyDownEvent });
            Capture(ui, folder, "17-processus-deplie");
            table.SelectedItem = table.Items.Cast<ProcessRow>().Single(r => r.Key == "msmpeng.exe"); Capture(ui, folder, "17-processus-windows");
            ui.Window.Width = ui.Window.MinWidth; ui.Window.Height = ui.Window.MinHeight; Capture(ui, folder, "17-processus-petite-fenetre");
            ui.Window.Width = 1900; ui.Window.Height = 1000; Capture(ui, folder, "17-processus-grande-fenetre");
            Part<RadioButton>(ui, "NavCores").IsChecked = true; Capture(ui, folder, "6-grande-fenetre");
            ui.Window.Width = 1060; ui.Window.Height = 720;
            Part<RadioButton>(ui, "NavSettings").IsChecked = true; Capture(ui, folder, "11-reglages");
            watch.Journal.Add("la lecture des programmes ouverts", new InvalidOperationException("La liste des programmes change trop vite pour être lue."));
            Deny(Account(Path.Combine(work, "steam-apercu"), 0), true);
            store.Delete("absent.exe"); store.Save(store.Get("cs2.exe")); link.Sync(); ui.Update(programs); Capture(ui, folder, "11-reglages-problemes");
            Deny(Account(Path.Combine(work, "steam-apercu"), 0), false);
            watch.Journal.Clear(); Thread.Sleep(2100); link.Sync(); ui.Update(programs);
            updater.Check(); ui.CheckUpdate(); Capture(ui, folder, "10-mise-a-jour-trouvee");
            Part<RadioButton>(ui, "NavCores").IsChecked = true; Capture(ui, folder, "10-mise-a-jour-trouvee-coeurs");
            ui.OpenUpdate(); Capture(ui, folder, "10-mise-a-jour");
            hub.File = new byte[3];
            Press(Part<Button>(ui, "InstallUpdate"));
            var frame = new DispatcherFrame();
            var wait = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(800) };
            wait.Tick += delegate { frame.Continue = false; wait.Stop(); };
            wait.Start(); Dispatcher.PushFrame(frame);
            Capture(ui, folder, "10-mise-a-jour-refusee");
            ui.Window.Width = ui.Window.MinWidth; ui.Window.Height = ui.Window.MinHeight;
            Capture(ui, folder, "10-mise-a-jour-petite-fenetre");

            // Tout remettre comme avant : ce qui va changer, Steam ouvert, son fichier refusé, puis terminé.
            FakeStartup(watch).Enabled = true;
            Shortcut.Create(Desktop(watch), "Escape from Tarkov", store.LaunchFile("EscapeFromTarkov.exe"), self);
            steamOpen = true;
            ui.OpenReset(); ui.Update(programs); Capture(ui, folder, "13-tout-remettre-petite-fenetre");
            Part<ScrollViewer>(ui, "ResetScroll").ScrollToEnd(); Capture(ui, folder, "13-tout-remettre-petite-fenetre-bas");
            ui.Window.Width = 1060; ui.Window.Height = 760;
            ui.OpenReset(); Capture(ui, folder, "13-tout-remettre");
            Press(Part<Button>(ui, "ResetConfirm")); ui.Update(programs); Capture(ui, folder, "13-tout-remettre-steam-ouvert");
            Press(Part<Button>(ui, "ResetBack")); Capture(ui, folder, "11-reglages-remise-en-cours");
            Deny(Account(library, 0), true); steamOpen = false; Thread.Sleep(2100);
            ResetOf(ui).Continue(); ui.OpenReset(); ui.Update(programs); Capture(ui, folder, "13-tout-remettre-bloque");
            Deny(Account(library, 0), false); File.SetLastWriteTimeUtc(Account(library, 0), DateTime.UtcNow); // sinon, nouvel essai dans 30 s
            True(ResetOf(ui).Continue(), "tout remettre va au bout");
            programs.RemoveAll(p => p.Kind == Kind.Protected); ui.Update(programs); Capture(ui, folder, "13-tout-remettre-termine");
            ui.Window.Width = ui.Window.MinWidth; ui.Window.Height = ui.Window.MinHeight; Capture(ui, folder, "13-tout-remettre-termine-petite-fenetre");
            ui.Window.Close();
            hub.Dispose();
            PreviewWithoutSmt(folder, t, light);
        }

        /// <summary>SMT coupé dans le BIOS : la règle verrouillée de Tarkov, faite pour 16 threads, sur 8.</summary>
        private static void PreviewWithoutSmt(string folder, Topology before, bool light)
        {
            var after = new Topology(Enumerable.Range(0, 8).Select(i => 1UL << i));
            Store("apercu-8", before).Save(new Rule { Exe = "EscapeFromTarkov.exe", Title = "Escape from Tarkov", Protected = true, MaskValue = before.WithoutCore0, Launcher = "bsg", CoreLock = true });
            RuleStore store = Store("apercu-8", after);
            var ui = Ui(Watching(store, new Engine(store, after), new SteamLink(store, store.DataDirectory, FakeSteam("steam-apercu-8", Config), () => true, id => true), after), Short("apercu-8", new FakePower()));
            Part<RadioButton>(ui, light ? "ThemeLight" : "ThemeDark").IsChecked = true;
            ui.Window.WindowStartupLocation = WindowStartupLocation.Manual;
            ui.Window.Left = -4000; ui.Window.ShowInTaskbar = false; ui.Window.ShowActivated = false; ui.Window.Height = 1000;
            ui.Window.Show();
            var programs = new List<ProgramEntry> { new ProgramEntry { Exe = "EscapeFromTarkov.exe", Title = "Escape from Tarkov", Kind = Kind.Protected, Locked = true, Family = "bsg", Count = 1, HasWindow = true, Cpu = 23, Started = DateTime.Now } };
            ui.Update(programs); ui.Select("EscapeFromTarkov.exe"); ui.Update(programs);
            Capture(ui, folder, "16-suspendue-smt-coupe");
            ui.Window.Close();
        }

        private static Reset ResetOf(MainWindow ui) { return (Reset)typeof(MainWindow).GetField("reset", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(ui); }

        /// <summary>L'icône près de l'horloge, sans puis avec le point rouge, agrandie quatre fois, sur une barre des tâches sombre puis claire.</summary>
        private static void TrayPicture(string path)
        {
            using (var sheet = new System.Drawing.Bitmap(640, 288))
            using (var g = System.Drawing.Graphics.FromImage(sheet))
            {
                g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.NearestNeighbor;
                g.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.Half;
                g.Clear(System.Drawing.Color.FromArgb(32, 32, 32));
                g.FillRectangle(System.Drawing.Brushes.WhiteSmoke, 0, 144, 640, 144);
                for (int row = 0; row < 2; row++)
                {
                    int x = 8;
                    foreach (int size in new[] { 16, 20, 24, 32 })
                        foreach (bool dot in new[] { false, true })
                            using (System.Drawing.Icon icon = Tray.Draw(size, dot))
                            using (System.Drawing.Bitmap picture = icon.ToBitmap())
                            {
                                g.DrawImage(picture, new System.Drawing.Rectangle(x, 8 + row * 144, size * 3, size * 3));
                                x += size * 3 + 8;
                            }
                }
                sheet.Save(path);
            }
        }

        private static void Capture(MainWindow ui, string folder, string name)
        {
            ui.ShowLoads(new double[] { 9, 4, 71, 38, 64, 41, 58, 33, 52, 36, 47, 29, 44, 31, 40, 22 });
            ui.Window.Dispatcher.Invoke(new Action(delegate { }), DispatcherPriority.ApplicationIdle);
            var content = (FrameworkElement)ui.Window.Content;
            var bitmap = new RenderTargetBitmap((int)content.ActualWidth, (int)content.ActualHeight, 96, 96, PixelFormats.Pbgra32);
            var visual = new DrawingVisual();
            using (DrawingContext dc = visual.RenderOpen())
            {
                var area = new Rect(0, 0, content.ActualWidth, content.ActualHeight);
                dc.DrawRectangle(ui.Window.Background, null, area);
                dc.DrawRectangle(new VisualBrush(content) { ViewboxUnits = BrushMappingMode.Absolute, Viewbox = area }, null, area); // sans cadre imposé, l'image est étirée
            }
            bitmap.Render(visual);
            var png = new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(bitmap));
            using (FileStream file = File.Create(Path.Combine(folder, name + ".png"))) png.Save(file);
        }

        // ---- Outils ----

        private static string Copy(string name) { string path = Path.Combine(work, name); if (!File.Exists(path)) File.Copy(self, path); return path; }
        private static Process Spawn(string path, string args) { return Process.Start(new ProcessStartInfo(path, args) { UseShellExecute = false, CreateNoWindow = true }); }

        private static Process Fake(string name, string args)
        {
            Process p = Spawn(Copy(name), args);
            started.Add(p);
            return p;
        }

        /// <summary>Fois 50 ms, soit 15 secondes. Un faux programme, neuf et sans signature, a déjà mis 10,7 s à démarrer, sans doute retenu par l'antivirus.</summary>
        private const int Patience = 300;

        /// <summary>Attend un faux programme lancé depuis le dossier d'essai, jamais un programme de l'utilisateur.</summary>
        private static Process WaitFor(string name, int count)
        {
            DateTime asked = DateTime.Now;
            for (int i = 0; i < Patience; i++)
            {
                List<Process> found = Mine(name);
                if (found.Count >= count) return found[0];
                Thread.Sleep(50);
            }
            throw new Exception(name + " n'a pas démarré, demandé à " + asked.ToString("HH:mm:ss.fff") + ". Ouverts : " + string.Join(" ; ", ProcessScanner.Snapshot().Where(p => p.CreateTime > asked.AddSeconds(-3).ToFileTime() || p.Name.Equals(name + ".exe", StringComparison.OrdinalIgnoreCase)).Select(p => p.Name + " " + p.Pid + " né à " + DateTime.FromFileTime(p.CreateTime).ToString("HH:mm:ss.fff") + " de " + p.ParentPid)));
        }

        private static List<Process> Mine(string name)
        {
            var found = new List<Process>();
            foreach (ProcInfo p in ProcessScanner.Snapshot().Where(p => p.Name.Equals(name + ".exe", StringComparison.OrdinalIgnoreCase)))
                try
                {
                    Process mine = Hold(p);
                    if (mine != null && mine.MainModule != null) found.Add(mine);
                }
                catch (System.ComponentModel.Win32Exception) { } // en train de naître : fermer son parent maintenant l'en empêcherait
                catch (NullReferenceException) { }
                catch (InvalidOperationException) { }
            return found;
        }

        /// <summary>
        /// Ce programme, s'il vient du dossier d'essai ; sinon null, sans l'avoir ouvert : l'utilisateur joue peut-être au vrai cs2.exe pendant les tests.
        /// Tant qu'on le tient, Windows ne redonne pas son numéro : l'emplacement relu ensuite est donc bien le sien.
        /// </summary>
        private static Process Hold(ProcInfo p)
        {
            Func<bool> here = () => (ProcessScanner.PathOf(p) ?? "").StartsWith(home, StringComparison.OrdinalIgnoreCase);
            if (!here()) return null;
            try
            {
                Process held = Process.GetProcessById(p.Pid);
                if (held.Handle != IntPtr.Zero && here()) return held;
                held.Dispose();
            }
            catch (ArgumentException) { } // fermé entre-temps
            catch (InvalidOperationException) { }
            catch (System.ComponentModel.Win32Exception) { }
            return null;
        }

        /// <summary>Ferme ce faux programme, puis attend que Windows le retire de sa liste : sur un PC chargé, il y reste jusqu'à 24 ms après sa fermeture.</summary>
        private static void Close(Process p)
        {
            p.Kill();
            for (int i = 0; i < Patience; i++)
            {
                if (p.WaitForExit(50) && !ProcessScanner.Snapshot().Any(x => x.Pid == p.Id)) return;
                Thread.Sleep(5);
            }
            throw new Exception("Toujours dans la liste de Windows : " + p.Id);
        }

        private static void KillAll(string name) { foreach (Process p in Mine(name)) { p.Kill(); p.WaitForExit(2000); } }
        private static ulong Mask(Process p) { p.Refresh(); return (ulong)p.ProcessorAffinity.ToInt64(); }
        private static ProcInfo Snap(int pid) { return ProcessScanner.Snapshot().Single(p => p.Pid == pid); }

        private static void True(bool condition, string what) { if (!condition) throw new Exception("Attendu : " + what); }
        private static void Equal<T>(T expected, T actual) { if (!EqualityComparer<T>.Default.Equals(expected, actual)) throw new Exception("Attendu " + Show(expected) + ", obtenu " + Show(actual)); }
        private static string Show(object o) { return o is ulong ? "0x" + ((ulong)o).ToString("X") : Convert.ToString(o); }
        private static void Throws<E>(Action action) where E : Exception
        {
            try { action(); } catch (E) { return; }
            throw new Exception("Attendu : " + typeof(E).Name);
        }
    }
}
