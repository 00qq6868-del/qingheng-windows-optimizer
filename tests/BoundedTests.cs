#if TESTING
using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

namespace WinOpt
{
    internal static partial class TestRunner
    {
        // Read only the already-installed vendor utility, never a PATH substitute.
        private static double? Temperature()
        {
            string binary=Path.Combine(Environment.SystemDirectory,"nvidia-smi.exe");
            if(!File.Exists(binary)) return null;
            try
            {
                using(var query=Process.Start(new ProcessStartInfo {
                    FileName=binary,Arguments="--query-gpu=temperature.gpu --format=csv,noheader,nounits",
                    UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true
                }))
                {
                    if(query==null || !query.WaitForExit(2500) || query.ExitCode!=0) return null;
                    double n;
                    string line=query.StandardOutput.ReadLine();
                    if(double.TryParse(line,NumberStyles.Float,CultureInfo.InvariantCulture,out n) && n>=0 && n<150)
                        return n;
                }
            }
            catch (Exception) { return null; }
            return null;
        }
        private static bool CheckHeadroom(string phase, Stopwatch timer)
        {
            SamplerNative.PerformanceInfo mem;
            if(!SamplerNative.K32GetPerformanceInfo(out mem,System.Runtime.InteropServices.Marshal.SizeOf<SamplerNative.PerformanceInfo>()))
                return false;
            double available=mem.PhysicalAvailable.ToUInt64()*mem.PageSize.ToUInt64()/1073741824.0;
            double? committed=Sampler.PagePercent(mem.CommitTotal.ToUInt64(),mem.CommitLimit.ToUInt64());
            double? gpu=Temperature();
            double free=new DriveInfo(Path.GetPathRoot(Root)).AvailableFreeSpace/1073741824.0;
            var start=new CpuTimes();var finish=new CpuTimes(); double total;
            if(!SamplerNative.GetSystemTimes(out start.Idle,out start.Kernel,out start.User)) return false;
            Thread.Sleep(250);
            if(!SamplerNative.GetSystemTimes(out finish.Idle,out finish.Kernel,out finish.User)) return false;
            var load=finish.PercentSince(start,out total);
            using(var current=Process.GetCurrentProcess())
            {
                double peak=current.PeakWorkingSet64/1048576d;
                Console.WriteLine("{0}  cpu={1}%  gpu={2}C  available={3}GiB  commit={4}%  process_peak={5}MiB  seconds={6}",
                    phase,Ui.Num(load),Ui.Num(gpu),Ui.Num(available),Ui.Num(committed),Ui.Num(peak),Ui.Num(timer.Elapsed.TotalSeconds));
                return gpu<75 && load<65 && free>1 && available>6 && committed<90 && peak<256 && timer.Elapsed.TotalSeconds<30;
            }
        }
        static partial void Bounded()
        {
            Console.WriteLine("仅单线程合成数据和微小临时文件，不执行硬件压力循环。CPU 温度未读取。");
            var timer=Stopwatch.StartNew();
            if(!CheckHeadroom("开始",timer))
            { Skip("资源或温度条件无法核对，未进行边界测试。");return; }
            var top=Stopwatch.StartNew();
            using(var stream=new MemoryStream(3600000))
            {
                byte[] header=Encoding.ASCII.GetBytes("ProcessID,SwapChainAddress,DisplayedTime\n");
                stream.Write(header,0,header.Length);
                byte[] group=Encoding.ASCII.GetBytes(string.Concat(Enumerable.Repeat("7,0xA,16.5\n",1000)));
                for(int j=0;j<250;j++) stream.Write(group,0,group.Length);
                stream.Position=0;
                var result=FrameReader.Read(stream);
                Check(result.Rows==250000 && result.Groups.Single().Valid==250000 && result.Groups[0].P99==16.5,
                    "恰好 25 万条合成帧时间全部可统计，P99 与输入一致");
                Check(result.Groups[0].PeakRecord==1 && result.Groups[0].TimeShare33==0 &&
                    result.Groups[0].TimeShare50==0,"25 万个等值的首次最大值为第 1 条，两个时长占比均为零");
            }
            Console.WriteLine("fixture_csv_ms="+top.ElapsedMilliseconds);
            if(!CheckHeadroom("解析后",timer))
            {Skip("触发保守资源门槛，跳过额外列、文件数量和容量测试。");return;}
            VerifyCsvAllocations();
            if(!CheckHeadroom("列对照后",timer))
            {Skip("触发保守资源门槛，跳过文件数量和容量测试。");return;}
            var now=DateTime.UtcNow.AddDays(45);
            var vault=TempVault.ForFixtures(Path.Combine(Root,"bounded"),()=>now);
            Directory.CreateDirectory(vault.Source);
            top.Restart();
            for(int i=0;i<501;i++) using(File.Create(Path.Combine(vault.Source,i+".tmp"))) {}
            var listing=vault.Scan(30);
            Check(listing.Limited && listing.Rows.Count==500 && listing.Seen==500 &&
                Directory.GetFiles(vault.Source).Length==501,"501 个空样本只列出 500 项，标记截断且保留所有文件");
            Console.WriteLine("fixture_preview_ms="+top.ElapsedMilliseconds);
            if(!CheckHeadroom("预览后",timer))
            {Skip("触发保守资源门槛，跳过容量测试。");return;}
            Directory.CreateDirectory(vault.Store);
            for(int i=0;i<999;i++) using(File.Create(Path.Combine(vault.Store,i+".fixture"))) {}
            Check(Blocked(()=>vault.Isolate(listing.Rows[0])) && Directory.GetFiles(vault.Store).Length==999 &&
                Directory.GetFiles(vault.Source).Length==501,"隔离区不足两个记录位置时拒绝隔离，原件和邻项不变");
            string selected=Path.Combine(vault.Source,listing.Rows[0].Name);
            File.Move(Path.Combine(vault.Store,"1.fixture"),Path.Combine(Root,"fixture-kept.txt"));
            Held approved=vault.Isolate(listing.Rows[0]);
            var inventory=vault.Inventory();
            Check(inventory.Rows.Single().Token==approved.Token && inventory.Seen==1000 && !inventory.Limited &&
                inventory.Excluded==998,"容量保护线上最新隔离项可见，孤立记录单独计数");
            Check(vault.Restore(inventory.Rows.Single()) && File.Exists(selected) && Directory.GetFiles(vault.Store).Length==998,
                "容量保护线上恢复仍可操作，清除相应记录且保留其他条目");
            Console.WriteLine("fixture_storage_ms="+top.ElapsedMilliseconds);
            Check(CheckHeadroom("结束",timer),"收尾时资源与温度仍在本次测试的保守门槛内");
        }
    }
}
#endif
