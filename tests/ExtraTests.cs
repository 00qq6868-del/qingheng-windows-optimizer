#if TESTING
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace WinOpt
{
    internal static partial class TestRunner
    {
        static partial void MoreTests()
        {
            RunCase("指标与提示", TestAnalysis);
            RunCase("摘要与隐私", TestSummary);
            RunCase("文件导入", TestInput);
            RunCase("目录联接", TestJunction);
            RunCase("长路径", TestRecordLength);
        }
        private static void TestAnalysis()
        {
            var r=new ReadingSeries(new double?[]{double.NaN, null, double.PositiveInfinity,10,0,20});
            Check(r.Count==3 && r.Max==20 && r.At(0.5)==10 && r.At(.95)==19,"线性分位数保留零、排除空值和非有限值");
            Check(r.At(-1)==null && r.At(1.1)==null && r.At(double.NaN)==null,"分位超界时无读数");
            Check(new ReadingSeries(new double?[]{null}).At(0.99)==null,"空序列不补零");
            var run=new Capture { Planned=15 };
            for(int i=0;i<7;i++) run.Samples.Add(new Sample { Seconds=i+1, Cpu=i<2?92:70, DiskMs=300, DiskMBs=0 });
            Check(run.Gaps==0 && run.Insights().Count==1 && run.Insights()[0].Contains("未达到"),"零吞吐不触发磁盘提醒，两次 CPU 尖峰不触发重复提醒");
            var logical=new SamplerNative.PdhValue { Status=0,Number=98 };
            Check(PdhCounters.LogicalPeak(null,"_Total",logical)==null &&
                PdhCounters.LogicalPeak(10,"23",logical)==98,"排除汇总实例，只比较独立逻辑处理器");
            logical.Status=2;
            Check(PdhCounters.LogicalPeak(10,"23",logical)==10 && PdhCounters.Value(logical,false)==null,"忽略无效计数器状态");
            logical.Status=1;logical.Number=220;
            Check(PdhCounters.Value(logical,false)==220 && PdhCounters.Value(logical,true)==100,"次数不按百分比封顶");
            var busy=new Capture();
            for(int i=1;i<=5;i++) busy.Samples.Add(new Sample {Seconds=i,Cpu=15,BusyLogical=93});
            Check(busy.Insights().Any(x=>x.Contains("最忙逻辑处理器")),"低总占用下的反复局部高占用能提示复查");
            run.Samples[3].Cpu=90;
            Check(run.Insights()[0].Contains("3 个区间"),"从三个 CPU 高占用区间开始提示");
            run.Samples[6].Seconds=10;
            Check(run.Gaps==1 && run.Nearest(8)==null && run.Nearest(5.2).Seconds==5,"缺口和最近标记读数");
            Check(run.Mark(1) && !run.Mark(1.3) && !run.Mark(-3) && !run.Mark(double.NaN),"标记最短间隔与无效时间");
            for(int i=2;i<=12;++i) run.Mark(i);
            Check(run.Marks.Count==12 && !run.Mark(13),"标记数量上限");
            Check(Machine.Rank("NVIDIA RTX example")>Machine.Rank("Virtual Display Adapter") &&
                Machine.Edition("CoreCountrySpecific")=="家庭中文版","显卡类型优先级与中文版本");
            var m=FakeMachine();
            m.Available=null;m.Free=null;m.Limit=0;m.CpuLoad=null;
            Check(m.MemoryPercent==null && m.CommitPercent==null && m.DiskPercent==null,"缺失和分母为零时不伪造读数");
            Check(m.Suggestions().First().Contains("读数不足"),"全部未知时给出读数不足提示");
            m=FakeMachine();
            m.Free=12;m.Commit=8;m.Limit=10;
            Check(m.Suggestions().Count==2,"空间和系统提交量分别提醒");
            Check(Ui.Size(0)=="0 B" && Ui.Size(1024)=="1.0 KiB" && Ui.Size(1048576)=="1.00 MiB","二进制容量单位");
        }
        private static void TestSummary()
        {
            const string secret="UNIQUE_PRIVATE_FIXTURE";
            var m=FakeMachine();
            m.Driver=secret; m.Gpu=secret;m.Cpu=secret;m.Warnings.Add(secret);
            var c=FakeTrace();
            c.Samples[0].TopProcess=secret;c.Warnings=new[]{secret};
            var l=FakeLogin();
            l.Items[0].Name=secret;l.Warnings.Add(secret);l.Loads.Add(new LoadRecord { Name=secret });
            var frames=Shell.ParseCsv(null);
            frames.Groups[0].App=secret;frames.Groups[0].Chain=secret;frames.Groups[1].Pid=secret;
            string s=Report.Compose(m,c,l,frames,true,new List<double>{2.3},new List<double>());
            Check(!s.Contains(secret) && !s.Contains("示例程序") && !s.Contains(m.Drive),"摘要不含进程名、卷名、硬件名称、事件名、原始提示或 CSV 标识");
            Check(s.Contains("合成示例") && s.Contains("未测量游戏帧时间") && s.Contains("启动耗时未知"),"摘要保留数据限制与样例标签");
            string a=Report.Save(Root,s),b=Report.Save(Root,"test");
            Check(a!=b && File.ReadAllText(a)==s && File.ReadAllText(b)=="test","连续两次创建文件不覆盖，UTF-8 中文回读一致");
            Check(new FileInfo(a).DirectoryName==Path.Combine(Root,"reports"),"导出仅在指定目录的 reports 子文件夹");
            m.Cores=0;
            frames.Rows++;
            frames.Groups[0].App="名称不一致";
            var preview=Report.Compose(m,c,l,frames,false,new List<double>(),new List<double>());
            Check(preview.Contains("— 核") && preview.Contains("未能分组的记录  1") && preview.Contains("PID 复用") &&
                preview.Contains("少于 100"),"未知核心数、结构错误、PID 冲突及短样本均有提示");
        }
        private static void TestRecordLength()
        {
            // Payload = 246 chars, matching record = 248 chars. The original must stay put.
            int leaf = 246-Root.Length-1-1-TempVault.VaultName.Length-1-32-5;
            if (leaf<2) { Console.WriteLine("[SKIP] 测试根路径过长。");return; }
            string local=Path.Combine(Root,new string('x',leaf));
            var v=TempVault.ForFixtures(local,()=>DateTime.UtcNow);
            string path=Path.Combine(v.Source,"a.tmp");
            Directory.CreateDirectory(v.Source);
            File.WriteAllText(path,"keep");
            File.SetCreationTimeUtc(path,DateTime.UtcNow.AddDays(-60));
            File.SetLastWriteTimeUtc(path,DateTime.UtcNow.AddDays(-60));
            var candidate=v.Scan(30).Rows.Single();
            Check(Blocked(()=>v.Isolate(candidate)) && !Directory.Exists(v.Store) &&
                File.ReadAllText(path)=="keep","恢复记录路径超限时，先拒绝再移动，保留临时文件且不创建隔离区");
        }
        private static void TestInput()
        {
            string path=Path.Combine(Root,"逐帧.csv");
            File.Copy(Path.Combine(Project,"examples","示例帧时间.csv"),path);
            var data=Shell.ParseCsv(path);
            Check(data.Rows==11 && data.Groups.Count==3 && Math.Abs(data.Groups[0].P95.Value-57)<.001,"从本地 CSV 文件读取示例");
            bool reject=false;
            try { Shell.ParseCsv(path+".txt"); }
            catch(InvalidDataException){reject=true;}
            Check(reject,"导入拒绝其他扩展名");
            File.WriteAllText(path,"=1+1,hello\r\n");
            try { Shell.ParseCsv(path);reject=false; }
            catch(InvalidDataException) { reject=true; }
            Check(reject,"遇到无效 CSV 表头安全拒绝");
        }

        [DllImport("kernel32.dll", CharSet=CharSet.Unicode, SetLastError=true, ExactSpelling=true)]
        private static extern SafeFileHandle CreateFileW(string name,uint access,uint share,IntPtr security,
            uint creation,uint flags,IntPtr template);
        [DllImport("kernel32.dll", ExactSpelling=true, SetLastError=true)]
        private static extern bool DeviceIoControl(SafeFileHandle f,uint code,byte[] input,int length,
            IntPtr output,int capacity,out int used,IntPtr unused);
        private static void Set16(byte[] array,int pos,int value)
        {
            Buffer.BlockCopy(BitConverter.GetBytes(checked((ushort)value)),0,array,pos,2);
        }
        private static void FixtureJunction(string path,string target)
        {
            // Both the new empty directory and its target must be direct, verified children
            // of this run's unique temporary directory, never a host path or a volume.
            using(var pins=new LocalFiles())
            {
                if(!LocalFiles.Same(Path.GetDirectoryName(path),Root) ||
                   !LocalFiles.Same(Path.GetDirectoryName(target),Root) || Directory.Exists(path))
                    throw new IOException("联接测试越界。");
                pins.Pin(target);
                Directory.CreateDirectory(path);
                using(var handle=CreateFileW(path,0x40000000,0,IntPtr.Zero,3,0x02200000,IntPtr.Zero))
                {
                    if(handle.IsInvalid) throw new Win32Exception(Marshal.GetLastWin32Error());
                    var substitute=Encoding.Unicode.GetBytes(@"\??\"+target);
                    var print=Encoding.Unicode.GetBytes(target);
                    var data=new byte[16+substitute.Length+2+print.Length+2];
                    Buffer.BlockCopy(BitConverter.GetBytes(0xA0000003u),0,data,0,4); // IO_REPARSE_TAG_MOUNT_POINT
                    Set16(data,4,data.Length-8);
                    Set16(data,10,substitute.Length);
                    Set16(data,12,substitute.Length+2);
                    Set16(data,14,print.Length);
                    Buffer.BlockCopy(substitute,0,data,16,substitute.Length);
                    Buffer.BlockCopy(print,0,data,18+substitute.Length,print.Length);
                    int used;
                    if(!DeviceIoControl(handle,0x900A4,data,data.Length,IntPtr.Zero,0,out used,IntPtr.Zero))
                        throw new Win32Exception(Marshal.GetLastWin32Error());
                }
            }
        }
        private static bool Blocked(Action call)
        {
            try { call();return false; }
            catch(IOException){return true;}
        }
        private static void TestJunction()
        {
            string target=Directory.CreateDirectory(Path.Combine(Root,"junction-target")).FullName;
            string guard=Path.Combine(target,"guard.tmp");
            File.WriteAllText(guard,"guard");
            var vault=TempVault.ForFixtures(Root,()=>DateTime.UtcNow);
            FixtureJunction(vault.Source,target);
            Check((File.GetAttributes(vault.Source)&FileAttributes.ReparsePoint)!=0,"项目内 NTFS 目录联接已建立");
            Check(Blocked(()=>vault.Scan(14)),"拒绝经联接重定向的临时目录");
            Directory.Delete(vault.Source,false);
            Directory.CreateDirectory(vault.Source);
            string f=Path.Combine(vault.Source,"ok.tmp");
            File.WriteAllText(f,"keep");
            File.SetCreationTimeUtc(f,DateTime.UtcNow.AddDays(-60));
            File.SetLastWriteTimeUtc(f,DateTime.UtcNow.AddDays(-60));
            var selection=vault.Scan(14).Rows.Single();
            FixtureJunction(vault.Store,target);
            Check(Blocked(()=>vault.Isolate(selection)) && Blocked(()=>vault.Inventory()),"拒绝经联接重定向的隔离区");
            string ancestor=Path.Combine(Root,"junction-parent");
            FixtureJunction(ancestor,target);
            var nested=TempVault.ForFixtures(ancestor,()=>DateTime.UtcNow);
            Check(Blocked(()=>nested.Inventory()) && Blocked(()=>Report.Save(ancestor,"x")),"上级目录为联接时停止读取与写入");
            Check(File.ReadAllText(f)=="keep" && Directory.GetFileSystemEntries(target).Length==1 &&
                File.ReadAllText(guard)=="guard","拒绝后样本与目标目录均未发生预期外变化");
            Directory.Delete(ancestor,false);
            Directory.Delete(vault.Store,false);
        }
    }
}
#endif
