using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Management;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace WinOpt
{
    internal sealed class Machine
    {
        public string Version = "Windows 版本未知", Build = "未知", Cpu = "处理器型号未知", Gpu = "显卡型号未知",
            Driver = "未知", Power = "供电未知", Drive = "系统盘";
        public int Threads, Cores;
        public double? Ram, Available, Commit, Limit, Free, Capacity, CpuLoad;
        public DateTime At;
        public readonly List<string> Warnings = new List<string>();
        public double? MemoryPercent { get { return Ram > 0 ? 100.0 * (Ram - Available) / Ram : null; } }
        public double? CommitPercent { get { return Limit > 0 ? 100.0 * Commit / Limit : null; } }
        public double? DiskPercent { get { return Capacity > 0 ? 100.0 * (Capacity - Free) / Capacity : null; } }

        [StructLayout(LayoutKind.Sequential)]
        private struct PowerState
        {
            public byte Ac, BatteryFlag, Percent, Flags;
            public int Life, FullLife;
        }
        [DllImport("kernel32.dll", ExactSpelling = true)]
        private static extern bool GetSystemPowerStatus(out PowerState state);

        public static string Edition(string id)
        {
            switch (id)
            {
                case "CoreCountrySpecific": return "家庭中文版";
                case "CoreSingleLanguage": return "家庭单语言版";
                case "Core": return "家庭版";
                case "Professional": return "专业版";
                case "Enterprise": return "企业版";
                case "Education": return "教育版";
                default: return "";
            }
        }
        private void ReadOs()
        {
            using (var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion", false))
            {
                if (key == null) throw new IOException();
                int major = int.Parse(Convert.ToString(key.GetValue("CurrentBuildNumber"), CultureInfo.InvariantCulture),
                    CultureInfo.InvariantCulture);
                string release = Convert.ToString(key.GetValue("DisplayVersion"), CultureInfo.InvariantCulture);
                string edition = Edition(key.GetValue("EditionID") as string);
                var rev = key.GetValue("UBR");
                Version = (major >= 22000 ? "Windows 11 " : "Windows ") + edition + " " + release;
                Build = major.ToString(CultureInfo.InvariantCulture) + (rev == null ? "" : "." + rev);
            }
        }
        private static void Query(string sql, Action<ManagementBaseObject> visit)
        {
            var options = new EnumerationOptions { ReturnImmediately = true, Rewindable = false,
                Timeout = TimeSpan.FromSeconds(2) };
            using (var search = new ManagementObjectSearcher(@"root\cimv2", sql, options))
            using (var rows = search.Get())
                foreach (ManagementBaseObject row in rows) using (row) visit(row);
        }

        // A virtual display adapter may precede the notebook GPU. Prefer an RTX
        // match for display only. This is not evidence of which GPU an app used.
        internal static int Rank(string model)
        {
            if (string.IsNullOrWhiteSpace(model)) return 0;
            string s = model.ToUpperInvariant();
            if (s.Contains("VIRTUAL") || s.Contains("REMOTE") || s.Contains("BASIC DISPLAY")) return 1;
            if (s.Contains("NVIDIA") && s.Contains("RTX")) return 4;
            if (s.Contains("NVIDIA") || s.Contains("RADEON") || s.Contains("ARC(TM)")) return 3;
            return 2;
        }
        private static int wmiBusy;
        private static Machine Hardware()
        {
            var m = new Machine();
            try
            {
                int rank = 0;
                Query("SELECT Name, DriverVersion FROM Win32_VideoController", row =>
                {
                    string model = Convert.ToString(row["Name"]);
                    if (Rank(model) > rank)
                    {
                        m.Gpu = model;
                        rank = Rank(model);
                        m.Driver = Convert.ToString(row["DriverVersion"]);
                    }
                });
                if (rank < 2) m.Warnings.Add("未识别到物理显卡，已保留可见的显示设备信息。");
            }
            catch (Exception) { m.Warnings.Add("显卡信息不可用。"); }
            try
            {
                Query("SELECT Name, NumberOfCores FROM Win32_Processor", row =>
                {
                    m.Cpu = Convert.ToString(row["Name"]).Trim();
                    m.Cores += Convert.ToInt32(row["NumberOfCores"]);
                });
            }
            catch (Exception) { m.Warnings.Add("处理器型号和核心数不完整。"); }
            return m;
        }

        private void ReadMemory()
        {
            SamplerNative.PerformanceInfo p;
            if (!SamplerNative.K32GetPerformanceInfo(out p, Marshal.SizeOf<SamplerNative.PerformanceInfo>()))
            { Warnings.Add("未能读取内存和提交量。"); return; }
            double pages = p.PageSize.ToUInt64() / 1073741824.0;
            Ram = p.PhysicalTotal.ToUInt64() * pages;
            Available = p.PhysicalAvailable.ToUInt64() * pages;
            Commit = p.CommitTotal.ToUInt64() * pages;
            Limit = p.CommitLimit.ToUInt64() * pages;
        }

        public static Machine Read()
        {
            var machine = new Machine { Threads = Environment.ProcessorCount };
            Task<Machine> info = null;
            if (Interlocked.Exchange(ref wmiBusy, 1) == 0)
                info = Task.Run(() =>
                {
                    try { return Hardware(); }
                    finally { Interlocked.Exchange(ref wmiBusy, 0); }
                });
            try { machine.ReadOs(); }
            catch (Exception) { machine.Warnings.Add("系统版本读取失败。"); }
            try
            {
                machine.Drive = Path.GetPathRoot(Environment.SystemDirectory);
                var disk = new DriveInfo(machine.Drive);
                machine.Free = disk.AvailableFreeSpace / 1073741824.0;
                machine.Capacity = disk.TotalSize / 1073741824.0;
            }
            catch (Exception) { machine.Warnings.Add("系统盘余量不可用。"); }
            PowerState power;
            if (GetSystemPowerStatus(out power))
                machine.Power = power.Ac == 1 ? "交流电源" : power.Ac == 0 ? "电池供电" : "供电未知";
            var a = new CpuTimes();
            var b = new CpuTimes();
            if (SamplerNative.GetSystemTimes(out a.Idle, out a.Kernel, out a.User))
            {
                Thread.Sleep(600);
                double ticks;
                if (SamplerNative.GetSystemTimes(out b.Idle, out b.Kernel, out b.User))
                    machine.CpuLoad = b.PercentSince(a, out ticks);
            }
            machine.ReadMemory();
            machine.At = DateTime.Now;
            if (info != null && info.Wait(3500))
            {
                var hw = info.Result;
                machine.Cpu = hw.Cpu; machine.Cores = hw.Cores;
                machine.Gpu = hw.Gpu; machine.Driver = hw.Driver;
                machine.Warnings.AddRange(hw.Warnings);
            }
            else machine.Warnings.Add("硬件查询繁忙或超时，请稍后刷新。");
            return machine;
        }

        public List<string> Suggestions()
        {
            var tips = new List<string>();
            var unknown = new List<string>();
            if (!CpuLoad.HasValue) unknown.Add("处理器");
            if (!MemoryPercent.HasValue) unknown.Add("物理内存");
            if (!CommitPercent.HasValue) unknown.Add("系统提交量");
            if (!Free.HasValue || !DiskPercent.HasValue) unknown.Add("系统盘");
            if (unknown.Count>0) tips.Add("读数不足，无法判断" + string.Join("、",unknown) + "。");
            if (Free < 15 || DiskPercent > 92)
                tips.Add("系统盘可用空间较少。先核对「设置 → 系统 → 存储」的占用分类，给更新和临时文件留出余量。");
            if (CommitPercent >= 80)
                tips.Add("系统提交量达到上限的八成。观察负载结束后是否回落，保留系统管理的分页文件。");
            if (MemoryPercent >= 85)
                tips.Add("可用内存偏少。用任务管理器核对工作集，先保存工作再处理已确认不用的应用。");
            if (CpuLoad >= 85)
                tips.Add("短时 CPU 占用偏高。用「卡顿诊断」检查它是否持续，单次读数无法定位原因。");
            if (Power == "电池供电") tips.Add("正使用电池。做对比时请保持供电方式一致。");
            if (tips.Count == 0) tips.Add("本次快照未触发空间、内存或 CPU 提醒。短时尖峰仍需在卡顿出现时采样。");
            return tips;
        }
    }
}
