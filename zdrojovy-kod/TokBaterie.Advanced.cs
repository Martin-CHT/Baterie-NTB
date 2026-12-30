using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Win32;

namespace TokBaterie
{
    sealed partial class MonitorForm
    {
        readonly PowerWindow windows = new PowerWindow();
        EnergyHistory history;
        TextBox forecastDetails, archiveDetails, healthDetails, systemDetails, notificationLog;
        ArchivePlot archivePlot;
        ComboBox historyRange, historyMetric;
        Button archiveExport;
        EnergyRecord[] archiveRows = new EnergyRecord[0];
        readonly int[] archiveMinutes = { 360, 1440, 10080, 43200, 525600 };
        bool archiveBusy, systemBusy, sensorBusy;
        DateTimeOffset lastArchive, lastSystem;
        string sensorText = "Rozšířené údaje načti tlačítkem.";
        Form compact;
        Label compactValue, compactInfo;
        bool darkApplied;
        int actualSeconds = 2;
        bool foreground;
        DateTimeOffset nextUpdateCheck = DateTimeOffset.MinValue;
        bool checkingUpdate;
        Version notifiedUpdate;
        Label cadenceInfo, updateStatus;
        DateTimeOffset? excessiveSince, idleSince;
        readonly HashSet<string> extraArmed = new HashSet<string>();
        readonly Queue<string> messages = new Queue<string>();
        bool? previousAc;
        double? priorFull, previousHealth;
        DateTimeOffset? previousHealthAt;
        string fault;
        DateTimeOffset nextErrorLog;

