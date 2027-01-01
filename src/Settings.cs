using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace Glance
{
    public sealed class AppSettings
    {
        public GlanceMode Mode = GlanceMode.Peek;
        public string MonitorDevice = "";
        public DockEdge Edge = DockEdge.Left;
        public double OffsetFrac = 0.28;
        public bool HasClassicPos;
        public int ClassicX;
        public int ClassicY;
        public bool TopMost = true;
        public bool ClickThroughCalm = true;
        public bool ClickThroughManual = false;
        public bool Pinned = false;
        public bool PeekHung = true;
        public bool PeekCpu = true;
        public bool PeekGpu = true;
        public bool PeekTemp = true;
        public bool PeekVram = true;
        public bool PeekNet = true;
        public double? NetDownMaxMbps;
        public double? NetUpMaxMbps;
        public bool NetSqrtScale = true;
        public bool AutoUpdate = false;
        public DateTime LastUpdateCheckUtc = DateTime.MinValue;

        static readonly object SaveGate = new object();
        static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

        public AppSettings Clone()
        {
            return (AppSettings)MemberwiseClone();
        }

        public static string SettingsPath()
        {
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "Glance", "window.txt");
        }

        public static AppSettings Load()
        {
            AppSettings settings = new AppSettings();
            Dictionary<string, string> values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                foreach (string line in File.ReadAllLines(SettingsPath(), Encoding.UTF8))
                {
                    int eq = line.IndexOf('=');
                    if (eq > 0) values[line.Substring(0, eq).Trim()] = line.Substring(eq + 1).Trim();
                }
            }
            catch (Exception ex)
            {
                if (!(ex is FileNotFoundException) && !(ex is DirectoryNotFoundException))
                    AppLog.Write("settings load " + ex.Message);
                return settings;
            }

            string mode;
            if (!values.TryGetValue("Mode", out mode))
            {
                int x, y;
                if (TryReadInt(values, "X", out x) && TryReadInt(values, "Y", out y))
                {
                    settings.ClassicX = x;
                    settings.ClassicY = y;
                    settings.HasClassicPos = true;
                }
                settings.ClickThroughManual = ReadBool(values, "ClickThrough", settings.ClickThroughManual);
                return settings;
            }

            GlanceMode parsedMode;
            if (Enum.TryParse(mode, true, out parsedMode) && Enum.IsDefined(typeof(GlanceMode), parsedMode))
                settings.Mode = parsedMode;
            string value;
            if (values.TryGetValue("MonitorDevice", out value)) settings.MonitorDevice = value;
            DockEdge edge;
            if (values.TryGetValue("Edge", out value) && Enum.TryParse(value, true, out edge) &&
                Enum.IsDefined(typeof(DockEdge), edge))
                settings.Edge = edge;
            double offset;
            if (values.TryGetValue("OffsetFrac", out value) && double.TryParse(value, NumberStyles.Float, Invariant, out offset))
                settings.OffsetFrac = ClampOffset(offset);
            bool hasX = TryReadInt(values, "ClassicX", out settings.ClassicX) ||
                TryReadInt(values, "X", out settings.ClassicX);
            bool hasY = TryReadInt(values, "ClassicY", out settings.ClassicY) ||
                TryReadInt(values, "Y", out settings.ClassicY);
            settings.HasClassicPos = hasX && hasY && ReadBool(values, "HasClassicPos", true);
            settings.TopMost = ReadBool(values, "TopMost", settings.TopMost);
            settings.ClickThroughCalm = ReadBool(values, "ClickThroughCalm", settings.ClickThroughCalm);
            settings.ClickThroughManual = ReadBool(values, "ClickThroughManual",
                ReadBool(values, "ClickThrough", settings.ClickThroughManual));
            settings.Pinned = ReadBool(values, "Pinned", settings.Pinned);
            settings.PeekHung = ReadBool(values, "PeekHung", settings.PeekHung);
            settings.PeekCpu = ReadBool(values, "PeekCpu", settings.PeekCpu);
            settings.PeekGpu = ReadBool(values, "PeekGpu", settings.PeekGpu);
            settings.PeekTemp = ReadBool(values, "PeekTemp", settings.PeekTemp);
            settings.PeekVram = ReadBool(values, "PeekVram", settings.PeekVram);
            settings.PeekNet = ReadBool(values, "PeekNet", settings.PeekNet);
            settings.NetDownMaxMbps = ReadLimit(values, "NetDownMaxMbps");
            settings.NetUpMaxMbps = ReadLimit(values, "NetUpMaxMbps");
            settings.NetSqrtScale = ReadBool(values, "NetSqrtScale", settings.NetSqrtScale);
            settings.AutoUpdate = ReadBool(values, "AutoUpdate", settings.AutoUpdate);
            DateTime checkedUtc;
            if (values.TryGetValue("LastUpdateCheckUtc", out value) &&
                DateTime.TryParse(value, Invariant, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out checkedUtc))
                settings.LastUpdateCheckUtc = checkedUtc;
            return settings;
        }

        public void Save()
        {
            lock (SaveGate)
            {
                string path = SettingsPath();
                string temp = path + ".tmp";
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(path));
                    string[] lines =
                    {
                        "Mode=" + Mode,
                        "MonitorDevice=" + (MonitorDevice ?? ""),
                        "Edge=" + Edge,
                        "OffsetFrac=" + ClampOffset(OffsetFrac).ToString("R", Invariant),
                        "HasClassicPos=" + HasClassicPos,
                        "ClassicX=" + ClassicX.ToString(Invariant),
                        "ClassicY=" + ClassicY.ToString(Invariant),
                        "TopMost=" + TopMost,
                        "ClickThroughCalm=" + ClickThroughCalm,
                        "ClickThroughManual=" + ClickThroughManual,
                        "Pinned=" + Pinned,
                        "PeekHung=" + PeekHung,
                        "PeekCpu=" + PeekCpu,
                        "PeekGpu=" + PeekGpu,
                        "PeekTemp=" + PeekTemp,
                        "PeekVram=" + PeekVram,
                        "PeekNet=" + PeekNet,
                        "NetDownMaxMbps=" + FormatLimit(NetDownMaxMbps),
                        "NetUpMaxMbps=" + FormatLimit(NetUpMaxMbps),
                        "NetSqrtScale=" + NetSqrtScale,
                        "AutoUpdate=" + AutoUpdate,
                        "LastUpdateCheckUtc=" + LastUpdateCheckUtc.ToString("o", Invariant)
                    };
                    File.WriteAllLines(temp, lines, new UTF8Encoding(false));
                    if (File.Exists(path))
                    {
                        try
                        {
                            File.Replace(temp, path, null);
                            return;
                        }
                        catch (IOException) { }
                        catch (NotSupportedException) { }
                        File.Delete(path);
                    }
                    File.Move(temp, path);
                }
                catch (Exception ex) { AppLog.Write("settings save " + ex.Message); }
                finally
                {
                    try { File.Delete(temp); }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                }
            }
        }

        static bool TryReadInt(Dictionary<string, string> values, string key, out int result)
        {
            string value;
            values.TryGetValue(key, out value);
            return int.TryParse(value, NumberStyles.Integer, Invariant, out result);
        }

        static bool ReadBool(Dictionary<string, string> values, string key, bool fallback)
        {
            string value;
            if (!values.TryGetValue(key, out value)) return fallback;
            if (value == "1") return true;
            if (value == "0") return false;
            bool result;
            return bool.TryParse(value, out result) ? result : fallback;
        }

        static double ClampOffset(double value)
        {
            return double.IsNaN(value) ? 0.28 : Math.Max(0, Math.Min(1, value));
        }

        static bool IsValidLimit(double mbps)
        {
            return mbps > 0 && mbps <= 100000;
        }

        static double? ReadLimit(Dictionary<string, string> values, string key)
        {
            string value;
            double mbps;
            if (values.TryGetValue(key, out value) && double.TryParse(value, NumberStyles.Float, Invariant, out mbps) &&
                IsValidLimit(mbps))
                return mbps;
            return null;
        }

        static string FormatLimit(double? mbps)
        {
            return mbps.HasValue && IsValidLimit(mbps.Value) ? mbps.Value.ToString("R", Invariant) : "";
        }
    }
}
