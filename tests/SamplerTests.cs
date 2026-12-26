using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace WinOpt
{
    internal static class SamplerTests
    {
        public static void Run(Action<bool, string> check)
        {
            var before = new CpuTimes { Idle = 10, Kernel = 100, User = 20 };
            var now = new CpuTimes { Idle = 40, Kernel = 140, User = 40 };
            double total;
            check(now.PercentSince(before, out total) == 50 && total == 60,
                "CPU 时间差包含内核和用户时间，空闲仅扣除一次");
            check(before.PercentSince(before, out total) == null && total == 0, "零时长不报 CPU 0%");
            check(before.PercentSince(now, out total) == null, "CPU 计数回退留空");
            now.Idle = 71;
            check(now.PercentSince(before, out total) == null, "空闲增量超过总时间留空");
            now.Idle = 10;
            check(now.PercentSince(before, out total) == 100, "无空闲增量可报 100%");
            now = new CpuTimes { Idle = 50, Kernel = 140, User = 20 };
            check(now.PercentSince(before, out total) == 0, "完全空闲可报 0%");

            check(Sampler.PagePercent(0, 0) == null && Sampler.PagePercent(10, 9) == null,
                "无效内存页计数留空");
            check(Sampler.PagePercent(0, 5) == 0 && Sampler.PagePercent(7, 7) == 100 &&
                  Sampler.PagePercent(1UL << 36, 1UL << 38) == 25, "内存与提交率支持 64 位页数");

            CheckProcesses(check);
            CheckDisk(check);
            CheckGpu(check);
            check(IntPtr.Size == 8 && Marshal.SizeOf<SamplerNative.PerformanceInfo>() == 104 &&
                  Marshal.SizeOf<SamplerNative.ProcessEntry>() == 568 &&
                  Marshal.SizeOf<SamplerNative.PdhValue>() == 16 && Marshal.SizeOf<SamplerNative.PdhItem>() == 24,
                "x64 原生结构大小符合 SDK 布局");
        }

        private static ProcessReading Reading(long created, long ticks, string name)
        {
            return new ProcessReading { Created = created, Ticks = ticks, Name = name };
        }

        private static void CheckProcesses(Action<bool, string> check)
        {
            var old = new Dictionary<uint, ProcessReading>
            {
                { 0, Reading(1, 1, "Idle") },
                { 1, Reading(1, 2, "old") },
                { 2, Reading(2, 150, "editor.exe") },
                { 3, Reading(3, 200, "gone") },
                { 4, Reading(4, 100, "reset") },
                { 5, Reading(5, 0, "工作.exe") }
            };
            var current = new Dictionary<uint, ProcessReading>
            {
                { 0, Reading(1, 999, "Idle") },
                { 1, Reading(99, 900, "reused") },
                { 2, Reading(2, 158, "editor.exe") },
                { 4, Reading(4, 1, "reset") },
                { 5, Reading(5, 20, @"demo\工作.EXE") },
                { 6, Reading(6, 800, "new") }
            };
            var sample = new Sample();
            ProcessReading.SelectTop(old, current, 200, sample);
            check(sample.TopProcess == "工作" && sample.TopCpu == 10,
                "跨 CPU 归一化，排除空闲、PID 复用、回退、新进程和已退出进程，剥离路径");
            current[2] = Reading(2, 170, "editor.exe");
            ProcessReading.SelectTop(old, current, 200, sample);
            check(sample.TopProcess == "editor", "相同 CPU 增量选 PID 较小的进程");
            current[2] = Reading(2, 170, "s\u202Etxt.exe");
            ProcessReading.SelectTop(old, current, 200, sample);
            check(sample.TopProcess == "名称已隐藏", "进程名隐藏双向控制字符");
            ProcessReading.SelectTop(old, current, 19, sample);
            check(sample.TopCpu == 100, "快照时间错位时百分比不越界");
            ProcessReading.SelectTop(current, current, 200, sample);
            check(sample.TopProcess == null && sample.TopCpu == null, "无活动不沿用上次进程");
            ProcessReading.SelectTop(old, current, 0, sample);
            check(sample.TopProcess == null && sample.TopCpu == null, "分母为零时进程占用留空");
        }

        private static void CheckDisk(Action<bool, string> check)
        {
            var raw = new SamplerNative.PdhValue { Status = 0, Number = 0.0125 };
            check(PdhCounters.DiskValue(raw, true) == 12.5, "秒转毫秒");
            raw.Status = 1;
            raw.Number = 256 * 1024 * 1024;
            check(PdhCounters.DiskValue(raw, false) == 256, "PDH 新数据按 MiB/s 换算");
            raw.Number = 0;
            check(PdhCounters.DiskValue(raw, false) == 0, "有效零吞吐量保留");
            raw.Status = 0x800007D1;
            check(PdhCounters.DiskValue(raw, false) == null && PdhCounters.DiskValue(null, true) == null,
                "PDH 无效状态和缺失计数器均留空");
            raw.Status = 0;
            foreach (double invalid in new[] { -1, double.NaN, double.PositiveInfinity, double.MaxValue })
            {
                raw.Number = invalid;
                check(PdhCounters.DiskValue(raw, true) == null, "过滤负数、非有限数和溢出延迟");
            }
        }

        private static void CheckGpu(Action<bool, string> check)
        {
            const string adapter = "_luid_0x00000000_0x00001001";
            const string engine = adapter + "_phys_0_eng_2_engtype_3D";
            var gpu = new GpuEngines();
            gpu.Add("_Total", 95);
            gpu.Add("pid_3" + adapter + "_phys_0_eng__engtype_Copy", 70);
            gpu.Add("pid_4" + engine, double.NaN);
            gpu.Add("pid_5" + engine, -1);
            gpu.Add("pid_6" + engine, double.PositiveInfinity);
            check(!gpu.Busiest.HasValue, "GPU 不识别的实例及无效数字留空");
            gpu.Add("pid_10" + engine, 0);
            check(gpu.Busiest == 0, "有效 GPU 零值保留");
            gpu.Add("pid_11" + engine, 25);
            gpu.Add("pid_12" + engine.ToUpperInvariant(), 30);
            gpu.Add("pid_13" + adapter + "_phys_0_eng_20_engtype_3D", 52);
            gpu.Add("pid_14" + adapter + "_phys_1_eng_2_engtype_3D", 44);
            gpu.Add("pid_15_luid_0x00000000_0x00001002_phys_0_eng_2_engtype_3D", 40);
            check(gpu.Busiest == 55, "按适配器、物理编号、引擎编号汇总进程，再取最高值");
            gpu.Add("pid_16" + engine, 50);
            check(gpu.Busiest == 100, "GPU 同引擎汇总最多 100%");
        }
    }
}
