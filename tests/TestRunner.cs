using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Windows;
using static WinOpt.Ui;

namespace WinOpt
{
    internal static partial class TestRunner
    {
        private static int count, failures, skipped;
        internal static string Root, Project;
        internal static string Results { get; private set; }
        internal static void Skip(string reason)
        {
            ++skipped;
            Console.WriteLine("[SKIP] " + reason);
        }
        internal static void Check(bool ok, string what)
        {
            count++;
            if (!ok) failures++;
            Console.WriteLine((ok ? "PASS " : "FAIL ") + what);
        }
        private static void RunCase(string name, Action test)
        {
            Console.WriteLine("\n[" + name + "]");
            try { test(); }
            catch (DesktopBusyException) { Skip("检测到近期输入或无法确认空闲，暂停本组交互或实机采样。"); }
            catch (Exception e)
            {
                Check(false, e.GetBaseException().GetType().Name + " " + e.GetBaseException().Message);
                Console.WriteLine(e.GetBaseException().StackTrace);
            }
        }

        [STAThread]
        public static int Main(string[] args)
        {
            Console.OutputEncoding = new UTF8Encoding(false);
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("zh-CN");
            var dir = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory);
            Project = dir.Parent.FullName;
            if (dir.Name != "tests" || !File.Exists(Path.Combine(Project, "src", "WinOpt.manifest"))) return 2;
            string mode = args.Length == 0 ? "--unit" : args[0];
            Guid runId;
            idleOnly=args.Length==3 && args[2]=="--idle-only";
            if (args.Length>(idleOnly?3:2) || (args.Length>=2 && !Guid.TryParseExact(args[1],"N",out runId))) return 2;
            using (var id = WindowsIdentity.GetCurrent())
                if (new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator))
                { Console.WriteLine("请在普通权限下测试。"); return 2; }
            if (args.Length==2 && mode.StartsWith("--peer-",StringComparison.Ordinal))
                return FixturePeer(mode,Path.Combine(dir.FullName,"scratch",args[1]));
            Console.WriteLine("WinOpt " + Program.Version + "  " +
                mode + "  " + DateTimeOffset.Now.ToString("yyyy-MM-dd HH:mm:ss zzz"));
            string scratch = Path.Combine(dir.FullName,"scratch");
            Root = Path.Combine(scratch,Guid.NewGuid().ToString("N"));
            using (var dirs = new LocalFiles())
            {
                string parent=Path.Combine(dir.FullName,"results");
                dirs.Pin(parent,true);
                Results=Path.Combine(parent,args.Length>=2?args[1]:Guid.NewGuid().ToString("N"));
                dirs.Pin(Results,true);
                Console.WriteLine("RESULT_DIR "+Path.GetFileName(Results));
                dirs.Pin(scratch,true);
                if (Directory.Exists(Root)) return 2;
                Directory.CreateDirectory(Root);
                Environment.SetEnvironmentVariable("TEMP",Root);
                Environment.SetEnvironmentVariable("TMP",Root);
                try
                {
                    switch(mode)
                    {
                        case "--unit":
                        case "--unit-wait":
                            RunCase("采样", () => SamplerTests.Run(Check));
                            RunCase("采样质量", TestQuality);
                            RunCase("手动计时", () => TimingTests.Run(Check));
                            RunCase("启动", () => StartupTests.Run(Check));
                            RunCase("帧时间", () => FrameTests.Run(Check));
                            RunCase("隔离与恢复", () => StorageTests.Run(Check,Root));
                            RunCase("符号链接", () => StorageTests.SymbolicLinks(Check,Root,mode=="--unit-wait"));
                            RunCase("跨进程占用和恢复", TestPeer);
                            MoreTests();
                            break;
                        case "--recovery": RunCase("跨进程占用和恢复", TestPeer); break;
                        case "--links":
                        case "--links-wait":
                            RunCase("符号链接", () => StorageTests.SymbolicLinks(Check,Root,mode=="--links-wait"));
                            break;
                        case "--live": RunDesktop("本机只读", Live); break;
                        case "--capture": RunDesktop("WPF 真实采样 15 秒", () => TestCapture(15)); break;
                        case "--capture30": RunDesktop("WPF 真实采样 30 秒", () => TestCapture(30)); break;
                        case "--capture60": RunDesktop("WPF 真实采样 60 秒", () => TestCapture(60)); break;
                        case "--stop": RunDesktop("采集中途停止", TestMidIntervalStop); break;
                        case "--ui": RunDesktop("交互测试", () => TestInterface()); break;
                        case "--wheel": RunDesktop("嵌套表格滚轮", TestWheel); break;
                        case "--smoke": RunDesktop("发行版", () => TestRelease()); break;
                        case "--bounded": RunCase("边界测试", () => Bounded()); break;
                        case "--csv-cost": RunCase("CSV 额外列", CsvCost); break;
                        default: return 2;
                    }
                }
                finally
                {
                    if (Path.GetFullPath(Root).StartsWith(scratch+"\\",StringComparison.OrdinalIgnoreCase) &&
                        Path.GetFileName(Root).Length == 32 && (File.GetAttributes(Root) & FileAttributes.ReparsePoint) == 0)
                        RemoveFixture(new DirectoryInfo(Root));
                }
            }
            Console.WriteLine("\nRESULT  {0} passed / {1} failed / {2} total",count - failures,failures,count);
            Console.WriteLine("SKIPPED "+skipped);
            return failures>0 ? 1 : skipped>0 ? 3 : count>0 ? 0 : 1;
        }
        private static void RemoveFixture(DirectoryInfo root)
        {
            foreach (var f in root.EnumerateFileSystemInfos())
            {
                var sub = f as DirectoryInfo;
                if (sub != null && (f.Attributes & FileAttributes.ReparsePoint) == 0) RemoveFixture(sub);
                else
                {
                    if ((f.Attributes & FileAttributes.ReadOnly) != 0 && (f.Attributes & FileAttributes.ReparsePoint) == 0)
                        f.Attributes &= ~FileAttributes.ReadOnly;
                    f.Delete();
                }
            }
            root.Delete(false);
        }
        static partial void TestInterface();
        static partial void TestRelease();
        static partial void MoreTests();
        static partial void Bounded();

        private static void Live()
        {
            var wall = Stopwatch.StartNew();
            var m = Machine.Read();
            Console.WriteLine("{0} {1}  {2}  {3}C/{4}T  {5} GiB  {6} ({7})  {8}",m.Version,m.Build,
                m.Cpu,m.Cores,m.Threads,Num(m.Ram),m.Gpu,m.Driver,m.Power);
            Console.WriteLine("overview_ms={0} CPU={1}% RAM={2}% Commit={3}% SystemFree={4} GiB",
                wall.ElapsedMilliseconds,Num(m.CpuLoad),Num(m.MemoryPercent),Num(m.CommitPercent),Num(m.Free));
            foreach (var w in m.Warnings) Console.WriteLine("WARN "+w);
            Check(m.Build != "未知" && m.Ram>0 && m.Capacity>0 && m.Available>=0, "读取系统、内存及系统盘");
            Check(m.CpuLoad>=0 && m.CpuLoad<=100 && m.CommitPercent>0, "处理器及提交量");
            Check(m.Cores>0 && m.Threads>=m.Cores && Machine.Rank(m.Gpu)>=2, "可识别物理显卡和处理器核心");
            wall.Restart();
            var boot = StartupReader.Read();
            Console.WriteLine("startup_ms={0} total={1} boot100={2} app101={3}",
                wall.ElapsedMilliseconds,boot.Items.Count,boot.Boots.Count,boot.Loads.Count);
            Console.WriteLine(boot.HistoryLine(100));
            Console.WriteLine(boot.HistoryLine(101));
            foreach (var w in boot.Warnings) Console.WriteLine("WARN "+w);
            Check(wall.Elapsed.TotalSeconds < 5, "启动登记项限时读取");
            Check(boot.Items.All(x => !string.IsNullOrEmpty(x.Name) && x.State=="未知"), "启动登记不推断启用状态");
            Check(boot.BootState!=HistoryState.Unknown && boot.LoadState!=HistoryState.Unknown &&
                (boot.BootState!=HistoryState.Read || boot.Boots.Count>0) &&
                (boot.LoadState!=HistoryState.Read || boot.Loads.Count>0) &&
                ((boot.Boots.Count>0 && boot.Loads.Count>0) || boot.Warnings.Count>0),
                "两种启动事件独立返回可用记录或明确的缺失原因");
            using (var sampler = new Sampler())
            {
                const int n = 12;
                sampler.Start();
                wall.Restart();
                var readings = new Sample[n];
                Console.WriteLine("elapsed_s    CPU%    RAM%  commit%  busyGPU%  disk_ms  disk_MiB/s  top_cpu%    core%   DPC%   IRQ%  reads/s");
                for (int i=0;i<n;++i)
                {
                    Thread.Sleep(Math.Max(1,(int)((i+1)*1000 - wall.ElapsedMilliseconds)));
                    var v = readings[i] = sampler.Next();
                    Console.WriteLine("{0,9} {1,7} {2,7} {3,8} {4,9} {5,8} {6,11} {7,9} {8,8} {9,6} {10,6} {11,8}",
                        Num(v.Seconds,"","0.000"),Num(v.Cpu),Num(v.Memory),Num(v.Commit),Num(v.Gpu),
                        Num(v.DiskMs,"","0.000"),Num(v.DiskMBs,"","0.000"),Num(v.TopCpu),
                        Num(v.BusyLogical),Num(v.Dpc,"","0.00"),Num(v.Interrupt,"","0.00"),Num(v.PageReads));
                }
                foreach(var w in sampler.Warnings) Console.WriteLine("WARN "+w);
                Check(readings.All(r=>r.Cpu >= 0 && r.Cpu<=100 && r.Memory>=0 && r.Commit>=0), "CPU、内存、提交量连续有效");
                Check(readings.All(r=>r.Gpu==null || (r.Gpu>=0 && r.Gpu<=100)), "GPU 范围");
                Check(readings.All(r=>r.DiskMBs==null || r.DiskMBs>=0) && readings.All(r=>r.DiskMs==null || r.DiskMs>=0), "磁盘计数器范围");
                Check(readings.All(r=>r.TopCpu==null || (r.TopCpu>0 && r.TopCpu<=100)), "可比较进程占比范围");
                Check(readings.Zip(readings.Skip(1),(a,b)=>b.Seconds>a.Seconds).All(x=>x), "高精度时间单调递增");
                Check(readings.All(r=>r.BusyLogical==null || r.BusyLogical>=0 && r.BusyLogical<=100),"最忙逻辑处理器占比范围");
                Check(readings.All(r=>(r.Dpc==null || r.Dpc>=0 && r.Dpc<=100) &&
                    (r.Interrupt==null || r.Interrupt>=0 && r.Interrupt<=100) && (r.PageReads==null || r.PageReads>=0)),"DPC、中断及缺页计数器范围");
                Console.WriteLine("logical={0} dpc={1} irq={2} page_reads={3}",
                    readings.Count(r=>r.BusyLogical.HasValue),readings.Count(r=>r.Dpc.HasValue),
                    readings.Count(r=>r.Interrupt.HasValue),readings.Count(r=>r.PageReads.HasValue));
                Console.WriteLine("valid_samples={0} gpu={1} latency={2} throughput={3} process={4}",
                    n,readings.Count(r=>r.Gpu.HasValue),readings.Count(r=>r.DiskMs.HasValue),
                    readings.Count(r=>r.DiskMBs.HasValue),readings.Count(r=>r.TopCpu.HasValue));
            }
        }
    }
}
