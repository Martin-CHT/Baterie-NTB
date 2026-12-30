using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security;
using System.Xml;
using System.Xml.Serialization;

namespace TokBaterie
{
    public sealed class Threshold
    {
        public int Percent;
        public bool Charge, Notify;

        internal int Key { get { return Percent + (Charge ? 101 : 0); } }
        internal bool Standard
        {
            get { return Charge ? Percent == 80 || Percent == 100 : Percent == 0 || Percent == 30; }
        }

        public override string ToString()
        {
            return (Charge ? "↑  " : "↓  ") + Percent + " %  ·  " + (Charge ? "Nabíjení" : "Vybíjení");
        }
    }

    public sealed class ChargeBand
    {
        public double Watts, Seconds;
    }

    [XmlRoot("TokBaterie")]
    public sealed class Preferences
    {
        public int ChargeLimit;
        public int RefreshSeconds = 2;
        public bool Adaptive = true, AutomaticTheme = true, DarkTheme, AlwaysOnTop;
        public bool ExtraAlerts, AlertSound, RecordHistory = true;
        public bool AutoUpdateCheck = true;
        public bool AlertHigh = true, AlertRuntime = true, AlertAC = true, AlertIdle = true, AlertACDrain = true, AlertCapacity = true, AlertDeadline = true;
        public int HighWatts = 40, LowMinutes = 15, AlertDelay = 30;
        public int BadgeMode, FontPercent = 100, CompactOpacity = 95;
        public int WindowX, WindowY, WindowWidth, WindowHeight, LastTab;
        public int DesiredHour = 18, DesiredMinute;
        public double AlertHealthDrop = 2;
        public int GraphMinutes = 30;
        public bool CloseToTray = true;
        public bool KeepTaskbarOnClose = true;
        public List<Threshold> Thresholds;
        public ChargeBand[] Profile;
        public double TrainedDesign;

        internal static Preferences Default()
        {
            var preferences = new Preferences();
            preferences.Normalize();
            return preferences;
        }

        internal void ClearProfile()
        {
            Profile = new ChargeBand[ChargeProfile.Boundaries.Length - 1];
            for (int i = 0; i < Profile.Length; i++) Profile[i] = new ChargeBand();
            TrainedDesign = 0;
        }

        internal void Normalize()
        {
            if (BadgeMode < 0 || BadgeMode > 4) BadgeMode = 0;
            if (FontPercent < 85 || FontPercent > 125) FontPercent = 100;
            if (CompactOpacity < 50 || CompactOpacity > 100) CompactOpacity = 95;
            if (HighWatts < 1 || HighWatts > 500) HighWatts = 40;
            if (LowMinutes < 1 || LowMinutes > 180) LowMinutes = 15;
            if (AlertDelay < 5 || AlertDelay > 300) AlertDelay = 30;
            if (DesiredHour < 0 || DesiredHour > 23) DesiredHour = 18;
            if (DesiredMinute < 0 || DesiredMinute > 59) DesiredMinute = 0;
            if (!(AlertHealthDrop >= 0.1 && AlertHealthDrop <= 50)) AlertHealthDrop = 2;
            if (LastTab < 0 || LastTab > 6) LastTab = 0;
            if (ChargeLimit < 0 || ChargeLimit > 100) ChargeLimit = 0;
            if (RefreshSeconds < 1 || RefreshSeconds > 30) RefreshSeconds = 2;
            if (!PowerPlot.Ranges.Contains(GraphMinutes)) GraphMinutes = 30;
            var rules = new Dictionary<int, Threshold>();
            if (Thresholds != null)
            {
                foreach (Threshold rule in Thresholds)
                    if (rule != null && rule.Percent >= 0 && rule.Percent <= 100) rules[rule.Key] = rule;
            }
            foreach (Threshold rule in StandardThresholds())
                if (!rules.ContainsKey(rule.Key)) rules.Add(rule.Key, rule);
            Thresholds = rules.Values.ToList();
            Sort();

            if (Profile == null || Profile.Length != ChargeProfile.Boundaries.Length - 1) ClearProfile();
            if (!(TrainedDesign >= 0 && TrainedDesign <= 10000)) TrainedDesign = 0;
            for (int i = 0; i < Profile.Length; i++)
            {
                ChargeBand band = Profile[i];
                if (band == null || !(band.Seconds > 0 && band.Seconds <= 1200 && band.Watts > 0 && band.Watts <= 10000))
                    Profile[i] = new ChargeBand();
            }
        }

        internal void Sort()
        {
            Thresholds = Thresholds.OrderBy(rule => rule.Charge)
                .ThenBy(rule => rule.Charge ? rule.Percent : -rule.Percent).ToList();
        }

        static Threshold[] StandardThresholds()
        {
            return new[]
            {
                new Threshold { Percent = 30, Notify = true },
                new Threshold { Percent = 0 },
                new Threshold { Percent = 80, Charge = true, Notify = true },
                new Threshold { Percent = 100, Charge = true }
            };
        }
    }

    sealed class PreferencesFile
    {
        static readonly XmlSerializer Serializer = new XmlSerializer(typeof(Preferences));
        readonly string filePath;
        public bool LoadFailed { get; private set; }

        public PreferencesFile(string filePath)
        {
            this.filePath = filePath;
        }

        public static PreferencesFile ForCurrentUser()
        {
            return new PreferencesFile(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "TokBaterie", "nastaveni.xml"));
        }

        public Preferences Load()
        {
            try
            {
                if (!File.Exists(filePath)) return Preferences.Default();
                using (var stream = File.OpenRead(filePath))
                using (var reader = XmlReader.Create(stream, new XmlReaderSettings
                    { DtdProcessing = DtdProcessing.Prohibit, MaxCharactersInDocument = 100000 }))
                {
                    var preferences = (Preferences)Serializer.Deserialize(reader);
                    preferences.Normalize();
                    return preferences;
                }
            }
            catch (Exception exception)
            {
                if (!Expected(exception)) throw;
                LoadFailed = true;
                return Preferences.Default();
            }
        }

        public bool TrySave(Preferences preferences)
        {
            string temporary = filePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(filePath));
                using (FileStream stream = File.Create(temporary)) Serializer.Serialize(stream, preferences);
                if (File.Exists(filePath))
                {
                    string backup = LoadFailed ? filePath + ".zaloha-" + Guid.NewGuid().ToString("N") : null;
                    File.Replace(temporary, filePath, backup);
                }
                else File.Move(temporary, filePath);
                LoadFailed = false;
                return true;
            }
            catch (Exception exception)
            {
                if (!Expected(exception)) throw;
                try { File.Delete(temporary); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
                return false;
            }
        }

        static bool Expected(Exception exception)
        {
            return exception is IOException || exception is UnauthorizedAccessException || exception is InvalidOperationException ||
                exception is XmlException || exception is SecurityException;
        }
    }
}
