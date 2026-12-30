using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace TokBaterie
{
    enum Flow { Unknown, Charging, Discharging, Paused, NoBattery }

    sealed class Sample
    {
        public Flow Flow;
        public bool? OnAc;
        public double? Percent, Stored, Full, Design, Watts;
        public int? CriticalLevel;
        public TimeSpan? WindowsRemaining;
        public DateTimeOffset At;
        public bool Detailed;
    }

    static class Sampling
    {
        public static int Cadence(int configured, bool adaptive, bool visible, bool minimized, bool compact, Flow flow, bool? ac, bool settling)
        {
            configured = Math.Max(1, Math.Min(30, configured));
            if (!adaptive) return configured;
            if (settling) return 1;
            if ((visible && !minimized) || compact) return configured;
            if (flow == Flow.Paused && ac == true) return 30;
            return Math.Max(configured, flow == Flow.Charging ? 10 : 5);
        }
        public static TimeSpan MaximumGap(int seconds)
        {
            return TimeSpan.FromSeconds(Math.Max(10, seconds * 2.5 + 1));
        }
    }

    sealed class Trend
    {
        readonly Queue<Sample> samples = new Queue<Sample>();
        readonly Queue<Sample> stable = new Queue<Sample>();
        readonly List<Sample> pending = new List<Sample>();
        Sample previous;
        DateTimeOffset? lastEnergyChange;
        int seconds = 2, previousSeconds = 2;
        public double? AverageWatts { get; private set; }
        public double? InferredWatts { get; private set; }
        public bool Settling { get; private set; }

        public void SetInterval(int refreshSeconds) { seconds = refreshSeconds; }

        public void UpdateInterval(int refreshSeconds)
        {
            seconds = previousSeconds = refreshSeconds;
            samples.Clear();
            stable.Clear();
            pending.Clear();
            previous = null;
            lastEnergyChange = null;
            AverageWatts = InferredWatts = null;
            Settling = false;
        }

        public void Add(Sample current)
        {
            AverageWatts = InferredWatts = null;
            Settling = false;
            if (previous != null && (previous.Flow != current.Flow || previous.OnAc != current.OnAc ||
                previous.Detailed != current.Detailed || current.At <= previous.At ||
                current.At - previous.At > Sampling.MaximumGap(Math.Max(seconds, previousSeconds))))
            {
                samples.Clear();
                stable.Clear();
                pending.Clear();
                lastEnergyChange = null;
                previous = null;
            }
            int direction = current.Flow == Flow.Charging ? 1 : current.Flow == Flow.Discharging ? -1 : 0;
            if (previous != null && current.Stored.HasValue && previous.Stored.HasValue &&
                (current.Stored.Value - previous.Stored.Value) * direction > 0.0001)
                lastEnergyChange = current.At;
            previous = current; previousSeconds = seconds;
            if (direction == 0) return;

            while (samples.Count > 0 && current.At - samples.Peek().At > TimeSpan.FromSeconds(Math.Max(60, seconds * 3)))
                samples.Dequeue();
            samples.Enqueue(current);
            while (stable.Count > 0 && current.At - stable.Peek().At > TimeSpan.FromSeconds(Math.Max(30, seconds * 2.5)))
                stable.Dequeue();

            Sample first = samples.Peek();
            TimeSpan interval = current.At - first.At;
            bool energyFresh = lastEnergyChange.HasValue &&
                (current.At - lastEnergyChange.Value).TotalSeconds <= Math.Max(25, seconds * 1.5);
            if (energyFresh && interval.TotalSeconds >= 16 && first.Stored.HasValue && current.Stored.HasValue)
            {
                double watts = (current.Stored.Value - first.Stored.Value) / interval.TotalHours;
                if (watts * direction >= 0.1 && current.Watts != 0) InferredWatts = watts;
            }

            if (!current.Watts.HasValue || current.Watts.Value * direction < 0.1)
            {
                pending.Clear();
                stable.Clear();
                AverageWatts = InferredWatts;
                return;
            }

            double measured = current.Watts.Value;
            double? baseline = stable.Count > 0 ? (double?)stable.Average(sample => sample.Watts.Value) : null;
            bool shifted = baseline.HasValue
                ? Math.Abs(measured - baseline.Value) >= Math.Max(5, Math.Abs(baseline.Value) * 0.4)
                : pending.Count > 0;
            if (shifted)
            {
                if (pending.Count > 0)
                {
                    double candidate = pending.Average(sample => sample.Watts.Value);
                    if (Math.Abs(measured - candidate) > Math.Max(4, Math.Abs(candidate) * 0.3))
                        pending.Clear();
                }
                pending.Add(current);
                if (pending.Count < 3 || current.At - pending[0].At < TimeSpan.FromSeconds(3))
                {
                    Settling = true;
                    return;
                }
                stable.Clear();
                foreach (Sample sample in pending) stable.Enqueue(sample);
                pending.Clear();
                AverageWatts = stable.Average(sample => sample.Watts.Value);
                return;
            }

            pending.Clear();
            stable.Enqueue(current);
            AverageWatts = stable.Average(sample => sample.Watts.Value);
        }
    }

    static class Forecast
    {
        static readonly CultureInfo Czech = CultureInfo.GetCultureInfo("cs-CZ");
        public const string Missing = "—";

        public static TimeSpan? TimePerPoint(Sample sample, double? watts)
        {
            if (!(sample.Full > 0) || !Usable(watts)) return null;
            return ToDuration(sample.Full.Value / 100 / Math.Abs(watts.Value));
        }

        public static TimeSpan? ToDischargeTarget(Sample sample, double? watts, double target)
        {
            if (!sample.Stored.HasValue || !(sample.Full > 0) || !Usable(watts) || watts.Value >= 0) return null;
            return ToDuration(Math.Max(0, sample.Stored.Value - sample.Full.Value * target / 100) / -watts.Value);
        }

        public static bool Usable(double? watts)
        {
            return watts.HasValue && Math.Abs(watts.Value) >= 0.1 && !double.IsInfinity(watts.Value);
        }

        public static TimeSpan? ToDuration(double hours)
        {
            if (hours < 0 || hours > 24 * 7 || double.IsNaN(hours)) return null;
            return TimeSpan.FromHours(hours);
        }

        public static string Number(double? value, string format, string unit)
        {
            return value.HasValue ? value.Value.ToString(format, Czech) + " " + unit : Missing;
        }

        public static string Percent(double? value)
        {
            if (value.HasValue)
            {
                double nearest = Math.Round(value.Value);
                double difference = value.Value - nearest;
                if (difference != 0 && Math.Abs(difference) < 0.05)
                {
                    if (Math.Abs(difference) < 0.005)
                        return (difference < 0 ? "< " : "> ") + Number(nearest, "0", "%");
                    return Number(value, "0.00", "%");
                }
            }
            return Number(value, "0.#", "%");
        }

        public static string Watts(double? value)
        {
            if (value.HasValue && Math.Abs(value.Value) < 0.05) value = 0;
            return Number(value, "+0.0;−0.0;0.0", "W");
        }

        public static void Timing(DateTimeOffset now, TimeSpan duration, out string remaining, out string clock)
        {
            bool seconds = duration.TotalMinutes < 10;
            long unit = seconds ? TimeSpan.TicksPerSecond : TimeSpan.TicksPerMinute;
            long origin = RoundTicks(now.UtcDateTime.Ticks, unit);
            long endpoint = RoundTicks((now + duration).UtcDateTime.Ticks, unit);
            var target = new DateTimeOffset(endpoint, TimeSpan.Zero).ToLocalTime();
            remaining = FormatDuration(TimeSpan.FromTicks(Math.Max(0, endpoint - origin)), seconds);
            string format = seconds ? "HH:mm:ss" : "HH:mm";
            DateTime localDay = now.ToLocalTime().Date;
            if (target.Date == localDay) clock = target.ToString(format, Czech);
            else if (target.Date == localDay.AddDays(1)) clock = "zítra " + target.ToString(format, Czech);
            else clock = target.ToString("d. M. " + format, Czech);
        }

        static long RoundTicks(long value, long unit)
        {
            return ((value + unit / 2) / unit) * unit;
        }

        public static string Duration(TimeSpan time)
        {
            if (time.TotalSeconds < 1) return "< 1 s";
            return FormatDuration(TimeSpan.FromSeconds(Math.Round(time.TotalSeconds, MidpointRounding.AwayFromZero)), true);
        }

        static string FormatDuration(TimeSpan time, bool seconds)
        {
            if (time.TotalSeconds < 1) return "< 1 s";
            if (time.Days > 0) return time.Days + " d " + time.Hours + " h " + time.Minutes + " min";
            if (time.Hours > 0) return time.Hours + " h " + time.Minutes + " min";
            if (time.Minutes == 0) return time.Seconds + " s";
            if (seconds) return time.Minutes + " min " + time.Seconds.ToString("00") + " s";
            return time.Minutes + " min";
        }
    }

    sealed class ChargeProfile
    {
        internal static readonly int[] Boundaries = { 0, 20, 40, 60, 80, 90, 95, 98, 100 };
        readonly Preferences preferences;
        Sample previous;

        public ChargeProfile(Preferences preferences)
        {
            this.preferences = preferences;
        }

        static int Band(double percent)
        {
            for (int i = 1; i < Boundaries.Length; i++)
                if (percent < Boundaries[i]) return i - 1;
            return Boundaries.Length - 2;
        }

        public void ResetObservation() { previous = null; }

        bool DesignMatches(Sample sample)
        {
            return preferences.TrainedDesign <= 0 || !sample.Design.HasValue ||
                Math.Abs(preferences.TrainedDesign - sample.Design.Value) <= preferences.TrainedDesign * 0.08;
        }

        public bool Observe(Sample sample, bool settling, int refreshSeconds = 2)
        {
            Sample last = previous;
            previous = settling ? null : sample;
            if (settling || !Eligible(sample) || last == null || !Eligible(last)) return false;
            double seconds = (sample.At - last.At).TotalSeconds;
            if (seconds <= 0 || sample.At - last.At > Sampling.MaximumGap(refreshSeconds) || last.OnAc != sample.OnAc) return false;

            if (!DesignMatches(sample))
                preferences.ClearProfile();
            if (sample.Design.HasValue) preferences.TrainedDesign = sample.Design.Value;

            int band = Band(sample.Percent.Value);
            if (band != Band(last.Percent.Value)) return false;
            ChargeBand item = preferences.Profile[band];
            double watts = (sample.Watts.Value + last.Watts.Value) / 2;
            double priorWeight = Math.Min(1200 - seconds, item.Seconds);
            item.Watts = (item.Watts * priorWeight + watts * seconds) / (priorWeight + seconds);
            item.Seconds = priorWeight + seconds;
            return true;
        }

        static bool Eligible(Sample sample)
        {
            return sample.Flow == Flow.Charging && sample.Percent.HasValue && sample.Percent < 100 &&
                sample.Watts >= 0.5 && sample.OnAc != false;
        }

        public TimeSpan? Estimate(Sample sample, double? watts, int target, out int learnedBands, out int unknownBands)
        {
            learnedBands = unknownBands = 0;
            if (!(sample.Full > 0) || !sample.Stored.HasValue || !Forecast.Usable(watts) || watts.Value <= 0) return null;
            double current = Math.Min(100.0, sample.Stored.Value * 100 / sample.Full.Value);
            if (target <= current) return TimeSpan.Zero;
            int currentBand = Band(current);
            double hours = 0;
            ChargeBand currentHistory = preferences.Profile[currentBand];
            bool useHistory = DesignMatches(sample);
            double ratio = useHistory && currentHistory.Seconds >= 60
                ? Math.Max(0.5, Math.Min(1.7, watts.Value / currentHistory.Watts)) : 1;
            for (int i = currentBand; i < preferences.Profile.Length && current < target; i++)
            {
                double next = Math.Min(Boundaries[i + 1], target);
                ChargeBand learned = preferences.Profile[i];
                double rate = watts.Value;
                if (i != currentBand)
                {
                    if (useHistory && learned.Seconds >= 60 && learned.Watts > 0)
                    {
                        rate = learned.Watts * ratio;
                        learnedBands++;
                    }
                    else unknownBands++;
                }
                hours += (next - current) / 100 * sample.Full.Value / rate;
                current = next;
            }
            return Forecast.ToDuration(hours);
        }
    }

    sealed class AlertTracker
    {
        readonly HashSet<int> armed = new HashSet<int>();
        Sample previous;
        const double Hysteresis = 0.5;

        public void Reset()
        {
            armed.Clear();
            previous = null;
        }

        public List<Threshold> Observe(Sample sample, IEnumerable<Threshold> thresholds)
        {
            var fired = new List<Threshold>();
            if (!sample.Percent.HasValue || sample.Flow == Flow.NoBattery)
            {
                previous = null;
                return fired;
            }
            Sample last = previous;
            previous = sample;
            foreach (Threshold rule in thresholds)
            {
                if (!rule.Notify) continue;
                double direction = rule.Charge ? 1 : -1;
                double distance = (sample.Percent.Value - rule.Percent) * direction;
                if (distance <= -Hysteresis || (last == null && distance < 0)) armed.Add(rule.Key);
                bool active = sample.Flow == (rule.Charge ? Flow.Charging : Flow.Discharging);
                bool reachedAsChargingStopped = rule.Charge && sample.Flow == Flow.Paused &&
                    sample.OnAc == true && last != null && last.Flow == Flow.Charging;
                if (distance < 0 || (!active && !reachedAsChargingStopped) || last == null || !last.Percent.HasValue ||
                    (last.Percent.Value - rule.Percent) * direction >= 0 || !armed.Remove(rule.Key))
                    continue;
                fired.Add(rule);
            }
            return fired;
        }
    }
}
