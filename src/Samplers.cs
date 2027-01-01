using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Windows.Forms;
using Microsoft.Win32;

namespace Glance
{
    sealed class Sampler
    {
        ulong prevIdle, prevTotal;
        bool hasCpu;
        bool elevated;
        DiskReader disk = new DiskReader();
        GpuReader gpu = new GpuReader();
        NetReader net = new NetReader();
        ProcReader procs = new ProcReader();
        bool gpuTried;
        bool diskTried;
        List<string> holdHung = new List<string>();
        List<string> holdTop = new List<string>();
        List<double> holdPct = new List<double>();
        List<string> holdMem = new List<string>();
        List<double> holdMemMb = new List<double>();
        RankBoard holdRanks = new RankBoard();

        public Sampler()
        {
            try
            {
                WindowsIdentity id = WindowsIdentity.GetCurrent();
                WindowsPrincipal principal = new WindowsPrincipal(id);
                elevated = principal.IsInRole(WindowsBuiltInRole.Administrator);
            }
            catch { elevated = false; }
        }

        public Snapshot Collect(bool processes)
        {
            Snapshot s = new Snapshot();
            s.TakenUtc = DateTime.UtcNow;
            ReadCpu(s);
            ReadRam(s);
            if (!gpuTried)
            {
                gpuTried = true;
                try
                {
                    if (!gpu.Init()) MainFormLog("gpu init failed");
                }
                catch (Exception ex) { MainFormLog("gpu " + ex.GetType().Name + " " + ex.Message); }
            }
            int util, temp;
            double vu, vt;
            bool hasUtil, hasTemp, hasVram;
            if (gpu.TrySample(out util, out temp, out vu, out vt, out hasUtil, out hasTemp, out hasVram))
            {
                s.GpuName = gpu.Name;
                s.HasGpu = hasUtil;
                s.Gpu = util;
                s.HasTemp = hasTemp;
                s.Temp = temp;
                s.HasVram = hasVram;
                s.VramUsed = vu;
                s.VramTotal = vt;
                if (vt > 0.01) s.VramPct = vu / vt * 100.0;
            }
            if (!diskTried)
            {
                diskTried = true;
                try
                {
                    if (!disk.Init()) MainFormLog("disk init failed");
                }
                catch (Exception ex) { MainFormLog("disk " + ex.GetType().Name + " " + ex.Message); }
            }
            double busy, mbs;
            if (disk.TrySample(out busy, out mbs))
            {
                s.HasDisk = true;
                s.DiskBusy = busy;
                s.DiskMBs = mbs;
            }
            double down, up;
            double linkMbps;
            string netName, netId;
            if (net.TrySample(out down, out up, out netName, out netId, out linkMbps))
            {
                s.HasNet = true;
                s.Down = down;
                s.Up = up;
                s.NetName = netName;
                s.NetId = netId;
                s.NetLinkMbps = linkMbps;
            }
            if (processes)
            {
                procs.Sample(s.Hung, s.TopName, s.TopPct, s.MemName, s.MemMb, s.Ranks);
                try { gpu.FillRanks(procs, s.Ranks.Rows[2], s.Ranks.Rows[3]); }
                catch (Exception ex) { MainFormLog("gpu ranks " + ex.GetType().Name); }
                holdHung = s.Hung;
                holdTop = s.TopName;
                holdPct = s.TopPct;
                holdMem = s.MemName;
                holdMemMb = s.MemMb;
            }
            else
            {
                s.Hung = holdHung;
                s.TopName = holdTop;
                s.TopPct = holdPct;
                s.MemName = holdMem;
                s.MemMb = holdMemMb;
            }
            if (elevated)
            {
                try { net.SampleFlows(); }
                catch (Exception ex) { MainFormLog("flows " + ex.GetType().Name + " " + ex.Message); }
                for (int i = 0; i < net.Hot.Count; i++)
                {
                    PidRate rate = net.Hot[i];
                    FlowHit hit = new FlowHit();
                    hit.Pid = rate.Pid;
                    hit.Name = procs.NameOf(rate.Pid);
                    hit.Down = rate.Down;
                    hit.Up = rate.Up;
                    s.Flows.Add(hit);
                }
            }
            if (processes) holdRanks = s.Ranks;
            else s.Ranks = holdRanks;
            if (elevated && s.Ranks != null) s.Ranks.Rows[5] = BuildNetRanks();
            return s;
        }

        List<Rank> BuildNetRanks()
        {
            List<Rank> dst = new List<Rank>();
            Dictionary<string, double[]> by = new Dictionary<string, double[]>();
            for (int i = 0; i < net.Ranked.Count; i++)
            {
                PidRate rate = net.Ranked[i];
                string name = procs.NameOf(rate.Pid);
                double[] a;
                if (!by.TryGetValue(name, out a))
                {
                    a = new double[2];
                    by[name] = a;
                }
                a[0] += rate.Down;
                a[1] += rate.Up;
            }
            List<Rank> tmp = new List<Rank>();
            foreach (KeyValuePair<string, double[]> kv in by)
            {
                Rank r = new Rank();
                r.Text = NetLine(kv.Key, kv.Value[0], kv.Value[1]);
                r.Share = (kv.Value[0] >= 5 || kv.Value[1] >= 5) ? 76 : -1;
                r.Sort = kv.Value[0] + kv.Value[1];
                tmp.Add(r);
            }
            tmp.Sort(delegate(Rank a, Rank b) { return b.Sort.CompareTo(a.Sort); });
            int n = tmp.Count > 5 ? 5 : tmp.Count;
            for (int i = 0; i < n; i++) dst.Add(tmp[i]);
            return dst;
        }

        static string NetLine(string name, double down, double up)
        {
            if (string.IsNullOrEmpty(name)) name = "Процесс";
            CultureInfo ru = CultureInfo.GetCultureInfo("ru-RU");
            string d = down.ToString("0.0", ru);
            string u = up.ToString("0.0", ru);
            if (down >= 5 && up >= 5) return name + "   ↓ " + d + "   ↑ " + u + " Мбит/с";
            if (down >= up) return name + "   ↓ " + d + " Мбит/с";
            return name + "   ↑ " + u + " Мбит/с";
        }

        void ReadCpu(Snapshot s)
        {
            FILETIME idle, kernel, user;
            if (!GetSystemTimes(out idle, out kernel, out user)) return;
            ulong idleNow = ToULong(idle);
            ulong totalNow = ToULong(kernel) + ToULong(user);
            if (hasCpu && totalNow > prevTotal)
            {
                double dTot = totalNow - prevTotal;
                double dIdle = idleNow - prevIdle;
                double pct = (1.0 - dIdle / dTot) * 100.0;
                if (pct < 0) pct = 0;
                if (pct > 100) pct = 100;
                s.HasCpu = true;
                s.Cpu = pct;
            }
            prevIdle = idleNow;
            prevTotal = totalNow;
            hasCpu = true;
        }

        static void ReadRam(Snapshot s)
        {
            MEMORYSTATUSEX m = new MEMORYSTATUSEX();
            m.dwLength = (uint)Marshal.SizeOf(typeof(MEMORYSTATUSEX));
            if (!GlobalMemoryStatusEx(ref m)) return;
            s.HasRam = true;
            s.RamPct = m.dwMemoryLoad;
            s.RamTotal = m.ullTotalPhys / 1073741824.0;
            s.RamUsed = (m.ullTotalPhys - m.ullAvailPhys) / 1073741824.0;
        }

        static void MainFormLog(string msg)
        {
            try
            {
                string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Glance");
                Directory.CreateDirectory(dir);
                File.AppendAllText(Path.Combine(dir, "log.txt"),
                    DateTime.Now.ToString("s", CultureInfo.InvariantCulture) + " " + msg + Environment.NewLine, Encoding.UTF8);
            }
            catch { }
        }

        static ulong ToULong(FILETIME ft)
        {
            return ((ulong)ft.dwHighDateTime << 32) | ft.dwLowDateTime;
        }

