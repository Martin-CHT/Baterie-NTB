using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace TokBaterie
{
    sealed class PowerPoint
    {
        public DateTimeOffset At;
        public double? Watts;
        public bool Estimated;
        public double? Percent, Stored;
        public Flow Flow;
        public int RefreshSeconds;
    }

    sealed class PowerPlot : Control
    {
        readonly Queue<PowerPoint> points = new Queue<PowerPoint>();
        readonly ToolTip readingTip = new ToolTip();
        static readonly TimeSpan History = TimeSpan.FromHours(2);
        static readonly CultureInfo Czech = CultureInfo.GetCultureInfo("cs-CZ");
        internal static readonly int[] Ranges = { 5, 15, 30, 60, 120 };
        DateTimeOffset latest;
        PowerPoint[] visibleCache;
        Rectangle plotArea;
        int minutes = 30;
        int? cursorX;
        string tipText;
        public int Count { get { return points.Count; } }
        public int Minutes
        {
            get { return minutes; }
            set
            {
                minutes = value; visibleCache = null;
                AccessibleName = "Graf výkonu baterie za posledních " + minutes + " minut";
                ClearCursor();
                Invalidate();
            }
        }

        public PowerPlot()
        {
            DoubleBuffered = true;
            BackColor = Color.White;
            ForeColor = MonitorForm.Ink;
            Font = new Font("Segoe UI", 9.5f);
            AccessibleName = "Graf výkonu baterie za posledních 30 minut";
        }

        public void Add(DateTimeOffset now, double? watts, bool estimated)
        {
            Add(new Sample { At = now }, watts, estimated, 2);
        }

        public void Add(Sample sample, double? watts, bool estimated, int refreshSeconds)
        {
            DateTimeOffset now = sample.At;
            if (latest != default(DateTimeOffset) && now < latest) points.Clear();
            latest = now; visibleCache = null;
            if (watts.HasValue && (double.IsNaN(watts.Value) || double.IsInfinity(watts.Value))) watts = null;
            points.Enqueue(new PowerPoint
            {
                At = now, Watts = watts, Estimated = estimated, Flow = sample.Flow,
                Percent = sample.Percent, Stored = sample.Stored, RefreshSeconds = refreshSeconds
            });
            while (points.Count > 0 && latest - points.Peek().At > History) points.Dequeue();
            if (Visible) Invalidate();
        }

        PowerPoint[] VisibleReadings()
        {
            DateTimeOffset from = latest == default(DateTimeOffset) ? latest : latest.AddMinutes(-minutes);
            return visibleCache ?? (visibleCache = points.Where(point => point.At >= from).ToArray());
        }

        public bool HasReadings { get { return points.Count > 0; } }

        public string Statistics()
        {
            var measured = VisibleReadings().Where(point => point.Watts.HasValue && !point.Estimated).ToArray();
            if (measured.Length == 0) return "Naměřený výkon zatím chybí.";
            return "Minimum  " + Forecast.Watts(measured.Min(point => point.Watts)) +
                "     Maximum  " + Forecast.Watts(measured.Max(point => point.Watts));
        }

        public int Export(string path)
        {
            return WriteCsv(path, VisibleReadings());
        }

        public Task<int> ExportAsync(string path)
        {
            PowerPoint[] readings = VisibleReadings();
            return Task.Run(() => WriteCsv(path, readings));
        }

        static int WriteCsv(string path, PowerPoint[] readings)
        {
            string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (var writer = new StreamWriter(temporary, false, new UTF8Encoding(true)))
                {
                    writer.WriteLine("Čas;Výkon baterie (W);Zdroj výkonu;Nabití (%);Energie (Wh);Stav");
                    foreach (PowerPoint point in readings)
                    {
                        writer.WriteLine(string.Join(";", new[]
                        {
                            point.At.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss zzz", CultureInfo.InvariantCulture),
                            CsvNumber(point.Watts), point.Watts.HasValue ? (point.Estimated ? "Odhad" : "Měření") : "Chybí",
                            CsvNumber(point.Percent), CsvNumber(point.Stored), State(point.Flow)
                        }));
                    }
                }
                if (File.Exists(path)) File.Replace(temporary, path, null);
                else File.Move(temporary, path);
            }
            finally
            {
                try { File.Delete(temporary); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
            return readings.Length;
        }

        static string CsvNumber(double? value)
        {
            return value.HasValue ? value.Value.ToString("0.###", Czech) : "";
        }

        static string State(Flow flow)
        {
            switch (flow)
            {
                case Flow.Charging: return "Nabíjení";
                case Flow.Discharging: return "Vybíjení";
                case Flow.Paused: return "Bez toku";
                case Flow.NoBattery: return "Baterie nezjištěna";
                default: return "Neznámý";
            }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (!plotArea.Contains(e.Location) || latest == default(DateTimeOffset))
            {
                ClearCursor();
                return;
            }

            var at = latest.AddMinutes(-minutes * (plotArea.Right - e.X) / (double)plotArea.Width);
            PowerPoint nearest = null;
            TimeSpan difference = TimeSpan.MaxValue;
            PowerPoint[] visible = VisibleReadings();
            int left = 0, right = visible.Length;
            while (left < right)
            {
                int mid = left + (right - left) / 2;
                if (visible[mid].At < at) left = mid + 1; else right = mid;
            }
            for (int i = Math.Max(0, left - 1); i < Math.Min(visible.Length, left + 1); i++)
            {
                var point = visible[i]; TimeSpan distance = (point.At - at).Duration();
                if (distance < difference) { nearest = point; difference = distance; }
            }

            string value = "Bez měření v tomto čase";
            int position = e.X;
            if (nearest != null && difference <= TimeSpan.FromSeconds(Math.Max(2, nearest.RefreshSeconds * 1.15)))
            {
                position = plotArea.Left + (int)Math.Round(plotArea.Width * (1 - (latest - nearest.At).TotalMinutes / minutes));
                value = nearest.At.ToLocalTime().ToString("HH:mm:ss", Czech) + "  ·  " +
                    (nearest.Watts.HasValue ? (nearest.Estimated ? "≈ " : "") + Forecast.Watts(nearest.Watts) : "výkon chybí") +
                    "  ·  " + Forecast.Percent(nearest.Percent);
            }
            if (cursorX != position) { cursorX = position; Invalidate(); }
            if (tipText != value)
            {
                tipText = value;
                readingTip.Show(value, this, Math.Min(e.X + 15, Math.Max(0, Width - 250)), e.Y + 15, 3200);
            }
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            ClearCursor();
        }

        void ClearCursor()
        {
            if (cursorX == null && tipText == null) return;
            cursorX = null;
            tipText = null;
            readingTip.Hide(this);
            Invalidate();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) readingTip.Dispose();
            base.Dispose(disposing);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            Graphics graphics = e.Graphics;
            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            int textHeight = Font.Height;
            var area = new Rectangle(62, textHeight + 10, Width - 84, Height - textHeight * 3 - 22);
            plotArea = area;
            if (area.Width <= 10 || area.Height <= 10) return;

            PowerPoint[] visible = VisibleReadings();
            var readings = visible.Where(point => point.Watts.HasValue).ToArray();
            double min = readings.Length == 0 ? 0 : readings.Min(point => point.Watts.Value);
            double max = readings.Length == 0 ? 0 : readings.Max(point => point.Watts.Value);
            double step = TickStep(Math.Max(10, Math.Max(0, max) - Math.Min(0, min)) / 5);
            double bottom = Math.Min(0, Math.Floor(min / step) * step);
            double top = Math.Max(0, Math.Ceiling(max / step) * step);
            if (bottom == top) { bottom = -5; top = 5; step = 5; }

            using (var grid = new Pen(MonitorForm.Border))
            using (var zero = new Pen(Color.FromArgb(141, 154, 174), 1.4f))
            using (var muted = new SolidBrush(BackColor.GetBrightness() < .4f ? Color.LightSteelBlue : MonitorForm.Muted))
            using (var ink = new SolidBrush(ForeColor))
            {
                graphics.DrawString("Výkon baterie  (W)", Font, ink, area.Left, 5);
                for (double axisValue = bottom; axisValue <= top + 0.001; axisValue += step)
                {
                    float y = Y(area, axisValue, top, bottom);
                    graphics.DrawLine(Math.Abs(axisValue) < 0.001 ? zero : grid, area.Left, y, area.Right, y);
                    string tick = Forecast.Number(axisValue, "+0.#;−0.#;0", "").TrimEnd();
                    graphics.DrawString(tick, Font, muted, area.Left - graphics.MeasureString(tick, Font).Width - 7, y - textHeight / 2);
                }

                int divisions = minutes == 5 ? 5 : 6;
                for (int division = 0; division <= divisions; division++)
                {
                    float x = area.Left + area.Width * division / (float)divisions;
                    graphics.DrawLine(grid, x, area.Top, x, area.Bottom);
                    string tick = division == divisions ? "Teď" : "−" + (minutes * (divisions - division) / (double)divisions).ToString("0.#", Czech) + " min";
                    float width = graphics.MeasureString(tick, Font).Width;
                    graphics.DrawString(tick, Font, muted,
                        Math.Max(0, Math.Min(Width - width, x - width / 2)), area.Bottom + 9);
                }

                if (readings.Length == 0)
                {
                    const string waiting = "Čekám na údaje o výkonu baterie.";
                    graphics.DrawString(waiting, Font, ink, area.Left + (area.Width - graphics.MeasureString(waiting, Font).Width) / 2,
                        area.Top + area.Height / 2 - textHeight - 4);
                }
            }

            var clip = graphics.Save();
            graphics.SetClip(area);
            PowerPoint previous = null;
            var stroke = new PlotStroke(graphics);
            foreach (PowerPoint point in Reduce(visible, area.Width))
            {
                if (!point.Watts.HasValue)
                {
                    stroke.Flush();
                    previous = null;
                    continue;
                }

                PointF end = Coordinate(point, area, top, bottom);
                if (previous != null && point.At - previous.At <= Sampling.MaximumGap(Math.Max(previous.RefreshSeconds, point.RefreshSeconds)))
                {
                    PointF start = Coordinate(previous, area, top, bottom);
                    bool estimated = previous.Estimated || point.Estimated;
                    if ((previous.Watts.Value < 0 && point.Watts.Value > 0) || (previous.Watts.Value > 0 && point.Watts.Value < 0))
                    {
                        float fraction = (float)(-previous.Watts.Value / (point.Watts.Value - previous.Watts.Value));
                        var crossing = new PointF(start.X + fraction * (end.X - start.X), Y(area, 0, top, bottom));
                        stroke.Append(start, crossing, Tint(previous.Watts.Value), estimated);
                        stroke.Append(crossing, end, Tint(point.Watts.Value), estimated);
                    }
                    else stroke.Append(start, end, Tint(point.Watts.Value == 0 ? previous.Watts.Value : point.Watts.Value), estimated);
                }
                else
                {
                    stroke.Flush();
                    using (var dot = new SolidBrush(Tint(point.Watts.Value))) graphics.FillEllipse(dot, end.X - 2, end.Y - 2, 4, 4);
                }
                previous = point;
            }
            stroke.Flush();
            if (cursorX.HasValue)
            {
                using (var cursor = new Pen(MonitorForm.Muted) { DashStyle = DashStyle.Dot })
                    graphics.DrawLine(cursor, cursorX.Value, area.Top, cursorX.Value, area.Bottom);
            }
            graphics.Restore(clip);
        }

        IEnumerable<PowerPoint> Reduce(PowerPoint[] source, int width)
        {
            if (source.Length <= width * 3) return source;
            var result = new List<PowerPoint>();
            int i = 0;
            while (i < source.Length)
            {
                int start = i++, min = start, max = start;
                var first = source[start];
                if (!first.Watts.HasValue) { result.Add(first); continue; }
                int pixel = (int)((latest - first.At).TotalMinutes / minutes * width);
                while (i < source.Length && source[i].Watts.HasValue && source[i].Estimated == first.Estimated &&
                    Math.Sign(source[i].Watts.Value) == Math.Sign(first.Watts.Value) &&
                    (int)((latest - source[i].At).TotalMinutes / minutes * width) == pixel &&
                    source[i].At - source[i - 1].At <= Sampling.MaximumGap(Math.Max(source[i].RefreshSeconds, source[i - 1].RefreshSeconds)))
                {
                    if (source[i].Watts < source[min].Watts) min = i;
                    if (source[i].Watts > source[max].Watts) max = i;
                    i++;
                }
                foreach (int index in new[] { start, min, max, i - 1 }.Distinct().OrderBy(x => x)) result.Add(source[index]);
            }
            return result;
        }

        static Color Tint(double watts)
        {
            if (watts < 0) return PowerBadge.Red;
            return watts > 0 ? PowerBadge.Green : MonitorForm.Blue;
        }

        sealed class PlotStroke
        {
            readonly Graphics graphics;
            readonly List<PointF> line = new List<PointF>();
            Color color;
            bool estimated;

            public PlotStroke(Graphics graphics)
            {
                this.graphics = graphics;
            }

            public void Append(PointF start, PointF end, Color tint, bool estimate)
            {
                if (tint != color || estimate != estimated) Flush();
                if (line.Count == 0)
                {
                    color = tint;
                    estimated = estimate;
                    line.Add(start);
                }
                line.Add(end);
            }

            public void Flush()
            {
                if (line.Count < 2) return;
                using (var pen = new Pen(color, 2.2f))
                {
                    if (estimated) pen.DashStyle = DashStyle.Dash;
                    graphics.DrawLines(pen, line.ToArray());
                }
                line.Clear();
            }
        }

        PointF Coordinate(PowerPoint point, Rectangle area, double top, double bottom)
        {
            double progress = 1 - (latest - point.At).TotalMinutes / minutes;
            return new PointF(area.Left + (float)(progress * area.Width), Y(area, point.Watts.Value, top, bottom));
        }

        static float Y(Rectangle area, double watts, double top, double bottom)
        {
            return area.Top + (float)((top - watts) / (top - bottom) * area.Height);
        }

        static double TickStep(double raw)
        {
            double scale = Math.Pow(10, Math.Floor(Math.Log10(raw)));
            double normalized = raw / scale;
            if (normalized <= 1) return scale;
            if (normalized <= 2) return 2 * scale;
            return normalized <= 5 ? 5 * scale : 10 * scale;
        }
    }
}
