using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace TokBaterie
{
    static class Checks
    {
        static readonly DateTimeOffset At = new DateTimeOffset(2026, 12, 4, 12, 0, 0, TimeSpan.Zero);

        public static int Run()
        {
            try
            {
                Forecasts();
                Stabilization();
                ChargingHistory();
                ThresholdAlerts();
                Telemetry();
                ShellAndGraph();
                HistoryAndWindows();
                return 0;
            }
            catch (Exception exception)
            {
                File.WriteAllText("TokBaterie-test-error.txt", exception.ToString());
                return 1;
            }
        }

        static void Forecasts()
        {
            var discharge = SampleAt(0, 60, -24, Flow.Discharging);
            Match(Forecast.TimePerPoint(discharge, -24), 90, "discharge per point");
            Match(Forecast.ToDischargeTarget(discharge, -24, 30), 2700, "discharge 30%");
            Match(Forecast.ToDischargeTarget(discharge, -24, 0), 5400, "discharge 0%");
            Match(Forecast.ToDischargeTarget(discharge, -24, 5), 4950, "critical percentage");
            Assert(!Forecast.ToDischargeTarget(discharge, null, 0).HasValue, "missing rate");
            var charge = SampleAt(0, 60, 30, Flow.Charging);
            Match(Forecast.TimePerPoint(charge, 30), 72, "charge per point");

            Preferences preferences = Preferences.Default();
            var profile = new ChargeProfile(preferences);
            int learned, unknown;
            Match(profile.Estimate(charge, 30, 80, out learned, out unknown), 1440, "charge 80%");
            Match(profile.Estimate(charge, 30, 100, out learned, out unknown), 2880, "charge 100% without history");
            Assert(learned == 0 && unknown == 4, "unlearned bands");
            var local = new DateTimeOffset(2026, 12, 4, 14, 0, 0, TimeZoneInfo.Local.GetUtcOffset(new DateTime(2026, 12, 4)));
            string duration, clock;
            Forecast.Timing(local, TimeSpan.FromSeconds(61), out duration, out clock);
            Assert(duration == "1 min 01 s" && clock == "14:01:01", "shared rounding of countdown and clock");
            Forecast.Timing(local.AddHours(9).AddMinutes(45), TimeSpan.FromMinutes(30), out duration, out clock);
            Assert(duration == "30 min" && clock == "zítra 00:15", "clock after midnight");
            Assert(Forecast.Percent(99.96) == "99,96 %" && Forecast.Percent(100) == "100 %", "near 100% display");
            Assert(Forecast.Percent(30.04) == "30,04 %" && Forecast.Percent(79.999) == "< 80 %", "threshold remains visibly on the correct side");

            var trend = new Trend();
            Sample paused = SampleAt(0, 80, 0, Flow.Paused);
            trend.Add(paused);
            var target80 = new Threshold { Percent = 80, Charge = true };
            var target100 = new Threshold { Percent = 100, Charge = true };
            Assert(MonitorForm.Predict(paused, target80, 80, trend, profile).Remaining == "Dosaženo", "limit reached while idle");
            Assert(MonitorForm.Predict(paused, target100, 80, trend, profile).Remaining == "Nad nastaveným limitem", "target above configured limit");
            Assert(MonitorForm.Predict(paused, target100, 0, trend, profile).Remaining == "Nabíjení stojí", "unknown limit while idle");
            discharge.Stored = null;
            discharge.WindowsRemaining = TimeSpan.FromMinutes(45);
            Assert(MonitorForm.Predict(discharge, new Threshold { Percent = 0 }, 0, trend, profile).Remaining == "Údaje chybí",
                "system runtime is not relabeled as time to zero");
        }

        static void Stabilization()
        {
            var trend = new Trend();
            for (int seconds = 0; seconds <= 28; seconds += 2)
                trend.Add(SampleAt(seconds, 60, -10, Flow.Discharging));
            trend.Add(SampleAt(30, 60, -60, Flow.Discharging));
            Assert(trend.Settling && !trend.AverageWatts.HasValue, "step masks stale ETA");
            trend.Add(SampleAt(32, 60, -10, Flow.Discharging));
            Assert(!trend.Settling && trend.AverageWatts == -10, "single spike discarded");
            trend.Add(SampleAt(34, 60, -60, Flow.Discharging));
            trend.Add(SampleAt(36, 60, -61, Flow.Discharging));
            trend.Add(SampleAt(38, 60, -59, Flow.Discharging));
            Assert(!trend.Settling && trend.AverageWatts == -60, "stable step uses newly observed rate");
            Match(Forecast.ToDischargeTarget(SampleAt(38, 60, -60, Flow.Discharging), trend.AverageWatts, 30),
                1080, "new ETA follows the load");
            trend.Add(SampleAt(40, 60, 30, Flow.Charging));
            Assert(trend.AverageWatts == 30, "direction change clears window");
            trend.Add(SampleAt(42, 60, 0, Flow.Paused));
            Assert(!trend.AverageWatts.HasValue, "pause clears average");
            for (int seconds = 44; seconds <= 60; seconds += 2)
            {
                Sample item = SampleAt(seconds, 60, null, Flow.Charging);
                item.Stored += (seconds - 44) / 100.0;
                trend.Add(item);
            }
            Assert(trend.InferredWatts.HasValue && Math.Abs(trend.InferredWatts.Value - 36) < 0.001, "rate inferred from Wh");
            trend.Add(SampleAt(90, 62, null, Flow.Charging));
            Assert(!trend.AverageWatts.HasValue, "measurement gap clears inferred rate");
            trend.UpdateInterval(30);
            trend.Add(SampleAt(0, 60, -10, Flow.Discharging));
            trend.Add(SampleAt(30, 60, -60, Flow.Discharging));
            Assert(trend.Settling, "slow interval detects change");
            trend.Add(SampleAt(60, 59, -61, Flow.Discharging));
            trend.Add(SampleAt(90, 58, -59, Flow.Discharging));
            Assert(!trend.Settling && trend.AverageWatts == -60, "slow interval stabilizes rate");
            trend.UpdateInterval(1);
            for (int seconds = 0; seconds <= 16; seconds += 2)
                trend.Add(SampleAt(seconds, 64 + seconds * 0.01, null, Flow.Charging));
            Assert(trend.InferredWatts.HasValue, "available energy change estimates a missing rate");
            trend.Add(SampleAt(17, 64.16, 0, Flow.Charging));
            Assert(trend.AverageWatts == null && trend.InferredWatts == null, "reported zero is preserved");
        }

        static void ChargingHistory()
        {
            Preferences preferences = Preferences.Default();
            var profile = new ChargeProfile(preferences);
            for (int seconds = 0; seconds <= 64; seconds += 2)
                profile.Observe(SampleAt(seconds, 96, 12, Flow.Charging), false);
            Assert(preferences.Profile[6].Seconds >= 60 && preferences.Profile[6].Watts == 12, "learn later charging band");
            int learned, unknown;
            Sample at90 = SampleAt(100, 90, 30, Flow.Charging);
            TimeSpan? result = profile.Estimate(at90, 30, 100, out learned, out unknown);
            Match(result, 1044, "measured taper lengthens the forecast to 100%");
            Assert(learned == 1 && unknown == 1, "reports mixture of learned and unknown bands");

            string root = Path.Combine(Directory.GetCurrentDirectory(), "TokBaterie-test-" + Guid.NewGuid().ToString("N"));
            string path = Path.Combine(root, "prefs.xml");
            try
            {
                var store = new PreferencesFile(path);
                preferences.ChargeLimit = 85;
                preferences.CloseToTray = false;
                preferences.RefreshSeconds = 15;
                preferences.GraphMinutes = 60;
                preferences.Thresholds.Add(new Threshold { Percent = 50, Notify = true });
                Assert(store.TrySave(preferences), "save preferences");
                Preferences saved = store.Load();
                Assert(saved.ChargeLimit == 85 && !saved.CloseToTray && saved.Thresholds.Any(rule => rule.Percent == 50 && rule.Notify),
                    "settings persist across restarts");
                Assert(saved.Profile[6].Watts == 12 && saved.Profile[6].Seconds >= 60, "charging history persists");
                Assert(saved.RefreshSeconds == 15 && saved.GraphMinutes == 60, "interval and graph settings persist");
                saved.ChargeLimit = 80;
                Assert(store.TrySave(saved) && store.Load().ChargeLimit == 80, "atomic replacement");
                File.WriteAllText(path, "<TokBaterie>");
                Assert(store.Load().RefreshSeconds == 2 && store.LoadFailed, "corrupt file falls back to defaults");
                Assert(store.TrySave(saved), "settings can be saved after a corrupt file");
                string backup = Directory.GetFiles(root, "prefs.xml.zaloha-*").Single();
                Assert(File.ReadAllText(backup) == "<TokBaterie>", "corrupt original is backed up");
                File.Delete(backup);
                File.WriteAllText(path, "<TokBaterie><ChargeLimit>80</ChargeLimit><CloseToTray>true</CloseToTray></TokBaterie>");
                Preferences migrated = store.Load();
                Assert(migrated.ChargeLimit == 80 && migrated.RefreshSeconds == 2 && migrated.KeepTaskbarOnClose,
                    "version 1.1 settings retain their values and pick up new defaults");
                at90.Design = 90;
                Match(profile.Estimate(at90, 30, 100, out learned, out unknown), 720, "charge profile ignored for a different battery capacity");
                for (int seconds = 100; seconds <= 190; seconds += 30)
                    profile.Observe(SampleAt(seconds, 96, 12, Flow.Charging), false, 30);
                Assert(preferences.Profile[6].Seconds >= 90, "training with a 30-second interval");
            }
            finally
            {
                if (File.Exists(path)) File.Delete(path);
                if (Directory.Exists(root)) Directory.Delete(root);
            }
        }

        static void ThresholdAlerts()
        {
            var tracker = new AlertTracker();
            var rules = new[]
            {
                new Threshold { Percent = 30, Notify = true },
                new Threshold { Percent = 80, Charge = true, Notify = true },
                new Threshold { Percent = 50, Notify = true },
                new Threshold { Percent = 20, Notify = false }
            };
            Assert(tracker.Observe(SampleAt(0, 51, -22, Flow.Discharging), rules).Count == 0, "no startup alert");
            Assert(tracker.Observe(SampleAt(2, 29, -22, Flow.Discharging), rules).Count == 2, "multiple crossings");
            Assert(tracker.Observe(SampleAt(4, 30.1, -22, Flow.Discharging), rules).Count == 0, "small rebound");
            Assert(tracker.Observe(SampleAt(6, 29.9, -22, Flow.Discharging), rules).Count == 0, "no repeated alert from jitter");
            Assert(tracker.Observe(SampleAt(8, 19, -22, Flow.Discharging), rules).Count == 0, "unchecked alert");
            tracker.Observe(SampleAt(10, 79.9, 3, Flow.Charging), rules);
            Assert(tracker.Observe(SampleAt(12, 80, 0, Flow.Paused), rules).Single().Charge, "charge notification when reaching the pause");
            tracker.Reset();
            tracker.Observe(SampleAt(0, 79, 0, Flow.Paused), rules);
            Assert(tracker.Observe(SampleAt(2, 80.1, 25, Flow.Charging), rules).Single().Charge, "threshold during charging startup");
        }

        static void Telemetry()
        {
            Sample detailed = WindowsBattery.Decode(At, null, "Discharging", 36000, 60000, 86000, -24000);
            Assert(detailed.Flow == Flow.Discharging && detailed.Watts == -24 && detailed.Stored == 36 && detailed.Full == 60 &&
                detailed.Design == 86 && detailed.Percent == 60 && detailed.Detailed, "discharge report");
            Sample basic = WindowsBattery.Fallback(At, new WindowsBattery.SystemPowerStatus
                { AcLineStatus = 0, BatteryLifePercent = 40, BatteryFlag = 1, BatteryLifeTime = 1800 });
            Assert(basic.Flow == Flow.Discharging && basic.Percent == 40 && basic.WindowsRemaining == TimeSpan.FromMinutes(30),
                "Windows fallback");
        }

        static void ShellAndGraph()
        {
            Assert(PowerBadge.Compact(8.7) == "+9" && PowerBadge.Compact(-26.4) == "−26" &&
                PowerBadge.Compact(-0.2) == "−0,2" && PowerBadge.Compact(null) == "—", "shell badge signed values");
            Assert(PowerBadge.ColorFor(10).G > PowerBadge.ColorFor(10).R &&
                PowerBadge.ColorFor(-10).R > PowerBadge.ColorFor(-10).G, "red and green indicator");
            using (Icon icon = PowerBadge.NumberIcon(-28, 16))
            using (var shell = new ShellPresentation())
            {
                shell.Update(IntPtr.Zero, -26.4, 62.4, false);
                Assert(icon.Width == 16 && shell.Title.EndsWith("−26,4 W"), "thumbnail caption and icon");
                using (Bitmap thumbnail = shell.CreatePreview(new Size(330, 190)))
                    Assert(thumbnail.Width <= 330 && thumbnail.Height <= 190, "thumbnail dimensions");
            }

            string path = Path.Combine(Directory.GetCurrentDirectory(), "TokBaterie-test-" + Guid.NewGuid().ToString("N") + ".csv");
            try
            {
                using (var chart = new PowerPlot())
                {
                    chart.Add(SampleAt(0, 40, -12, Flow.Discharging), -12, false, 2);
                    chart.Add(At.AddMinutes(29), null, false);
                    chart.Add(At.AddMinutes(31), 10, true);
                    Assert(chart.Count == 3 && chart.Export(path) == 2, "visible range excludes older records");
                    chart.Minutes = 60;
                    Assert(chart.Export(path) == 3, "longer range expands CSV");
                    string rows = File.ReadAllText(path);
                    Assert(rows.Contains(";-12;Měření;40;24;Vybíjení") && rows.Contains(";10;Odhad;"), "CSV marks source and uses separate fields");
                    chart.Add(At.AddMinutes(122), 7, false);
                    Assert(chart.Count == 3, "history is limited to two hours");
                }
            }
            finally { if (File.Exists(path)) File.Delete(path); }
        }

        static void HistoryAndWindows()
        {
            var window = new PowerWindow();
            window.Add(SampleAt(0, 60, -10, Flow.Discharging), 2);
            window.Add(SampleAt(2, 60, -10, Flow.Discharging), 2);
            window.Add(SampleAt(4, 60, -30, Flow.Discharging), 2);
            Assert(Math.Abs(window.Average(10).Value + 15) < .001, "time-weighted average");
            window.Add(SampleAt(100, 60, 10, Flow.Charging), 2);
            Assert(window.Average(10) == 10, "new direction clears averages");
            string root = Path.Combine(Path.GetTempPath(), "TokBaterie-test-" + Guid.NewGuid().ToString("N"));
            try
            {
                var history = new EnergyHistory(root);
                var a = SampleAt(0, 60, -36, Flow.Discharging); a.At = DateTimeOffset.UtcNow;
                var b = SampleAt(0, 60, -36, Flow.Discharging); b.At = a.At.AddSeconds(2);
                history.Observe(a, 2); history.Observe(b, 2);
                history.Flush(true);
                var rows = history.ReadAsync(60).GetAwaiter().GetResult();
                Assert(Math.Abs(rows.Sum(r => r.OutWh) - .02) < .00001, "measured energy integration");
                Assert(rows.Sum(r => r.DrainSeconds) == 2, "recorded discharge time");
            }
            finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
        }

        static Sample SampleAt(int seconds, double percent, double? watts, Flow mode)
        {
            return new Sample { At = At.AddSeconds(seconds), Percent = percent, Stored = percent * 0.6, Full = 60,
                Flow = mode, Watts = watts, OnAc = mode != Flow.Discharging, Detailed = true, Design = 70 };
        }

        static void Match(TimeSpan? time, double seconds, string name)
        {
            Assert(time.HasValue && Math.Abs(time.Value.TotalSeconds - seconds) < 0.02, name);
        }

        static void Assert(bool success, string name)
        {
            if (!success) throw new InvalidOperationException(name);
        }
    }
}