        void InitAdvanced()
        {
            if (!demo) history = new EnergyHistory(historyRoot ?? Path.Combine(Diagnostics.Folder, "historie"));
            actualSeconds = preferences.RefreshSeconds;
            TopMost = preferences.AlwaysOnTop;
            if (preferences.WindowWidth >= MinimumSize.Width && preferences.WindowHeight >= MinimumSize.Height)
            {
                var wanted = new Rectangle(preferences.WindowX, preferences.WindowY, preferences.WindowWidth, preferences.WindowHeight);
                if (Screen.AllScreens.Any(s => Rectangle.Intersect(s.WorkingArea, wanted).Width >= 100 &&
                    Rectangle.Intersect(s.WorkingArea, wanted).Height >= 80))
                { StartPosition = FormStartPosition.Manual; Bounds = wanted; }
            }
            if (!demo) tabs.SelectedIndex = preferences.LastTab;
            if (preferences.FontPercent != 100) ApplyFontPreference(this, preferences.FontPercent / 100f);
            ApplyTheme();
            tabs.SelectedIndexChanged += delegate { RenderVisible(); ConfigureCadence(); };
            Resize += delegate { VisibilityChangedForSampling(); };
            VisibleChanged += delegate { VisibilityChangedForSampling(); };
        }
        void ApplyFontPreference(Control c, float factor)
        {
            // Fixed layout labels keep their dimensions; auto-ellipsis prevents overlap.
            if (c is Label || c is TextBox || c is Button || c is CheckBox || c is RadioButton || c is CheckedListBox)
                c.Font = new Font(c.Font.FontFamily, c.Font.Size * factor, c.Font.Style);
            var grid = c as DataGridView;
            if (grid != null)
            {
                grid.DefaultCellStyle.Font = new Font(grid.DefaultCellStyle.Font.FontFamily, grid.DefaultCellStyle.Font.Size * factor, grid.DefaultCellStyle.Font.Style);
                grid.RowTemplate.Height = (int)Math.Ceiling(grid.RowTemplate.Height * Math.Max(1f, factor));
                foreach (DataGridViewRow row in grid.Rows) row.Height = Math.Max(row.Height, grid.RowTemplate.Height);
            }
            foreach (Control child in c.Controls) ApplyFontPreference(child, factor);
        }
        void StoreWindow()
        {
            Rectangle b = WindowState == FormWindowState.Normal ? Bounds : RestoreBounds;
            preferences.WindowX = b.X; preferences.WindowY = b.Y;
            preferences.WindowWidth = b.Width; preferences.WindowHeight = b.Height; preferences.LastTab = tabs.SelectedIndex;
        }
        void VisibilityChangedForSampling()
        {
            if (!IsHandleCreated || closing) return;
            bool next = Visible && WindowState != FormWindowState.Minimized;
            bool restored = next && !foreground;
            foreground = next;
            ConfigureCadence();
            if (restored) { RenderVisible(); RequestRead(); }
        }
        void ConfigureCadence()
        {
            if (demo || closing) return;
            int seconds = Sampling.Cadence(preferences.RefreshSeconds, preferences.Adaptive, Visible,
                WindowState == FormWindowState.Minimized, compact != null, current == null ? Flow.Unknown : current.Flow,
                current == null ? null : current.OnAc, trend.Settling);
            if (cadenceInfo != null) cadenceInfo.Text = "Skutečný interval: " + seconds + " s";
            if (seconds == actualSeconds) return;
            actualSeconds = seconds; timer.Interval = seconds * 1000;
            trend.SetInterval(seconds);
        }
        void SetAdaptive(bool value)
        {
            preferences.Adaptive = value;
            ConfigureCadence(); SavePreferences(); RequestRead();
        }
        void NewAdvancedSample(Sample s)
        {
            windows.Add(s, actualSeconds);
            if (history != null && preferences.RecordHistory) history.Observe(s, actualSeconds);
            if (preferences.ExtraAlerts && !demo) ExtraAlerts(s);
            ConfigureCadence();
            UpdateCompact();
            if (Visible && WindowState != FormWindowState.Minimized) RenderVisible();
        }
        async void CheckUpdate(bool interactive)
        {
            if (demo || closing || checkingUpdate) return;
            checkingUpdate = true;
            nextUpdateCheck = DateTimeOffset.UtcNow.AddHours(12);
            if (updateStatus != null) updateStatus.Text = "Kontroluji verzi…";
            try
            {
                UpdateInfo info = await Task.Run(() => Updater.Check());
                if (closing) return;
                if (info.Version <= Updater.Current)
                {
                    if (updateStatus != null) updateStatus.Text = "Aktuální verze " + Updater.Current.ToString(3);
                    if (interactive) MessageBox.Show(this, "Používáš aktuální verzi.");
                    return;
                }
                if (updateStatus != null) updateStatus.Text = "Dostupná verze " + info.Version.ToString(3);
                if (!interactive)
                {
                    if (notifiedUpdate != info.Version)
                    {
                        notifiedUpdate = info.Version;
                        if (tray != null) tray.Message("Aktualizace Tok baterie", "Nová verze " + info.Version.ToString(3) + ". Otevři Nastavení → Aktualizace.");
                    }
                    return;
                }
                if (MessageBox.Show(this, "Je dostupná verze " + info.Version.ToString(3) +
                    ". Stáhnout, ověřit a nainstalovat? Aplikace se krátce restartuje.", "Aktualizace", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
                if (updateStatus != null) updateStatus.Text = "Stahuji a ověřuji balíček…";
                string folder = await Task.Run(() => Updater.Stage(info));
                if (closing) return;
                Updater.LaunchHelper(folder, info);
                ExitApp();
            }
            catch (Exception ex)
            {
                Diagnostics.LogAsync("Kontrola/instalace aktualizace: " + ex.Message);
                nextUpdateCheck = DateTimeOffset.UtcNow.AddHours(1);
                if (!closing)
                {
                    if (updateStatus != null) updateStatus.Text = "Aktualizaci nelze ověřit. Další pokus za hodinu.";
                    if (interactive) MessageBox.Show(this, "Aktualizace se nezdařila: " + ex.Message, "Tok baterie", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
            }
            finally { checkingUpdate = false; }
        }
        void RenderVisible()
        {
            if (closing || !Visible || WindowState == FormWindowState.Minimized) return;
            switch (tabs.SelectedIndex)
            {
                case 0: RenderCurrent(); break;
                case 1: RenderGraphActions(); RenderForecastDetails(); break;
                case 3: if ((DateTimeOffset.UtcNow - lastArchive).TotalSeconds >= 60) RefreshArchive(); break;
                case 4: RenderHealth(); break;
                case 5: if ((DateTimeOffset.UtcNow - lastSystem).TotalSeconds >= 15) RefreshSystem(); break;
                case 6: RenderEventLog(); break;
            }
        }
        void RenderForecastDetails()
        {
            if (current == null || forecastDetails == null) return;
            var s = current;
            string avg = string.Join("   |   ", new[] { 10, 60, 300, 900 }.Select(n =>
                (n < 60 ? n + " s" : n / 60 + " min") + ": " + Forecast.Watts(windows.Average(n))));
            string text = "Průměry (měření): " + avg + Environment.NewLine;
            if (s.Full > 0 && trend.AverageWatts.HasValue)
                text += "Tempo: " + Forecast.Number(trend.AverageWatts.Value / s.Full.Value * 100, "+0.0;−0.0;0.0", "%/h") + "   ";
            var rates = windows.Rates();
            if (s.Flow == Flow.Discharging && rates.Length >= 5 && s.Stored.HasValue && !trend.Settling)
            {
                double fast = rates[(rates.Length - 1) / 5], slow = rates[(rates.Length - 1) * 4 / 5];
                var optimistic = Forecast.ToDischargeTarget(s, -fast, s.CriticalLevel ?? 0);
                var realistic = Forecast.ToDischargeTarget(s, trend.AverageWatts, s.CriticalLevel ?? 0);
                var pessimistic = Forecast.ToDischargeTarget(s, -slow, s.CriticalLevel ?? 0);
                text += "Výdrž k rezervě: " + FormatScenario(optimistic) + " / " + FormatScenario(realistic) + " / " + FormatScenario(pessimistic);
                text += Environment.NewLine + "Scénáře: příznivý / běžný / nepříznivý; " + rates.Length + " vzorků (nikoli statistická jistota).";
            }
            else text += Environment.NewLine + "Spolehlivost: " + (trend.Settling ? "nízká – mění se zátěž" : rates.Length < 5 ? "málo vzorků" : "odhad ze současného průběhu");
            if (s.Full > 0 && s.Stored.HasValue && Forecast.Usable(trend.AverageWatts))
            {
                DateTime local = s.At.LocalDateTime; DateTime target = local.Date.AddHours(preferences.DesiredHour).AddMinutes(preferences.DesiredMinute);
                if (target <= local) target = target.AddDays(1);
                double result = s.Stored.Value + trend.AverageWatts.Value * (target - local).TotalHours;
                double max = s.Flow == Flow.Charging && preferences.ChargeLimit > 0 ? Math.Max(s.Stored.Value, s.Full.Value * preferences.ChargeLimit / 100) : s.Full.Value;
                text += Environment.NewLine + "V " + target.ToString("HH:mm") + " přibližně " + Forecast.Percent(Math.Max(0, Math.Min(max, result)) / s.Full.Value * 100) + " (při nezměněném výkonu).";
            }
            if (forecastDetails.Text != text) forecastDetails.Text = text;
        }
        static string FormatScenario(TimeSpan? t) { return t.HasValue ? Forecast.Duration(t.Value) : Forecast.Missing; }

        TabPage ArchivePage()
        {
            var page = new TabPage("Historie") { BackColor = Canvas, Padding = new Padding(10) };
            var box = Card(1, 4); box.RowStyles.Add(new RowStyle(SizeType.Absolute, 42)); box.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            box.RowStyles.Add(new RowStyle(SizeType.Absolute, 126)); box.RowStyles.Add(new RowStyle(SizeType.Absolute, 26));
            var top = new FlowLayoutPanel { Dock = DockStyle.Fill };
            historyRange = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 112 };
            historyRange.Items.AddRange(new object[] { "6 hodin", "24 hodin", "7 dní", "30 dní", "1 rok" }); historyRange.SelectedIndex = 1;
            historyMetric = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 148 };
            historyMetric.Items.AddRange(new object[] { "Průměrný výkon", "Nabití (%)", "Kapacita (Wh)", "Energie (Wh)" }); historyMetric.SelectedIndex = 0;
            var refresh = new Button { Text = "Obnovit", AutoSize = true }; refresh.Click += delegate { RefreshArchive(); };
            archiveExport = new Button { Text = "Export CSV", AutoSize = true, Enabled = false }; archiveExport.Click += delegate { ExportArchive(); };
            top.Controls.AddRange(new Control[] { historyRange, historyMetric, refresh, archiveExport });
            archivePlot = new ArchivePlot { Dock = DockStyle.Fill };
            archiveDetails = InfoBox();
            box.Controls.Add(top, 0, 0); box.Controls.Add(archivePlot, 0, 1); box.Controls.Add(archiveDetails, 0, 2);
            box.Controls.Add(LabelText("Minutové souhrny 30 dní · denní souhrny 1 rok · bez extrapolace výpadků", 9, Muted, false), 0, 3);
            page.Controls.Add(box);
            historyRange.SelectedIndexChanged += delegate { if (IsHandleCreated) RefreshArchive(); };
            historyMetric.SelectedIndexChanged += delegate { ShowArchive(); };
            return page;
        }
        async void RefreshArchive()
        {
            if (archiveBusy || archiveDetails == null || closing) return;
            lastArchive = DateTimeOffset.UtcNow;
            int range = historyRange.SelectedIndex;
            if (history == null) { archiveDetails.Text = "Historie je k dispozici při živém měření."; return; }
            archiveBusy = true; historyRange.Enabled = false;
            try
            {
                archiveRows = await history.ReadAsync(archiveMinutes[range]);
                if (!closing) ShowArchive();
            }
            catch (Exception ex) { if (!closing) archiveDetails.Text = "Historii nelze načíst: " + ex.Message; }
            finally { archiveBusy = false; if (!closing) historyRange.Enabled = true; }
        }
        void ShowArchive()
        {
            if (archivePlot == null) return;
            var all = new EnergyRecord(); foreach (var row in archiveRows) all.Add(row);
            archivePlot.Set(archiveRows, historyMetric.SelectedIndex, archiveMinutes[historyRange.SelectedIndex]);
            archiveExport.Enabled = archiveRows.Length > 0;
            var firstCapacity = archiveRows.FirstOrDefault(r => r.Full.HasValue); var lastCapacity = archiveRows.LastOrDefault(r => r.Full.HasValue);
            string capacityTrend = firstCapacity != null && lastCapacity != null ? "   |   Změna plné kapacity: " + Forecast.Number(lastCapacity.Full - firstCapacity.Full, "+0.00;−0.00;0.00", "Wh") : "";
            archiveDetails.Text = archiveRows.Length == 0 ? "Zatím nejsou zaznamenaná data." :
                "Nabito " + Forecast.Number(all.InWh, "0.00", "Wh") + "   |   Vyčerpáno " + Forecast.Number(all.OutWh, "0.00", "Wh") + Environment.NewLine +
                "Na baterii " + Forecast.Duration(TimeSpan.FromSeconds(all.DrainSeconds)) + "   |   Nabíjení " + Forecast.Duration(TimeSpan.FromSeconds(all.ChargeSeconds)) + Environment.NewLine +
                "Minimum / maximum: " + Forecast.Watts(all.Minimum) + " / " + Forecast.Watts(all.Maximum) +
                "   |   Průměr " + (all.MeasuredSeconds > 0 ? Forecast.Watts(all.Average) : "—") + Environment.NewLine +
                "Ekvivalentní cykly (odebrané Wh / aktuální plná kapacita): " + (all.Full > 0 ? (all.OutWh / all.Full.Value).ToString("0.00") : "—") +
                capacityTrend + Environment.NewLine + (history == null || history.Error == null ? "Pokrytí měřením: " + Forecast.Duration(TimeSpan.FromSeconds(all.MeasuredSeconds)) : "Zápis historie: " + history.Error);
        }
        async void ExportArchive()
        {
            using (var dialog = new SaveFileDialog { Filter = "CSV (*.csv)|*.csv", FileName = "TokBaterie-historie.csv" })
            {
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                string path = dialog.FileName; var snapshot = archiveRows.ToArray();
                try { await Task.Run(() => File.WriteAllLines(path, new[] { "UTC;Nabito Wh;Vyčerpáno Wh;Nabíjení s;Vybíjení s;Měřeno s;W*s;Min W;Max W;%;Plná Wh;Konstrukční Wh" }.Concat(snapshot.Select(x => x.Encode())))); }
                catch (Exception ex) { if (!closing) MessageBox.Show(this, ex.Message); }
            }
        }
        TabPage HealthPage()
        {
            var page = new TabPage("Baterie") { BackColor = Canvas, Padding = new Padding(10) };
            var box = Card(1, 3); box.RowStyles.Add(new RowStyle(SizeType.Absolute, 38)); box.RowStyles.Add(new RowStyle(SizeType.Percent, 100)); box.RowStyles.Add(new RowStyle(SizeType.Absolute, 28));
            var toolbar = new FlowLayoutPanel { Dock = DockStyle.Fill };
            var sensors = new Button { Text = "Načíst senzory", AutoSize = true }; sensors.Click += delegate { RefreshSensors(); };
            var report = new Button { Text = "Report Windows", AutoSize = true }; report.Click += delegate { BatteryReport(); };
            var graphs = new Button { Text = "Vývoj kapacity", AutoSize = true }; graphs.Click += delegate { historyMetric.SelectedIndex = 2; historyRange.SelectedIndex = 4; OpenTab(3); };
            toolbar.Controls.AddRange(new Control[] { sensors, report, graphs });
            healthDetails = InfoBox(); box.Controls.Add(toolbar, 0, 0); box.Controls.Add(healthDetails, 0, 1);
            box.Controls.Add(LabelText("Rozšířené údaje závisí na ovladači baterie. Pomlčka znamená nedostupný údaj.", 9, Muted, false), 0, 2);
            page.Controls.Add(box); return page;
        }
        void RenderHealth()
        {
            if (current == null || healthDetails == null) return;
            var s = current; double? ratio = s.Full.HasValue && s.Design > 0 ? s.Full / s.Design * 100 : null;
            healthDetails.Text = "Konstrukční kapacita: " + Forecast.Number(s.Design, "0.00", "Wh") + Environment.NewLine +
                "Maximální kapacita: " + Forecast.Number(s.Full, "0.00", "Wh") + Environment.NewLine +
                "Aktuální energie: " + Forecast.Number(s.Stored, "0.00", "Wh") + Environment.NewLine +
                "Kondice: " + Forecast.Number(ratio, "0.0", "%") + Environment.NewLine +
                "Rozdíl vůči konstrukční kapacitě: " + Forecast.Number(s.Design - s.Full, "0.00", "Wh") + Environment.NewLine +
                "Opotřebení: " + Forecast.Number(100 - ratio, "0.0", "%") + Environment.NewLine + Environment.NewLine + sensorText +
                Environment.NewLine + Environment.NewLine + "Přehled dlouhodobé degradace je v Historii; kapacita se může po kalibraci měnit oběma směry.";
        }
        async void RefreshSensors()
        {
            if (sensorBusy || demo) return;
            sensorBusy = true; sensorText = "Načítám rozšířené údaje…"; RenderHealth();
            double? w = current == null ? null : current.Watts;
            try { sensorText = await Task.Run(() => Diagnostics.BatteryDetails(w)); }
            catch (Exception ex) { sensorText = "Senzory nedostupné: " + ex.Message; }
            finally { sensorBusy = false; if (!closing) { sensorText += Environment.NewLine + "Senzory načteny: " + DateTime.Now.ToString("HH:mm:ss"); RenderHealth(); } }
        }
        async void BatteryReport()
        {
            if (demo) return;
            using (var d = new SaveFileDialog { Filter = "HTML (*.html)|*.html", FileName = "battery-report.html" })
            {
                if (d.ShowDialog(this) != DialogResult.OK) return;
                string path = d.FileName;
                try
                {
                    bool ok = await Task.Run(() => { using (Process p = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "powercfg.exe"),
                        "/batteryreport /output \"" + path + "\"") { UseShellExecute = false, CreateNoWindow = true }))
                    { return p.WaitForExit(20000) && p.ExitCode == 0 && File.Exists(path); } });
                    if (!closing && ok) Process.Start(path); else if (!closing) MessageBox.Show(this, "Report se nepodařilo vygenerovat.");
                }
                catch (Exception ex) { if (!closing) MessageBox.Show(this, ex.Message); }
            }
        }
        TabPage SystemPage()
        {
            var page = new TabPage("Systém") { BackColor = Canvas, Padding = new Padding(10) };
            var box = Card(1, 3); box.RowStyles.Add(new RowStyle(SizeType.Absolute, 38)); box.RowStyles.Add(new RowStyle(SizeType.Percent, 100)); box.RowStyles.Add(new RowStyle(SizeType.Absolute, 30));
            var refresh = new Button { Text = "Obnovit údaje", AutoSize = true, Anchor = AnchorStyles.Left }; refresh.Click += delegate { RefreshSystem(); };
            systemDetails = InfoBox(); systemDetails.Text = "Diagnostika se načítá pouze na této záložce.";
            box.Controls.Add(refresh, 0, 0); box.Controls.Add(systemDetails, 0, 1);
            box.Controls.Add(LabelText("Vytížení prostředků je vodítko, nikoli měření spotřeby jednotlivých procesů.", 9, Muted, false), 0, 2);
            page.Controls.Add(box); return page;
        }
        async void RefreshSystem()
        {
            if (systemBusy || closing || demo || systemDetails == null) return;
            systemBusy = true; lastSystem = DateTimeOffset.UtcNow;
            try
            {
                string result = await Task.Run(() => Diagnostics.SystemDetails());
                if (!closing) systemDetails.Text = result;
            }
            catch (Exception ex) { if (!closing) systemDetails.Text = "Diagnostika nedostupná: " + ex.Message; }
            finally { systemBusy = false; }
        }
        TabPage NotificationsPage()
        {
            var page = new TabPage("Upozornění") { BackColor = Canvas, Padding = new Padding(10) };
            var box = Card(1, 6);
            Rows(box, 36, 36, 36, 80, 28); box.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            var enabled = Toggle("Rozšířená upozornění", preferences.ExtraAlerts, v => { preferences.ExtraAlerts = v; ResetExtraAlerts(); SavePreferences(); });
            var thresholds = new FlowLayoutPanel { Dock = DockStyle.Fill };
            thresholds.Controls.AddRange(new Control[] { SmallLabel("Odběr nad"), Number(preferences.HighWatts, 1, 500, v => preferences.HighWatts = v), SmallLabel("W    Výdrž pod"),
                Number(preferences.LowMinutes, 1, 180, v => preferences.LowMinutes = v), SmallLabel("min") });
            var delay = new FlowLayoutPanel { Dock = DockStyle.Fill };
            delay.Controls.AddRange(new Control[] { SmallLabel("Prodleva (s)"), Number(preferences.AlertDelay, 5, 300, v => preferences.AlertDelay = v),
                Toggle("Zvuk", preferences.AlertSound, v => { preferences.AlertSound = v; SavePreferences(); }) });
            box.Controls.Add(enabled, 0, 0); box.Controls.Add(thresholds, 0, 1); box.Controls.Add(delay, 0, 2);
            var flags = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoScroll = true };
            flags.Controls.AddRange(new Control[] {
                Toggle("Odběr", preferences.AlertHigh, v => { preferences.AlertHigh = v; SavePreferences(); }),
                Toggle("Výdrž", preferences.AlertRuntime, v => { preferences.AlertRuntime = v; SavePreferences(); }),
                Toggle("Adaptér", preferences.AlertAC, v => { preferences.AlertAC = v; SavePreferences(); }),
                Toggle("Stojí nabíjení", preferences.AlertIdle, v => { preferences.AlertIdle = v; SavePreferences(); }),
                Toggle("Vybíjení na adaptéru", preferences.AlertACDrain, v => { preferences.AlertACDrain = v; SavePreferences(); }),
                Toggle("Kondice", preferences.AlertCapacity, v => { preferences.AlertCapacity = v; SavePreferences(); }),
                Toggle("Časový cíl", preferences.AlertDeadline, v => { preferences.AlertDeadline = v; SavePreferences(); })
            });
            box.Controls.Add(flags, 0, 3);
            box.Controls.Add(LabelText("Události od spuštění", 10, Ink, true), 0, 4);
            notificationLog = InfoBox(); box.Controls.Add(notificationLog, 0, 5); page.Controls.Add(box); return page;
        }
        void ResetExtraAlerts()
        {
            excessiveSince = idleSince = null; extraArmed.Clear(); previousAc = null;
            previousHealth = priorFull = null; previousHealthAt = null;
        }
        void ExtraAlerts(Sample s)
        {
            if (preferences.AlertAC && previousAc.HasValue && s.OnAc.HasValue && previousAc != s.OnAc)
                Notify("Napájení", s.OnAc.Value ? "Adaptér připojen." : "Adaptér odpojen.");
            previousAc = s.OnAc;
            TimedAlert("high", preferences.AlertHigh && s.Watts <= -preferences.HighWatts, s.At, ref excessiveSince, "Vysoký odběr: " + Forecast.Watts(s.Watts));
            TimedAlert("idle", preferences.AlertIdle && s.OnAc == true && s.Flow == Flow.Paused && s.Percent < (preferences.ChargeLimit > 0 ? preferences.ChargeLimit - 1 : 95),
                s.At, ref idleSince, "Adaptér je připojen, nabíjení stojí.");
            Once("acdrain", preferences.AlertACDrain && s.OnAc == true && s.Watts < -0.5, "Baterie se vybíjí i s adaptérem.");
            var t = Forecast.ToDischargeTarget(s, trend.AverageWatts, s.CriticalLevel ?? 0);
            Once("runtime", preferences.AlertRuntime && s.Flow == Flow.Discharging && t.HasValue && t.Value.TotalMinutes < preferences.LowMinutes, "Výdrž je pod " + preferences.LowMinutes + " min.");
            DateTime local = s.At.LocalDateTime; DateTime target = local.Date.AddHours(preferences.DesiredHour).AddMinutes(preferences.DesiredMinute);
            if (target <= local) target = target.AddDays(1);
            Once("deadline", preferences.AlertDeadline && s.Flow == Flow.Discharging && t.HasValue &&
                local + t.Value < target, "Odhadovaná výdrž nestačí do zadaného času " + target.ToString("HH:mm") + ".");
            if (preferences.AlertCapacity && s.Design > 0 && s.Full > 0)
            {
                double ratio = 100 * s.Full.Value / s.Design.Value;
                if (!previousHealth.HasValue || !previousHealthAt.HasValue)
                { previousHealth = ratio; previousHealthAt = s.At; }
                else if (s.At - previousHealthAt.Value >= TimeSpan.FromMinutes(10))
                {
                    if (previousHealth.Value - ratio >= preferences.AlertHealthDrop) Notify("Kondice", "Kapacita klesla o " + (previousHealth.Value - ratio).ToString("0.0") + " procentních bodů.");
                    previousHealth = ratio; previousHealthAt = s.At;
                }
                if (priorFull.HasValue && Math.Abs(priorFull.Value - s.Full.Value) > s.Design.Value * .08) Notify("Baterie", "Výrazná změna hlášené plné kapacity; ověř baterii.");
                priorFull = s.Full;
            }
        }
        void TimedAlert(string key, bool active, DateTimeOffset at, ref DateTimeOffset? start, string message)
        {
            if (!active) { start = null; extraArmed.Remove(key); return; }
            if (!start.HasValue) start = at;
            if (at - start.Value >= TimeSpan.FromSeconds(preferences.AlertDelay)) Once(key, true, message);
        }
        void Once(string key, bool active, string message)
        {
            if (!active) { extraArmed.Remove(key); return; }
            if (extraArmed.Add(key)) Notify("Tok baterie", message);
        }
        void Notify(string title, string message)
        {
            messages.Enqueue(DateTime.Now.ToString("HH:mm:ss") + "  " + message);
            while (messages.Count > 100) messages.Dequeue();
            if (tray != null) tray.Message(title, message);
            if (preferences.AlertSound) System.Media.SystemSounds.Asterisk.Play();
            if (tabs.SelectedIndex == 6) RenderEventLog();
        }
        void RenderEventLog()
        {
            if (notificationLog != null) notificationLog.Text = messages.Count == 0 ? "Zatím žádné události." : string.Join(Environment.NewLine, messages.Reverse());
        }
        static TextBox InfoBox()
        {
            return new TextBox { Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical,
                BorderStyle = BorderStyle.None, BackColor = Color.White, ForeColor = Ink, Font = new Font("Segoe UI", 10f) };
        }
        static Label SmallLabel(string text) { return new Label { Text = text, AutoSize = true, Margin = new Padding(2, 8, 2, 0) }; }
        CheckBox Toggle(string text, bool initial, Action<bool> apply)
        {
            var c = new CheckBox { Text = text, Checked = initial, AutoSize = true, Margin = new Padding(4, 6, 8, 0) };
            c.CheckedChanged += delegate { if (!syncingSettings) apply(c.Checked); }; return c;
        }
        NumericUpDown Number(int initial, int min, int max, Action<int> apply)
        {
            var n = new NumericUpDown { Minimum = min, Maximum = max, Value = initial, Width = 60 };
            n.ValueChanged += delegate { if (!syncingSettings) { apply((int)n.Value); SavePreferences(); } }; return n;
        }
        ComboBox Choice(string[] choices, int index, Action<int> apply)
        {
            var c = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 145 };
            c.Items.AddRange(choices.Cast<object>().ToArray()); c.SelectedIndex = index;
            c.SelectedIndexChanged += delegate { if (!syncingSettings) { apply(c.SelectedIndex); SavePreferences(); } }; return c;
        }
        Control AdvancedSettings()
        {
            var box = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoScroll = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Padding = new Padding(6) };
            
            box.Controls.Add(Toggle("Ukládat historii pouze místně", preferences.RecordHistory, v => { preferences.RecordHistory = v; if (history != null) { history.Reset(); if (!v) history.Flush(false); } SavePreferences(); }));
            box.Controls.Add(Toggle("Okno vždy nahoře", preferences.AlwaysOnTop, v => { preferences.AlwaysOnTop = v; TopMost = v; SavePreferences(); }));
            box.Controls.Add(SmallLabel("Barevný motiv"));
            box.Controls.Add(Choice(new[] { "Podle Windows", "Světlý", "Tmavý" }, preferences.AutomaticTheme ? 0 : preferences.DarkTheme ? 2 : 1,
                n => { preferences.AutomaticTheme = n == 0; preferences.DarkTheme = n == 2; ApplyTheme(); }));
            var fontRow = new FlowLayoutPanel { AutoSize = true };
            fontRow.Controls.AddRange(new Control[] { SmallLabel("Velikost textu (%) po restartu"), Number(preferences.FontPercent, 85, 125, n => preferences.FontPercent = n) });
            box.Controls.Add(fontRow);
            box.Controls.Add(SmallLabel("Zobrazení ikony"));
            box.Controls.Add(Choice(new[] { "Okamžitý výkon", "Průměrný výkon", "Nabití %", "Výdrž v minutách", "Střídat údaje" }, preferences.BadgeMode, n => { preferences.BadgeMode = n; if (current != null) UpdateShell(current.Watts, current.Percent, false); }));
            var opacity = new FlowLayoutPanel { AutoSize = true };
            opacity.Controls.AddRange(new Control[] { SmallLabel("Průhlednost kompaktního okna (%)"), Number(preferences.CompactOpacity, 50, 100, n => { preferences.CompactOpacity = n; if (compact != null) compact.Opacity = n / 100.0; }) });
            box.Controls.Add(opacity);
            var desired = new FlowLayoutPanel { AutoSize = true };
            desired.Controls.AddRange(new Control[] { SmallLabel("Odhad energie v čase"), Number(preferences.DesiredHour, 0, 23, v => preferences.DesiredHour = v),
                SmallLabel(":"), Number(preferences.DesiredMinute, 0, 59, v => preferences.DesiredMinute = v) }); box.Controls.Add(desired);
            bool start = false; try { if (!demo) start = Diagnostics.AutoStart; } catch { }
            var auto = Toggle("Spouštět s Windows minimalizovaně", start, v => { if (!demo) try { Diagnostics.SetAutoStart(v); } catch (Exception ex) { MessageBox.Show(this, ex.Message); } });
            box.Controls.Add(auto);
            var compactButton = new Button { Text = "Kompaktní okno", AutoSize = true }; compactButton.Click += delegate { OpenCompact(); }; box.Controls.Add(compactButton);
            var settingsExport = new Button { Text = "Export nastavení", AutoSize = true }; settingsExport.Click += delegate { ExportPreferences(); }; box.Controls.Add(settingsExport);
            var settingsImport = new Button { Text = "Import nastavení (po restartu)", AutoSize = true }; settingsImport.Click += delegate { ImportPreferences(); }; box.Controls.Add(settingsImport);
            var github = new Button { Text = "Otevřít GitHub", AutoSize = true }; github.Click += delegate { Process.Start("https://github.com/Martin-CHT/Baterie-NTB"); }; box.Controls.Add(github);
            var logButton = new Button { Text = "Otevřít složku dat a diagnostiky", AutoSize = true }; logButton.Click += delegate { Directory.CreateDirectory(Diagnostics.Folder); Process.Start(Diagnostics.Folder); }; box.Controls.Add(logButton);
            return box;
        }
        Control UpdateSettings()
        {
            var pane = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, Padding = new Padding(12), AutoScroll = true };
            pane.Controls.Add(SmallLabel("Nainstalovaná verze: " + Updater.Current.ToString(3)));
            pane.Controls.Add(Toggle("Automaticky zjišťovat novou verzi (2× denně)", preferences.AutoUpdateCheck,
                v => { preferences.AutoUpdateCheck = v; SavePreferences(); if (v) { nextUpdateCheck = DateTimeOffset.MinValue; CheckUpdate(false); } }));
            var update = new Button { Text = "Zkontrolovat a nainstalovat aktualizaci", AutoSize = true };
            update.Click += delegate { CheckUpdate(true); };
            pane.Controls.Add(update);
            updateStatus = new Label { Text = "Zatím neověřeno.", AutoSize = true, MaximumSize = new Size(480, 0), Margin = new Padding(3, 10, 3, 0) };
            pane.Controls.Add(updateStatus);
            pane.Controls.Add(SmallLabel("Instalace jen po potvrzení. Balíček se kontroluje pomocí SHA-256."));
            return pane;
        }

        void ExportPreferences()
        {
            using (var d = new SaveFileDialog { Filter = "XML (*.xml)|*.xml", FileName = "TokBaterie-nastaveni.xml" })
                if (d.ShowDialog(this) == DialogResult.OK && !new PreferencesFile(d.FileName).TrySave(preferences)) MessageBox.Show(this, "Nastavení se nepodařilo uložit.");
        }
        void ImportPreferences()
        {
            if (file == null) return;
            using (var d = new OpenFileDialog { Filter = "XML (*.xml)|*.xml" })
            {
                if (d.ShowDialog(this) != DialogResult.OK) return;
                var src = new PreferencesFile(d.FileName); Preferences loaded = src.Load();
                if (!File.Exists(d.FileName) || src.LoadFailed || !file.TrySave(loaded)) { MessageBox.Show(this, "Nastavení se nepodařilo importovat."); return; }
                profileDirty = savingFailed = false; ExitAppWithoutSave();
            }
        }
        bool skipSave;
        void ExitAppWithoutSave() { skipSave = true; ExitApp(); }
        public void OpenCompact()
        {
            if (compact != null) { compact.Activate(); return; }
            compact = new Form { Text = "Tok baterie · mini", StartPosition = FormStartPosition.CenterScreen, FormBorderStyle = FormBorderStyle.FixedToolWindow,
                ShowInTaskbar = false, TopMost = true, ClientSize = new Size(310, 120), Opacity = preferences.CompactOpacity / 100.0, BackColor = darkApplied ? Color.FromArgb(30, 36, 47) : Color.White };
            compactValue = new Label { Dock = DockStyle.Top, Height = 50, Font = new Font("Segoe UI", 21, FontStyle.Bold), TextAlign = ContentAlignment.MiddleCenter };
            compactInfo = new Label { Dock = DockStyle.Fill, ForeColor = darkApplied ? Color.WhiteSmoke : Ink, Font = new Font("Segoe UI", 10), TextAlign = ContentAlignment.MiddleCenter };
            compact.Controls.Add(compactInfo); compact.Controls.Add(compactValue);
            compact.FormClosed += delegate { compact = null; compactValue = compactInfo = null; ConfigureCadence(); };
            UpdateCompact(); compact.Show(); ConfigureCadence(); RequestRead();
        }
        void UpdateCompact()
        {
            if (compact == null) return;
            if (current == null) { compactValue.Text = "—"; compactInfo.Text = "Čekám na údaje"; return; }
            double? w = IsEstimated(current) ? trend.InferredWatts : current.Watts;
            compactValue.Text = Forecast.Percent(current.Percent) + "   " + Forecast.Watts(w); compactValue.ForeColor = PowerBadge.ColorFor(w);
            var a = preferences.Thresholds.Where(r => r.Charge == (current.Flow == Flow.Charging || (current.Flow == Flow.Paused && current.OnAc == true))).Where(r => r.Standard)
                .Select(r => r.Percent + " %: " + Predict(current, r, preferences.ChargeLimit, trend, profile).Remaining);
            compactInfo.Text = string.Join(Environment.NewLine, a);
        }
        void ApplyTheme()
        {
            bool dark = preferences.DarkTheme;
            if (preferences.AutomaticTheme) try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
                    dark = key != null && Convert.ToInt32(key.GetValue("AppsUseLightTheme", 1)) == 0;
            } catch { }
            if (darkApplied == dark) return;
            darkApplied = dark;
            ThemeControl(this, dark);
            Invalidate(true);
        }
        static Color ThemeColor(Color c, bool dark)
        {
            Color bg = Color.FromArgb(27, 33, 43), card = Color.FromArgb(37, 45, 59), text = Color.FromArgb(231, 236, 244), muted = Color.FromArgb(170, 184, 203);
            if (dark)
            {
                if (c == Canvas || c == SystemColors.Control) return bg;
                if (c == Color.White || c == SystemColors.Window) return card;
                if (c == Ink || c == SystemColors.ControlText || c == Color.Black || c == SystemColors.WindowText) return text;
                if (c == Muted) return muted;
            }
            else
            {
                if (c == bg) return Canvas; if (c == card) return Color.White; if (c == text) return Ink; if (c == muted) return Muted;
            }
            return c;
        }
        static void ThemeControl(Control c, bool dark)
        {
            c.BackColor = ThemeColor(c.BackColor, dark); c.ForeColor = ThemeColor(c.ForeColor, dark);
            var grid = c as DataGridView;
            if (grid != null)
            {
                grid.BackgroundColor = ThemeColor(grid.BackgroundColor, dark);
                grid.DefaultCellStyle.BackColor = ThemeColor(grid.DefaultCellStyle.BackColor, dark);
                grid.DefaultCellStyle.ForeColor = ThemeColor(grid.DefaultCellStyle.ForeColor, dark);
                grid.ColumnHeadersDefaultCellStyle.BackColor = ThemeColor(grid.ColumnHeadersDefaultCellStyle.BackColor, dark);
                grid.ColumnHeadersDefaultCellStyle.ForeColor = ThemeColor(grid.ColumnHeadersDefaultCellStyle.ForeColor, dark);
            }
            foreach (Control child in c.Controls) ThemeControl(child, dark);
        }
    }

    sealed class ArchivePlot : Control
    {
        EnergyRecord[] rows = new EnergyRecord[0];
        int metric, minutes;
        public ArchivePlot() { DoubleBuffered = true; BackColor = Color.White; ForeColor = MonitorForm.Ink; }
        public void Set(EnergyRecord[] values, int index, int range) { rows = values; metric = index; minutes = range; Invalidate(); }
        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            var area = new Rectangle(48, 16, Width - 62, Height - 44); if (area.Width < 20 || area.Height < 20) return;
            if (rows.Length == 0) { e.Graphics.DrawString("Čekám na historii", Font, SystemBrushes.GrayText, 18, 18); return; }
            var end = DateTime.UtcNow; var start = end.AddMinutes(-minutes);
            // Bucket to pixel columns, preserving gaps and measured extremes.
            var grouped = rows.GroupBy(r => Math.Max(0, Math.Min(area.Width - 1, (int)((r.At - start).TotalMinutes / minutes * area.Width))));
            var values = new List<Tuple<int, double>>();
            foreach (var g in grouped)
            {
                double? value = null;
                if (metric == 0) { double sec = g.Sum(r => r.MeasuredSeconds); if (sec > 0) value = g.Sum(r => r.WeightedWatts) / sec; }
                else if (metric == 1) { var last = g.LastOrDefault(r => r.Percent.HasValue); if (last != null) value = last.Percent; }
                else if (metric == 2) { var last = g.LastOrDefault(r => r.Full.HasValue); if (last != null) value = last.Full; }
                else value = g.Sum(r => r.InWh - r.OutWh);
                if (value.HasValue) values.Add(Tuple.Create(g.Key, value.Value));
            }
            if (values.Count == 0) return;
            double lo = Math.Min(0, values.Min(v => v.Item2)), hi = Math.Max(metric == 1 ? 100 : 0, values.Max(v => v.Item2)); if (hi == lo) hi++;
            Func<double, float> y = v => area.Bottom - (float)((v - lo) / (hi - lo) * area.Height);
            using (var ink = new SolidBrush(ForeColor))
            using (var grid = new Pen(Color.Gray))
            {
                for (int i = 0; i <= 4; i++)
                { double v = lo + (hi - lo) * i / 4; float yy = y(v); e.Graphics.DrawLine(grid, area.Left, yy, area.Right, yy); e.Graphics.DrawString(v.ToString("0.#"), Font, ink, 0, yy - 8); }
                foreach (var point in values)
                {
                    float xx = area.Left + point.Item1;
                    using (var pen = new Pen(point.Item2 < 0 ? PowerBadge.Red : PowerBadge.Green, Math.Max(1, Math.Min(4, area.Width / (float)Math.Max(1, values.Count)))))
                        e.Graphics.DrawLine(pen, xx, y(0), xx, y(point.Item2));
                }
                e.Graphics.DrawString(start.ToLocalTime().ToString("d.M. HH:mm"), Font, ink, area.Left, area.Bottom + 8);
                e.Graphics.DrawString("Teď", Font, ink, area.Right - 28, area.Bottom + 8);
            }
        }
    }
}
