using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using static WinOpt.Ui;
using R = WinOpt.ResourceValues;

namespace WinOpt
{
    internal static class Report
    {
        // Explicitly select fields. Do not serialize live model objects, hardware names,
        // paths, event messages, display/driver identifiers, process names or CSV text.
        public static string Compose(Machine m, Capture trace, StartupReport login, FrameReport frames,
            bool demo, List<double> a, List<double> b, int practiceCount=0)
        {
            var text = new StringBuilder();
            Action<string> line=s=>text.AppendLine(s);
            line("轻衡 "+Program.Version+"  |  本地诊断摘要");
            line("横线代表缺少读数。单次观测不能证明因果或优化收益。");
            if (m!=null)
            {
                line("\n设备快照  "+m.At.ToString("yyyy-MM-dd HH:mm:ss"));
                line("Windows 内部版本 "+m.Build+"    "+(m.Cores>0?m.Cores.ToString():"—")+" 核 / "+
                    (m.Threads>0?m.Threads.ToString():"—")+" 线程    "+m.Power);
                line("CPU 短时均值  "+Num(m.CpuLoad,"%"));
                line("物理内存  "+Num(m.Ram," GiB")+"    可用  "+Num(m.Available," GiB"));
                line("已提交 / 提交上限  "+Num(m.Commit)+" / "+Num(m.Limit," GiB"));
                line("系统盘可用 / 总计  "+Num(m.Free)+" / "+Num(m.Capacity," GiB"));
            }
            if (trace!=null)
            {
                line("\n资源采样  "+trace.Began.ToString("yyyy-MM-dd HH:mm:ss"));
                line(trace.QualityLine());
                line("未测量游戏帧时间。GPU 为所有可见适配器中最忙引擎。磁盘为物理磁盘合计。");
                if (trace.Marks.Count>0) line("标记时间（秒）  "+string.Join("  ",trace.Marks.Select(v=>Num(v))));
                if (trace.Samples.Count>0)
                {
                    line("末次读数  "+Num(trace.Duration," 秒")+"    "+trace.Coverage(false));
                    line("DPC 与中断均为 CPU 时间占比。缺页读取包含映射文件等来源。");
                    line("经过秒数\tCPU%\tGPU%\t内存%\t提交%\t磁盘ms\tMiB/s\t最忙逻辑处理器%\tDPC%\t中断%\t缺页读取/秒");
                    foreach(var s in trace.Samples)
                        line(string.Join("\t",Num(s.Seconds,"","0.000"),Num(R.Cpu(s)),Num(R.Gpu(s)),Num(R.Memory(s)),
                            Num(R.Commit(s)),Num(R.DiskMs(s),"","0.000"),Num(R.DiskMBs(s),"","0.000"),
                            Num(R.BusyLogical(s)),Num(R.Dpc(s),"","0.00"),Num(R.Interrupt(s),"","0.00"),Num(R.PageReads(s))));
                }
                foreach (string s in trace.Insights()) line("提示  "+s);
            }
            if (login!=null)
            {
                line("\n启动登记  "+login.Items.Count+" 条，实际启用状态未知。读取提示 "+login.Warnings.Count+" 条。");
                line(login.HistoryLine(100));
                line(login.HistoryLine(101));
                if (login.Boots.Count==0) line("启动耗时未知。");
                else if (login.Boots.All(t=>!t.TotalSec.HasValue)) line("启动总耗时未知，仅有阶段读数。");
                foreach(var t in login.Boots)
                    line("启动总计 / 主阶段 / 启动后（秒）  "+Num(t.TotalSec,"","0.###")+" / "+
                        Num(t.MainSec,"","0.###")+" / "+Num(t.PostSec,"","0.###"));
                foreach(var t in login.Loads)
                    line("应用加载总计 / 额外耗时（秒）  "+Num(t.TotalSec,"","0.###")+" / "+Num(t.ExtraSec,"","0.###"));
            }
            if(a.Count+b.Count+practiceCount>0)
            {
                line("\n手动计时，包含切换窗口和反应时间");
                foreach (string row in Timing.Describe(a,b,practiceCount)) line(row);
            }
            if (frames!=null)
            {
                line("\n帧时间  "+(demo?"合成示例，非实测":"来自本地导入")+"    "+frames.Rows+" 条原始记录");
                line("时长占比按每组有效间隔的时长之和计算。两档重叠，不能相加或当作掉帧数。");
                line("峰值首现记录按全表从 1 起计数，排除表头和空行，引号内换行不另计。");
                line("序号\t指标\t有效\t排除\tP50\tP95\tP99\t最大值(ms)\t>33.33\t>50\t>33.33时长占比\t>50时长占比\t峰值首现记录");
                int index=0;
                foreach (var g in frames.Groups)
                    line(string.Join("\t",++index,g.Metric,g.Valid,g.Missing,Num(g.P50,"","0.##"), Num(g.P95,"","0.##"),
                        Num(g.P99,"","0.##"),Num(g.Max,"","0.##"),g.Over33,g.Over50,
                        IntervalShare(g.TimeShare33,g.Over33,g.Valid),IntervalShare(g.TimeShare50,g.Over50,g.Valid),
                        g.PeakRecord.HasValue ? g.PeakRecord.ToString() : "—"));
                int ungrouped=frames.Rows-frames.Groups.Sum(g=>g.Valid+g.Missing);
                line("未能分组的记录  "+ungrouped+"    分组后排除  "+frames.Groups.Sum(g=>g.Missing));
                if (frames.Groups.Any(g=>g.Valid<100)) line("有分组有效样本少于 100，尾部分位数需谨慎解读。");
                if (frames.Groups.Any(g=>g.App=="名称不一致")) line("存在名称冲突，注意可能的 PID 复用。");
                if (frames.Groups.Any(g=>g.Metric=="MsBetweenPresents")) line("仅分析应用提交间隔，不能据此判断画面显示时长。");
                if (frames.Groups.Any(g=>g.Metric=="MsBetweenDisplayChange")) line("间隔代表上一帧显示时长。");
            }
            return text.ToString();
        }

