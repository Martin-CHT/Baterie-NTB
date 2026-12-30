using System;
using System.Reflection;
using System.Runtime.InteropServices;

namespace TokBaterie
{
    sealed class WindowsBattery
    {
        // The Windows Runtime projection is provided by .NET Framework on Windows 11.
        const string BatteryTypeName = "Windows.Devices.Power.Battery, Windows, ContentType=WindowsRuntime";
        static readonly Guid BatterySubgroup = new Guid("E73A048D-BF27-4F12-9731-8B2076E8891F");
        static readonly Guid CriticalThreshold = new Guid("9A66D8D7-4FF7-4EF9-B5A2-5A326CA2A469");
        ReportReader reader;
        DateTimeOffset lastPolicyRead, nextDetailedRead;
        int? criticalLevel;

        public Sample Read()
        {
            DateTimeOffset now = DateTimeOffset.UtcNow;
            SystemPowerStatus status;
            SystemPowerStatus? system = GetSystemPowerStatus(out status) ? status : (SystemPowerStatus?)null;
            Sample sample;
            try
            {
                if (reader == null && now >= nextDetailedRead) reader = new ReportReader(Type.GetType(BatteryTypeName, true));
                sample = reader == null ? Fallback(now, system) : reader.Read(now, system);
            }
            catch (Exception exception)
            {
                if (!IsTelemetryUnavailable(exception)) throw;
                reader = null; nextDetailedRead = now.AddSeconds(30);
                sample = Fallback(now, system);
            }
            if (now - lastPolicyRead > TimeSpan.FromSeconds(15) || now < lastPolicyRead)
            {
                lastPolicyRead = now;
                criticalLevel = ReadCriticalLevel();
            }
            sample.CriticalLevel = criticalLevel;
            sample.At = DateTimeOffset.UtcNow;
            return sample;
        }

        static bool IsTelemetryUnavailable(Exception exception)
        {
            return exception is TargetInvocationException || exception is COMException ||
                exception is TypeLoadException || exception is UnauthorizedAccessException ||
                exception is MissingMemberException || exception is InvalidCastException;
        }

        public static Sample Decode(DateTimeOffset now, SystemPowerStatus? system, string batteryStatus,
            int? capacity, int? full, int? design, int? rate)
        {
            Sample sample = Fallback(now, system);
            if (batteryStatus == "NotPresent") { sample.Flow = Flow.NoBattery; sample.Percent = null; sample.WindowsRemaining = null; return sample; }

            sample.Stored = Energy(capacity, true);
            sample.Full = Energy(full, false);
            sample.Design = Energy(design, false);
            sample.Watts = rate.HasValue && rate != int.MinValue && Math.Abs((long)rate.Value) <= 10000000 ? rate / 1000.0 : null;
            sample.Detailed = sample.Stored.HasValue || sample.Full.HasValue || sample.Design.HasValue || sample.Watts.HasValue;
            if (sample.Stored.HasValue && sample.Full.HasValue)
                sample.Percent = Math.Min(100.0, sample.Stored.Value * 100 / sample.Full.Value);

            if (sample.Watts > 0) sample.Flow = Flow.Charging;
            else if (sample.Watts < 0) sample.Flow = Flow.Discharging;
            else if (batteryStatus == "Charging") sample.Flow = Flow.Charging;
            else if (batteryStatus == "Discharging") sample.Flow = Flow.Discharging;
            else if (batteryStatus == "Idle") sample.Flow = Flow.Paused;
            return sample;
        }

        static double? Energy(int? milliwattHours, bool allowZero)
        {
            return milliwattHours >= (allowZero ? 0 : 1) && milliwattHours <= 10000000 ? milliwattHours / 1000.0 : null;
        }

        static int? ReadCriticalLevel()
        {
            IntPtr scheme;
            if (PowerGetActiveScheme(IntPtr.Zero, out scheme) != 0 || scheme == IntPtr.Zero) return null;
            try
            {
                Guid subgroup = BatterySubgroup;
                Guid setting = CriticalThreshold;
                uint index;
                uint status = PowerReadDCValueIndex(IntPtr.Zero, scheme, ref subgroup, ref setting, out index);
                return status == 0 && index <= 100 ? (int?)index : null;
            }
            finally { LocalFree(scheme); }
        }

        public static Sample Fallback(DateTimeOffset now, SystemPowerStatus? system)
        {
            var sample = new Sample { At = now, Flow = Flow.Unknown };
            if (!system.HasValue) return sample;
            SystemPowerStatus status = system.Value;
            if (status.BatteryLifePercent <= 100) sample.Percent = status.BatteryLifePercent;
            if (status.AcLineStatus < 2) sample.OnAc = status.AcLineStatus == 1;
            if (status.BatteryFlag != 255 && (status.BatteryFlag & 128) != 0) { sample.Flow = Flow.NoBattery; sample.Percent = null; }
            else if (status.BatteryFlag != 255 && (status.BatteryFlag & 8) != 0) sample.Flow = Flow.Charging;
            else if (sample.OnAc == false && sample.Percent.HasValue) sample.Flow = Flow.Discharging;
            else if (sample.OnAc == true && sample.Percent.HasValue) sample.Flow = Flow.Paused;
            if (sample.Flow == Flow.Discharging && status.BatteryLifeTime > 0 && status.BatteryLifeTime <= 7 * 86400)
                sample.WindowsRemaining = TimeSpan.FromSeconds(status.BatteryLifeTime);
            return sample;
        }

        sealed class ReportReader
        {
            readonly object battery;
            readonly MethodInfo getReport;
            readonly PropertyInfo status, capacity, full, design, rate;

            public ReportReader(Type batteryType)
            {
                battery = batteryType.GetProperty("AggregateBattery").GetValue(null, null);
                getReport = batteryType.GetMethod("GetReport");
                Type reportType = getReport.ReturnType;
                status = reportType.GetProperty("Status");
                capacity = reportType.GetProperty("RemainingCapacityInMilliwattHours");
                full = reportType.GetProperty("FullChargeCapacityInMilliwattHours");
                design = reportType.GetProperty("DesignCapacityInMilliwattHours");
                rate = reportType.GetProperty("ChargeRateInMilliwatts");
            }

            public Sample Read(DateTimeOffset now, SystemPowerStatus? system)
            {
                if (battery == null) return Fallback(now, system);
                object report = getReport.Invoke(battery, null);
                if (report == null) return Fallback(now, system);
                return Decode(now, system, status.GetValue(report, null).ToString(), (int?)capacity.GetValue(report, null),
                    (int?)full.GetValue(report, null), (int?)design.GetValue(report, null), (int?)rate.GetValue(report, null));
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct SystemPowerStatus
        {
            public byte AcLineStatus;
            public byte BatteryFlag;
            public byte BatteryLifePercent;
            public byte SystemStatusFlag;
            public uint BatteryLifeTime;
            public uint BatteryFullLifeTime;
        }

        [DllImport("kernel32.dll")]
        static extern bool GetSystemPowerStatus(out SystemPowerStatus status);

        [DllImport("powrprof.dll")]
        static extern uint PowerGetActiveScheme(IntPtr rootKey, out IntPtr activePolicyGuid);

        [DllImport("powrprof.dll")]
        static extern uint PowerReadDCValueIndex(IntPtr rootKey, IntPtr scheme, ref Guid subgroup, ref Guid setting, out uint value);

        [DllImport("kernel32.dll")]
        static extern IntPtr LocalFree(IntPtr pointer);
    }
}
