using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Windows.Forms;

namespace Glance
{
    public enum GlanceMode
    {
        Peek = 0,
        Drawer = 1,
        Rail = 2,
        Pill = 3,
        Corner = 4,
        Classic = 5
    }

    public enum DockEdge
    {
        Left = 0,
        Right = 1,
        Top = 2,
        TopLeft = 3,
        TopRight = 4,
        BottomLeft = 5,
        BottomRight = 6
    }

    public static class AppMeta
    {
        public const string Repo = "dovletix/Glance";
        public const string RepoUrl = "https://github.com/dovletix/Glance";
        public const string TaskName = "Glance";
        public const string MutexName = @"Local\DovleGlanceMetrics";

        public static Version CurrentVersion
        {
            get
            {
                Version v = typeof(AppMeta).Assembly.GetName().Version;
                if (v == null) return new Version(2, 0, 0);
                return new Version(v.Major, v.Minor, v.Build < 0 ? 0 : v.Build);
            }
        }

        public static string VersionString
        {
            get { return CurrentVersion.ToString(3); }
        }
    }

    public static class AppLabels
    {
        public const string Title = "Метрики";
        public const string StatusActive = "Обновляется";
        public const string StatusWarmup = "Сбор данных";
        public const string StatusStalePrefix = "Нет обновления ";
        public const string StatusStaleSuffix = " с";
        public const string Cpu = "Процессор";
        public const string Ram = "Оперативная память";
        public const string Gpu = "Графика";
        public const string Vram = "Память видеокарты";
        public const string Disk = "Диск";
        public const string Net = "Сеть";
        public const string NetDown = "Скачивание";
        public const string NetUp = "Отдача";
        public const string Hung = "Не отвечают";
        public const string HungNone = "Нет";
        public const string TopCpu = "Нагрузка на процессор";
        public const string TopRam = "Нагрузка на память";
        public const string NoLeader = "Всё ровно";
        public const string EmptyRank = "Нет активности";

        public static string ModeName(GlanceMode mode)
        {
            switch (mode)
            {
                case GlanceMode.Peek: return "Авто-шторка";
                case GlanceMode.Drawer: return "Плашка";
                case GlanceMode.Rail: return "Рейка";
                case GlanceMode.Pill: return "Пилюля";
                case GlanceMode.Corner: return "Уголок";
                case GlanceMode.Classic: return "Классический";
                default: return "Авто-шторка";
            }
        }

        public static string EdgeName(DockEdge edge)
        {
            switch (edge)
            {
                case DockEdge.Left: return "Левый край";
                case DockEdge.Right: return "Правый край";
                case DockEdge.Top: return "Верх по центру";
                case DockEdge.TopLeft: return "Левый верхний угол";
                case DockEdge.TopRight: return "Правый верхний угол";
                case DockEdge.BottomLeft: return "Левый нижний угол";
                case DockEdge.BottomRight: return "Правый нижний угол";
                default: return "Левый край";
            }
        }
    }

    public static class Palette
    {
        public static readonly Color Bg = Color.FromArgb(14, 16, 22);
        public static readonly Color Surface = Color.FromArgb(20, 24, 36);
        public static readonly Color ControlBg = Color.FromArgb(29, 34, 49);
        public static readonly Color Text = Color.FromArgb(236, 238, 244);
        public static readonly Color Muted = Color.FromArgb(148, 156, 174);
        public static readonly Color Ok = Color.FromArgb(61, 214, 140);
        public static readonly Color Warn = Color.FromArgb(245, 196, 81);
        public static readonly Color Bad = Color.FromArgb(255, 92, 122);
        public static readonly Color NetDown = Color.FromArgb(56, 189, 248);
        public static readonly Color NetDownHot = Color.FromArgb(96, 165, 250);
        public static readonly Color NetUp = Color.FromArgb(45, 212, 191);
        public static readonly Color NetUpHot = Color.FromArgb(251, 191, 36);
        public static readonly Color BarBg = Color.FromArgb(38, 42, 56);
        public static readonly Color Line = Color.FromArgb(46, 50, 66);

        public static Color Level(double v)
        {
            if (v >= 90) return Bad;
            if (v >= 75) return Warn;
            return Ok;
        }
    }

    public sealed class Ease
    {
        public double Value;
        public bool On;

