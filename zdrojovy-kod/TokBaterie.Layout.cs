using System;
using System.Drawing;
using System.Windows.Forms;

namespace TokBaterie
{
    sealed partial class MonitorForm
    {
        readonly Font graphNormalFont = new Font("Segoe UI", 9.5f);
        readonly Font graphSelectedFont = new Font("Segoe UI", 9.5f, FontStyle.Bold);

        void BuildLayout()
        {
            var root = Grid(1, 3);
            root.Padding = new Padding(20, 12, 20, 12);
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 59));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 55));
            Controls.Add(root);

            var header = Grid(2, 1);
            Columns(header, 72, 28);
            header.Controls.Add(LabelText(Text, 24, Ink, true), 0, 0);
            if (demo)
            {
                var next = new Button { Anchor = AnchorStyles.Right, Width = 148, Height = 34, Text = "Změnit stav" };
                next.Click += delegate { SelectDemo(tabs.SelectedIndex, (demoStep + 1) % DemoScenarios); };
                header.Controls.Add(next, 1, 0);
            }
            root.Controls.Add(header, 0, 0);

            tabs.Dock = DockStyle.Fill;
            tabs.Margin = Padding.Empty;
            tabs.TabPages.Add(Overview());
            tabs.TabPages.Add(Graph());
            tabs.TabPages.Add(Settings());
            tabs.TabPages.Add(ArchivePage());
            tabs.TabPages.Add(HealthPage());
            tabs.TabPages.Add(SystemPage());
            tabs.TabPages.Add(NotificationsPage());
            root.Controls.Add(tabs, 0, 1);

            footer = LabelText("Načítám údaje z Windows…", 9.5f, Muted, false);
            footer.Margin = new Padding(0, 5, 0, 0);
            root.Controls.Add(footer, 0, 2);
        }

        TabPage Overview()
        {
            var page = new TabPage("Přehled") { BackColor = Canvas, Padding = new Padding(10) };
            var overview = Grid(1, 4);
            overview.RowStyles.Add(new RowStyle(SizeType.Absolute, 153));
            overview.RowStyles.Add(new RowStyle(SizeType.Absolute, 81));
            overview.RowStyles.Add(new RowStyle(SizeType.Absolute, 73));
            overview.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            page.Controls.Add(overview);

            var summary = Card(2, 4);
            Columns(summary, 55, 45);
            Rows(summary, 21, 56, 25, 23);
            summary.Controls.Add(LabelText("NABITÍ BATERIE", 9, Muted, true), 0, 0);
            summary.Controls.Add(LabelText("VÝKON BATERIE", 9, Muted, true), 1, 0);
            level = LabelText(Forecast.Missing, 30, Ink, true);
            power = LabelText(Forecast.Missing, 30, Ink, true);
            level.AccessibleName = "Aktuální nabití baterie";
            power.AccessibleName = "Výkon na baterii ve wattech";
            summary.Controls.Add(level, 0, 1);
            summary.Controls.Add(power, 1, 1);
            state = LabelText("Načítám údaje", 10.5f, Blue, true);
            summary.Controls.Add(state, 0, 2);
            powerSource = LabelText("", 9.5f, Muted, false);
            summary.Controls.Add(powerSource, 1, 2);
            bar.Dock = DockStyle.Fill;
            bar.Margin = new Padding(0, 4, 24, 4);
            summary.Controls.Add(bar, 0, 3);
            perPoint = LabelText("", 10, Ink, true);
            summary.Controls.Add(perPoint, 1, 3);
            overview.Controls.Add(summary, 0, 0);

            var capacities = Card(4, 2);
            Columns(capacities, 25, 25, 25, 25);
            Rows(capacities, 23, 34);
            stored = Metric(capacities, "ENERGIE V BATERII", 0);
            full = Metric(capacities, "PŘI PLNÉM NABITÍ", 1);
            design = Metric(capacities, "KAPACITA Z VÝROBY", 2);
            health = Metric(capacities, "KONDICE BATERIE", 3);
            stored.AccessibleName = "Zbývající energie v baterii";
            full.AccessibleName = "Současná kapacita při plném nabití";
            design.AccessibleName = "Konstrukční kapacita nové baterie";
            health.AccessibleName = "Poměr současné plné kapacity a kapacity z výroby";
            overview.Controls.Add(capacities, 0, 1);

            var windows = Card(2, 2);
            Columns(windows, 50, 50);
            Rows(windows, 22, 30);
            windows.Controls.Add(LabelText("VÝDRŽ DLE WINDOWS", 9, Muted, true), 0, 0);
            criticalLabel = LabelText("DO KRITICKÉ HRANICE WINDOWS", 9, Muted, true);
            windows.Controls.Add(criticalLabel, 1, 0);
            windowsTime = LabelText(Forecast.Missing, 13, Ink, true);
            criticalTime = LabelText(Forecast.Missing, 13, Ink, true);
            windows.Controls.Add(windowsTime, 0, 1);
            windows.Controls.Add(criticalTime, 1, 1);
            overview.Controls.Add(windows, 0, 2);

            var forecast = Card(1, 2);
            forecast.Margin = Padding.Empty;
            forecast.RowStyles.Add(new RowStyle(SizeType.Absolute, 30));
            forecast.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            forecast.Controls.Add(LabelText("Odhad dosažení hranic", 13, Ink, true), 0, 0);
            targets = TargetGrid();
            forecast.Controls.Add(targets, 0, 1);
            overview.Controls.Add(forecast, 0, 3);
            return page;
        }

        DataGridView TargetGrid()
        {
            var grid = new DataGridView
            {
                Dock = DockStyle.Fill, Margin = Padding.Empty, BackgroundColor = Color.White,
                BorderStyle = BorderStyle.None, GridColor = Border, RowHeadersVisible = false,
                ReadOnly = true, AllowUserToAddRows = false, AllowUserToDeleteRows = false,
                AllowUserToResizeRows = false, AllowUserToOrderColumns = false, MultiSelect = false,
                AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill, ScrollBars = ScrollBars.Vertical,
                ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing,
                ColumnHeadersHeight = 24, EnableHeadersVisualStyles = false,
                SelectionMode = DataGridViewSelectionMode.FullRowSelect,
                AccessibleName = "Hranice nabití a časy dosažení"
            };
            grid.ColumnHeadersDefaultCellStyle = new DataGridViewCellStyle
            {
                Font = new Font("Segoe UI", 9, FontStyle.Bold), ForeColor = Muted, BackColor = Color.White,
                SelectionForeColor = Muted, SelectionBackColor = Color.White
            };
            grid.DefaultCellStyle = new DataGridViewCellStyle
            {
                Font = new Font("Segoe UI", 10), ForeColor = Ink, BackColor = Color.White,
                SelectionForeColor = Ink, SelectionBackColor = Color.FromArgb(229, 239, 251),
                Padding = new Padding(1, 0, 0, 0)
            };
            grid.RowTemplate.Height = 27;
            grid.Columns.Add(Column("HRANICE", 41));
            grid.Columns.Add(Column("ZA JAK DLOUHO", 34));
            grid.Columns.Add(Column("V KOLIK HODIN", 25));
            return grid;
        }

        static DataGridViewTextBoxColumn Column(string text, float fillWeight)
        {
            return new DataGridViewTextBoxColumn { HeaderText = text, FillWeight = fillWeight, SortMode = DataGridViewColumnSortMode.NotSortable };
        }

        TabPage Graph()
        {
            var page = new TabPage("Graf výkonu") { BackColor = Canvas, Padding = new Padding(10) };
            var content = Card(1, 6);
            content.Margin = Padding.Empty;
            content.RowStyles.Add(new RowStyle(SizeType.Absolute, 42));
            content.RowStyles.Add(new RowStyle(SizeType.Absolute, 34));
            content.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            content.RowStyles.Add(new RowStyle(SizeType.Absolute, 29));
            content.RowStyles.Add(new RowStyle(SizeType.Absolute, 30));
            content.RowStyles.Add(new RowStyle(SizeType.Absolute, 96));
            var heading = Grid(2, 1);
            Columns(heading, 74, 26);
            heading.Controls.Add(LabelText("Historie výkonu baterie", 15, Ink, true), 0, 0);
            exportGraph = new Button { Text = "Export CSV", Anchor = AnchorStyles.Right, Width = 108, Height = 31 };
            exportGraph.Click += delegate { ExportGraph(); };
            heading.Controls.Add(exportGraph, 1, 0);
            content.Controls.Add(heading, 0, 0);
            var rangeRow = new FlowLayoutPanel { Dock = DockStyle.Fill, Margin = Padding.Empty, WrapContents = false };
            rangeButtons = new Button[PowerPlot.Ranges.Length];
            for (int i = 0; i < rangeButtons.Length; i++)
            {
                int minutes = PowerPlot.Ranges[i];
                var button = new Button
                {
                    Text = minutes < 60 ? minutes + " min" : minutes / 60 + " h",
                    Width = 80, Height = 28, Margin = new Padding(0, 0, 7, 0), UseVisualStyleBackColor = false
                };
                button.Click += delegate { SetGraphMinutes(minutes); };
                rangeButtons[i] = button;
                rangeRow.Controls.Add(button);
            }
            content.Controls.Add(rangeRow, 0, 1);
            plot.Dock = DockStyle.Fill;
            plot.Margin = Padding.Empty;
            content.Controls.Add(plot, 0, 2);
            var legend = Grid(4, 1);
            Columns(legend, 24, 24, 24, 28);
            legend.Controls.Add(LabelText("↑  Nabíjení", 10, Green, true), 0, 0);
            legend.Controls.Add(LabelText("↓  Vybíjení", 10, PowerBadge.Red, true), 1, 0);
            legend.Controls.Add(LabelText("0 W  Bez toku", 10, Blue, true), 2, 0);
            legend.Controls.Add(LabelText("Čárkovaně  ·  odhad", 10, Muted, false), 3, 0);
            content.Controls.Add(legend, 0, 3);
            graphStats = LabelText("", 9.5f, Muted, false);
            content.Controls.Add(graphStats, 0, 4);
            forecastDetails = InfoBox(); content.Controls.Add(forecastDetails, 0, 5);
            page.Controls.Add(content);
            return page;
        }

        TabPage Settings()
        {
            var page = new TabPage("Nastavení") { BackColor = Canvas, Padding = new Padding(10) };
            var layout = Card(1, 10);
            layout.Margin = Padding.Empty;
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 36));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 36));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 30));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 33));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 33));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 29));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 41));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 34));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 32));
            var sections = new TabControl { Dock = DockStyle.Fill };
            var general = new TabPage("Hranice a měření"); general.Controls.Add(layout);
            var advanced = new TabPage("Vzhled a provoz"); advanced.Controls.Add(AdvancedSettings());
            var updates = new TabPage("Aktualizace"); updates.Controls.Add(UpdateSettings());
            sections.TabPages.Add(general); sections.TabPages.Add(advanced); sections.TabPages.Add(updates); page.Controls.Add(sections);
            layout.Controls.Add(LabelText("Nabíjení a upozornění", 15, Ink, true), 0, 0);

            var limitRow = Grid(4, 1);
            limitRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 177));
            limitRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 95));
            limitRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 178));
            limitRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 95));
            limitRow.Controls.Add(LabelText("Limit nabíjení (%)", 10, Ink, true), 0, 0);
            chargeLimitInput = new NumericUpDown
            {
                AccessibleName = "Limit nabíjení notebooku v procentech",
                Minimum = 0, Maximum = 100, Value = preferences.ChargeLimit, Anchor = AnchorStyles.Left, Width = 74
            };
            chargeLimitInput.ValueChanged += delegate { preferences.ChargeLimit = (int)chargeLimitInput.Value; OnSettingsChanged(); };
            limitRow.Controls.Add(chargeLimitInput, 1, 0);
            limitRow.Controls.Add(LabelText("Aktualizace (s)", 10, Ink, true), 2, 0);
            var refresh = new NumericUpDown
            {
                AccessibleName = "Interval aktualizace v sekundách", Minimum = 1, Maximum = 30,
                Value = preferences.RefreshSeconds, Anchor = AnchorStyles.Left, Width = 74
            };
            refresh.ValueChanged += delegate { SetRefreshInterval((int)refresh.Value); };
            limitRow.Controls.Add(refresh, 3, 0);
            layout.Controls.Add(limitRow, 0, 1);
            layout.Controls.Add(LabelText("Zadej limit z BIOSu nebo Dell aplikace. Hodnota 0 znamená, že limit neznáš nebo ho nepoužíváš.", 9.5f, Muted, false), 0, 2);
            var closeActions = new FlowLayoutPanel { Dock = DockStyle.Fill, Margin = Padding.Empty, WrapContents = false };
            var closeLabel = LabelText("Při zavření", 10, Ink, true);
            closeLabel.Dock = DockStyle.None;
            closeLabel.Width = 105;
            closeLabel.Height = 30;
            closeActions.Controls.Add(closeLabel);
            string[] actions = { "Minimalizovat", "Skrýt k hodinám", "Ukončit" };
            int currentAction = !preferences.CloseToTray ? 2 : preferences.KeepTaskbarOnClose ? 0 : 1;
            for (int i = 0; i < actions.Length; i++)
            {
                int action = i;
                var choice = new RadioButton
                {
                    Text = actions[i], Checked = currentAction == i,
                    Width = i == 2 ? 106 : 168, Height = 30, Margin = new Padding(0, 0, 7, 0)
                };
                choice.CheckedChanged += delegate
                {
                    if (!choice.Checked) return;
                    preferences.CloseToTray = action != 2;
                    preferences.KeepTaskbarOnClose = action == 0;
                    OnSettingsChanged();
                };
                closeActions.Controls.Add(choice);
            }
            var cadence = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, Margin = Padding.Empty };
            var adaptiveControl = Toggle("Automatický interval na pozadí", preferences.Adaptive, SetAdaptive);
            cadenceInfo = SmallLabel("Skutečný interval: " + preferences.RefreshSeconds + " s");
            cadence.Controls.Add(adaptiveControl); cadence.Controls.Add(cadenceInfo); layout.Controls.Add(cadence, 0, 3);
            layout.Controls.Add(closeActions, 0, 4);
            layout.Controls.Add(LabelText("Hranice  ·  zaškrtnutím zapneš upozornění", 10, Ink, true), 0, 5);
            thresholdList = new CheckedListBox
            {
                Dock = DockStyle.Fill, Margin = Padding.Empty, IntegralHeight = false, CheckOnClick = true,
                AccessibleName = "Hranice s upozorněním"
            };
            thresholdList.ItemCheck += delegate(object sender, ItemCheckEventArgs e)
            {
                if (syncingSettings) return;
                ((Threshold)thresholdList.Items[e.Index]).Notify = e.NewValue == CheckState.Checked;
                OnSettingsChanged();
            };
            thresholdList.SelectedIndexChanged += delegate
            {
                Threshold selected = thresholdList.SelectedItem as Threshold;
                removeThreshold.Enabled = selected != null && !selected.Standard;
            };
            layout.Controls.Add(thresholdList, 0, 6);

            var buttons = new FlowLayoutPanel { Dock = DockStyle.Fill, Margin = Padding.Empty, WrapContents = false };
            var controlMargin = new Padding(0, 5, 9, 0);
            var discharge = new RadioButton
            {
                Checked = true, Width = 105, Height = 30, Margin = controlMargin, Text = "Vybíjení",
                AccessibleName = "Vlastní hranice při vybíjení"
            };
            var charge = new RadioButton
            {
                Width = 105, Height = 30, Margin = controlMargin, Text = "Nabíjení",
                AccessibleName = "Vlastní hranice při nabíjení"
            };
            buttons.Controls.Add(discharge);
            buttons.Controls.Add(charge);
            var value = new NumericUpDown
            {
                Minimum = 0, Maximum = 100, Value = 50, Width = 68, Margin = controlMargin,
                AccessibleName = "Vlastní hranice v procentech"
            };
            buttons.Controls.Add(value);
            var add = new Button { Text = "Přidat", Width = 92, Height = 30, Margin = controlMargin };
            add.Click += delegate
            {
                var rule = new Threshold { Percent = (int)value.Value, Charge = charge.Checked, Notify = true };
                Threshold existing = preferences.Thresholds.Find(item => item.Key == rule.Key);
                if (existing != null)
                {
                    thresholdList.SelectedItem = existing;
                    settingsStatus.Text = "Tato hranice už v seznamu je.";
                    return;
                }
                preferences.Thresholds.Add(rule);
                preferences.Sort();
                RebuildThresholds();
                thresholdList.SelectedItem = rule;
                OnSettingsChanged();
            };
            buttons.Controls.Add(add);
            removeThreshold = new Button
            {
                Text = "Odebrat vlastní", Enabled = false, Width = 138, Height = 30, Margin = controlMargin
            };
            removeThreshold.Click += delegate
            {
                Threshold selected = thresholdList.SelectedItem as Threshold;
                if (selected == null || selected.Standard) return;
                preferences.Thresholds.Remove(selected);
                RebuildThresholds();
                OnSettingsChanged();
            };
            buttons.Controls.Add(removeThreshold);
            layout.Controls.Add(buttons, 0, 7);

            settingsStatus = LabelText(file != null && file.LoadFailed ? "Nastavení se nepodařilo načíst. Používám výchozí hodnoty." : "",
                9.5f, Muted, false);
            layout.Controls.Add(settingsStatus, 0, 8);
            layout.Controls.Add(LabelText("Vlastní hranice se přidá i do přehledu. Upozornění se spustí při překročení hranice.", 9.5f, Muted, false), 0, 9);
            return page;
        }

        static Label Metric(TableLayoutPanel panel, string title, int column)
        {
            panel.Controls.Add(LabelText(title, 8.7f, Muted, true), column, 0);
            var value = LabelText(Forecast.Missing, 17.5f, Ink, true);
            panel.Controls.Add(value, column, 1);
            return value;
        }

        static Label LabelText(string text, float size, Color color, bool bold)
        {
            return new Label
            {
                Text = text, AutoEllipsis = true, AutoSize = false, Dock = DockStyle.Fill, Margin = Padding.Empty,
                Font = new Font("Segoe UI", size, bold ? FontStyle.Bold : FontStyle.Regular),
                ForeColor = color, TextAlign = ContentAlignment.MiddleLeft, UseMnemonic = false
            };
        }

        static TableLayoutPanel Grid(int cols, int rows)
        {
            return new TableLayoutPanel { ColumnCount = cols, RowCount = rows, Dock = DockStyle.Fill, Margin = Padding.Empty };
        }

        static TableLayoutPanel Card(int cols, int rows)
        {
            TableLayoutPanel card = Grid(cols, rows);
            card.BackColor = Color.White;
            card.Padding = new Padding(14, 8, 14, 7);
            card.Margin = new Padding(0, 0, 0, 8);
            card.Paint += delegate(object sender, PaintEventArgs e)
            {
                using (var pen = new Pen(Border)) e.Graphics.DrawRectangle(pen, 0, 0, card.Width - 1, card.Height - 1);
            };
            return card;
        }

        static void Columns(TableLayoutPanel panel, params float[] sizes)
        {
            foreach (float size in sizes) panel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, size));
        }

        static void Rows(TableLayoutPanel panel, params float[] sizes)
        {
            foreach (float size in sizes) panel.RowStyles.Add(new RowStyle(SizeType.Absolute, size));
        }
    }
}
