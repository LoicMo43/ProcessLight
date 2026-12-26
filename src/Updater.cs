using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace ProcessLight
{
    /// <summary>Version publiée sur GitHub.</summary>
    public sealed class Release
    {
        public Version Version { get; internal set; }
        public string Notes { get; internal set; }
        internal string Address, Sha256;
        public string Name { get { return Version.ToString(3); } }
    }

    /// <summary>
    /// Seul endroit qui va sur internet. Il lit la dernière version publiée sur GitHub, sans rien envoyer sur le PC ni sur les règles.
    /// Le programme n'est téléchargé que si l'utilisateur clique.
    /// </summary>
    public sealed class Updater
    {
        /// <summary>Dépôt GitHub public, « compte/nom ». Vide : ProcessLight ne cherche pas de mise à jour.</summary>
        public const string Repository = "LoicMo43/ProcessLight";
        /// <summary>Nom du fichier attendu dans chaque version publiée.</summary>
        private const string FileName = "ProcessLight.exe";
        private const int MaxAnswer = 1 << 20, MaxProgram = 50 << 20;

        /// <summary>Fenêtre ouverte, ou dernier essai raté. GitHub accepte 60 demandes par heure.</summary>
        private static readonly TimeSpan Soon = TimeSpan.FromMinutes(10);
        private static readonly TimeSpan Later = TimeSpan.FromHours(6);

        private readonly string program, address;
        private DateTime lastCheck;

        public Version Current { get; private set; }
        /// <summary>Version plus récente que celle-ci, ou null.</summary>
        public Release Available { get; private set; }
        /// <summary>Pourquoi la dernière recherche n'a rien donné, ou null si elle a abouti.</summary>
        public string LastError { get; private set; }
        /// <summary>La nouvelle version est en place : il reste à fermer celle-ci et à appeler Restart.</summary>
        public bool Installed { get; private set; }
        public bool Enabled { get { return address != null; } }
        /// <summary>Une recherche est en cours.</summary>
        public bool Searching { get; private set; }
        /// <summary>Erreur imprévue pendant la dernière recherche, ou null.</summary>
        public string Problem { get; private set; }
        /// <summary>Une recherche commence ou se termine.</summary>
        public event Action Changed;

        /// <summary>Programme remplacé, gardé jusqu'à ce que le nouveau ait démarré.</summary>
        private string Former { get { return program + ".ancien"; } }

        public static string GitHub { get { return Repository.Length == 0 ? null : "https://api.github.com/repos/" + Repository + "/releases/latest"; } }

        public Updater(string program, Version current, string address)
        {
            this.program = program;
            this.address = address;
            Current = Short(current);
            // Compilé sans version cible, .NET s'en tient sinon à des protocoles que GitHub refuse.
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
        }

        /// <summary>Il est temps de chercher à nouveau.</summary>
        public bool Due(bool windowVisible)
        {
            return Enabled && !Installed && DateTime.UtcNow - lastCheck >= (windowVisible || LastError != null ? Soon : Later);
        }

        // ---- Recherche ----

        /// <summary>Comme Check, sans retenir l'interface. À appeler depuis son thread.</summary>
        public async void Search(Journal journal)
        {
            if (Searching) return;
            Searching = true;
            Tell();
            Problem = await Task.Run(() => journal.Try("la recherche de mise à jour", Check));
            Searching = false;
            Tell();
        }

        private void Tell()
        {
            Action changed = Changed;
            if (changed != null) changed();
        }

        /// <summary>Met à jour Available et LastError. Ne lève pas d'exception si internet ou GitHub manque.</summary>
        public void Check()
        {
            lastCheck = DateTime.UtcNow;
            try { File.Delete(Former); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { } // l'ancienne version finit de se fermer : au prochain passage

            try
            {
                Release latest = Read(Encoding.UTF8.GetString(Fetch(address, MaxAnswer)));
                Available = latest.Version > Current ? latest : null;
                LastError = null;
            }
            catch (WebException e)
            {
                var response = e.Response as HttpWebResponse;
                LastError = response != null && response.StatusCode == HttpStatusCode.NotFound ? "Aucune version publiée" : "GitHub injoignable";
            }
            catch (IOException) { LastError = "GitHub injoignable"; }
            catch (FormatException) { LastError = "Réponse de GitHub illisible"; }
        }

        // Noms choisis par GitHub.
        private sealed class Answer
        {
            public string tag_name { get; set; }
            public string body { get; set; }
            public List<Asset> assets { get; set; }
        }

        private sealed class Asset
        {
            public string name { get; set; }
            public string digest { get; set; }
            public string browser_download_url { get; set; }
        }

        private static Release Read(string json)
        {
            Answer answer;
            // Selon ce qui cloche, le lecteur JSON de .NET lève toutes sortes d'exceptions.
            try { answer = new JavaScriptSerializer().Deserialize<Answer>(json); }
            catch (Exception e) { throw new FormatException("JSON", e); }

            Version version;
            if (answer == null || answer.tag_name == null || !Version.TryParse(answer.tag_name.TrimStart('v'), out version)) throw new FormatException("tag_name");
            Asset file = (answer.assets ?? new List<Asset>()).FirstOrDefault(a => a != null && a.name == FileName);
            const string sha256 = "sha256:";
            if (file == null || file.browser_download_url == null || file.digest == null || !file.digest.StartsWith(sha256, StringComparison.Ordinal)) throw new FormatException("assets");
            return new Release { Version = Short(version), Notes = (answer.body ?? "").Trim(), Address = file.browser_download_url, Sha256 = file.digest.Substring(sha256.Length) };
        }

        // ---- Installation ----

        /// <summary>Télécharge la version, la contrôle, puis la met à la place de ce programme. En cas d'erreur, le programme en place n'a pas bougé.</summary>
        public void Install(Release release)
        {
            byte[] data = Fetch(release.Address, MaxProgram);
            string hash;
            using (SHA256 sha = SHA256.Create()) hash = BitConverter.ToString(sha.ComputeHash(data)).Replace("-", "");
            if (!hash.Equals(release.Sha256, StringComparison.OrdinalIgnoreCase)) throw new IOException("le fichier reçu est abîmé. Réessayez.");

            string fresh = program + ".nouveau";
            try
            {
                File.WriteAllBytes(fresh, data);
                if (!IsProgram(fresh, release.Version)) throw new IOException("le fichier publié n'est pas ProcessLight " + release.Name + ".");
                // Windows interdit d'écraser un programme ouvert, mais permet de le renommer.
                File.Delete(Former);
                File.Move(program, Former);
                try { File.Move(fresh, program); }
                catch { File.Move(Former, program); throw; }
            }
            finally { File.Delete(fresh); }
            Installed = true;
        }

        /// <summary>Sans ce contrôle, une version publiée avec un mauvais numéro se proposerait à nouveau sans fin.</summary>
        private static bool IsProgram(string path, Version version)
        {
            try
            {
                AssemblyName name = AssemblyName.GetAssemblyName(path);
                return name.Name == Path.GetFileNameWithoutExtension(FileName) && Short(name.Version) == version;
            }
            catch (BadImageFormatException) { return false; }
        }

        /// <summary>Ouvre la nouvelle version. À appeler une fois la fenêtre fermée et la place d'instance unique rendue.</summary>
        /// <returns>null, ou ce qu'il faut dire à l'utilisateur : Windows a refusé, et l'ancienne version a repris sa place si elle a pu.</returns>
        public string Restart(IEnumerable<string> args)
        {
            string line = CommandLine(args), refusal;
            try { Open(line); return null; }
            catch (Win32Exception e) { refusal = "Windows a refusé d'ouvrir la nouvelle version : " + e.Message + "\n\n"; }
            try
            {
                File.Delete(program);
                File.Move(Former, program);
                Open(line);
                return refusal + "L'ancienne a repris sa place.";
            }
            catch (Exception e)
            {
                if (!Disk.Refused(e) && !(e is Win32Exception)) throw;
                return refusal + "L'ancienne n'a pas pu se rouvrir : " + e.Message + "\n\nElle est ici : " + (File.Exists(Former) ? Former : program);
            }
        }

        /// <summary>Met ces arguments entre guillemets, comme Windows les attend.</summary>
        public static string CommandLine(IEnumerable<string> args) { return string.Join(" ", args.Select(a => "\"" + (a.EndsWith("\\") ? a + "\\" : a) + "\"")); }

        private void Open(string args)
        {
            Process.Start(new ProcessStartInfo(program, args) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(program) }).Dispose();
        }

        // ---- Outils ----

        private static byte[] Fetch(string address, int max)
        {
            var request = (HttpWebRequest)WebRequest.Create(address);
            request.UserAgent = "ProcessLight"; // GitHub refuse les demandes anonymes
            request.Timeout = request.ReadWriteTimeout = 15000;
            using (WebResponse response = request.GetResponse())
            using (Stream stream = response.GetResponseStream())
            using (var data = new MemoryStream())
            {
                var buffer = new byte[65536];
                for (int read; (read = stream.Read(buffer, 0, buffer.Length)) > 0; )
                {
                    data.Write(buffer, 0, read);
                    if (data.Length > max) throw new IOException("le fichier est trop gros.");
                }
                // Coupure en route : .NET rend alors ce qu'il a reçu, sans erreur.
                if (response.ContentLength >= 0 && data.Length != response.ContentLength) throw new IOException("le téléchargement a été coupé. Réessayez.");
                return data.ToArray();
            }
        }

        /// <summary>« 1.2 », « 1.2.0 » et « 1.2.0.0 » désignent la même version.</summary>
        private static Version Short(Version v) { return new Version(v.Major, v.Minor, Math.Max(v.Build, 0)); }
    }
}
