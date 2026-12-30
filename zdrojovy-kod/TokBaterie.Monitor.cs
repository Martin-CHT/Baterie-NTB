using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace TokBaterie
{
    sealed partial class MonitorForm : Form
    {
        internal static readonly Color Canvas = Color.FromArgb(245, 248, 252);
        internal static readonly Color Ink = Color.FromArgb(25, 37, 58);
        internal static readonly Color Muted = Color.FromArgb(82, 98, 119);
        internal static readonly Color Border = Color.FromArgb(222, 230, 241);
        internal static readonly Color Blue = Color.FromArgb(37, 80, 184);
        internal static readonly Color Orange = Color.FromArgb(155, 65, 23);
        internal static readonly Color Green = Color.FromArgb(10, 112, 80);

        readonly bool demo;
        readonly PreferencesFile file;
        readonly Preferences preferences;
        readonly ChargeProfile profile;
        readonly AlertTracker alerts = new AlertTracker();
        WindowsBattery battery = new WindowsBattery();
        readonly Func<Sample> readSample;
        Task<Sample> abandoned;
        readonly string historyRoot;
        bool suspended, stale;
        int sampleEpoch;
        readonly Trend trend = new Trend();
        readonly Timer timer = new Timer { Interval = 2000 };
        readonly ShellPresentation shell = new ShellPresentation();
        Icon windowBadge;
        string windowBadgeKey;
        double? shellWatts;
        string shellBadge = "—";
        readonly PowerPlot plot = new PowerPlot();
        readonly LevelBar bar = new LevelBar();
        readonly TabControl tabs = new TabControl();
        readonly TrayIndicator tray;
        Label level, state, power, powerSource, perPoint, stored, full, design, health, footer, windowsTime, criticalTime, criticalLabel;
        Label settingsStatus;
        Label graphStats;
        Button[] rangeButtons;
        Button exportGraph;
        NumericUpDown chargeLimitInput;
        DataGridView targets;
        CheckedListBox thresholdList;
        Button removeThreshold;
        Sample current;
        bool polling, pollAgain, closing, exitRequested, profileDirty, savingFailed, syncingSettings;
        DateTimeOffset lastSave = DateTimeOffset.UtcNow;
        int demoStep;
        const int DemoScenarios = 5;

        public MonitorForm(bool demo, PreferencesFile file, Func<Sample> readSample = null, string historyRoot = null)
        {
            this.demo = demo;
            this.file = file;
            this.readSample = readSample;
            this.historyRoot = historyRoot;
            preferences = file == null ? Preferences.Default() : file.Load();
            profile = new ChargeProfile(preferences);
            timer.Interval = preferences.RefreshSeconds * 1000;
            trend.UpdateInterval(preferences.RefreshSeconds);
            plot.Minutes = preferences.GraphMinutes;
            Text = demo ? "Tok baterie – ukázka" : "Tok baterie";
            Icon = shell.MainIcon;
            SuspendLayout();
            AutoScaleDimensions = new SizeF(96f, 96f);
            AutoScaleMode = AutoScaleMode.Dpi;
            BackColor = Canvas;
            ClientSize = new Size(824, 716);
            MinimumSize = new Size(756, 700);
            StartPosition = FormStartPosition.CenterScreen;
            Font = new Font("Segoe UI", 10f);
            BuildLayout();
            RebuildThresholds();
            RenderGraphActions();
            ResumeLayout(true);
            InitAdvanced();
            if (demo)
            {
                preferences.Profile[5] = new ChargeBand { Seconds = 180, Watts = 21 };
                preferences.Profile[6] = new ChargeBand { Seconds = 180, Watts = 11 };
                preferences.Profile[7] = new ChargeBand { Seconds = 180, Watts = 5 };
                SeedPlot();
            }
            else
            {
                tray = new TrayIndicator(this);
                timer.Tick += async delegate { if (preferences.AutoUpdateCheck && DateTimeOffset.UtcNow >= nextUpdateCheck) CheckUpdate(false); await ReadBattery(); };
                Shown += async delegate { timer.Start(); if (preferences.AutoUpdateCheck) CheckUpdate(false); await ReadBattery(); };
            }
        }

        async Task ReadBattery()
        {
            if (closing || suspended) return;
            if (polling)
            {
                if (current != null && DateTimeOffset.UtcNow - current.At > Sampling.MaximumGap(actualSeconds))
                    MarkUnavailable("Čekám na nové údaje z Windows od " + LocalClock(current.At) + ".");
                return;
            }

            polling = true; int epoch = sampleEpoch;
            try
            {
                var worker = readSample ?? new Func<Sample>(battery.Read);
                Task<Sample> task = Task.Run(worker);
                if (await Task.WhenAny(task, Task.Delay(12000)) != task)
                {
                    if (!closing) MarkUnavailable("Odečet Windows překročil časový limit. Zkouším obnovu.");
                    // Only one abandoned worker. Never create an unlimited queue of native calls.
                    if (abandoned == null || abandoned.IsCompleted)
                    {
                        abandoned = task;
                        var observer = task.ContinueWith(t => { var ignored = t.Exception; GC.KeepAlive(ignored); }, TaskContinuationOptions.OnlyOnFaulted); GC.KeepAlive(observer);
                        battery = new WindowsBattery();
                        return;
                    }
                }
                Sample sample = await task;
                if (!closing && !suspended && epoch == sampleEpoch) { fault = null; stale = false; UpdateSample(sample); }
            }
            catch (Exception ex)
            {
                if (!closing)
                {
                    bool changed = fault != ex.Message;
                    fault = ex.Message;
                    MarkUnavailable("Měření selhalo – další pokus automaticky.");
                    if (changed || DateTimeOffset.UtcNow > nextErrorLog)
                    { nextErrorLog = DateTimeOffset.UtcNow.AddMinutes(1); var details = ex.ToString(); Diagnostics.LogAsync(details); }
                }
            }
            finally { polling = false; }
            if (pollAgain && !closing && !suspended)
            {
                pollAgain = false;
                await ReadBattery();
            }
        }

        void MarkUnavailable(string message)
        {
            if (stale) return;
            stale = true;
            current = null; trend.UpdateInterval(actualSeconds); windows.Reset(); profile.ResetObservation(); alerts.Reset();
            if (history != null) history.Reset();
            ResetExtraAlerts();
            footer.Text = message;
            power.Text = level.Text = stored.Text = full.Text = design.Text = health.Text = windowsTime.Text = criticalTime.Text = perPoint.Text = Forecast.Missing;
            state.Text = "Údaje nejsou dostupné"; powerSource.Text = "Čekám na měření"; bar.UpdateLevel(null, Blue);
            foreach (DataGridViewRow row in targets.Rows) { row.Cells[1].Value = "Údaje chybí"; row.Cells[2].Value = Forecast.Missing; }
            if (forecastDetails != null) forecastDetails.Text = message;
            if (healthDetails != null) healthDetails.Text = message;
            UpdateCompact(); UpdateShell(null, null, false);
        }

        void SetRefreshInterval(int seconds)
        {
            preferences.RefreshSeconds = seconds;
            actualSeconds = seconds; timer.Interval = seconds * 1000;
            trend.UpdateInterval(seconds);
            ConfigureCadence();
            profile.ResetObservation();
            SavePreferences();
            RenderCurrent();
            RequestRead();
        }

        void RequestRead()
        {
            if (demo || closing || suspended || !timer.Enabled || !IsHandleCreated) return;
            if (polling) { pollAgain = true; return; }
            BeginInvoke(new MethodInvoker(async delegate { if (!closing) await ReadBattery(); }));
        }

        void UpdateSample(Sample sample)
        {
            current = sample;
            trend.Add(sample);
            if (!demo)
            {
                if (profile.Observe(sample, trend.Settling, actualSeconds)) profileDirty = true;
                if (profileDirty && sample.At - lastSave >= TimeSpan.FromMinutes(1)) SavePreferences(false);
                List<Threshold> fired = alerts.Observe(sample, preferences.Thresholds);
                if (fired.Count != 0)
                {
                    tray.Alert(fired, sample.Percent);
                    messages.Enqueue(DateTime.Now.ToString("HH:mm:ss") + "  Dosaženo: " + string.Join(", ", fired.ConvertAll(r => r.ToString())));
                    while (messages.Count > 100) messages.Dequeue();
                    if (preferences.AlertSound) System.Media.SystemSounds.Asterisk.Play();
                }
            }

            bool estimated = IsEstimated(sample);
            double? watts = estimated ? trend.InferredWatts : sample.Watts;
            plot.Add(sample, watts, estimated, actualSeconds);
            UpdateShell(watts, sample.Percent, estimated);
            NewAdvancedSample(sample);
            if (demo) { Render(sample, watts, estimated); RenderGraphActions(); }
        }

        bool IsEstimated(Sample sample)
        {
            return !sample.Watts.HasValue && trend.InferredWatts.HasValue;
        }

        void UpdateShell(double? watts, double? percent, bool estimated)
        {
            shellWatts = watts;
            int mode = preferences.BadgeMode == 4 ? (int)((long)(DateTimeOffset.UtcNow.UtcDateTime - new DateTime(1970, 1, 1)).TotalSeconds / 5 % 4) : preferences.BadgeMode;
            shellBadge = PowerBadge.Compact(watts);
            if (mode == 1) shellBadge = PowerBadge.Compact(watts.HasValue ? trend.AverageWatts : null);
            else if (mode == 2) shellBadge = percent.HasValue ? Math.Round(percent.Value).ToString("0") + "%" : "—";
            else if (mode == 3 && current != null && watts.HasValue)
            {
                var runtime = Forecast.ToDischargeTarget(current, trend.AverageWatts, current.CriticalLevel ?? 0);
                shellBadge = runtime.HasValue ? (runtime.Value.TotalMinutes < 100 ? Math.Round(runtime.Value.TotalMinutes).ToString("0") + "m" : runtime.Value.TotalHours.ToString("0.#") + "h") : "—";
            }
            if (tray != null) tray.Update(current ?? new Sample { Percent = percent }, watts, estimated, shellBadge);
            shell.Update(IsHandleCreated ? Handle : IntPtr.Zero, watts, percent, estimated, shellBadge);
            UpdateWindowIcon();
            string caption = demo ? "Ukázka  ·  " + shell.Title : shell.Title;
            if (Text != caption) Text = caption;
        }

        void UpdateWindowIcon()
        {
            string key = shell.OverlayAvailable ? "base" : shellBadge + ":" + PowerBadge.ColorFor(shellWatts).ToArgb();
            if (key == windowBadgeKey) return;
            Icon old = windowBadge;
            windowBadge = shell.OverlayAvailable ? null : PowerBadge.NumberIcon(shellWatts, 32, shellBadge);
            windowBadgeKey = key;
            Icon = windowBadge ?? shell.MainIcon;
            if (old != null) old.Dispose();
        }

        void RenderCurrent()
        {
            if (current == null || stale) return;
            bool estimated = IsEstimated(current);
            Render(current, estimated ? trend.InferredWatts : current.Watts, estimated);
        }

        void Render(Sample sample, double? watts, bool estimated)
        {
            bool charging = sample.Flow == Flow.Charging;
            bool discharging = sample.Flow == Flow.Discharging;
            Color accent = charging ? Green : discharging ? PowerBadge.Red : Blue;
            level.Text = Forecast.Percent(sample.Percent);
            bar.UpdateLevel(sample.Percent, accent);
            state.ForeColor = accent;
            state.Text = StateText(sample);

            power.Text = Forecast.Watts(watts);
            power.ForeColor = PowerBadge.ColorFor(watts);
            if (estimated) powerSource.Text = "Odhad ze změny energie";
            else if (!watts.HasValue) powerSource.Text = "Výkon není k dispozici";
            else if (trend.Settling) powerSource.Text = "Odhad se ustaluje";
            else if (trend.AverageWatts.HasValue) powerSource.Text = "Průměr pro odhad  " + Forecast.Watts(trend.AverageWatts);
            else powerSource.Text = "Okamžitý výkon baterie";
            TimeSpan? perPercent = Forecast.TimePerPoint(sample, trend.AverageWatts);
            perPoint.Text = charging || discharging
                ? (charging ? "+1 procentní bod  ·  " : "−1 procentní bod  ·  ") +
                    (perPercent.HasValue ? Forecast.Duration(perPercent.Value) : Forecast.Missing)
                : "";
            stored.Text = Forecast.Number(sample.Stored, "0.00", "Wh");
            full.Text = Forecast.Number(sample.Full, "0.00", "Wh");
            design.Text = Forecast.Number(sample.Design, "0.00", "Wh");
            health.Text = Forecast.Number(sample.Full.HasValue && sample.Design > 0
                ? sample.Full.Value * 100.0 / sample.Design.Value : (double?)null, "0.0", "%");

            windowsTime.Text = FormatRuntime(sample, discharging ? sample.WindowsRemaining : null);
            criticalLabel.Text = "DO KRITICKÉ HRANICE WINDOWS" + (sample.CriticalLevel.HasValue ? "  ·  " + sample.CriticalLevel.Value + " %" : "");
            criticalTime.Text = FormatCritical(sample);
            bool learned = false, missingBands = false;
            for (int i = 0; i < preferences.Thresholds.Count; i++)
            {
                Threshold rule = preferences.Thresholds[i];
                var prediction = Predict(sample, rule, preferences.ChargeLimit, trend, profile);
                DataGridViewRow row = targets.Rows[i];
                if (!Equals(row.Cells[1].Value, prediction.Remaining)) row.Cells[1].Value = prediction.Remaining;
                if (!Equals(row.Cells[2].Value, prediction.Clock)) row.Cells[2].Value = prediction.Clock;
                row.Cells[1].Style.ForeColor = ThemeColor(prediction.Remaining == Forecast.Missing ? Muted : Ink, darkApplied);
                learned |= prediction.Learned;
                missingBands |= prediction.MissingBands;
            }

            string note;
            if (sample.Flow == Flow.NoBattery) note = "Windows nehlásí přítomnou baterii.";
            else if (!sample.Detailed) note = "Podrobné údaje baterie nejsou dostupné. Zobrazuji základní stav z Windows.";
            else if (trend.Settling) note = "Výkon se výrazně změnil. Čekám na několik vzorků z nové zátěže.";
            else if (charging && learned && missingBands) note = "Pro část nabíjení používám uložená měření, pro zbývající pásma dnešní výkon.";
            else if (charging && learned) note = "Odhad vychází z dnešního výkonu a uloženého průběhu nabíjení.";
            else if (charging) note = "Odhad vychází z aktuálního výkonu. Nabíjení může ke konci zpomalit.";
            else if (discharging) note = "Hranice 0 % je teoretická. Kritická hranice a výdrž z Windows jsou uvedené zvlášť.";
            else note = preferences.ChargeLimit > 0
                ? "Zadaný limit nabíjení  " + preferences.ChargeLimit + " %"
                : "Při připojeném adaptéru může baterie zůstat bez toku energie.";
            footer.Text = (demo ? "Ukázková data" : "Aktualizováno  " + LocalClock(sample.At) + "  ·  Interval " + actualSeconds + " s") +
                Environment.NewLine + note;
        }

        string FormatCritical(Sample sample)
        {
            if (!sample.CriticalLevel.HasValue || sample.Flow != Flow.Discharging) return Forecast.Missing;
            if (sample.Percent <= sample.CriticalLevel.Value) return "Dosaženo";
            if (trend.Settling) return "Odhad se ustaluje";
            return FormatRuntime(sample, Forecast.ToDischargeTarget(sample, trend.AverageWatts, sample.CriticalLevel.Value));
        }

        static string FormatRuntime(Sample sample, TimeSpan? time)
        {
            if (!time.HasValue) return Forecast.Missing;
            string remaining, clock;
            Forecast.Timing(sample.At, time.Value, out remaining, out clock);
            return remaining + "   ·   " + clock;
        }

        static string LocalClock(DateTimeOffset time)
        {
            return time.ToLocalTime().ToString("HH:mm:ss", CultureInfo.InvariantCulture);
        }

        static string StateText(Sample sample)
        {
            string mode;
            switch (sample.Flow)
            {
                case Flow.Charging: mode = "Nabíjí se"; break;
                case Flow.Discharging: mode = "Vybíjí se"; break;
                case Flow.Paused: mode = sample.Percent >= 100 ? "Plně nabitá" : "Nenabíjí se"; break;
                case Flow.NoBattery: return "Baterie nezjištěna";
                default: mode = "Stav není dostupný"; break;
            }
            if (!sample.OnAc.HasValue) return mode;
            return mode + (sample.OnAc.Value ? "  ·  Adaptér připojen" : "  ·  Napájení z baterie");
        }

        internal sealed class TargetPrediction
        {
            public string Remaining = Forecast.Missing;
            public string Clock = Forecast.Missing;
            public bool Learned, MissingBands;
        }

        internal static TargetPrediction Predict(Sample sample, Threshold rule, int limit, Trend trend, ChargeProfile profile)
        {
            var result = new TargetPrediction();
            bool pausedOnAc = rule.Charge && sample.Flow == Flow.Paused && sample.OnAc != false;
            bool active = sample.Flow == (rule.Charge ? Flow.Charging : Flow.Discharging);
            if (!active && !pausedOnAc) return result;

            bool reached = rule.Charge ? sample.Percent >= rule.Percent : sample.Percent <= rule.Percent;
            if (reached)
            {
                result.Remaining = "Dosaženo";
                return result;
            }
            if (rule.Charge && limit > 0 && rule.Percent > limit)
            {
                result.Remaining = "Nad nastaveným limitem";
                return result;
            }
            if (pausedOnAc)
            {
                result.Remaining = "Nabíjení stojí";
                return result;
            }
            if (trend.Settling)
            {
                result.Remaining = "Odhad se ustaluje";
                return result;
            }

            TimeSpan? time;
            if (rule.Charge)
            {
                int learned, unknown;
                time = profile.Estimate(sample, trend.AverageWatts, rule.Percent, out learned, out unknown);
                result.Learned = learned > 0;
                result.MissingBands = unknown > 0;
            }
            else time = Forecast.ToDischargeTarget(sample, trend.AverageWatts, rule.Percent);

            if (!time.HasValue) result.Remaining = "Údaje chybí";
            else Forecast.Timing(sample.At, time.Value, out result.Remaining, out result.Clock);
            return result;
        }

        void RebuildThresholds()
        {
            syncingSettings = true;
            thresholdList.BeginUpdate();
            try
            {
                thresholdList.Items.Clear();
                targets.Rows.Clear();
                foreach (Threshold rule in preferences.Thresholds)
                {
                    thresholdList.Items.Add(rule, rule.Notify);
                    int index = targets.Rows.Add(rule + (rule.Percent == 0 && !rule.Charge ? " (teoreticky)" : ""),
                        Forecast.Missing, Forecast.Missing);
                    targets.Rows[index].Cells[0].Style.ForeColor = rule.Charge ? Green : PowerBadge.Red;
                }
                targets.ClearSelection();
            }
            finally
            {
                thresholdList.EndUpdate();
                syncingSettings = false;
            }
            removeThreshold.Enabled = false;
            RenderCurrent();
        }

        void OnSettingsChanged()
        {
            alerts.Reset();
            SavePreferences();
            RenderCurrent();
        }

        void SetGraphMinutes(int minutes)
        {
            preferences.GraphMinutes = minutes;
            plot.Minutes = minutes;
            SavePreferences();
            RenderGraphActions();
        }

        void RenderGraphActions()
        {
            graphStats.Text = plot.Statistics();
            exportGraph.Enabled = plot.HasReadings;
            for (int i = 0; i < rangeButtons.Length; i++)
            {
                bool selected = preferences.GraphMinutes == PowerPlot.Ranges[i];
                Button button = rangeButtons[i];
                button.BackColor = selected ? Color.FromArgb(224, 235, 252) : ThemeColor(SystemColors.Control, darkApplied);
                button.ForeColor = selected ? Ink : ThemeColor(Ink, darkApplied);
                button.Font = selected ? graphSelectedFont : graphNormalFont;
                button.AccessibleDescription = selected ? "Aktuálně zobrazený rozsah" : "";
            }
        }

        async void ExportGraph()
        {
            using (var dialog = new SaveFileDialog
            {
                Filter = "Tabulka CSV (*.csv)|*.csv", DefaultExt = "csv", AddExtension = true,
                FileName = "TokBaterie_" + DateTime.Now.ToString("yyyy-MM-dd_HHmm", CultureInfo.InvariantCulture) + ".csv"
            })
            {
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                try
                {
                    int count = await plot.ExportAsync(dialog.FileName);
                    if (closing) return;
                    MessageBox.Show(this, "Z grafu bylo uloženo " + count + " odečtů.", "Export CSV", MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
                catch (IOException) { ExportFailed(); }
                catch (UnauthorizedAccessException) { ExportFailed(); }
            }
        }

        void ExportFailed()
        {
            MessageBox.Show(this, "Soubor se nepodařilo uložit. Zkontroluj cestu a přístup ke složce.",
                "Export CSV", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }

        void SavePreferences(bool userInitiated = true)
        {
            if (file == null) return;
            if (file.LoadFailed && !userInitiated) return;
            savingFailed = !file.TrySave(preferences);
            if (!savingFailed) profileDirty = false;
            lastSave = DateTimeOffset.UtcNow;
            settingsStatus.Text = savingFailed ? "Nastavení se nepodařilo uložit." : "Nastavení uložené v tomto počítači.";
        }

        public void OpenTab(int tab)
        {
            if (closing) return;
            tabs.SelectedIndex = tab;
            if (!Visible) Show();
            if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
            Activate();
        }

        public void ExitApp()
        {
            exitRequested = true;
            Close();
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (tray != null && !exitRequested && e.CloseReason == CloseReason.UserClosing && preferences.CloseToTray)
            {
                e.Cancel = true;
                if (preferences.KeepTaskbarOnClose) WindowState = FormWindowState.Minimized;
                else Hide();
                return;
            }
            closing = true;
            timer.Stop();
            if (compact != null) compact.Close();
            if (history != null) history.Flush(true);
            if (!skipSave) { StoreWindow(); SavePreferences(false); }
            base.OnFormClosing(e);
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            timer.Dispose();
            if (tray != null) tray.Dispose();
            if (windowBadge != null) windowBadge.Dispose();
            shell.Dispose();
            graphNormalFont.Dispose();
            graphSelectedFont.Dispose();
            base.OnFormClosed(e);
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            if (shell != null) shell.Attach(Handle);
        }

        protected override void OnHandleDestroyed(EventArgs e)
        {
            if (shell != null) shell.Detach();
            base.OnHandleDestroyed(e);
        }

        protected override void WndProc(ref Message message)
        {
            if (shell != null)
            {
                if (message.Msg == ShellPresentation.TaskbarButtonCreated && message.Msg != 0)
                {
                    shell.SetTaskbarReady(message.HWnd);
                    UpdateWindowIcon();
                }
                else if (message.Msg == ShellPresentation.ThumbnailMessage)
                {
                    long size = message.LParam.ToInt64();
                    var maximum = new Size((int)((size >> 16) & 0xFFFF), (int)(size & 0xFFFF));
                    if (shell.SupplyThumbnail(message.HWnd, maximum, false)) return;
                    shell.UseDefaultThumbnail(message.HWnd);
                }
                else if (message.Msg == ShellPresentation.PreviewMessage)
                {
                    if (shell.SupplyThumbnail(message.HWnd, ClientSize, true)) return;
                }
                else if (message.Msg == 0x0218 && message.WParam.ToInt64() == 4 && !demo)
                {
                    suspended = true; sampleEpoch++; pollAgain = false;
                    MarkUnavailable("Měření pozastaveno při uspání.");
                }
                else if (message.Msg == 0x0218 && message.WParam.ToInt64() == 0x000A && !demo)
                {
                    RequestRead();
                }
                else if (message.Msg == 0x0218 && (message.WParam.ToInt64() == 0x0012 || message.WParam.ToInt64() == 7) && !demo)
                {
                    suspended = false; sampleEpoch++; trend.UpdateInterval(actualSeconds); windows.Reset(); profile.ResetObservation();
                    if (history != null) history.Reset(); ResetExtraAlerts(); RequestRead();
                }
            }
            base.WndProc(ref message);
        }

        public void SelectDemo(int tab, int scenario)
        {
            tabs.SelectedIndex = tab;
            demoStep = scenario;
            chargeLimitInput.Value = scenario == 2 ? 80 : 0;
            var at = DateTimeOffset.UtcNow;
            if (scenario == 3)
                UpdateSample(new Sample { At = at, Percent = 62, Flow = Flow.Discharging, OnAc = false,
                    CriticalLevel = 5, WindowsRemaining = TimeSpan.FromMinutes(56) });
            else if (scenario == 2)
                UpdateSample(new Sample { At = at, Percent = 80, Stored = 57.6, Full = 72, Design = 86,
                    Flow = Flow.Paused, OnAc = true, Watts = 0, Detailed = true, CriticalLevel = 5 });
            else if (scenario == 4)
                UpdateSample(new Sample { At = at, Percent = 99.96, Stored = 71.9712, Full = 72, Design = 86,
                    Flow = Flow.Charging, OnAc = true, Watts = 2, Detailed = true, CriticalLevel = 5 });
            else
                UpdateSample(new Sample
                {
                    At = at, Percent = 62.4, Stored = 44.928, Full = 72, Design = 86, CriticalLevel = 5,
                    Flow = scenario == 1 ? Flow.Charging : Flow.Discharging, Detailed = true,
                    OnAc = scenario == 1, Watts = scenario == 1 ? 47.8 : -26.4,
                    WindowsRemaining = scenario == 0 ? (TimeSpan?)TimeSpan.FromMinutes(108) : null
                });
        }

        void SeedPlot()
        {
            DateTimeOffset end = DateTimeOffset.UtcNow;
            for (int seconds = -1800; seconds < 0; seconds += 2)
            {
                int age = -seconds;
                double jitter = Math.Sin(age / 7.0) * 2 + Math.Sin(age / 17.0) * 3;
                double? watts;
                if (age > 1300) watts = -16 + jitter * 0.4;
                else if (age > 1260) watts = null;
                else if (age > 900) watts = 34 + jitter * 0.6 - (1260 - age) / 26.0;
                else if (age > 735) watts = 0;
                else if (age > 390) watts = -52 + jitter;
                else watts = -23 + jitter * 0.6;
                plot.Add(end.AddSeconds(seconds), watts, age > 70 && age < 110);
            }
        }

        internal Sample TestCurrent { get { return current; } }
        internal int TestInterval { get { return actualSeconds; } }
        internal string TestDisplayedLevel { get { return level.Text; } }
        internal void TestSetInterval(int seconds) { SetRefreshInterval(seconds); }
        internal void TestSetAdaptive(bool value) { SetAdaptive(value); }
        internal void TestFailOrResume(bool suspend)
        {
            var message = Message.Create(Handle, 0x0218, new IntPtr(suspend ? 4 : 0x12), IntPtr.Zero);
            WndProc(ref message);
        }
        public void SavePreview(string path)
        {
            Show();
            Application.DoEvents();
            using (var bitmap = new Bitmap(Width, Height))
            {
                DrawToBitmap(bitmap, new Rectangle(0, 0, bitmap.Width, bitmap.Height));
                bitmap.Save(path, System.Drawing.Imaging.ImageFormat.Png);
            }
            ExitApp();
        }

        public void SaveShellPreview(string path)
        {
            using (Bitmap bitmap = shell.CreatePreview(new Size(330, 190)))
                bitmap.Save(path, System.Drawing.Imaging.ImageFormat.Png);
            ExitApp();
        }

        sealed class LevelBar : Control
        {
            double? percent;
            Color accent;

            public void UpdateLevel(double? value, Color color)
            {
                if (percent == value && accent == color) return;
                percent = value; accent = color; Invalidate();
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                e.Graphics.Clear(Border);
                if (!percent.HasValue) return;
                using (var brush = new SolidBrush(accent))
                    e.Graphics.FillRectangle(brush, 0, 0, (float)(Width * percent.Value / 100), Height);
            }
        }
    }
}
