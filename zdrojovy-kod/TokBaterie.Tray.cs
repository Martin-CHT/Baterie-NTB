using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace TokBaterie
{
    sealed class TrayIndicator : IDisposable
    {
        readonly NotifyIcon indicator = new NotifyIcon();
        readonly ContextMenuStrip menu = new ContextMenuStrip();
        Icon icon;
        string badge;

        public TrayIndicator(MonitorForm form)
        {
            menu.Items.Add("Otevřít přehled", null, delegate { form.OpenTab(0); });
            menu.Items.Add("Graf výkonu", null, delegate { form.OpenTab(1); });
            menu.Items.Add("Nastavení", null, delegate { form.OpenTab(2); });
            menu.Items.Add("Kompaktní okno", null, delegate { form.OpenCompact(); });
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Ukončit", null, delegate { form.ExitApp(); });
            indicator.ContextMenuStrip = menu;
            indicator.DoubleClick += delegate { form.OpenTab(0); };
            indicator.BalloonTipClicked += delegate { form.OpenTab(0); };
            Update(new Sample(), null, false);
            indicator.Visible = true;
        }

        public void Update(Sample sample, double? watts, bool estimated) { Update(sample, watts, estimated, PowerBadge.Compact(watts)); }

        public void Update(Sample sample, double? watts, bool estimated, string badgeText)
        {
            string tooltip = "Tok baterie  ·  " + Forecast.Percent(sample.Percent);
            if (watts.HasValue) tooltip += "  ·  " + (estimated ? "≈ " : "") + Forecast.Watts(watts);
            string nextTooltip = tooltip.Length > 63 ? tooltip.Substring(0, 63) : tooltip;
            if (indicator.Text != nextTooltip) indicator.Text = nextTooltip;

            string nextBadge = badgeText + ":" + PowerBadge.ColorFor(watts).ToArgb();
            if (nextBadge == badge) return;
            Icon updated = PowerBadge.NumberIcon(watts, 32, badgeText);
            indicator.Icon = updated;
            if (icon != null) icon.Dispose();
            icon = updated;
            badge = nextBadge;
        }

        public void Message(string title, string message) { indicator.ShowBalloonTip(5000, title, message, ToolTipIcon.Info); }

        public void Alert(IList<Threshold> fired, double? percent)
        {
            string rules = string.Join(", ", fired.Select(rule => rule.Percent + " %"));
            string title = fired[0].Charge ? "Nabíjení baterie" : "Vybíjení baterie";
            indicator.ShowBalloonTip(5000, title, "Dosažené hranice  " + rules + "\nAktuálně  " + Forecast.Percent(percent), ToolTipIcon.Info);
        }

        public void Dispose()
        {
            indicator.Visible = false;
            indicator.Dispose();
            menu.Dispose();
            if (icon != null) icon.Dispose();
        }
    }
}
