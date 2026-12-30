using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Forms;
using System.Xml;

namespace TokBaterie
{
    sealed class UpdateInfo
    {
        public Version Version { get; private set; }
        public string Hash { get; private set; }
        public string PackageName { get { return "TokBaterie_" + Version.ToString(3) + ".zip"; } }
        public static UpdateInfo Parse(string text)
        {
            string[] lines = text.Trim().Replace("\r", "").Split('\n');
            Version version;
            if (lines.Length != 2 || !Regex.IsMatch(lines[0], @"^\d{1,5}\.\d{1,5}\.\d{1,5}\.0$") ||
                !Version.TryParse(lines[0], out version) || version.Major > 65535 || version.Minor > 65535 || version.Build > 65535 ||
                !Regex.IsMatch(lines[1], @"\A[0-9a-fA-F]{64}\z"))
                throw new InvalidDataException("Neplatný manifest aktualizace.");
            return new UpdateInfo { Version = version, Hash = lines[1].ToLowerInvariant() };
        }
    }

    static class Updater
    {
        const string BaseUrl = "https://raw.githubusercontent.com/Martin-CHT/Baterie-NTB/main/";
        const int PackageLimit = 12 * 1024 * 1024;
        public static Version Current { get { return typeof(Updater).Assembly.GetName().Version; } }
        static byte[] Fetch(string name, int maximum)
        {
            // Fixed HTTPS origin, no redirects, no cache of a stale version.
            var request = (HttpWebRequest)WebRequest.Create(BaseUrl + name + "?v=" + DateTime.UtcNow.Ticks);
            request.Timeout = 12000; request.ReadWriteTimeout = 12000; request.AllowAutoRedirect = false;
            request.UserAgent = "TokBaterie/" + Current;
            request.CachePolicy = new System.Net.Cache.RequestCachePolicy(System.Net.Cache.RequestCacheLevel.NoCacheNoStore);
            using (var response = (HttpWebResponse)request.GetResponse())
            using (var input = response.GetResponseStream())
            using (var result = new MemoryStream())
            {
                if (response.StatusCode != HttpStatusCode.OK || response.ContentLength > maximum) throw new InvalidDataException("Neplatná odpověď serveru.");
                var buffer = new byte[8192]; int n;
                while ((n = input.Read(buffer, 0, buffer.Length)) > 0)
                {
                    if (result.Length + n > maximum) throw new InvalidDataException("Soubor je příliš velký.");
                    result.Write(buffer, 0, n);
                }
                return result.ToArray();
            }
        }
        public static UpdateInfo Check()
        {
            return UpdateInfo.Parse(Encoding.UTF8.GetString(Fetch("update.txt", 1024)).TrimStart('\ufeff'));
        }
        public static string Sha256(string path)
        {
            using (var hash = SHA256.Create()) using (var stream = File.OpenRead(path))
                return BitConverter.ToString(hash.ComputeHash(stream)).Replace("-", "").ToLowerInvariant();
        }
        public static string Stage(UpdateInfo info)
        {
            if (info.Version <= Current) throw new InvalidOperationException("Aktualizace není novější.");
            string folder = Path.Combine(Diagnostics.Folder, "aktualizace", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            try
            {
                string zip = Path.Combine(folder, "package.zip");
                File.WriteAllBytes(zip, Fetch(info.PackageName, PackageLimit));
                Extract(zip, info, folder);
                return folder;
            }
            catch { try { Directory.Delete(folder, true); } catch { } throw; }
        }
        public static void Extract(string package, UpdateInfo info, string folder)
        {
            if (!File.Exists(package) || new FileInfo(package).Length > PackageLimit || Sha256(package) != info.Hash)
                throw new InvalidDataException("Kontrolní součet balíčku nesouhlasí.");
            // Extract only two explicitly named root entries, never arbitrary archive paths.
            using (var zip = ZipFile.OpenRead(package))
            {
                foreach (string name in new[] { "TokBaterie.exe", "TokBaterie.exe.config" })
                {
                    var entries = zip.Entries.Where(e => string.Equals(e.FullName, name, StringComparison.OrdinalIgnoreCase)).ToArray();
                    if (entries.Length != 1 || entries[0].Length <= 0 || entries[0].Length > (name.EndsWith(".config") ? 65536 : PackageLimit))
                        throw new InvalidDataException("Balíček neobsahuje platný soubor " + name);
                    string target = Path.Combine(folder, name);
                    using (var source = entries[0].Open())
                    using (var dest = new FileStream(target, FileMode.Create, FileAccess.Write, FileShare.None))
                    {
                        byte[] buffer = new byte[8192]; int n;
                        while ((n = source.Read(buffer, 0, buffer.Length)) > 0)
                        {
                            if (dest.Length + n > entries[0].Length) throw new InvalidDataException("Neplatná velikost.");
                            dest.Write(buffer, 0, n);
                        }
                        if (dest.Length != entries[0].Length) throw new InvalidDataException("Neúplný soubor.");
                    }
                }
            }
            var assembly = AssemblyName.GetAssemblyName(Path.Combine(folder, "TokBaterie.exe"));
            if (assembly.Name != "TokBaterie" || assembly.Version != info.Version) throw new InvalidDataException("Verze EXE neodpovídá manifestu.");
            using (var xml = XmlReader.Create(Path.Combine(folder, "TokBaterie.exe.config"), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, MaxCharactersInDocument = 65536 }))
                while (xml.Read()) { }
        }
        public static void LaunchHelper(string folder, UpdateInfo info)
        {
            string executable = Application.ExecutablePath;
            string helper = Path.Combine(folder, "Updater.exe");
            File.Copy(executable, helper, true);
            if (File.Exists(executable + ".config")) File.Copy(executable + ".config", helper + ".config", true);
            Process.Start(new ProcessStartInfo(helper, "--apply-update " + Quote(executable) + " " +
                Process.GetCurrentProcess().Id.ToString(CultureInfo.InvariantCulture) + " " + info.Version + " " + info.Hash)
                { UseShellExecute = false, WorkingDirectory = folder });
        }
        static string Quote(string path) { return "\"" + path + "\""; }
        public static int Apply(string[] args)
        {
            string executable = Path.GetFullPath(args[1]), folder = Path.GetDirectoryName(Application.ExecutablePath);
            try
            {
                var info = UpdateInfo.Parse(args[3] + "\n" + args[4]);
                string parentDir = Path.GetFullPath(Path.Combine(Diagnostics.Folder, "aktualizace")) + Path.DirectorySeparatorChar;
                if (!folder.StartsWith(parentDir, StringComparison.OrdinalIgnoreCase) || Path.GetFileName(Application.ExecutablePath) != "Updater.exe" ||
                    info.Version <= Current || AssemblyName.GetAssemblyName(executable).Name != "TokBaterie" ||
                    AssemblyName.GetAssemblyName(executable).Version != Current)
                    throw new InvalidOperationException("Neplatný požadavek na aktualizaci.");
                Process running = null;
                try { running = Process.GetProcessById(int.Parse(args[2], CultureInfo.InvariantCulture)); } catch (ArgumentException) { }
                if (running != null) using (var parent = running)
                {
                    if (!parent.HasExited && !string.Equals(parent.MainModule.FileName, executable, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidOperationException("Nesouhlasí původní proces.");
                    if (!parent.WaitForExit(30000)) throw new IOException("Původní aplikace se neukončila.");
                }
                Extract(Path.Combine(folder, "package.zip"), info, folder);
                InstallFiles(executable, folder);
                Diagnostics.Log("Aktualizováno na " + info.Version);
                Process.Start(new ProcessStartInfo(executable) { WorkingDirectory = Path.GetDirectoryName(executable) });
                return 0;
            }
            catch (Exception ex)
            {
                Diagnostics.Log("Aktualizace selhala: " + ex);
                MessageBox.Show("Aktualizace se nezdařila. Původní soubory byly ponechány nebo obnoveny, pokud to systém dovolil.\n" + ex.Message +
                    "\nSpusť původní aplikaci nebo rozbal ZIP ručně.", "Tok baterie", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return 1;
            }
        }
        // Each replacement is atomic on the target volume. Keep the two original files
        // until both replacements succeed, and restore on any failure.
        internal static void InstallFiles(string executable, string folder)
        {
            string token = Guid.NewGuid().ToString("N");
            string cfg = executable + ".config";
            string newExe = executable + "." + token + ".new", newCfg = cfg + "." + token + ".new";
            string backupExe = executable + "." + token + ".bak", backupCfg = cfg + "." + token + ".bak";
            bool hadCfg = File.Exists(cfg), exeDone = false, cfgDone = false;
            try
            {
                File.Copy(Path.Combine(folder, "TokBaterie.exe"), newExe);
                File.Copy(Path.Combine(folder, "TokBaterie.exe.config"), newCfg);
                File.Replace(newExe, executable, backupExe); exeDone = true;
                if (hadCfg) File.Replace(newCfg, cfg, backupCfg); else File.Move(newCfg, cfg);
                cfgDone = true;
            }
            catch
            {
                if (cfgDone) { if (hadCfg) File.Replace(backupCfg, cfg, null); else File.Delete(cfg); }
                if (exeDone) File.Replace(backupExe, executable, null);
                throw;
            }
            finally
            {
                foreach (string path in new[] { newExe, newCfg }) try { File.Delete(path); } catch { }
            }
            foreach (string path in new[] { backupExe, backupCfg }) try { File.Delete(path); } catch { }
        }
    }
}
