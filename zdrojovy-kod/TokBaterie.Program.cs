using System;
using System.IO;
using System.Security;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

[assembly: System.Reflection.AssemblyTitle("Tok baterie")]
[assembly: System.Reflection.AssemblyDescription("Monitor výkonu a kapacity baterie")]
[assembly: System.Reflection.AssemblyVersion("2.0.1.0")]
[assembly: System.Reflection.AssemblyFileVersion("2.0.1.0")]

namespace TokBaterie
{
    static class Program
    {
        [STAThread]
        static int Main(string[] args)
        {
            if (args.Length == 5 && args[0] == "--apply-update") return Updater.Apply(args);
            if (args.Length == 1 && args[0] == "--self-test") return Checks.Run();
            if (args.Length == 2 && args[0] == "--probe")
            {
                var battery = new WindowsBattery();
                Sample sample = Task.Run(() => battery.Read()).GetAwaiter().GetResult();
                File.WriteAllText(args[1], "Flow=" + sample.Flow + "\nDetailed=" + sample.Detailed +
                    "\nPercent=" + sample.Percent + "\nPower=" + sample.Watts + "\nStored=" + sample.Stored +
                    "\nFull=" + sample.Full + "\nDesign=" + sample.Design + "\nCriticalLevel=" + sample.CriticalLevel + "\n");
                return 0;
            }

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            if (args.Length == 1 && args[0] == "--live-test") return Checks.LiveSmoke();
            string mode = args.Length > 0 ? args[0] : "";
            bool shellDemo = mode == "--demo-thumbnail" || mode == "--demo-thumbnail-charge";
            bool demo = mode == "--demo" || mode == "--demo-graph" || mode == "--demo-settings" ||
                mode == "--demo-charge" || mode == "--demo-limit" || mode == "--demo-history" || mode == "--demo-health" || mode == "--demo-system" || mode == "--demo-alerts" || shellDemo;
            if (demo)
            {
                int tab = mode == "--demo-graph" ? 1 : mode == "--demo-settings" ? 2 : mode == "--demo-history" ? 3 : mode == "--demo-health" ? 4 : mode == "--demo-system" ? 5 : mode == "--demo-alerts" ? 6 : 0;
                int scenario = mode == "--demo-charge" || mode == "--demo-thumbnail-charge" ? 1 : mode == "--demo-limit" ? 2 : 0;
                using (var form = new MonitorForm(true, null))
                {
                    form.SelectDemo(tab, scenario);
                    if (args.Length == 2 && shellDemo) form.SaveShellPreview(args[1]);
                    else if (args.Length == 2) form.SavePreview(args[1]);
                    else Application.Run(form);
                }
                return 0;
            }

            bool created;
            using (EventWaitHandle signal = OpenActivationSignal(out created))
            {
                if (signal != null && !created)
                {
                    signal.Set();
                    return 0;
                }
                using (var form = new MonitorForm(false, PreferencesFile.ForCurrentUser()))
                {
                    RegisteredWaitHandle wait = null;
                    try
                    {
                        if (signal != null)
                        {
                            form.Shown += delegate
                            {
                                wait = ThreadPool.RegisterWaitForSingleObject(signal, delegate
                                {
                                    try { form.BeginInvoke(new MethodInvoker(() => form.OpenTab(0))); }
                                    catch (InvalidOperationException) { }
                                }, null, Timeout.Infinite, false);
                            };
                        }
                        if (mode == "--minimized") form.WindowState = FormWindowState.Minimized;
                        Application.Run(form);
                    }
                    finally { if (wait != null) wait.Unregister(null); }
                }
            }
            return 0;
        }

        static EventWaitHandle OpenActivationSignal(out bool created)
        {
            created = true;
            try { return new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\TokBaterie-ShowWindow", out created); }
            catch (UnauthorizedAccessException) { }
            catch (SecurityException) { }
            return null;
        }
    }
}
