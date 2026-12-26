using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace WinOpt
{
    internal sealed class Sample
    {
        public double Seconds;
        public double? Cpu, Memory, Commit, DiskMs, DiskMBs, Gpu;
        public double? BusyLogical, Dpc, Interrupt, PageReads;
        public string TopProcess;
        public double? TopCpu;
    }

    // One baseline, then one observation per caller tick. No timer or background worker.
    internal sealed class Sampler : IDisposable
    {
        private readonly object gate = new object();
        internal readonly Stopwatch Clock = new Stopwatch();
        private readonly List<string> warnings = new List<string>();
        private readonly PdhCounters counters = new PdhCounters();
        private Dictionary<uint, ProcessReading> previous = new Dictionary<uint, ProcessReading>();
        private Dictionary<uint, ProcessReading> current = new Dictionary<uint, ProcessReading>();
        private CpuTimes? baseline;
        private bool disposed;

        public string[] Warnings
        {
            get { lock (gate) return warnings.ToArray(); }
        }

        public void Start()
        {
            lock (gate)
            {
                if (disposed) return;
                warnings.Clear();
                counters.Start();
                Clock.Restart();
                baseline = ReadCpu();
                ReadProcesses(previous);
            }
        }

        public Sample Next()
        {
            lock (gate)
            {
                var sample = new Sample { Seconds = Clock.Elapsed.TotalSeconds };
                if (disposed || !Clock.IsRunning)
                {
                    Warn("采样未启动或已结束。");
                    return sample;
                }

                CpuTimes? now = ReadCpu();
                ReadProcesses(current);
                if (now.HasValue && baseline.HasValue)
                {
                    double total;
                    sample.Cpu = now.Value.PercentSince(baseline.Value, out total);
                    if (sample.Cpu.HasValue)
                        ProcessReading.SelectTop(previous, current, total, sample);
                }

                // Always advance both baselines, even on failure. Never compare across a gap.
                baseline = now;
                var reuse = previous;
                previous = current;
                current = reuse;
                ReadMemory(sample);
                counters.Read(sample);
                if (!sample.Cpu.HasValue) Warn("部分区间缺少有效 CPU 时间差。");
                if (!sample.TopCpu.HasValue) Warn("部分区间没有可比较的活跃进程。");
                if (!sample.Memory.HasValue) Warn("部分样本缺少物理内存数据。");
                if (!sample.Commit.HasValue) Warn("部分样本缺少提交量数据。");
                if (!sample.DiskMs.HasValue) Warn("部分区间缺少磁盘延迟数据。");
                if (!sample.DiskMBs.HasValue) Warn("部分区间缺少磁盘吞吐量数据。");
                if (!sample.Gpu.HasValue) Warn("部分区间缺少有效 GPU 引擎数据。");
                if (!sample.BusyLogical.HasValue || !sample.Dpc.HasValue || !sample.Interrupt.HasValue || !sample.PageReads.HasValue)
                    Warn("部分逻辑处理器、中断或缺页计数器不可用。");
                return sample;
            }
        }

        public void Dispose()
        {
            lock (gate)
            {
                if (disposed) return;
                disposed = true;
                Clock.Stop();
                counters.Dispose();
                previous.Clear();
                current.Clear();
            }
        }

        private void Warn(string warning)
        {
            if (!warnings.Contains(warning)) warnings.Add(warning);
        }

        private static CpuTimes? ReadCpu()
        {
            try
            {
                var time = new CpuTimes();
                if (SamplerNative.GetSystemTimes(out time.Idle, out time.Kernel, out time.User)) return time;
            }
            catch (Exception ex) when (SamplerNative.Unavailable(ex)) { }
            return null;
        }

        private static void ReadMemory(Sample sample)
        {
            try
            {
                SamplerNative.PerformanceInfo info;
                if (!SamplerNative.K32GetPerformanceInfo(out info, Marshal.SizeOf<SamplerNative.PerformanceInfo>())) return;
                ulong total = info.PhysicalTotal.ToUInt64(), available = info.PhysicalAvailable.ToUInt64();
                if (total >= available) sample.Memory = PagePercent(total - available, total);
                sample.Commit = PagePercent(info.CommitTotal.ToUInt64(), info.CommitLimit.ToUInt64());
            }
            catch (Exception ex) when (SamplerNative.Unavailable(ex)) { }
        }

        public static double? PagePercent(ulong pages, ulong limit)
        {
            if (limit == 0 || pages > limit) return null;
            return pages * 100.0 / limit;
        }

        private static void ReadProcesses(Dictionary<uint, ProcessReading> result)
        {
            result.Clear();
            try
            {
                const uint processesOnly = 0x2, queryLimited = 0x1000;
                using (SafeFileHandle snapshot = SamplerNative.CreateToolhelp32Snapshot(processesOnly, 0))
                {
                    if (snapshot.IsInvalid) return;
                    var entry = new SamplerNative.ProcessEntry { Size = Marshal.SizeOf<SamplerNative.ProcessEntry>() };
                    if (!SamplerNative.Process32FirstW(snapshot, ref entry)) return;
                    do
                    {
                        if (entry.Pid == 0) continue; // System Idle Process
                        using (SafeProcessHandle process = SamplerNative.OpenProcess(queryLimited, false, entry.Pid))
                        {
                            long created, exit, kernel, user;
                            if (process.IsInvalid ||
                                !SamplerNative.GetProcessTimes(process, out created, out exit, out kernel, out user)) continue;
                            result[entry.Pid] = new ProcessReading
                            {
                                Created = created, Ticks = kernel + user, Name = entry.Name
                            };
                        }
                    } while (SamplerNative.Process32NextW(snapshot, ref entry));
                }
            }
            catch (Exception ex) when (SamplerNative.Unavailable(ex)) { result.Clear(); }
        }
    }

    internal struct CpuTimes
    {
        public long Idle, Kernel, User;

        public double? PercentSince(CpuTimes before, out double total)
        {
            total = 0;
            if (before.Idle < 0 || before.Kernel < 0 || before.User < 0 ||
                Idle < before.Idle || Kernel < before.Kernel || User < before.User) return null;
            double delta = (double)(Kernel - before.Kernel) + (User - before.User);
            long idle = Idle - before.Idle;
            if (delta <= 0 || idle > delta) return null;
            total = delta; // GetSystemTimes includes idle ticks in kernel time.
            return (delta - idle) * 100.0 / delta;
        }
    }

    internal struct ProcessReading
    {
        public long Created, Ticks;
        public string Name;

        public static void SelectTop(Dictionary<uint, ProcessReading> before,
            Dictionary<uint, ProcessReading> after, double total, Sample sample)
        {
            sample.TopProcess = null;
            sample.TopCpu = null;
            if (!(total > 0) || double.IsInfinity(total)) return;
            long best = 0;
            uint winner = uint.MaxValue;
            foreach (var pair in after)
            {
                var now = pair.Value;
                ProcessReading old;
                if (pair.Key == 0 || !before.TryGetValue(pair.Key, out old) ||
                    now.Created <= 0 || old.Created != now.Created || old.Ticks < 0 ||
                    now.Ticks <= old.Ticks || string.IsNullOrWhiteSpace(now.Name)) continue;
                long delta = now.Ticks - old.Ticks;
                if (delta < best || (delta == best && pair.Key >= winner)) continue;
                best = delta;
                winner = pair.Key;
                // PROCESSENTRY32W.szExeFile supplies the file name only.
                string name = now.Name;
                int slash = Math.Max(name.LastIndexOf('\\'), name.LastIndexOf('/'));
                if (slash >= 0) name = name.Substring(slash + 1);
                foreach (char c in name)
                {
                    var kind = char.GetUnicodeCategory(c);
                    if (char.IsControl(c) || kind == System.Globalization.UnicodeCategory.Format ||
                        kind == System.Globalization.UnicodeCategory.LineSeparator ||
                        kind == System.Globalization.UnicodeCategory.ParagraphSeparator)
                    { name = "名称已隐藏"; break; }
                }
                sample.TopProcess = name.Length > 4 && name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
                    ? name.Substring(0, name.Length - 4) : name;
            }
            if (best > 0) sample.TopCpu = Math.Min(100, best * 100.0 / total);
        }
    }

    internal sealed class PdhCounters : IDisposable
    {
        // PDH_FMT_DOUBLE | PDH_FMT_NOSCALE | PDH_FMT_NOCAP100.
        // In particular, bytes/sec must never be capped at 100 or scaled for display.
        private const uint Format = 0x0200 | 0x1000 | 0x8000;
        private const uint MoreData = 0x800007D2;
        private const int MaxArrayBytes = 16 * 1024 * 1024;
        private SamplerNative.QueryHandle query;
        private IntPtr latency, throughput, gpu, logical, dpc, interrupt, paging;
        private bool primed;

        public void Start()
        {
            Dispose();
            try
            {
                if (SamplerNative.PdhOpenQueryW(IntPtr.Zero, UIntPtr.Zero, out query) != 0 || query.IsInvalid)
                {
                    Dispose();
                    return;
                }
                latency = Add(@"\PhysicalDisk(_Total)\Avg. Disk sec/Transfer");
                throughput = Add(@"\PhysicalDisk(_Total)\Disk Bytes/sec");
                gpu = Add(@"\GPU Engine(*)\Utilization Percentage");
                logical = Add(@"\Processor(*)\% Processor Time");
                dpc = Add(@"\Processor(_Total)\% DPC Time");
                interrupt = Add(@"\Processor(_Total)\% Interrupt Time");
                paging = Add(@"\Memory\Page Reads/sec");
                primed = SamplerNative.PdhCollectQueryData(query) == 0;
            }
            catch (Exception ex) when (SamplerNative.Unavailable(ex)) { Dispose(); }
        }

        public void Read(Sample sample)
        {
            if (query == null) return;
            try
            {
                bool previousOk = primed;
                primed = SamplerNative.PdhCollectQueryData(query) == 0;
                if (!previousOk || !primed) return;
                sample.DiskMs = DiskValue(ReadCounter(latency), true);
                sample.DiskMBs = DiskValue(ReadCounter(throughput), false);
                if (gpu != IntPtr.Zero) sample.Gpu = ReadPeak(gpu, true);
                if (logical != IntPtr.Zero) sample.BusyLogical = ReadPeak(logical, false);
                sample.Dpc = Value(ReadCounter(dpc), true);
                sample.Interrupt = Value(ReadCounter(interrupt), true);
                sample.PageReads = Value(ReadCounter(paging), false);
            }
            catch (Exception ex) when (SamplerNative.Unavailable(ex)) { Dispose(); }
        }

        public void Dispose()
        {
            if (query != null) query.Dispose();
            query = null;
            latency = throughput = gpu = logical = dpc = interrupt = paging = IntPtr.Zero;
            primed = false;
        }

        private IntPtr Add(string path)
        {
            IntPtr handle;
            return SamplerNative.PdhAddEnglishCounterW(query, path, UIntPtr.Zero, out handle) == 0
                ? handle : IntPtr.Zero;
        }

        public static double? DiskValue(SamplerNative.PdhValue? value, bool latency)
        {
            // PDH_CSTATUS_VALID_DATA and PDH_CSTATUS_NEW_DATA are both usable.
            if (!value.HasValue || value.Value.Status > 1) return null;
            double raw = value.Value.Number;
            if (!(raw >= 0)) return null;
            double result = latency ? raw * 1000 : raw / (1024 * 1024);
            if (double.IsInfinity(result)) return null;
            return result;
        }

        private static SamplerNative.PdhValue? ReadCounter(IntPtr handle)
        {
            SamplerNative.PdhValue value;
            if (handle == IntPtr.Zero ||
                SamplerNative.PdhGetFormattedCounterValue(handle, Format, IntPtr.Zero, out value) != 0) return null;
            return value;
        }

        internal static double? Value(SamplerNative.PdhValue? input, bool percent)
        {
            if (!input.HasValue || input.Value.Status>1) return null;
            double n=input.Value.Number;
            if (!(n>=0) || double.IsInfinity(n)) return null;
            return percent ? Math.Min(100,n) : n;
        }

        internal static double? LogicalPeak(double? high, string instance, SamplerNative.PdhValue reading)
        {
            int index;
            if (!int.TryParse(instance,System.Globalization.NumberStyles.None,
                    System.Globalization.CultureInfo.InvariantCulture,out index) || index<0) return high;
            double? value=Value(reading,true);
            return value.HasValue && (!high.HasValue || value>high) ? value : high;
        }

        private double? ReadPeak(IntPtr counter, bool isGpu)
        {
            int bytes = 0, count;
            if (SamplerNative.PdhGetFormattedCounterArrayW(counter, Format, ref bytes, out count, IntPtr.Zero) != MoreData ||
                bytes <= 0 || bytes > MaxArrayBytes) return null;
            int capacity = bytes;
            IntPtr buffer = Marshal.AllocHGlobal(capacity);
            try
            {
                // If the instance list changed, omit this value and size afresh next tick.
                int stride = Marshal.SizeOf<SamplerNative.PdhItem>();
                if (SamplerNative.PdhGetFormattedCounterArrayW(counter, Format, ref bytes, out count, buffer) != 0 ||
                    bytes <= 0 || bytes > capacity || count <= 0 || count > bytes / stride) return null;
                var engines = isGpu ? new GpuEngines() : null;
                double? peak = null;
                for (int i = 0; i < count; i++)
                {
                    var item = Marshal.PtrToStructure<SamplerNative.PdhItem>(IntPtr.Add(buffer, i * stride));
                    if (item.Name == IntPtr.Zero || item.Value.Status > 1 ||
                        (item.Value.Number == 0 && (isGpu ? engines.Busiest.HasValue : peak.HasValue))) continue;
                    string name = Marshal.PtrToStringUni(item.Name);
                    if (isGpu) engines.Add(name, item.Value.Number);
                    else peak = LogicalPeak(peak, name, item.Value);
                }
                return isGpu ? engines.Busiest : peak;
            }
            finally { Marshal.FreeHGlobal(buffer); }
        }
    }

    internal sealed class GpuEngines
    {
        private readonly Dictionary<string, double> totals = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        public double? Busiest { get; private set; }

        private static int NumberEnd(string value, int start)
        {
            int end = start;
            while (end < value.Length && value[end] >= '0' && value[end] <= '9') end++;
            return end;
        }

        public void Add(string instance, double percent)
        {
            // pid_N_luid_..._phys_N_eng_N_engtype_... . Keep LUID, physical index and engine index.
            const StringComparison comparison = StringComparison.OrdinalIgnoreCase;
            if (string.IsNullOrEmpty(instance) || !instance.StartsWith("pid_", comparison) ||
                !(percent >= 0) || double.IsInfinity(percent)) return;
            int luid = instance.IndexOf("_luid_", 4, comparison);
            if (luid <= 4 || NumberEnd(instance, 4) != luid) return;
            int physical = instance.IndexOf("_phys_", luid + 6, comparison);
            if (physical <= luid + 6) return;
            int engine = instance.IndexOf("_eng_", physical + 6, comparison);
            if (engine <= physical + 6 || NumberEnd(instance, physical + 6) != engine) return;
            int end = NumberEnd(instance, engine + 5);
            if (end == engine + 5 || (end < instance.Length && instance[end] != '_')) return;
            if (percent == 0)
            {
                if (!Busiest.HasValue) Busiest = 0;
                return;
            }
            string key = instance.Substring(luid, end - luid);
            double previous;
            totals.TryGetValue(key, out previous);
            double sum = Math.Min(100, previous + percent);
            totals[key] = sum;
            Busiest = Math.Max(Busiest.GetValueOrDefault(), sum);
        }
    }

    internal static class SamplerNative
    {
        public static bool Unavailable(Exception error)
        {
            return error is DllNotFoundException || error is EntryPointNotFoundException ||
                error is BadImageFormatException || error is UnauthorizedAccessException ||
                error is System.Security.SecurityException || error is MarshalDirectiveException;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct PerformanceInfo
        {
            public uint Size;
            public UIntPtr CommitTotal, CommitLimit, CommitPeak, PhysicalTotal, PhysicalAvailable;
            public UIntPtr SystemCache, KernelTotal, KernelPaged, KernelNonpaged, PageSize;
            public uint HandleCount, ProcessCount, ThreadCount;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        public struct ProcessEntry
        {
            public int Size;
            public uint Usage, Pid;
            public UIntPtr Heap;
            public uint ModuleId, ThreadCount, ParentId;
            public int Priority;
            public uint Flags;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string Name;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct PdhValue
        {
            public uint Status;
            public double Number;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct PdhItem
        {
            public IntPtr Name;
            public PdhValue Value;
        }

        public sealed class QueryHandle : SafeHandleZeroOrMinusOneIsInvalid
        {
            public QueryHandle() : base(true) { }

            protected override bool ReleaseHandle()
            {
                try { return PdhCloseQuery(handle) == 0; }
                catch (Exception ex) when (Unavailable(ex)) { return false; }
            }
        }

        [DllImport("kernel32.dll", ExactSpelling = true)]
        public static extern bool GetSystemTimes(out long idle, out long kernel, out long user);

        [DllImport("kernel32.dll", ExactSpelling = true)]
        public static extern bool K32GetPerformanceInfo(out PerformanceInfo info, int size);

        [DllImport("kernel32.dll", ExactSpelling = true)]
        public static extern SafeFileHandle CreateToolhelp32Snapshot(uint flags, uint pid);

        [DllImport("kernel32.dll", ExactSpelling = true)]
        public static extern bool Process32FirstW(SafeFileHandle snapshot, ref ProcessEntry entry);

        [DllImport("kernel32.dll", ExactSpelling = true)]
        public static extern bool Process32NextW(SafeFileHandle snapshot, ref ProcessEntry entry);

        [DllImport("kernel32.dll", ExactSpelling = true)]
        public static extern SafeProcessHandle OpenProcess(uint access, bool inherit, uint pid);

        [DllImport("kernel32.dll", ExactSpelling = true)]
        public static extern bool GetProcessTimes(SafeProcessHandle process, out long created, out long exit,
            out long kernel, out long user);

        [DllImport("pdh.dll", ExactSpelling = true)]
        public static extern uint PdhOpenQueryW(IntPtr source, UIntPtr user, out QueryHandle query);

        [DllImport("pdh.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
        public static extern uint PdhAddEnglishCounterW(QueryHandle query, string path, UIntPtr user, out IntPtr counter);

        [DllImport("pdh.dll", ExactSpelling = true)]
        public static extern uint PdhCollectQueryData(QueryHandle query);

        [DllImport("pdh.dll", ExactSpelling = true)]
        public static extern uint PdhGetFormattedCounterValue(IntPtr counter, uint format, IntPtr type, out PdhValue value);

        [DllImport("pdh.dll", ExactSpelling = true)]
        public static extern uint PdhGetFormattedCounterArrayW(IntPtr counter, uint format, ref int bytes,
            out int count, IntPtr buffer);

        [DllImport("pdh.dll", ExactSpelling = true)]
        private static extern uint PdhCloseQuery(IntPtr handle);
    }
}