        public void Toward(double target, double dt)
        {
            if (!On)
            {
                Value = target;
                On = true;
                return;
            }
            if (dt <= 0) return;
            double k = 1.0 - Math.Exp(-dt / 0.20);
            Value = Value + (target - Value) * k;
            if (Math.Abs(target - Value) < 0.05) Value = target;
        }

        public void TowardFast(double target, double dt)
        {
            if (!On)
            {
                Value = target;
                On = true;
                return;
            }
            if (dt <= 0) return;
            double k = 1.0 - Math.Exp(-dt / 0.09);
            Value = Value + (target - Value) * k;
            if (Math.Abs(target - Value) < 0.004) Value = target;
        }

        public void Snap(double target)
        {
            Value = target;
            On = true;
        }
    }

    public sealed class Rank
    {
        public string Text = "";
        public double Share;
        public double Sort;
    }

    public sealed class RankBoard
    {
        public readonly List<Rank>[] Rows = new List<Rank>[6];

        public RankBoard()
        {
            for (int i = 0; i < 6; i++) Rows[i] = new List<Rank>();
        }
    }

    public sealed class Ring
    {
        public float[] V = new float[80];
        public int N;
        public int I;

        public void Push(float x)
        {
            V[I] = x;
            I = (I + 1) % V.Length;
            if (N < V.Length) N++;
        }
    }

    public sealed class FlowHit
    {
        public uint Pid;
        public string Name = "";
        public double Down;
        public double Up;
    }

    public sealed class Snapshot
    {
        public DateTime TakenUtc;
        public bool HasCpu;
        public double Cpu;
        public bool HasRam;
        public double RamPct;
        public double RamUsed;
        public double RamTotal;
        public bool HasGpu;
        public double Gpu;
        public bool HasTemp;
        public int Temp;
        public bool HasVram;
        public double VramPct;
        public double VramUsed;
        public double VramTotal;
        public string GpuName = "";
        public bool HasDisk;
        public double DiskBusy;
        public double DiskMBs;
        public bool HasNet;
        public double Down;
        public double Up;
        public string NetName = "";
        public string NetId = "";
        public double NetLinkMbps;
        public List<string> Grabbers = new List<string>();
        public List<FlowHit> Flows = new List<FlowHit>();
        public List<string> Hung = new List<string>();
        public List<string> TopName = new List<string>();
        public List<double> TopPct = new List<double>();
        public List<string> MemName = new List<string>();
        public List<double> MemMb = new List<double>();
        public RankBoard Ranks = new RankBoard();
    }

    public sealed class AlertInfo
    {
        public bool Active;
        public bool Critical;
        public string Headline = "";
        public string Detail = "";
        public double Ratio;
        public Color Accent = Palette.Ok;
    }

    public static class AppLog
    {
        public static string DataDir()
        {
            string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Glance");
            Directory.CreateDirectory(dir);
            return dir;
        }

        public static void Write(string msg)
        {
            try
            {
                string line = DateTime.Now.ToString("s", System.Globalization.CultureInfo.InvariantCulture) + " " + msg + Environment.NewLine;
                File.AppendAllText(Path.Combine(DataDir(), "log.txt"), line, System.Text.Encoding.UTF8);
            }
            catch { }
        }
    }

    public static class AppFonts
    {
        static System.Drawing.Text.PrivateFontCollection collection;
        static FontFamily family;

        public static void Load()
        {
            if (collection != null) return;
            collection = new System.Drawing.Text.PrivateFontCollection();
            string dir = Path.Combine(Path.GetDirectoryName(Application.ExecutablePath), "fonts");
            string regular = Path.Combine(dir, "Roboto-Regular.ttf");
            string bold = Path.Combine(dir, "Roboto-Bold.ttf");
            if (File.Exists(regular)) collection.AddFontFile(regular);
            if (File.Exists(bold)) collection.AddFontFile(bold);
            if (collection.Families != null && collection.Families.Length > 0) family = collection.Families[0];
        }

        public static Font Make(float px, FontStyle style)
        {
            Load();
            if (px < 8f) px = 8f;
            if (family != null)
            {
                FontStyle use = style;
                if (!family.IsStyleAvailable(use)) use = FontStyle.Regular;
                return new Font(family, px, use, GraphicsUnit.Pixel);
            }
            return new Font("Segoe UI", px, style, GraphicsUnit.Pixel);
        }
    }
}