        [DllImport("kernel32.dll")]
        static extern bool GetSystemTimes(out FILETIME idle, out FILETIME kernel, out FILETIME user);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX lpBuffer);
    }

    [StructLayout(LayoutKind.Sequential)]
    struct FILETIME
    {
        public uint dwLowDateTime;
        public uint dwHighDateTime;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct MEMORYSTATUSEX
    {
        public uint dwLength;
        public uint dwMemoryLoad;
        public ulong ullTotalPhys;
        public ulong ullAvailPhys;
        public ulong ullTotalPageFile;
        public ulong ullAvailPageFile;
        public ulong ullTotalVirtual;
        public ulong ullAvailVirtual;
        public ulong ullAvailExtendedVirtual;
    }

    sealed class GpuReader
    {
        IntPtr device;
        bool ready;
        public string Name = "";

        public bool Init()
        {
            if (nvmlInit_v2() != 0) return false;
            uint count = 0;
            if (nvmlDeviceGetCount_v2(ref count) != 0 || count == 0) return false;
            IntPtr best = IntPtr.Zero;
            ulong bestMem = 0;
            string bestName = "";
            bool bestGeForce = false;
            for (uint i = 0; i < count; i++)
            {
                IntPtr h;
                if (nvmlDeviceGetHandleByIndex_v2(i, out h) != 0) continue;
                byte[] buf = new byte[128];
                string name = "";
                if (nvmlDeviceGetName(h, buf, (uint)buf.Length) == 0)
                {
                    int len = Array.IndexOf(buf, (byte)0);
                    if (len < 0) len = buf.Length;
                    name = Encoding.ASCII.GetString(buf, 0, len);
                }
                NvmlMemory mem;
                ulong total = 0;
                if (nvmlDeviceGetMemoryInfo(h, out mem) == 0) total = mem.Total;
                bool ge = name.IndexOf("GeForce", StringComparison.OrdinalIgnoreCase) >= 0;
                if (best == IntPtr.Zero || (ge && !bestGeForce) || (ge == bestGeForce && total > bestMem))
                {
                    best = h;
                    bestMem = total;
                    bestName = name;
                    bestGeForce = ge;
                }
            }
            if (best == IntPtr.Zero) return false;
            device = best;
            Name = Short(bestName);
            ready = true;
            return true;
        }

        static string Short(string name)
        {
            if (string.IsNullOrEmpty(name)) return "Видеокарта";
            string n = name.Replace("NVIDIA GeForce ", "");
            if (n.Length > 22) n = n.Substring(0, 22);
            return n;
        }

        public bool TrySample(out int util, out int temp, out double usedGb, out double totalGb, out bool hasUtil, out bool hasTemp, out bool hasVram)
        {
            util = 0;
            temp = 0;
            usedGb = 0;
            totalGb = 0;
            hasUtil = false;
            hasTemp = false;
            hasVram = false;
            if (!ready) return false;
            NvmlUtilization u;
            if (nvmlDeviceGetUtilizationRates(device, out u) == 0)
            {
                util = (int)u.Gpu;
                hasUtil = true;
            }
            uint t;
            if (nvmlDeviceGetTemperature(device, 0, out t) == 0)
            {
                temp = (int)t;
                hasTemp = true;
            }
            NvmlMemory m;
            if (nvmlDeviceGetMemoryInfo(device, out m) == 0 && m.Total > 0)
            {
                usedGb = m.Used / 1073741824.0;
                totalGb = m.Total / 1073741824.0;
                hasVram = true;
            }
            return hasUtil || hasTemp || hasVram;
        }

        public void FillRanks(ProcReader procs, List<Rank> gpu, List<Rank> vram)
        {
            if (!ready || procs == null) return;
            if (gpu != null) FillUtil(procs, gpu);
            if (vram != null) FillVram(procs, vram);
        }

        void FillUtil(ProcReader procs, List<Rank> dst)
        {
            uint count = 0;
            int rc = nvmlDeviceGetProcessUtilization(device, IntPtr.Zero, ref count, lastUtil);
            if ((rc != 0 && rc != 7) || count == 0 || count > 128) return;
            int stride = Marshal.SizeOf(typeof(NvmlProcUtil));
            IntPtr buf = Marshal.AllocHGlobal((int)count * stride);
            try
            {
                rc = nvmlDeviceGetProcessUtilization(device, buf, ref count, lastUtil);
                if (rc != 0) return;
                Dictionary<uint, uint> byPid = new Dictionary<uint, uint>();
                ulong newest = lastUtil;
                for (uint i = 0; i < count; i++)
                {
                    IntPtr p = new IntPtr(buf.ToInt64() + (long)i * stride);
                    NvmlProcUtil s = (NvmlProcUtil)Marshal.PtrToStructure(p, typeof(NvmlProcUtil));
                    if (s.TimeStamp > newest) newest = s.TimeStamp;
                    if (s.Pid == 0) continue;
                    uint have;
                    if (!byPid.TryGetValue(s.Pid, out have) || s.SmUtil > have) byPid[s.Pid] = s.SmUtil;
                }
                lastUtil = newest;
                Dictionary<string, double> byName = new Dictionary<string, double>();
                foreach (KeyValuePair<uint, uint> kv in byPid)
                {
                    if (kv.Value < 1) continue;
                    string name = procs.NameOf(kv.Key);
                    double have;
                    if (!byName.TryGetValue(name, out have)) have = 0;
                    have += kv.Value;
                    if (have > 100) have = 100;
                    byName[name] = have;
                }
                PutGpu(byName, dst, true);
            }
            finally { Marshal.FreeHGlobal(buf); }
        }

        void FillVram(ProcReader procs, List<Rank> dst)
        {
            Dictionary<uint, double> pids = ReadDedicated();
            if (pids.Count == 0) return;
            Dictionary<string, double> byName = new Dictionary<string, double>();
            foreach (KeyValuePair<uint, double> kv in pids)
            {
                if (kv.Key == 0 || kv.Key == 4) continue;
                if (kv.Value < 16) continue;
                string name = procs.NameOf(kv.Key);
                double have;
                if (!byName.TryGetValue(name, out have)) have = 0;
                byName[name] = have + kv.Value;
            }
            PutGpu(byName, dst, false);
        }

        Dictionary<uint, double> ReadDedicated()
        {
            Dictionary<uint, double> empty = new Dictionary<uint, double>();
            uint chars = 0;
            int rc = PdhExpandWildCardPath(null, @"\GPU Process Memory(*)\Dedicated Usage", IntPtr.Zero, ref chars, 0);
            if (chars < 2 || chars > 200000) return empty;
            IntPtr list = Marshal.AllocHGlobal((int)chars * 2);
            IntPtr query = IntPtr.Zero;
            try
            {
                rc = PdhExpandWildCardPath(null, @"\GPU Process Memory(*)\Dedicated Usage", list, ref chars, 0);
                if (rc != 0) return empty;
                List<string> paths = new List<string>();
                int offset = 0;
                while (offset < (int)chars)
                {
                    string path = Marshal.PtrToStringUni(new IntPtr(list.ToInt64() + offset * 2));
                    if (string.IsNullOrEmpty(path)) break;
                    paths.Add(path);
                    offset += path.Length + 1;
                }
                if (paths.Count == 0) return empty;
                if (PdhOpenQuery(null, IntPtr.Zero, out query) != 0) return empty;
                List<IntPtr> counters = new List<IntPtr>();
                List<uint> counterPids = new List<uint>();
                List<string> counterLuids = new List<string>();
                for (int i = 0; i < paths.Count; i++)
                {
                    uint pid;
                    string luid;
                    if (!ParseGpuInstance(paths[i], out pid, out luid)) continue;
                    IntPtr counter;
                    if (PdhAddEnglishCounter(query, paths[i], IntPtr.Zero, out counter) != 0) continue;
                    counters.Add(counter);
                    counterPids.Add(pid);
                    counterLuids.Add(luid);
                }
                if (counters.Count == 0) return empty;
                if (PdhCollectQueryData(query) != 0) return empty;
                Dictionary<string, double> luidSum = new Dictionary<string, double>();
                Dictionary<string, Dictionary<uint, double>> luidPid = new Dictionary<string, Dictionary<uint, double>>();
                for (int i = 0; i < counters.Count; i++)
                {
                    PdhFmt v;
                    if (PdhGetFormattedCounterValue(counters[i], 0x200, IntPtr.Zero, out v) != 0) continue;
                    if (v.doubleValue <= 0) continue;
                    double mb = v.doubleValue / 1048576.0;
                    string luid = counterLuids[i];
                    double sum;
                    if (!luidSum.TryGetValue(luid, out sum)) sum = 0;
                    luidSum[luid] = sum + mb;
                    Dictionary<uint, double> bucket;
                    if (!luidPid.TryGetValue(luid, out bucket))
                    {
                        bucket = new Dictionary<uint, double>();
                        luidPid[luid] = bucket;
                    }
                    double have;
                    if (!bucket.TryGetValue(counterPids[i], out have)) have = 0;
                    bucket[counterPids[i]] = have + mb;
                }
                string best = "";
                double bestSum = -1;
                foreach (KeyValuePair<string, double> kv in luidSum)
                {
                    if (kv.Value > bestSum)
                    {
                        bestSum = kv.Value;
                        best = kv.Key;
                    }
                }
                Dictionary<uint, double> found;
                if (best.Length == 0 || !luidPid.TryGetValue(best, out found)) return empty;
                return found;
            }
            finally
            {
                if (query != IntPtr.Zero) PdhCloseQuery(query);
                Marshal.FreeHGlobal(list);
            }
        }

        static bool ParseGpuInstance(string path, out uint pid, out string luid)
        {
            pid = 0;
            luid = "";
            int pidAt = path.IndexOf("pid_", StringComparison.OrdinalIgnoreCase);
            int luidAt = path.IndexOf("_luid_", StringComparison.OrdinalIgnoreCase);
            int physAt = path.IndexOf("_phys_", StringComparison.OrdinalIgnoreCase);
            if (pidAt < 0 || luidAt < 0 || physAt < 0 || luidAt <= pidAt) return false;
            string pidText = path.Substring(pidAt + 4, luidAt - (pidAt + 4));
            if (!uint.TryParse(pidText, NumberStyles.Integer, CultureInfo.InvariantCulture, out pid)) return false;
            luid = path.Substring(luidAt + 6, physAt - (luidAt + 6));
            return luid.Length > 0;
        }

        void ReadProcs(ProcQuery query, Dictionary<uint, ulong> byPid)
        {
            if (query == null) return;
            uint count = 0;
            int rc = query(device, ref count, IntPtr.Zero);
            if ((rc != 0 && rc != 7) || count == 0 || count > 128) return;
            int stride = Marshal.SizeOf(typeof(NvmlProcInfo));
            IntPtr buf = Marshal.AllocHGlobal((int)count * stride);
            try
            {
                rc = query(device, ref count, buf);
                if (rc != 0) return;
                for (uint i = 0; i < count; i++)
                {
                    IntPtr p = new IntPtr(buf.ToInt64() + (long)i * stride);
                    NvmlProcInfo info = (NvmlProcInfo)Marshal.PtrToStructure(p, typeof(NvmlProcInfo));
                    if (info.Pid == 0 || info.Used == ulong.MaxValue) continue;
                    ulong have;
                    if (!byPid.TryGetValue(info.Pid, out have) || info.Used > have) byPid[info.Pid] = info.Used;
                }
            }
            finally { Marshal.FreeHGlobal(buf); }
        }

        static void PutGpu(Dictionary<string, double> map, List<Rank> dst, bool percent)
        {
            dst.Clear();
            List<KeyValuePair<string, double>> items = new List<KeyValuePair<string, double>>();
            foreach (KeyValuePair<string, double> kv in map) items.Add(kv);
            items.Sort(delegate(KeyValuePair<string, double> a, KeyValuePair<string, double> b) { return b.Value.CompareTo(a.Value); });
            int n = items.Count > 5 ? 5 : items.Count;
            CultureInfo ru = CultureInfo.GetCultureInfo("ru-RU");
            for (int i = 0; i < n; i++)
            {
                Rank r = new Rank();
                if (percent)
                {
                    r.Text = ((int)Math.Round(items[i].Value)).ToString(CultureInfo.InvariantCulture) + "%   " + items[i].Key;
                    r.Share = items[i].Value;
                }
                else
                {
                    double mb = items[i].Value;
                    string label = mb >= 1024 ? (mb / 1024.0).ToString("0.0", ru) + " ГБ" : ((int)Math.Round(mb)).ToString(CultureInfo.InvariantCulture) + " МБ";
                    r.Text = label + "   " + items[i].Key;
                    r.Share = -1;
                }
                dst.Add(r);
            }
        }

        delegate int ProcQuery(IntPtr device, ref uint count, IntPtr infos);

        ulong lastUtil;

        [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl)]
        static extern int nvmlDeviceGetProcessUtilization(IntPtr device, IntPtr samples, ref uint count, ulong lastSeen);

        [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl)]
        static extern int nvmlDeviceGetGraphicsRunningProcesses_v3(IntPtr device, ref uint count, IntPtr infos);

        [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl)]
        static extern int nvmlDeviceGetComputeRunningProcesses_v3(IntPtr device, ref uint count, IntPtr infos);

        [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl)]
        static extern int nvmlInit_v2();

        [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl)]
        static extern int nvmlDeviceGetCount_v2(ref uint count);

        [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl)]
        static extern int nvmlDeviceGetHandleByIndex_v2(uint index, out IntPtr device);

        [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl)]
        static extern int nvmlDeviceGetName(IntPtr device, byte[] name, uint length);

        [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl)]
        static extern int nvmlDeviceGetUtilizationRates(IntPtr device, out NvmlUtilization util);

        [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl)]
        static extern int nvmlDeviceGetTemperature(IntPtr device, uint sensor, out uint temp);

        [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl)]
        static extern int nvmlDeviceGetMemoryInfo(IntPtr device, out NvmlMemory mem);

        [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
        static extern int PdhOpenQuery(string src, IntPtr user, out IntPtr query);

        [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
        static extern int PdhAddEnglishCounter(IntPtr query, string path, IntPtr user, out IntPtr counter);

        [DllImport("pdh.dll")]
        static extern int PdhCollectQueryData(IntPtr query);

        [DllImport("pdh.dll")]
        static extern int PdhGetFormattedCounterValue(IntPtr counter, int format, IntPtr type, out PdhFmt value);

        [DllImport("pdh.dll")]
        static extern int PdhCloseQuery(IntPtr query);

        [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
        static extern int PdhExpandWildCardPath(string src, string path, IntPtr list, ref uint size, uint flags);
    }

    [StructLayout(LayoutKind.Sequential)]
    struct NvmlUtilization
    {
        public uint Gpu;
        public uint Memory;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct NvmlProcUtil
    {
        public uint Pid;
        public ulong TimeStamp;
        public uint SmUtil;
        public uint MemUtil;
        public uint EncUtil;
        public uint DecUtil;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct NvmlProcInfo
    {
        public uint Pid;
        public ulong Used;
        public uint GpuInstanceId;
        public uint ComputeInstanceId;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct NvmlMemory
    {
        public ulong Total;
        public ulong Free;
        public ulong Used;
    }

    sealed class DiskReader
    {
        IntPtr query;
        IntPtr idle;
        IntPtr bytes;
        bool ready;
        int warmup;

        public bool Init()
        {
            if (PdhOpenQuery(null, IntPtr.Zero, out query) != 0) return false;
            int a = PdhAddEnglishCounter(query, @"\PhysicalDisk(_Total)\% Idle Time", IntPtr.Zero, out idle);
            int b = PdhAddEnglishCounter(query, @"\PhysicalDisk(_Total)\Disk Bytes/sec", IntPtr.Zero, out bytes);
            if (a != 0 || b != 0) return false;
            PdhCollectQueryData(query);
            ready = true;
            return true;
        }

        public bool TrySample(out double busy, out double mbps)
        {
            busy = 0;
            mbps = 0;
            if (!ready) return false;
            int rc = PdhCollectQueryData(query);
            if (rc != 0) return false;
            warmup++;
            if (warmup < 2) return false;
            PdhFmt v;
            bool ok = false;
            if (PdhGetFormattedCounterValue(idle, 0x200, IntPtr.Zero, out v) == 0)
            {
                busy = 100.0 - v.doubleValue;
                if (busy < 0) busy = 0;
                if (busy > 100) busy = 100;
                ok = true;
            }
            if (PdhGetFormattedCounterValue(bytes, 0x200, IntPtr.Zero, out v) == 0)
            {
                mbps = v.doubleValue / 1048576.0;
                if (mbps < 0) mbps = 0;
                ok = true;
            }
            return ok;
        }

        [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
        static extern int PdhOpenQuery(string src, IntPtr user, out IntPtr query);

        [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
        static extern int PdhAddEnglishCounter(IntPtr query, string path, IntPtr user, out IntPtr counter);

        [DllImport("pdh.dll")]
        static extern int PdhCollectQueryData(IntPtr query);

        [DllImport("pdh.dll")]
        static extern int PdhGetFormattedCounterValue(IntPtr counter, int format, IntPtr type, out PdhFmt value);
    }

    [StructLayout(LayoutKind.Explicit, Size = 16)]
    struct PdhFmt
    {
        [FieldOffset(0)] public uint CStatus;
        [FieldOffset(8)] public double doubleValue;
    }

    sealed class NetReader
    {
        Dictionary<string, long[]> prev = new Dictionary<string, long[]>();
        string previousId = "";
        long displayedSpeed;
        long pendingSpeed;
        int pendingSamples;
        DateTime prevT;
        bool hasPrev;
            public readonly List<PidRate> Hot = new List<PidRate>();
            public readonly List<PidRate> Ranked = new List<PidRate>();
        Dictionary<string, ulong[]> flowPrev = new Dictionary<string, ulong[]>();
        Dictionary<string, bool> flowEnabled = new Dictionary<string, bool>();
        DateTime flowT;
        bool hasFlow;
        bool flowLogged;
        int selfPid;

        public NetReader()
        {
            selfPid = Process.GetCurrentProcess().Id;
        }

        public bool TrySample(out double down, out double up, out string name, out string id, out double linkMbps)
        {
            down = 0;
            up = 0;
            name = "";
            id = "";
            linkMbps = 0;
            DateTime now = DateTime.UtcNow;
            Dictionary<string, long[]> cur = new Dictionary<string, long[]>();
            Dictionary<string, NetworkInterface> interfaces = new Dictionary<string, NetworkInterface>();
            NetworkInterface[] nics = NetworkInterface.GetAllNetworkInterfaces();
            for (int i = 0; i < nics.Length; i++)
            {
                NetworkInterface nic = nics[i];
                if (nic.OperationalStatus != OperationalStatus.Up) continue;
                if (nic.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                if (nic.NetworkInterfaceType == NetworkInterfaceType.Tunnel) continue;
                string label = (nic.Description + " " + nic.Name).ToLowerInvariant();
                if (label.Contains("virtual") || label.Contains("vmware") || label.Contains("hyper-v") ||
                    label.Contains("bluetooth") || label.Contains("loopback") || label.Contains("pseudo") ||
                    label.Contains("vpn") || label.Contains("tunnel") || label.Contains("wintun") ||
                    label.Contains("tap-") || label.Contains("meta") || label.Contains("radmin") ||
                    label.Contains("wireguard") || label.Contains("tailscale") || label.Contains("zerotier")) continue;
                long rx, tx;
                try
                {
                    IPv4InterfaceStatistics st = nic.GetIPv4Statistics();
                    rx = st.BytesReceived;
                    tx = st.BytesSent;
                }
                catch { continue; }
                cur[nic.Id] = new long[] { rx, tx };
                interfaces[nic.Id] = nic;
            }
            if (!hasPrev)
            {
                prev = cur;
                prevT = now;
                hasPrev = true;
                return false;
            }
            double sec = (now - prevT).TotalSeconds;
            if (sec < 0.2) sec = 0.2;
            double best = -1;
            string bestId = "";
            double bestDown = 0, bestUp = 0;
            foreach (KeyValuePair<string, long[]> kv in cur)
            {
                long[] old;
                if (!prev.TryGetValue(kv.Key, out old)) continue;
                long dr = kv.Value[0] - old[0];
                long ds = kv.Value[1] - old[1];
                if (dr < 0) dr = 0;
                if (ds < 0) ds = 0;
                double score = (double)dr + ds;
                if (score > best)
                {
                    best = score;
                    bestId = kv.Key;
                    bestDown = dr * 8.0 / sec / 1000000.0;
                    bestUp = ds * 8.0 / sec / 1000000.0;
                }
            }
            prev = cur;
            prevT = now;
            if (best < 0)
            {
                previousId = "";
                pendingSamples = 0;
                return false;
            }
            if (best == 0 && cur.ContainsKey(previousId)) bestId = previousId;
            NetworkInterface selected = interfaces[bestId];
            down = bestDown;
            up = bestUp;
            name = selected.Name;
            id = bestId;
            linkMbps = ReadLinkSpeed(selected, bestId == previousId);
            previousId = bestId;
            return true;
        }

        double ReadLinkSpeed(NetworkInterface nic, bool sameNic)
        {
            long rawSpeed = 0;
            try { rawSpeed = nic.Speed; }
            catch { }
            long speed = Math.Max(0, rawSpeed);
            if (!sameNic || nic.NetworkInterfaceType != NetworkInterfaceType.Wireless80211 ||
                speed == 0 || displayedSpeed == 0)
            {
                displayedSpeed = speed;
                pendingSamples = 0;
            }
            else if (speed == displayedSpeed)
            {
                pendingSamples = 0;
            }
            else
            {
                if (speed != pendingSpeed)
                {
                    pendingSpeed = speed;
                    pendingSamples = 0;
                }
                if (++pendingSamples == 3)
                {
                    displayedSpeed = speed;
                    pendingSamples = 0;
                }
            }
            return displayedSpeed / 1000000.0;
        }

        public void SampleFlows()
        {
            Hot.Clear();
            Ranked.Clear();
            DateTime now = DateTime.UtcNow;
            Dictionary<string, ulong[]> cur = new Dictionary<string, ulong[]>();
            Dictionary<string, uint> pids = new Dictionary<string, uint>();
            try { ReadFamily(2, cur, pids); }
            catch (Exception ex) { FlowLogOnce("v4 " + ex.GetType().Name + " " + ex.Message); }
            try { ReadFamily(23, cur, pids); }
            catch (Exception ex) { FlowLogOnce("v6 " + ex.GetType().Name + " " + ex.Message); }

            Dictionary<uint, double[]> acc = new Dictionary<uint, double[]>();
            if (hasFlow)
            {
                double sec = (now - flowT).TotalSeconds;
                if (sec < 0.2) sec = 0.2;
                foreach (KeyValuePair<string, ulong[]> kv in cur)
                {
                    ulong[] old;
                    if (!flowPrev.TryGetValue(kv.Key, out old)) continue;
                    uint pid;
                    if (!pids.TryGetValue(kv.Key, out pid) || pid == 0 || pid == 4 || (int)pid == selfPid) continue;
                    ulong inn = kv.Value[0] < old[0] ? old[0] : kv.Value[0];
                    ulong outb = kv.Value[1] < old[1] ? old[1] : kv.Value[1];
                    double[] a;
                    if (!acc.TryGetValue(pid, out a))
                    {
                        a = new double[2];
                        acc[pid] = a;
                    }
                    a[0] += (inn - old[0]) * 8.0 / sec / 1000000.0;
                    a[1] += (outb - old[1]) * 8.0 / sec / 1000000.0;
                }
            }
            flowPrev = cur;
            flowT = now;
            hasFlow = true;
            List<string> stale = new List<string>();
            foreach (KeyValuePair<string, bool> en in flowEnabled)
            {
                if (!cur.ContainsKey(en.Key)) stale.Add(en.Key);
            }
            for (int i = 0; i < stale.Count; i++) flowEnabled.Remove(stale[i]);

            List<PidRate> list = new List<PidRate>();
            foreach (KeyValuePair<uint, double[]> kv in acc)
            {
                if (kv.Value[0] < 5 && kv.Value[1] < 5) continue;
                PidRate r = new PidRate();
                r.Pid = kv.Key;
                r.Down = kv.Value[0];
                r.Up = kv.Value[1];
                list.Add(r);
            }
            list.Sort(delegate(PidRate a, PidRate b)
            {
                double pa = a.Down > a.Up ? a.Down : a.Up;
                double pb = b.Down > b.Up ? b.Down : b.Up;
                return pb.CompareTo(pa);
            });
            int n = list.Count > 3 ? 3 : list.Count;
            for (int i = 0; i < n; i++) Hot.Add(list[i]);

            List<PidRate> all = new List<PidRate>();
            foreach (KeyValuePair<uint, double[]> kv in acc)
            {
                if (kv.Value[0] < 0.2 && kv.Value[1] < 0.2) continue;
                PidRate r = new PidRate();
                r.Pid = kv.Key;
                r.Down = kv.Value[0];
                r.Up = kv.Value[1];
                all.Add(r);
            }
            all.Sort(delegate(PidRate a, PidRate b)
            {
                double pa = a.Down + a.Up;
                double pb = b.Down + b.Up;
                return pb.CompareTo(pa);
            });
            int m = all.Count > 12 ? 12 : all.Count;
            for (int i = 0; i < m; i++) Ranked.Add(all[i]);
        }

        void ReadFamily(int family, Dictionary<string, ulong[]> cur, Dictionary<string, uint> pids)
        {
            int size = 0;
            GetExtendedTcpTable(IntPtr.Zero, ref size, false, family, 5, 0);
            if (size <= 0) return;
            IntPtr buf = Marshal.AllocHGlobal(size);
            try
            {
                uint rc = GetExtendedTcpTable(buf, ref size, false, family, 5, 0);
                if (rc != 0) return;
                int count = Marshal.ReadInt32(buf);
                if (family == 2) ReadV4(buf, count, cur, pids);
                else ReadV6(buf, count, cur, pids);
            }
            finally { Marshal.FreeHGlobal(buf); }
        }

        void ReadV4(IntPtr buf, int count, Dictionary<string, ulong[]> cur, Dictionary<string, uint> pids)
        {
            int rowSize = Marshal.SizeOf(typeof(MibTcpRowOwner));
            int limit = count > 600 ? 600 : count;
            for (int i = 0; i < limit; i++)
            {
                IntPtr p = new IntPtr(buf.ToInt64() + 4 + (long)i * rowSize);
                MibTcpRowOwner row = (MibTcpRowOwner)Marshal.PtrToStructure(p, typeof(MibTcpRowOwner));
                if (row.State != 5) continue;
                if ((row.LocalAddr & 0xFF) == 127 || (row.RemoteAddr & 0xFF) == 127) continue;
                if (row.RemoteAddr == 0) continue;
                MibTcpRow est = new MibTcpRow();
                est.State = row.State;
                est.LocalAddr = row.LocalAddr;
                est.LocalPort = row.LocalPort;
                est.RemoteAddr = row.RemoteAddr;
                est.RemotePort = row.RemotePort;
                string key = "4:" + row.LocalAddr.ToString(CultureInfo.InvariantCulture) + ":" + row.LocalPort.ToString(CultureInfo.InvariantCulture)
                    + "-" + row.RemoteAddr.ToString(CultureInfo.InvariantCulture) + ":" + row.RemotePort.ToString(CultureInfo.InvariantCulture);
                ulong inn, outb;
                if (!ReadV4Bytes(ref est, key, out inn, out outb)) continue;
                cur[key] = new ulong[] { inn, outb };
                pids[key] = row.OwningPid;
            }
        }

        void ReadV6(IntPtr buf, int count, Dictionary<string, ulong[]> cur, Dictionary<string, uint> pids)
        {
            int limit = count > 600 ? 600 : count;
            for (int i = 0; i < limit; i++)
            {
                IntPtr p = new IntPtr(buf.ToInt64() + 4 + (long)i * 56);
                byte[] local = new byte[16];
                byte[] remote = new byte[16];
                Marshal.Copy(p, local, 0, 16);
                Marshal.Copy(new IntPtr(p.ToInt64() + 24), remote, 0, 16);
                if (IsV6Loopback(local) || IsV6Loopback(remote)) continue;
                uint state = (uint)Marshal.ReadInt32(p, 48);
                if (state != 5) continue;
                uint localPort = (uint)Marshal.ReadInt32(p, 20);
                uint remotePort = (uint)Marshal.ReadInt32(p, 44);
                uint pid = (uint)Marshal.ReadInt32(p, 52);
                MibTcp6Row est = new MibTcp6Row();
                est.State = state;
                est.LocalAddr = local;
                est.LocalScopeId = (uint)Marshal.ReadInt32(p, 16);
                est.LocalPort = localPort;
                est.RemoteAddr = remote;
                est.RemoteScopeId = (uint)Marshal.ReadInt32(p, 40);
                est.RemotePort = remotePort;
                string key = "6:" + Bit(local) + ":" + localPort.ToString(CultureInfo.InvariantCulture)
                    + "-" + Bit(remote) + ":" + remotePort.ToString(CultureInfo.InvariantCulture);
                ulong inn, outb;
                if (!ReadV6Bytes(ref est, key, out inn, out outb)) continue;
                cur[key] = new ulong[] { inn, outb };
                pids[key] = pid;
            }
        }

        bool ReadV4Bytes(ref MibTcpRow row, string key, out ulong inn, out ulong outb)
        {
            inn = 0;
            outb = 0;
            if (!flowEnabled.ContainsKey(key))
            {
                TcpDataRw rw = new TcpDataRw();
                rw.Enable = true;
                uint src = SetPerTcpConnectionEStats(ref row, 1, ref rw, 0, 1, 0);
                if (src != 0)
                {
                    FlowLogOnce("set4 " + src.ToString(CultureInfo.InvariantCulture));
                    return false;
                }
                flowEnabled[key] = true;
            }
            TcpDataRod rod = new TcpDataRod();
            uint grc = GetPerTcpConnectionEStats(ref row, 1, IntPtr.Zero, 0, 0, IntPtr.Zero, 0, 0, ref rod, 0, 96);
            if (grc != 0)
            {
                FlowLogOnce("get4 " + grc.ToString(CultureInfo.InvariantCulture));
                return false;
            }
            inn = rod.DataBytesIn;
            outb = rod.DataBytesOut;
            return true;
        }

        bool ReadV6Bytes(ref MibTcp6Row row, string key, out ulong inn, out ulong outb)
        {
            inn = 0;
            outb = 0;
            if (!flowEnabled.ContainsKey(key))
            {
                TcpDataRw rw = new TcpDataRw();
                rw.Enable = true;
                uint src = SetPerTcp6ConnectionEStats(ref row, 1, ref rw, 0, 1, 0);
                if (src != 0)
                {
                    FlowLogOnce("set6 " + src.ToString(CultureInfo.InvariantCulture));
                    return false;
                }
                flowEnabled[key] = true;
            }
            TcpDataRod rod = new TcpDataRod();
            uint grc = GetPerTcp6ConnectionEStats(ref row, 1, IntPtr.Zero, 0, 0, IntPtr.Zero, 0, 0, ref rod, 0, 96);
            if (grc != 0)
            {
                FlowLogOnce("get6 " + grc.ToString(CultureInfo.InvariantCulture));
                return false;
            }
            inn = rod.DataBytesIn;
            outb = rod.DataBytesOut;
            return true;
        }

        static bool IsV6Loopback(byte[] a)
        {
            for (int i = 0; i < 15; i++) if (a[i] != 0) return false;
            return a[15] == 1;
        }

        static string Bit(byte[] a)
        {
            StringBuilder sb = new StringBuilder(a.Length * 2);
            for (int i = 0; i < a.Length; i++) sb.Append(a[i].ToString("x2", CultureInfo.InvariantCulture));
            return sb.ToString();
        }

        void FlowLogOnce(string msg)
        {
            if (flowLogged) return;
            flowLogged = true;
            try
            {
                string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Glance");
                Directory.CreateDirectory(dir);
                File.AppendAllText(Path.Combine(dir, "log.txt"),
                    DateTime.Now.ToString("s", CultureInfo.InvariantCulture) + " " + msg + Environment.NewLine, Encoding.UTF8);
            }
            catch { }
        }

        [DllImport("iphlpapi.dll", SetLastError = true)]
        static extern uint GetExtendedTcpTable(IntPtr table, ref int size, bool order, int family, int tableClass, uint reserved);

        [DllImport("iphlpapi.dll", SetLastError = true)]
        static extern uint SetPerTcpConnectionEStats(ref MibTcpRow row, int estatsType, ref TcpDataRw rw, uint rwVersion, uint rwSize, uint offset);

        [DllImport("iphlpapi.dll", SetLastError = true)]
        static extern uint GetPerTcpConnectionEStats(ref MibTcpRow row, int estatsType, IntPtr rw, uint rwVersion, uint rwSize, IntPtr ros, uint rosVersion, uint rosSize, ref TcpDataRod rod, uint rodVersion, uint rodSize);

        [DllImport("iphlpapi.dll", SetLastError = true)]
        static extern uint SetPerTcp6ConnectionEStats(ref MibTcp6Row row, int estatsType, ref TcpDataRw rw, uint rwVersion, uint rwSize, uint offset);

        [DllImport("iphlpapi.dll", SetLastError = true)]
        static extern uint GetPerTcp6ConnectionEStats(ref MibTcp6Row row, int estatsType, IntPtr rw, uint rwVersion, uint rwSize, IntPtr ros, uint rosVersion, uint rosSize, ref TcpDataRod rod, uint rodVersion, uint rodSize);
    }

    sealed class PidRate
    {
        public uint Pid;
        public double Down;
        public double Up;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct MibTcpRowOwner
    {
        public uint State;
        public uint LocalAddr;
        public uint LocalPort;
        public uint RemoteAddr;
        public uint RemotePort;
        public uint OwningPid;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct MibTcpRow
    {
        public uint State;
        public uint LocalAddr;
        public uint LocalPort;
        public uint RemoteAddr;
        public uint RemotePort;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct MibTcp6Row
    {
        public uint State;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 16)]
        public byte[] LocalAddr;
        public uint LocalScopeId;
        public uint LocalPort;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 16)]
        public byte[] RemoteAddr;
        public uint RemoteScopeId;
        public uint RemotePort;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct TcpDataRw
    {
        [MarshalAs(UnmanagedType.U1)]
        public bool Enable;
    }

    [StructLayout(LayoutKind.Explicit, Size = 96)]
    struct TcpDataRod
    {
        [FieldOffset(0)] public ulong DataBytesOut;
        [FieldOffset(16)] public ulong DataBytesIn;
    }

    sealed class ProcReader
    {
        Dictionary<uint, ulong> prevCpu = new Dictionary<uint, ulong>();
        Dictionary<uint, ulong> prevIo = new Dictionary<uint, ulong>();
        Dictionary<uint, string> lastNames = new Dictionary<uint, string>();
        long prevWall;
        bool hasPrev;
        int selfPid;

        public ProcReader()
        {
            selfPid = Process.GetCurrentProcess().Id;
            prevWall = Stopwatch.GetTimestamp();
        }

        public string NameOf(uint pid)
        {
            string n;
            if (lastNames.TryGetValue(pid, out n) && n != null && n.Length > 0)
            {
                if (n.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) n = n.Substring(0, n.Length - 4);
                return n;
            }
            return "Процесс " + pid.ToString(CultureInfo.InvariantCulture);
        }

        public void Sample(List<string> hung, List<string> topName, List<double> topPct, List<string> memName, List<double> memMb, RankBoard ranks)
        {
            Dictionary<uint, ulong> nowCpu = new Dictionary<uint, ulong>();
            Dictionary<uint, ulong> nowMem = new Dictionary<uint, ulong>();
            Dictionary<uint, ulong> nowIo = new Dictionary<uint, ulong>();
            Dictionary<uint, string> names = new Dictionary<uint, string>();
            Dictionary<string, double> cpuBy = new Dictionary<string, double>();
            long wall = Stopwatch.GetTimestamp();
            IntPtr snap = CreateToolhelp32Snapshot(2, 0);
            if (snap == IntPtr.Zero || snap == new IntPtr(-1)) return;
            try
            {
                PROCESSENTRY32 pe = new PROCESSENTRY32();
                pe.dwSize = (uint)Marshal.SizeOf(typeof(PROCESSENTRY32));
                if (!Process32First(snap, ref pe)) return;
                do
                {
                    uint pid = pe.th32ProcessID;
                    if (pid == 0 || pid == 4) continue;
                    names[pid] = pe.szExeFile ?? "";
                    IntPtr h = OpenProcess(0x1000, false, pid);
                    if (h == IntPtr.Zero) continue;
                    try
                    {
                        FILETIME c, e, k, u;
                        if (GetProcessTimes(h, out c, out e, out k, out u))
                        {
                            ulong t = (((ulong)k.dwHighDateTime << 32) | k.dwLowDateTime) + (((ulong)u.dwHighDateTime << 32) | u.dwLowDateTime);
                            nowCpu[pid] = t;
                        }
                        MemCounters mem = new MemCounters();
                        mem.cb = (uint)Marshal.SizeOf(typeof(MemCounters));
                        if (GetProcessMemoryInfo(h, out mem, mem.cb))
                        {
                            ulong bytes = mem.PrivateWorkingSetSize;
                            if (bytes == 0) bytes = mem.WorkingSetSize;
                            nowMem[pid] = bytes;
                        }
                        IoCounters io;
                        if (GetProcessIoCounters(h, out io))
                            nowIo[pid] = io.ReadTransferCount + io.WriteTransferCount;
                    }
                    finally { CloseHandle(h); }
                }
                while (Process32Next(snap, ref pe));
            }
            finally { CloseHandle(snap); }

            double sec = (wall - prevWall) / (double)Stopwatch.Frequency;
            if (sec < 0.2) sec = 0.2;
            List<Item> items = new List<Item>();
            if (hasPrev)
            {
                int cores = Environment.ProcessorCount;
                if (cores < 1) cores = 1;
                foreach (KeyValuePair<uint, ulong> kv in nowCpu)
                {
                    if ((int)kv.Key == selfPid) continue;
                    ulong old;
                    if (!prevCpu.TryGetValue(kv.Key, out old)) continue;
                    if (kv.Value < old) continue;
                    double procSec = (kv.Value - old) / 10000000.0;
                    double pct = procSec / sec / cores * 100.0;
                    if (pct > 100) pct = 100;
                    string nm;
                    if (!names.TryGetValue(kv.Key, out nm) || nm.Length == 0) nm = "pid " + kv.Key.ToString(CultureInfo.InvariantCulture);
                    if (nm.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) nm = nm.Substring(0, nm.Length - 4);
                    if (pct >= 0.3)
                    {
                        double have;
                        if (!cpuBy.TryGetValue(nm, out have)) have = 0;
                        have += pct;
                        if (have > 100) have = 100;
                        cpuBy[nm] = have;
                    }
                    if (pct < 0.8) continue;
                    Item it = new Item();
                    it.Pct = pct;
                    it.Name = nm;
                    items.Add(it);
                }
                items.Sort(delegate(Item a, Item b) { return b.Pct.CompareTo(a.Pct); });
                int n = items.Count > 4 ? 4 : items.Count;
                for (int i = 0; i < n; i++)
                {
                    topName.Add(items[i].Name);
                    topPct.Add(items[i].Pct);
                }
            }
            if (ranks != null) PutRanks(cpuBy, ranks.Rows[0], 5, 0.3, 0, 0);
            FillMemory(nowMem, names, memName, memMb, ranks);
            FillDisk(nowIo, names, ranks, sec);
            prevCpu = nowCpu;
            prevIo = nowIo;
            prevWall = wall;
            hasPrev = true;
            if (names.Count > 0) lastNames = names;
            CollectHung(hung, names);
        }

        void FillDisk(Dictionary<uint, ulong> nowIo, Dictionary<uint, string> names, RankBoard ranks, double sec)
        {
            if (ranks == null || !hasPrev) return;
            if (sec < 0.2) sec = 0.2;
            Dictionary<string, double> by = new Dictionary<string, double>();
            foreach (KeyValuePair<uint, ulong> kv in nowIo)
            {
                if ((int)kv.Key == selfPid) continue;
                ulong old;
                if (!prevIo.TryGetValue(kv.Key, out old) || kv.Value < old) continue;
                double mbs = (kv.Value - old) / 1048576.0 / sec;
                if (mbs < 0.15) continue;
                string nm = Nice(names, kv.Key);
                double have;
                if (!by.TryGetValue(nm, out have)) have = 0;
                by[nm] = have + mbs;
            }
            PutRanks(by, ranks.Rows[4], 5, 0.15, 2, 0);
        }

        static string Nice(Dictionary<uint, string> names, uint pid)
        {
            string nm;
            if (!names.TryGetValue(pid, out nm) || nm.Length == 0) nm = "pid " + pid.ToString(CultureInfo.InvariantCulture);
            if (nm.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) nm = nm.Substring(0, nm.Length - 4);
            return nm;
        }

        static void PutRanks(Dictionary<string, double> map, List<Rank> dst, int limit, double floor, int mode, double totalMb)
        {
            if (dst == null) return;
            dst.Clear();
            List<Item> items = new List<Item>();
            foreach (KeyValuePair<string, double> kv in map)
            {
                if (kv.Value < floor) continue;
                Item it = new Item();
                it.Name = kv.Key;
                it.Mb = kv.Value;
                items.Add(it);
            }
            items.Sort(delegate(Item a, Item b) { return b.Mb.CompareTo(a.Mb); });
            int n = items.Count > limit ? limit : items.Count;
            CultureInfo ru = CultureInfo.GetCultureInfo("ru-RU");
            for (int i = 0; i < n; i++)
            {
                Rank r = new Rank();
                double v = items[i].Mb;
                if (mode == 0)
                {
                    r.Text = ((int)Math.Round(v)).ToString(CultureInfo.InvariantCulture) + "%   " + items[i].Name;
                    r.Share = v;
                }
                else if (mode == 1)
                {
                    r.Text = MemLabel(v) + "   " + items[i].Name;
                    r.Share = totalMb > 1 ? v / totalMb * 100.0 : -1;
                }
                else
                {
                    r.Text = v.ToString("0.0", ru) + " МБ/с   " + items[i].Name;
                    r.Share = -1;
                }
                dst.Add(r);
            }
        }

        static string MemLabel(double mb)
        {
            if (mb >= 1024) return (mb / 1024.0).ToString("0.0", CultureInfo.GetCultureInfo("ru-RU")) + " ГБ";
            return ((int)Math.Round(mb)).ToString(CultureInfo.InvariantCulture) + " МБ";
        }

        void FillMemory(Dictionary<uint, ulong> nowMem, Dictionary<uint, string> names, List<string> memName, List<double> memMb, RankBoard ranks)
        {
            Dictionary<string, double> byName = new Dictionary<string, double>();
            foreach (KeyValuePair<uint, ulong> kv in nowMem)
            {
                if ((int)kv.Key == selfPid) continue;
                string nm;
                if (!names.TryGetValue(kv.Key, out nm) || nm.Length == 0) continue;
                if (nm.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) nm = nm.Substring(0, nm.Length - 4);
                double mb = kv.Value / 1048576.0;
                double have;
                if (!byName.TryGetValue(nm, out have)) have = 0;
                byName[nm] = have + mb;
            }
            List<Item> items = new List<Item>();
            foreach (KeyValuePair<string, double> kv in byName)
            {
                if (kv.Value < 200) continue;
                Item it = new Item();
                it.Name = kv.Key;
                it.Mb = kv.Value;
                items.Add(it);
            }
            items.Sort(delegate(Item a, Item b) { return b.Mb.CompareTo(a.Mb); });
            int n = items.Count > 4 ? 4 : items.Count;
            for (int i = 0; i < n; i++)
            {
                memName.Add(items[i].Name);
                memMb.Add(items[i].Mb);
            }
            if (ranks != null)
            {
                Dictionary<string, double> hover = new Dictionary<string, double>();
                foreach (KeyValuePair<string, double> kv in byName)
                {
                    if (kv.Value >= 40) hover[kv.Key] = kv.Value;
                }
                double totalMb = 0;
                foreach (KeyValuePair<uint, ulong> kv in nowMem) totalMb += kv.Value / 1048576.0;
                PutRanks(hover, ranks.Rows[1], 5, 40, 1, totalMb);
            }
        }

        void CollectHung(List<string> hung, Dictionary<uint, string> names)
        {
            List<IntPtr> windows = new List<IntPtr>();
            EnumWindows(delegate(IntPtr h, IntPtr l)
            {
                windows.Add(h);
                return true;
            }, IntPtr.Zero);
            int added = 0;
            for (int i = 0; i < windows.Count && added < 3; i++)
            {
                IntPtr h = windows[i];
                if (!IsWindowVisible(h)) continue;
                int cloaked;
                if (DwmGetWindowAttribute(h, 14, out cloaked, 4) == 0 && cloaked != 0) continue;
                if (!IsHungAppWindow(h)) continue;
                int len = GetWindowTextLength(h);
                if (len <= 0) continue;
                StringBuilder sb = new StringBuilder(len + 2);
                GetWindowText(h, sb, sb.Capacity);
                string title = sb.ToString().Trim();
                if (title.Length == 0) continue;
                uint pid;
                GetWindowThreadProcessId(h, out pid);
                if ((int)pid == selfPid) continue;
                string exe;
                if (!names.TryGetValue(pid, out exe)) exe = "";
                if (exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) exe = exe.Substring(0, exe.Length - 4);
                string line = exe.Length == 0 ? title : exe + " — " + title;
                if (line.Length > 64) line = line.Substring(0, 64);
                hung.Add(line);
                added++;
            }
        }

        class Item
        {
            public double Pct;
            public double Mb;
            public string Name;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct MemCounters
        {
            public uint cb;
            public uint PageFaultCount;
            public ulong PeakWorkingSetSize;
            public ulong WorkingSetSize;
            public ulong QuotaPeakPagedPoolUsage;
            public ulong QuotaPagedPoolUsage;
            public ulong QuotaPeakNonPagedPoolUsage;
            public ulong QuotaNonPagedPoolUsage;
            public ulong PagefileUsage;
            public ulong PeakPagefileUsage;
            public ulong PrivateUsage;
            public ulong PrivateWorkingSetSize;
            public ulong SharedCommitUsage;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct IoCounters
        {
            public ulong ReadOperationCount;
            public ulong WriteOperationCount;
            public ulong OtherOperationCount;
            public ulong ReadTransferCount;
            public ulong WriteTransferCount;
            public ulong OtherTransferCount;
        }

        delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint pid);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool Process32First(IntPtr snap, ref PROCESSENTRY32 pe);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool Process32Next(IntPtr snap, ref PROCESSENTRY32 pe);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool GetProcessTimes(IntPtr hProcess, out FILETIME creation, out FILETIME exit, out FILETIME kernel, out FILETIME user);

        [DllImport("psapi.dll", SetLastError = true)]
        static extern bool GetProcessMemoryInfo(IntPtr hProcess, out MemCounters counters, uint size);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool GetProcessIoCounters(IntPtr hProcess, out IoCounters counters);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool CloseHandle(IntPtr h);

        [DllImport("user32.dll")]
        static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

        [DllImport("user32.dll")]
        static extern bool IsWindowVisible(IntPtr hWnd);

        [DllImport("user32.dll")]
        static extern bool IsHungAppWindow(IntPtr hWnd);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        static extern int GetWindowText(IntPtr hWnd, StringBuilder lpString, int nMaxCount);

        [DllImport("user32.dll")]
        static extern int GetWindowTextLength(IntPtr hWnd);

        [DllImport("user32.dll")]
        static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);

        [DllImport("dwmapi.dll")]
        static extern int DwmGetWindowAttribute(IntPtr hwnd, int attr, out int value, int size);
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct PROCESSENTRY32
    {
        public uint dwSize;
        public uint cntUsage;
        public uint th32ProcessID;
        public IntPtr th32DefaultHeapID;
        public uint th32ModuleID;
        public uint cntThreads;
        public uint th32ParentProcessID;
        public int pcPriClassBase;
        public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string szExeFile;
    }

    public static class Autostart
    {
        public static bool IsAdmin()
        {
            try
            {
                WindowsIdentity id = WindowsIdentity.GetCurrent();
                WindowsPrincipal principal = new WindowsPrincipal(id);
                return principal.IsInRole(WindowsBuiltInRole.Administrator);
            }
            catch { return false; }
        }

        static string AutostartOffMarker()
        {
            return Path.Combine(AppLog.DataDir(), "autostart-off");
        }

        public static void RemoveRunKey()
        {
            try
            {
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", true))
                {
                    if (k != null) k.DeleteValue("Glance", false);
                }
            }
            catch { }
        }

        public static bool TaskExists()
        {
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo();
                psi.FileName = "schtasks.exe";
                psi.Arguments = "/Query /TN Glance";
                psi.CreateNoWindow = true;
                psi.UseShellExecute = false;
                psi.RedirectStandardOutput = true;
                psi.RedirectStandardError = true;
                using (Process p = Process.Start(psi))
                {
                    if (p == null) return false;
                    p.BeginOutputReadLine();
                    p.BeginErrorReadLine();
                    if (p.WaitForExit(5000)) return p.ExitCode == 0;
                    try { p.Kill(); } catch { }
                    return false;
                }
            }
            catch { return false; }
        }

        public static void MaintainAutostart()
        {
            try
            {
                if (File.Exists(AutostartOffMarker()))
                {
                    RemoveRunKey();
                    return;
                }
                if (!TaskExists()) RunTaskScript(false);
                if (TaskExists()) RemoveRunKey();
            }
            catch (Exception ex) { AppLog.Write("task " + ex.GetType().Name + " " + ex.Message); }
        }

        public static void RunTaskScript(bool off)
        {
            string script = Path.Combine(Path.GetDirectoryName(Application.ExecutablePath), "register-task.ps1");
            ProcessStartInfo psi = new ProcessStartInfo();
            psi.FileName = "powershell.exe";
            psi.Arguments = "-NoProfile -ExecutionPolicy Bypass -File \"" + script + "\" -Exe \"" + Application.ExecutablePath + "\"" + (off ? " -Off" : "");
            psi.CreateNoWindow = true;
            psi.UseShellExecute = false;
            using (Process p = Process.Start(psi))
            {
                if (p == null) return;
                if (!p.WaitForExit(20000))
                {
                    try { p.Kill(); } catch { }
                    AppLog.Write("task timeout");
                    return;
                }
                if (p.ExitCode != 0) AppLog.Write("task exit " + p.ExitCode.ToString(CultureInfo.InvariantCulture));
            }
        }

        public static bool IsAutostart()
        {
            if (IsAdmin()) return TaskExists();
            try
            {
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", false))
                {
                    if (k == null) return false;
                    object v = k.GetValue("Glance");
                    return v != null && v.ToString().IndexOf("Glance.exe", StringComparison.OrdinalIgnoreCase) >= 0;
                }
            }
            catch { return false; }
        }

        public static void SetAutostart(bool on)
        {
            try
            {
                if (IsAdmin())
                {
                    string marker = AutostartOffMarker();
                    if (on)
                    {
                        if (File.Exists(marker)) File.Delete(marker);
                        RunTaskScript(false);
                        if (TaskExists()) RemoveRunKey();
                    }
                    else
                    {
                        File.WriteAllText(marker, "off", Encoding.UTF8);
                        RunTaskScript(true);
                        RemoveRunKey();
                    }
                    return;
                }
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", true))
                {
                    if (k == null) return;
                    if (on) k.SetValue("Glance", "\"" + Application.ExecutablePath + "\"");
                    else k.DeleteValue("Glance", false);
                }
            }
            catch (Exception ex) { AppLog.Write("autostart " + ex.Message); }
        }
    }

    public static class ScreenHelper
    {
        public static Screen LeftScreen()
        {
            Screen best = Screen.PrimaryScreen;
            foreach (Screen screen in Screen.AllScreens)
                if (best == null || screen.Bounds.Left < best.Bounds.Left) best = screen;
            return best;
        }

        public static Screen RightScreen()
        {
            Screen best = Screen.PrimaryScreen;
            foreach (Screen screen in Screen.AllScreens)
                if (best == null || screen.Bounds.Right > best.Bounds.Right) best = screen;
            return best;
        }

        public static Screen FindMonitor(string deviceName)
        {
            if (!string.IsNullOrEmpty(deviceName))
                foreach (Screen screen in Screen.AllScreens)
                    if (string.Equals(screen.DeviceName, deviceName, StringComparison.OrdinalIgnoreCase)) return screen;
            return LeftScreen();
        }

        public static Rectangle ComputeAnchoredBounds(Screen screen, DockEdge edge, Size size, double offsetFrac, int margin)
        {
            Rectangle area = screen.WorkingArea;
            int width = Math.Max(0, Math.Min(size.Width, area.Width));
            int height = Math.Max(0, Math.Min(size.Height, area.Height));
            int xTravel = area.Width - width;
            int yTravel = area.Height - height;
            int xMargin = Math.Min(Math.Max(margin, 0), xTravel);
            int yMargin = Math.Min(Math.Max(margin, 0), yTravel);
            double frac = double.IsNaN(offsetFrac) ? 0.28 : ClampFraction(offsetFrac);
            int x = area.Left + (int)Math.Round(xTravel * frac);
            int y = area.Top + (int)Math.Round(yTravel * frac);
            switch (edge)
            {
                case DockEdge.Right:
                    x = area.Right - width - xMargin;
                    break;
                case DockEdge.Top:
                    y = area.Top + yMargin;
                    break;
                case DockEdge.TopRight:
                    x = area.Right - width - xMargin;
                    y = area.Top + yMargin;
                    break;
                case DockEdge.BottomRight:
                    x = area.Right - width - xMargin;
                    y = area.Bottom - height - yMargin;
                    break;
                case DockEdge.TopLeft:
                    x = area.Left + xMargin;
                    y = area.Top + yMargin;
                    break;
                case DockEdge.BottomLeft:
                    x = area.Left + xMargin;
                    y = area.Bottom - height - yMargin;
                    break;
                default:
                    x = area.Left + xMargin;
                    break;
            }
            return new Rectangle(x, y, width, height);
        }

        public static DockEdge SnapEdge(Point formCenter, Size formSize, Screen screen, int snapTol,
            out double offsetFrac, out bool snapped)
        {
            Rectangle area = screen.WorkingArea;
            int width = Math.Max(0, Math.Min(formSize.Width, area.Width));
            int height = Math.Max(0, Math.Min(formSize.Height, area.Height));
            int x = formCenter.X - formSize.Width / 2;
            int y = formCenter.Y - formSize.Height / 2;
            int left = Math.Abs(x - area.Left);
            int right = Math.Abs(x + formSize.Width - area.Right);
            int top = Math.Abs(y - area.Top);
            int bottom = Math.Abs(y + formSize.Height - area.Bottom);
            bool onLeft = left <= right;
            int side = Math.Min(left, right);
            bool onTop = top <= bottom;
            int vertical = Math.Min(top, bottom);

            if (side <= snapTol && vertical <= snapTol)
            {
                snapped = true;
                offsetFrac = 0;
                if (onTop) return onLeft ? DockEdge.TopLeft : DockEdge.TopRight;
                return onLeft ? DockEdge.BottomLeft : DockEdge.BottomRight;
            }

            snapped = Math.Min(side, top) <= snapTol;
            if (top < side)
            {
                offsetFrac = width == area.Width ? 0 : ClampFraction((double)(x - area.Left) / (area.Width - width));
                return DockEdge.Top;
            }
            offsetFrac = height == area.Height ? 0 : ClampFraction((double)(y - area.Top) / (area.Height - height));
            return onLeft ? DockEdge.Left : DockEdge.Right;
        }

        static double ClampFraction(double fraction)
        {
            return Math.Max(0, Math.Min(1, fraction));
        }

        public static string FormatSpeedLimit(double mbps)
        {
            if (!(mbps > 0) || double.IsInfinity(mbps)) return "неизвестно";
            CultureInfo russian = CultureInfo.GetCultureInfo("ru-RU");
            if (mbps >= 1000) return string.Format(russian, "{0:0.#} Гбит/с", mbps / 1000);
            return string.Format(russian, "{0:0} Мбит/с", mbps);
        }
    }
}
