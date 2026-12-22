using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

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
        private static readonly List<Process> started = new List<Process>();

        [STAThread]
        public static int Main(string[] args)
        {
            self = Assembly.GetExecutingAssembly().Location;
            // Rôles des faux programmes.
            if (args.Length >= 2 && args[0] == "--dormir") { Thread.Sleep(int.Parse(args[1]) * 1000); return 0; }
            if (args.Length >= 3 && args[0] == "--lancer") { Spawn(args[1], "--dormir " + args[2]); Thread.Sleep(int.Parse(args[2]) * 1000); return 0; }
            if (args.Length >= 3 && args[0] == "--bruler") { Burn(int.Parse(args[1]), args[2]); return 0; }
            if (args.Length >= 4 && args[0] == "--lancer-quand")
            {
                // Faux launcher : démarre le jeu chaque fois que le fichier signal suivant apparaît.
                for (int n = 1, i = 0; i < 600; i++, Thread.Sleep(100)) if (File.Exists(args[1] + n)) { Spawn(args[2], args.Length > 4 ? args[4] : "--dormir " + args[3]); n++; }
                return 0;
            }
            // Une copie renommée ne doit jamais relancer les tests, sinon elle se multiplierait.
            if (!Path.GetFileName(self).Equals("ProcessLightTests.exe", StringComparison.OrdinalIgnoreCase)) { Thread.Sleep(20000); return 0; }

            if (args.Length >= 2 && args[0] == "--verifier-steam") return CheckRealConfig(args[1]);

            work = Path.Combine(Path.GetDirectoryName(self), "essais é (x86) " + Process.GetCurrentProcess().Id);
            Directory.CreateDirectory(work);
            try
            {
                if (args.Length >= 2 && args[0] == "--apercu") { Preview(args[1]); return 0; }
                foreach (MethodInfo test in typeof(TestProgram).GetMethods(BindingFlags.NonPublic | BindingFlags.Static).Where(m => m.Name.StartsWith("Test_") && (args.Length < 2 || args[0] != "--seul" || m.Name.Contains(args[1]))))
                {
                    try { test.Invoke(null, null); passed++; Console.WriteLine("ok     " + test.Name.Substring(5).Replace('_', ' ')); }
                    catch (TargetInvocationException e) { failures++; Console.WriteLine("ECHEC  " + test.Name.Substring(5).Replace('_', ' ') + "\n       " + (e.InnerException.GetType() == typeof(Exception) ? e.InnerException.Message : e.InnerException.ToString())); }
                }
                Console.WriteLine(passed + " reussis, " + failures + " en echec");
                return failures == 0 ? 0 : 1;
            }
            finally
            {
                foreach (Process p in started) try { if (!p.HasExited) p.Kill(); p.WaitForExit(2000); } catch (InvalidOperationException) { }
                Directory.Delete(work, true);
            }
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

            // Le choix de l'utilisateur passe toujours avant.
            seen = Seen(Seen(new List<ProcInfo>(), epic(), middle()), game());
            Equal(Kind.Normal, Catalog.Classify(seen.Last(), new Rule { Exe = "inconnu.exe" }, false).Kind);
            // Parent retenu mais fermé pendant un jeu Steam : toujours le doute, donc protégé.
            seen = Seen(Seen(new List<ProcInfo>(), Proc(6, 1, "truc.exe")), game());
            Equal(Kind.Protected, Catalog.Classify(seen.Last(), null, true).Kind);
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
            Equal("Suspendue tant que tu ne choisis pas ses cœurs : faite pour 12 threads, il y en a 16", plan[4].Warning); Equal("Nouvelle", plan[4].Note);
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

        private static void LaunchLikeSteam(RuleStore s, string exe, string command)
        {
            // Steam remplace %command% puis lance la ligne telle quelle.
            string line = s.SteamLine(exe).Replace("%command%", command);
            int split = line.IndexOf('"', 1) + 1;
            var info = new ProcessStartInfo(line.Substring(1, split - 2), line.Substring(split).Trim()) { UseShellExecute = false, CreateNoWindow = true };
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

            // Règle supprimée mais ligne oubliée dans Steam : le jeu doit démarrer, sans restriction.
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
            Equal(SteamLinkState.Manual, link.StateOf(rule));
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

        /// <summary>Un launcher réglable qui n'est pas ouvert sur ce PC : les tests ne doivent jamais toucher au vrai.</summary>
        private static LauncherFamily FreeFamily()
        {
            List<ProcInfo> open = ProcessScanner.Snapshot();
            return Catalog.Families.First(f => f.Adjustable && !open.Any(p => Catalog.FamilyOf(p.Name) == f));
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
                Equal("Identique", Check(s, t, seen, engine.LauncherOf(seen.Exe)).Word);
            }
            // ProcessLight rouvert pendant la partie : la note est toujours là.
            RuleStore again = Store("coupe");
            Equal("Identique", Check(again, t, new Engine(again, t).Tick().Single(e => e.Exe == "jeucoupe.exe")).Word);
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
            Equal("Identique", Check(s, t, seen, engine.LauncherOf(seen.Exe)).Word);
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

        private sealed class FakePower : IPowerPlan
        {
            public static readonly Guid Balanced = new Guid("381b4222-f694-41f0-9685-ff5bb260df2e"), High = new Guid("8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c");
            public readonly Dictionary<Guid, int[]> Plans = new Dictionary<Guid, int[]> { { Balanced, new[] { 5, 4 } }, { High, new[] { 5, 5 } } };
            public Guid Current = Balanced;
            public bool Known = true, Refuses, Silent;

            public event Action Announced;
            public bool Supported { get { return Known; } }
            public int? InForce { get { return Known && !Silent ? Plans[Current][0] : (int?)null; } }
            public DateTime AnnouncedAt { get { return DateTime.Now; } }
            public Guid Active() { return Current; }
            public string NameOf(Guid plan) { return !Plans.ContainsKey(plan) ? null : plan == Balanced ? "Utilisation normale" : "Performances élevées"; }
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

        /// <summary>Vrai petit programme avec ce numéro de version. Lancé, il note ses arguments à côté de lui puis attend.</summary>
        private static string Build(string folder, string version, string name = "ProcessLight")
        {
            string path = Path.Combine(work, folder, name + ".exe");
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            using (var compiler = new Microsoft.CSharp.CSharpCodeProvider())
            {
                var result = compiler.CompileAssemblyFromSource(new System.CodeDom.Compiler.CompilerParameters { GenerateExecutable = true, OutputAssembly = path, CompilerOptions = "/target:winexe" },
                    "[assembly: System.Reflection.AssemblyVersion(\"" + version + "\")] static class P { static void Main(string[] a) { System.IO.File.WriteAllText(System.Reflection.Assembly.GetExecutingAssembly().Location + \".lance\", \"" + version + "|\" + string.Join(\"|\", a)); System.Threading.Thread.Sleep(20000); } }");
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
                File.Delete(trace);
                Equal(null, u.Restart(new[] { "--donnees", @"C:\Mes règles\", "" }));
                WaitFor("ProcessLight", 2);
                for (int i = 0; i < 100 && !File.Exists(trace); i++) Thread.Sleep(50);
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

        private static T Part<T>(MainWindow ui, string name) where T : class { return (T)ui.Window.FindName(name); }
        private static void Press(Button button) { button.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent)); }
        private static void Settle(MainWindow ui) { ui.Window.Dispatcher.Invoke(new Action(delegate { }), DispatcherPriority.ApplicationIdle); }

        private static void Test_changer_de_page_garde_le_programme_et_les_choix_en_cours()
        {
            Topology t = X3D();
            var store = new RuleStore(Path.Combine(work, "pages"), t);
            var power = new FakePower();
            ShortThreads shortThreads = Short("pages", power);
            var link = new SteamLink(store, work, FakeSteam("steam-pages", Config), () => true, id => true);
            var ui = new MainWindow(store, new Engine(store, t), t, link, shortThreads, new Hotkeys(shortThreads), new Updater(Path.Combine(work, "ProcessLight.exe"), new Version(1, 0), null));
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

        // ---- Aperçu de l'interface ----

        private static void Preview(string folder)
        {
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext()); // comme dans l'appli, où la boucle de messages s'en charge
            Topology t = X3D();
            var store = new RuleStore(Path.Combine(work, "apercu"), t);
            store.Save(new Rule { Exe = "cs2.exe", Title = "Counter-Strike 2", Protected = true, MaskValue = t.WithoutCore0, AppId = 730 });
            store.Save(new Rule { Exe = "Discord.exe", Title = "Discord", MaskValue = 0xC000 });
            store.Save(new Rule { Exe = "firefox.exe", Title = "Firefox", MaskValue = t.WithoutSmtNorCore0 });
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
            var ui = new MainWindow(store, new Engine(store, t), t, link, shortThreads, new Hotkeys(shortThreads), updater);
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
            File.Delete(Path.ChangeExtension(store.LaunchFile("cs2.exe"), ".lance"));
            ui.Update(programs); Capture(ui, folder, "2-jeu-pas-relance");
            ui.Select("Discord.exe"); ui.Update(programs); Capture(ui, folder, "3-appli");
            ui.Select("firefox.exe"); ui.Update(programs); Capture(ui, folder, "3-appli-differente");
            ui.Select("EscapeFromTarkov.exe"); ui.Update(programs); Capture(ui, folder, "4-jeu-sans-regle");
            store.Save(new Rule { Exe = "EscapeFromTarkov.exe", Title = "Escape from Tarkov", Protected = true, MaskValue = t.WithoutCore0, Launcher = "bsg" });
            ui.Select("EscapeFromTarkov.exe"); ui.Update(programs); Capture(ui, folder, "4-jeu-launcher-ferme");
            ui.Select("steam.exe"); ui.Update(programs); Capture(ui, folder, "5-launcher");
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
            Part<RadioButton>(ui, "TabOpen").IsChecked = true; Capture(ui, folder, "6-petite-fenetre-ouverts");
            ui.OpenShortThreads(); Capture(ui, folder, "9-threads-courts-petite-fenetre");
            ui.Window.Width = 1060; ui.Window.Height = 720;
            Capture(ui, folder, "9-threads-courts");
            ((StackPanel)ui.Window.FindName("ShortChoices")).Children.OfType<RadioButton>().First().IsChecked = true; Capture(ui, folder, "9-threads-courts-choix");
            shortThreads.Apply(0); Capture(ui, folder, "9-threads-courts-applique");
            power.Current = FakePower.High; ui.Update(programs); Capture(ui, folder, "9-threads-courts-autre-mode");
            ui.Window.Width = 1900; ui.Window.Height = 1000; Capture(ui, folder, "9-threads-courts-grande-fenetre");
            Part<RadioButton>(ui, "NavCores").IsChecked = true; Capture(ui, folder, "6-grande-fenetre");
            ui.Window.Width = 1060; ui.Window.Height = 720;
            Part<RadioButton>(ui, "NavSettings").IsChecked = true; Capture(ui, folder, "11-reglages");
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
            ui.Window.Close();
            hub.Dispose();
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

        /// <summary>Attend un faux programme lancé depuis le dossier d'essai, jamais un programme de l'utilisateur.</summary>
        private static Process WaitFor(string name, int count)
        {
            for (int i = 0; i < 100; i++)
            {
                List<Process> found = Mine(name);
                if (found.Count >= count) { started.AddRange(found); return found[0]; }
                Thread.Sleep(50);
            }
            throw new Exception(name + " n'a pas démarré");
        }

        private static List<Process> Mine(string name)
        {
            return Process.GetProcessesByName(name).Where(p =>
            {
                try { return p.MainModule != null && p.MainModule.FileName.StartsWith(work, StringComparison.OrdinalIgnoreCase); }
                catch (System.ComponentModel.Win32Exception) { return false; }
                catch (NullReferenceException) { return false; } // .NET, quand le processus est en train de naître : on réessaiera
                catch (InvalidOperationException) { return false; }
            }).ToList();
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
