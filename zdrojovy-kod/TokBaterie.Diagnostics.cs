using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Management;
using System.Net;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace TokBaterie
{
    static class Diagnostics
    {
        public static string Folder { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TokBaterie"); } }
        public static void LogAsync(string message) { Task.Run(() => Log(message)); }
        public static void Log(string message)
        {
            try
            {
                Directory.CreateDirectory(Folder);
                string path = Path.Combine(Folder, "diagnostika.log");
                if (File.Exists(path) && new FileInfo(path).Length > 256000)
                {
                    if (File.Exists(path + ".old")) File.Delete(path + ".old");
                    File.Move(path, path + ".old");
                }
                File.AppendAllText(path, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " " + message + Environment.NewLine);
            }
            catch { }
        }
        static List<Dictionary<string, object>> Query(string scope, string query)
        {
            var results = new List<Dictionary<string, object>>();
            try
            {
                using (var search = new ManagementObjectSearcher(scope, query, new EnumerationOptions
                    { Timeout = TimeSpan.FromSeconds(4), ReturnImmediately = true }))
                using (var rows = search.Get())
                    foreach (ManagementObject row in rows)
                        using (row)
                        {
                            var properties = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
                            foreach (PropertyData item in row.Properties) properties[item.Name] = item.Value;
                            results.Add(properties);
                        }
            }
            catch (Exception ex) { if (!(ex is ManagementException || ex is UnauthorizedAccessException || ex is System.Runtime.InteropServices.COMException)) throw; }
            return results;
        }
        static string Value(Dictionary<string, object> row, string property, string unit = "")
        {
            object value;
            if (row == null || !row.TryGetValue(property, out value) || value == null) return "—";
            return Convert.ToString(value, CultureInfo.GetCultureInfo("cs-CZ")) + unit;
        }
        public static string BatteryDetails(double? watts)
        {
            var text = new List<string>();
            foreach (var b in Query(@"root\CIMV2", "SELECT Name,DeviceID,DesignVoltage FROM Win32_Battery"))
                text.Add("Baterie: " + Value(b, "Name") + " | konstrukční napětí: " + Value(b, "DesignVoltage", " mV"));
            foreach (var b in Query(@"root\WMI", "SELECT InstanceName,ManufactureName,DeviceName FROM BatteryStaticData"))
                text.Add("Výrobce / model: " + Value(b, "ManufactureName") + " / " + Value(b, "DeviceName"));
            foreach (var b in Query(@"root\WMI", "SELECT CycleCount FROM BatteryCycleCount"))
                text.Add("Počet cyklů (firmware): " + Value(b, "CycleCount"));
            var voltages = Query(@"root\WMI", "SELECT Voltage FROM BatteryStatus");
            foreach (var b in voltages)
            {
                text.Add("Aktuální napětí: " + Value(b, "Voltage", " mV"));
                double mv;
                if (voltages.Count == 1 && watts.HasValue && double.TryParse(Value(b, "Voltage"), out mv) && mv > 1000 && mv < 100000)
                    text.Add("Odhad proudu (výkon / napětí): " + (watts.Value / (mv / 1000)).ToString("+0.00;−0.00;0.00") + " A");
            }
            foreach (var b in Query(@"root\WMI", "SELECT CurrentTemperature FROM BatteryTemperature"))
            {
                object raw; double n;
                if (b.TryGetValue("CurrentTemperature", out raw) && raw != null &&
                    double.TryParse(Convert.ToString(raw, CultureInfo.InvariantCulture), NumberStyles.Any, CultureInfo.InvariantCulture, out n) && n > 2000 && n < 4000)
                    text.Add("Teplota (firmware): " + (n / 10 - 273.15).ToString("0.0") + " °C");
            }
            return text.Count == 0 ? "Firmware neposkytl rozšířené údaje." : string.Join(Environment.NewLine, text);
        }
        public static string SystemDetails()
        {
            var lines = new List<string>();
            var cpu = Query(@"root\CIMV2", "SELECT LoadPercentage,CurrentClockSpeed FROM Win32_Processor").FirstOrDefault();
            lines.Add("CPU: " + Value(cpu, "LoadPercentage", " %") + "   |   " + Value(cpu, "CurrentClockSpeed", " MHz"));
            var ram = Query(@"root\CIMV2", "SELECT TotalVisibleMemorySize,FreePhysicalMemory FROM Win32_OperatingSystem").FirstOrDefault();
            double total, free;
            if (ram != null && double.TryParse(Value(ram, "TotalVisibleMemorySize"), out total) && double.TryParse(Value(ram, "FreePhysicalMemory"), out free) && total > 0)
                lines.Add("RAM: " + ((total - free) / 1048576).ToString("0.0") + " / " + (total / 1048576).ToString("0.0") + " GiB");
            var gpu = Query(@"root\CIMV2", "SELECT UtilizationPercentage FROM Win32_PerfFormattedData_GPUPerformanceCounters_GPUEngine");
            double max = -1;
            foreach (var g in gpu) { double n; if (double.TryParse(Value(g, "UtilizationPercentage"), out n)) max = Math.Max(n, max); }
            lines.Add("GPU (nejvytíženější engine): " + (max < 0 ? "—" : max.ToString("0") + " %"));
            var disk = Query(@"root\CIMV2", "SELECT DiskBytesPersec FROM Win32_PerfFormattedData_PerfDisk_PhysicalDisk WHERE Name='_Total'").FirstOrDefault();
            lines.Add("Disk: " + Value(disk, "DiskBytesPersec", " B/s"));
            var net = Query(@"root\CIMV2", "SELECT BytesTotalPersec FROM Win32_PerfFormattedData_Tcpip_NetworkInterface");
            double traffic = 0; bool hasNet = false;
            foreach (var n in net) { double v; if (double.TryParse(Value(n, "BytesTotalPersec"), out v)) { traffic += v; hasNet = true; } }
            lines.Add("Síť: " + (hasNet ? (traffic / 1024).ToString("0.0") + " KiB/s" : "—"));
            var brightness = Query(@"root\WMI", "SELECT CurrentBrightness FROM WmiMonitorBrightness").FirstOrDefault();
            lines.Add("Jas: " + Value(brightness, "CurrentBrightness", " %"));
            var plan = Query(@"root\CIMV2\power", "SELECT ElementName FROM Win32_PowerPlan WHERE IsActive=True").FirstOrDefault();
            lines.Add("Plán napájení: " + Value(plan, "ElementName"));
            var processes = Query(@"root\CIMV2", "SELECT Name,PercentProcessorTime FROM Win32_PerfFormattedData_PerfProc_Process");
            lines.Add(""); lines.Add("Nejaktivnější procesy (CPU, procenta jednoho jádra):");
            lines.AddRange(processes.Where(p => Value(p, "Name") != "_Total" && Value(p, "Name") != "Idle")
                .OrderByDescending(p => { double n; return double.TryParse(Value(p, "PercentProcessorTime"), out n) ? n : 0; })
                .Take(8).Select(p => Value(p, "Name") + "   " + Value(p, "PercentProcessorTime", " %")));
            lines.Add(""); lines.Add("Příkon CPU/GPU a příkon ze zásuvky nejsou z těchto údajů zjistitelné.");
            return string.Join(Environment.NewLine, lines);
        }
        public static bool AutoStart
        {
            get
            {
                using (var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run"))
                    return key != null && key.GetValue("TokBaterie") != null;
            }
        }
        public static void SetAutoStart(bool on)
        {
            using (var key = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run"))
            {
                if (on) key.SetValue("TokBaterie", "\"" + System.Windows.Forms.Application.ExecutablePath + "\" --minimized");
                else key.DeleteValue("TokBaterie", false);
            }
        }
        public static string UpdateCheck()
        {
            // Fixed origin; no downloading/executing code. User opens GitHub manually.
            var request = (HttpWebRequest)WebRequest.Create("https://raw.githubusercontent.com/Martin-CHT/Baterie-NTB/main/version.txt");
            request.Timeout = 8000; request.ReadWriteTimeout = 8000; request.AllowAutoRedirect = false;
            using (var response = request.GetResponse())
            using (var reader = new StreamReader(response.GetResponseStream()))
            {
                char[] chars = new char[64];
                string versionText = new string(chars, 0, reader.ReadBlock(chars, 0, chars.Length)).Trim();
                Version remote;
                if (!Version.TryParse(versionText, out remote)) return "Server neposkytl platnou verzi.";
                return remote > typeof(Diagnostics).Assembly.GetName().Version ? "Nová verze: " + remote + ". Stáhni ji na GitHubu." : "Používáš aktuální verzi.";
            }
        }
    }
}
