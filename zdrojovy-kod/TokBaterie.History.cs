using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace TokBaterie
{
    // One record per observed minute. Wh are integrated only across valid, same-mode samples.
    sealed class EnergyRecord
    {
        public DateTime At;
        public double InWh, OutWh, ChargeSeconds, DrainSeconds, MeasuredSeconds, WeightedWatts;
        public double? Minimum, Maximum, Percent, Full, Design;
        public double Average { get { return MeasuredSeconds > 0 ? WeightedWatts / MeasuredSeconds : 0; } }
        public void Add(EnergyRecord other)
        {
            InWh += other.InWh; OutWh += other.OutWh; ChargeSeconds += other.ChargeSeconds;
            DrainSeconds += other.DrainSeconds; MeasuredSeconds += other.MeasuredSeconds; WeightedWatts += other.WeightedWatts;
            if (other.Minimum.HasValue) Minimum = Minimum.HasValue ? Math.Min(Minimum.Value, other.Minimum.Value) : other.Minimum;
            if (other.Maximum.HasValue) Maximum = Maximum.HasValue ? Math.Max(Maximum.Value, other.Maximum.Value) : other.Maximum;
            if (other.Percent.HasValue) Percent = other.Percent;
            if (other.Full.HasValue) Full = other.Full;
            if (other.Design.HasValue) Design = other.Design;
        }
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
        public string Encode()
        {
            return At.ToString("o", Inv) + ";" + string.Join(";", new double?[] { InWh, OutWh, ChargeSeconds,
                DrainSeconds, MeasuredSeconds, WeightedWatts, Minimum, Maximum, Percent, Full, Design }
                .Select(x => x.HasValue ? x.Value.ToString("R", Inv) : ""));
        }
        public static EnergyRecord Decode(string line)
        {
            var a = line.Split(';'); DateTime at;
            if (a.Length != 12 || !DateTime.TryParse(a[0], Inv, DateTimeStyles.RoundtripKind, out at)) return null;
            var n = new double?[11]; double x;
            for (int i = 0; i < n.Length; i++)
            {
                if (double.TryParse(a[i + 1], NumberStyles.Float, Inv, out x) && !double.IsNaN(x) && !double.IsInfinity(x)) n[i] = x;
                else if (i < 6 || a[i + 1].Length > 0) return null;
            }
            if (n.Take(5).Any(v => v < 0)) return null;
            return new EnergyRecord { At = at, InWh = n[0].Value, OutWh = n[1].Value, ChargeSeconds = n[2].Value,
                DrainSeconds = n[3].Value, MeasuredSeconds = n[4].Value, WeightedWatts = n[5].Value,
                Minimum = n[6], Maximum = n[7], Percent = n[8], Full = n[9], Design = n[10] };
        }
    }

    sealed class EnergyHistory
    {
        readonly string root;
        readonly object io = new object();
        readonly List<EnergyRecord> pending = new List<EnergyRecord>();
        readonly List<EnergyRecord> unsaved = new List<EnergyRecord>();
        EnergyRecord active;
        Sample previous;
        int previousInterval;
        Task writer = Task.FromResult(0);
        DateTime lastMaintenance = DateTime.MinValue;
        public string Error { get; private set; }
        public EnergyHistory(string root) { this.root = root; }
        public void Reset() { previous = null; }
        static DateTime Minute(DateTime at) { return at.AddTicks(-(at.Ticks % TimeSpan.TicksPerMinute)); }
        public void Observe(Sample s, int interval)
        {
            DateTime now = s.At.UtcDateTime;
            if (previous != null)
            {
                double dt = (s.At - previous.At).TotalSeconds;
                if (dt > 0 && dt <= Sampling.MaximumGap(Math.Max(interval, previousInterval)).TotalSeconds &&
                    s.Flow == previous.Flow && s.OnAc == previous.OnAc)
                {
                    DateTime from = previous.At.UtcDateTime;
                    double? w = s.Watts.HasValue && previous.Watts.HasValue ? (s.Watts + previous.Watts) / 2 : null;
                    if (s.Watts * previous.Watts < 0) w = null;
                    while (from < now)
                    {
                        DateTime end = Minute(from).AddMinutes(1);
                        if (end > now) end = now;
                        double part = (end - from).TotalSeconds;
                        EnergyRecord r = Bucket(Minute(from));
                        if (s.Flow == Flow.Discharging) r.DrainSeconds += part;
                        if (s.Flow == Flow.Charging) r.ChargeSeconds += part;
                        if (w.HasValue)
                        {
                            double startFraction = (from - previous.At.UtcDateTime).TotalSeconds / dt;
                            double endFraction = (end - previous.At.UtcDateTime).TotalSeconds / dt;
                            double rate = previous.Watts.Value + (s.Watts.Value - previous.Watts.Value) * (startFraction + endFraction) / 2;
                            r.MeasuredSeconds += part; r.WeightedWatts += rate * part;
                            if (rate > 0) r.InWh += rate * part / 3600;
                            if (rate < 0) r.OutWh -= rate * part / 3600;
                        }
                        from = end;
                    }
                }
            }
            var b = Bucket(Minute(now));
            if (s.Watts.HasValue)
            {
                b.Minimum = b.Minimum.HasValue ? Math.Min(b.Minimum.Value, s.Watts.Value) : s.Watts;
                b.Maximum = b.Maximum.HasValue ? Math.Max(b.Maximum.Value, s.Watts.Value) : s.Watts;
            }
            if (s.Percent.HasValue) b.Percent = s.Percent;
            if (s.Full.HasValue) b.Full = s.Full;
            if (s.Design.HasValue) b.Design = s.Design;
            previous = s; previousInterval = interval;
            if (pending.Count > 0 && writer.IsCompleted) Flush(false);
        }
        EnergyRecord Bucket(DateTime at)
        {
            if (active == null || active.At != at)
            {
                if (active != null) pending.Add(active);
                active = new EnergyRecord { At = at };
            }
            return active;
        }
        public void Flush(bool final)
        {
            if (final && active != null) { pending.Add(active); active = null; }
            if (pending.Count == 0 && !final) return;
            var records = pending.ToArray(); pending.Clear();
            writer = writer.ContinueWith(t =>
            {
                lock (io)
                {
                    try
                    {
                        unsaved.AddRange(records);
                        Directory.CreateDirectory(root);
                        foreach (var group in unsaved.GroupBy(r => r.At.Date).ToArray())
                        {
                            string path = Path.Combine(root, group.Key.ToString("yyyyMMdd") + ".minutes");
                            using (var stream = new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.Read))
                            {
                                long offset = stream.Length; stream.Position = offset;
                                try
                                {
                                    var bytes = System.Text.Encoding.UTF8.GetBytes(string.Join(Environment.NewLine, group.Select(r => r.Encode())) + Environment.NewLine);
                                    stream.Write(bytes, 0, bytes.Length); stream.Flush();
                                }
                                catch
                                {
                                    // If rollback is impossible, the file may have partial data: do not duplicate that group.
                                    try { stream.SetLength(offset); stream.Flush(); }
                                    catch { foreach (var item in group) unsaved.Remove(item); }
                                    throw;
                                }
                            }
                            foreach (var item in group) unsaved.Remove(item);
                        }
                        if (lastMaintenance != DateTime.UtcNow.Date) { Compact(); lastMaintenance = DateTime.UtcNow.Date; }
                        Error = null;
                    }
                    catch (Exception ex) { Error = ex.Message; }
                }
            }, TaskScheduler.Default);
            if (final) try { writer.Wait(5000); } catch { }
        }
        void Compact()
        {
            foreach (string path in Directory.GetFiles(root, "*.minutes"))
            {
                DateTime day;
                if (!DateTime.TryParseExact(Path.GetFileNameWithoutExtension(path), "yyyyMMdd", CultureInfo.InvariantCulture,
                    DateTimeStyles.None, out day) || day >= DateTime.UtcNow.Date.AddDays(-30)) continue;
                var summary = new EnergyRecord { At = DateTime.SpecifyKind(day, DateTimeKind.Utc) };
                foreach (var row in File.ReadLines(path).Select(EnergyRecord.Decode).Where(r => r != null)) summary.Add(row);
                string target = Path.ChangeExtension(path, ".day");
                File.WriteAllText(target + ".tmp", summary.Encode() + Environment.NewLine);
                if (File.Exists(target)) File.Replace(target + ".tmp", target, null); else File.Move(target + ".tmp", target);
                File.Delete(path);
            }
            foreach (string path in Directory.GetFiles(root, "*.day"))
            {
                DateTime day;
                if (DateTime.TryParseExact(Path.GetFileNameWithoutExtension(path), "yyyyMMdd", CultureInfo.InvariantCulture,
                    DateTimeStyles.None, out day) && day < DateTime.UtcNow.Date.AddDays(-365)) File.Delete(path);
            }
        }
        public Task<EnergyRecord[]> ReadAsync(int minutes)
        {
            // Snapshot UI-owned buffers before leaving the UI thread.
            var extra = pending.Select(x => EnergyRecord.Decode(x.Encode())).ToList();
            if (active != null) extra.Add(EnergyRecord.Decode(active.Encode()));
            Task wait = writer;
            var read = wait.ContinueWith(t =>
            {
                lock (io)
                {
                    DateTime from = DateTime.UtcNow.AddMinutes(-minutes);
                    var rows = new List<EnergyRecord>();
                    if (Directory.Exists(root))
                        foreach (string path in Directory.GetFiles(root).Where(p => p.EndsWith(".minutes") || p.EndsWith(".day")))
                        {
                            DateTime day;
                            if (!DateTime.TryParseExact(Path.GetFileNameWithoutExtension(path), "yyyyMMdd", CultureInfo.InvariantCulture,
                                DateTimeStyles.None, out day) || day < from.Date || (path.EndsWith(".day") && File.Exists(Path.ChangeExtension(path, ".minutes")))) continue;
                            rows.AddRange(File.ReadLines(path).Select(EnergyRecord.Decode).Where(r => r != null && (r.At >= from || path.EndsWith(".day"))));
                        }
                    rows.AddRange(unsaved.Where(r => r.At >= from));
                    rows.AddRange(extra.Where(r => r.At >= from));
                    return rows.OrderBy(r => r.At).ToArray();
                }
            }, TaskScheduler.Default);
            writer = read;
            return read;
        }
    }

    // Measured samples, duration-weighted; never mix different flow modes or bridge gaps.
    sealed class PowerWindow
    {
        readonly Queue<Tuple<Sample, int>> items = new Queue<Tuple<Sample, int>>();
        public void Reset() { items.Clear(); }
        public void Add(Sample s, int interval)
        {
            if (items.Count > 0)
            {
                var last = items.Last();
                if (last.Item1.Flow != s.Flow || last.Item1.OnAc != s.OnAc || s.At <= last.Item1.At ||
                    s.At - last.Item1.At > Sampling.MaximumGap(Math.Max(last.Item2, interval))) items.Clear();
            }
            items.Enqueue(Tuple.Create(s, interval));
            while (items.Count > 1 && s.At - items.Peek().Item1.At > TimeSpan.FromMinutes(16)) items.Dequeue();
        }
        public double? Average(int seconds)
        {
            var a = items.ToArray(); if (a.Length == 0) return null;
            DateTimeOffset cutoff = a[a.Length - 1].Item1.At.AddSeconds(-seconds);
            double sum = 0, duration = 0;
            for (int i = 1; i < a.Length; i++)
            {
                Sample p = a[i - 1].Item1, s = a[i].Item1;
                if (!p.Watts.HasValue || !s.Watts.HasValue || s.At <= cutoff) continue;
                double dt = (s.At - (p.At > cutoff ? p.At : cutoff)).TotalSeconds;
                double fraction = (s.At - p.At).TotalSeconds > 0 ? dt / (s.At - p.At).TotalSeconds : 0;
                double atStart = s.Watts.Value - (s.Watts.Value - p.Watts.Value) * fraction;
                sum += (atStart + s.Watts.Value) * .5 * dt; duration += dt;
            }
            return duration > 0 ? (double?)(sum / duration) : a[a.Length - 1].Item1.Watts;
        }
        public double[] Rates()
        {
            return items.Select(i => i.Item1.Watts).Where(w => Forecast.Usable(w)).Select(w => Math.Abs(w.Value)).OrderBy(w => w).ToArray();
        }
    }
}