        internal static string Save(string appRoot,string content)
        {
            TempVault.RequireOrdinaryUser();
            string folder=Path.Combine(appRoot,"reports");
            using(var guard=new LocalFiles())
            {
                guard.Pin(folder,true);
                string name="摘要-"+DateTime.Now.ToString("yyyyMMdd-HHmmss")+"-"+Guid.NewGuid().ToString("N").Substring(0,8)+".txt";
                string path=Path.Combine(folder,name);
                using (var stream=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                using (var writer=new StreamWriter(stream,new UTF8Encoding(true))) writer.Write(content);
                return path;
            }
        }
    }

    internal sealed partial class Shell
    {
        partial void WriteReport()
        {
            if (loadTime.IsRunning)
            { Feedback("手动计时中，请先返回「启动与加载」停止计时。",true); return; }
            if (changing || stop!=null || readingLogin || readingFrames || loading)
            { Feedback("请等待正在进行的诊断结束后再导出。",true); return; }
            try
            {
                string content=Report.Compose(machine,trace,login,frames,exampleFrames,
                    timings.Baseline,timings.Repeat,timings.PracticeCount);
                string path=Report.Save(AppDomain.CurrentDomain.BaseDirectory,content);
                Feedback("已保存到程序旁的 reports 文件夹  ·  "+Path.GetFileName(path));
            }
            catch(Exception ex){ Feedback("导出失败。"+Reason(ex),true); }
        }
        partial void InitHelp()
        {
            pages[6].Add(
                Box(Col(Head("从现象开始"),
                    Detail("日常卡顿","打开「卡顿诊断」，选择 15、30 或 60 秒，开始后复现操作。回到窗口按 F8 标记，结束后对照进程、磁盘和 GPU。"),
                    Detail("画面停顿","有 PresentMon 逐帧记录时，导入「帧时间分析」。用示例熟悉 P95 和 P99，再比较同一进程、交换链与游戏场景。"),
                    Detail("登录或加载慢","读取启动登记。若日志无权限，用手动计时比较相同的打开方式，避免把缓存预热误判成改进。"),
                    Detail("空间紧张","先核对 Windows 存储分类。预览只列出旧 .tmp 文件，按逻辑大小排序，默认单选且不勾选。"))),
                Box(Col(Head("隔离和恢复"),
                    Txt("1. 关闭相关应用并另存重要文件。确认隔离后，原位置会暂时缺少该文件。").Space(0,10),
                    Txt("2. 打开「隔离与恢复」并读取隔离区。选中一项并复核原位置，再确认恢复。同名冲突时先另存冲突文件。").Space(0,8),
                    Txt("3. 隔离本身不能释放空间。满 7 天后可输入确认文字逐项永久删除，此操作绕过回收站，无法撤销。").Space(0,8),
                    Sub(@"若条目缺失或核验失败，保留 %LOCALAPPDATA%\WinOpt-Vault-v1 中同编号的 .record 和 .hold，先复制备份。原文件名在记录第二行。详见 README 的异常恢复。").Space(0,10))).Space(0,14),
                Box(Col(Head("权限与数据"),
                    Detail("普通权限","不写注册表，不启停服务，不调整电源计划、更新或安全设置。日志不可读时显示缺失。以管理员权限运行将阻止文件修改。"),
                    Detail("本地摘要","点「导出摘要」才在程序旁的 reports 目录创建文本，包含读数、系统版本、统计与时间，不含进程名、启动项名称、账户或原始路径。"),
                    Detail("范围与依据","提醒阈值用于筛查，无法替代逐帧和线程跟踪。对照试验应保持场景与供电一致。具体算法、来源和测试结果见项目 README。"))).Space(0,14));
        }
    }
}
