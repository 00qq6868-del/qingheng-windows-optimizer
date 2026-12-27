using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace WinOpt
{
    // Percentiles describe the interval readings themselves, not individual I/O requests or frames.
    internal sealed class ReadingSeries
    {
        private readonly double[] values;
        public int Count { get { return values.Length; } }
        public ReadingSeries(IEnumerable<double?> source)
        {
            values = source.Where(v => v.HasValue && !double.IsInfinity(v.Value) && !double.IsNaN(v.Value))
                .Select(v => v.Value).OrderBy(v => v).ToArray();
        }
        public double? At(double p)
        {
            if (Count == 0 || !(p >= 0 && p <= 1)) return null;
            double pos = p * (Count-1);
            int left = (int)pos, right = (int)Math.Ceiling(pos);
            return values[left] + (pos-left)*(values[right]-values[left]);
        }
        public double? Max { get { return At(1); } }
    }

    // Validate once per use, without changing stored samples. The graph, tables,
    // alerts and anonymized export all use the same selectors. Zero is a reading.
    internal static class ResourceValues
    {
        private static double? Percent(double? value) { return value>=0 && value<=100 ? value : null; }
        private static double? Amount(double? value) { return value>=0 && value<=double.MaxValue ? value : null; }
        public static double? Cpu(Sample s) { return Percent(s.Cpu); }
        public static double? Gpu(Sample s) { return Percent(s.Gpu); }
        public static double? Memory(Sample s) { return Percent(s.Memory); }
        public static double? Commit(Sample s) { return Percent(s.Commit); }
        public static double? DiskMs(Sample s) { return Amount(s.DiskMs); }
        public static double? DiskMBs(Sample s) { return Amount(s.DiskMBs); }
        public static double? BusyLogical(Sample s) { return Percent(s.BusyLogical); }
        public static double? Dpc(Sample s) { return Percent(s.Dpc); }
        public static double? Interrupt(Sample s) { return Percent(s.Interrupt); }
        public static double? PageReads(Sample s) { return Amount(s.PageReads); }
        public static double? TopCpu(Sample s) { return Percent(s.TopCpu); }
    }

    internal sealed class Capture
    {
        public readonly List<Sample> Samples = new List<Sample>();
        public readonly List<double> Marks = new List<double>();
        public string[] Warnings = new string[0];
        public DateTime Began = DateTime.Now;
        public int Planned;
        public bool StoppedEarly;
        internal const double GapSeconds=1.5;
        private static readonly string GapLabel=GapSeconds.ToString(CultureInfo.InvariantCulture)+" 秒";
        internal static bool ValidTime(double t) { return t>0 && t<=double.MaxValue; }
        internal static bool Connected(double earlier,double later)
        {
            return ValidTime(earlier) && later>earlier && later-earlier<=GapSeconds;
        }
        public double Duration { get { return Samples.Select(x=>x.Seconds).Where(ValidTime).DefaultIfEmpty().Max(); } }
        private IEnumerable<double> Intervals()
        {
            // The sampler establishes its baseline at t=0. A long pause is one
            // gap, never a number of fabricated missing readings.
            double previous=0;
            foreach(var sample in Samples)
            {
                if(!ValidTime(sample.Seconds) || sample.Seconds<=previous) continue;
                yield return sample.Seconds-previous;
                previous=sample.Seconds;
            }
        }
        public int Gaps { get { return Intervals().Count(dt=>dt>GapSeconds); } }
        public string QualityLine()
        {
            double? longest=Intervals().Select(x=>(double?)x).Max();
            string elapsed=longest.HasValue ? longest.Value.ToString("0.000",CultureInfo.InvariantCulture)+" 秒" : "—";
            // The gap count is based on elapsed time before rounding. Do not show
            // a positive count next to an apparent maximum of exactly 1.500 s.
            if(longest>GapSeconds && Math.Round(longest.Value,3)==GapSeconds) elapsed="略高于 "+GapLabel;
            return (Planned>0 ? "计划 "+Planned+" 秒   ·   " : "")+"记录 "+Samples.Count+" 个区间"+
                (StoppedEarly ? "（提前停止）" : "")+"   ·   最长间隔 "+elapsed+
                "   ·   超过 "+GapLabel+" "+Gaps+" 次"+(Warnings.Length>0 ? "   ·   采集提示 "+Warnings.Length+" 条" : "");
        }
        public string Coverage(bool missingOnly)
        {
            var counts=new List<string>();
            Action<string,Func<Sample,double?>> add=(name,read)=>{
                int valid=Samples.Count(s=>read(s).HasValue);
                if(!missingOnly || valid<Samples.Count) counts.Add(name+" "+valid+"/"+Samples.Count);
            };
            add("CPU",ResourceValues.Cpu); add("GPU",ResourceValues.Gpu);
            add("物理内存",ResourceValues.Memory); add("提交量",ResourceValues.Commit);
            add("磁盘响应",ResourceValues.DiskMs); add("磁盘吞吐",ResourceValues.DiskMBs);
            add("最忙逻辑处理器",ResourceValues.BusyLogical); add("DPC",ResourceValues.Dpc);
            add("中断",ResourceValues.Interrupt); add("缺页读取",ResourceValues.PageReads);
            add("活跃进程占比",ResourceValues.TopCpu);
            return counts.Count==0 ? "" : (missingOnly?"有缺测的指标（有效 / 已记录）  ":"有效 / 已记录  ")+string.Join("、",counts);
        }
        public ReadingSeries Series(Func<Sample,double?> select)
        {
            return new ReadingSeries(Samples.Select(select));
        }
        public bool Mark(double at)
        {
            if (!(at >= 0 && at <= Planned + 1) || Marks.Count >= 12 ||
                (Marks.Count > 0 && at-Marks.Last()<0.5)) return false;
            Marks.Add(at);
            return true;
        }
        public Sample Nearest(double seconds)
        {
            return Samples.Where(s => ValidTime(s.Seconds) && Math.Abs(s.Seconds - seconds) <= GapSeconds)
                .OrderBy(s=>Math.Abs(s.Seconds - seconds)).FirstOrDefault();
        }
        public List<string> Insights()
        {
            var ideas = new List<string>();
            int gaps=Gaps;
            if (gaps>0) ideas.Add("有 "+gaps+" 个采样间隔超过 "+GapLabel+"，空缺可能来自程序调度、休眠或采集耗时。");
            if (Samples.Count < 5) { ideas.Add("有效时段较短。建议在相同场景重新采集，至少记录 5 个区间。"); return ideas; }
            int usable=new[] {
                Samples.Count(x=>ResourceValues.Cpu(x).HasValue), Samples.Count(x=>ResourceValues.Gpu(x).HasValue),
                Samples.Count(x=>ResourceValues.Commit(x).HasValue), Samples.Count(x=>ResourceValues.Memory(x).HasValue),
                Samples.Count(x=>ResourceValues.DiskMs(x).HasValue && ResourceValues.DiskMBs(x).HasValue)
            }.Max();
            if(usable<3)
            {
                ideas.Add(usable==0 ? "缺少可用于重复提醒的系统读数，无法判断。" :
                    "各项判断所需的有效读数均不足 3 个区间，暂时无法判断是否反复出现。");
                return ideas;
            }
            int cpu = Samples.Count(x=>ResourceValues.Cpu(x)>=90), gpu = Samples.Count(x=>ResourceValues.Gpu(x)>=95),
                commit = Samples.Count(x=>ResourceValues.Commit(x)>=85), memory = Samples.Count(x=>ResourceValues.Memory(x)>=90),
                disk = Samples.Count(x=>ResourceValues.DiskMs(x)>=30 && ResourceValues.DiskMBs(x)>0);
            if (commit>=3) ideas.Add(commit + " 个采样点的系统提交量达到上限的 85%。核对应用提交大小，保留分页文件。");
            if (memory>=3) ideas.Add(memory + " 个采样点的物理内存占用达到 90%。核对工作集与磁盘活动是否同时升高。");
            if (cpu>=3) ideas.Add(cpu + " 个区间的总 CPU 占用达到 90%。对照下表的活跃进程和标记时刻，不要据此结束进程。");
            int single = Samples.Count(x=>ResourceValues.BusyLogical(x)>=90 && ResourceValues.Cpu(x)<65);
            if (single>=3) ideas.Add(single + " 个区间总 CPU 低于 65%，但最忙逻辑处理器达到 90%。可再查线程负载，各次未必是同一处理器。");
            if (gpu>=3) ideas.Add(gpu + " 个区间的最忙 GPU 引擎达到 95%。可在相同场景比较游戏画质和帧率上限的影响。");
            if (disk>=3) ideas.Add(disk + " 个有传输的区间平均磁盘响应达到 30 ms。用资源监视器核对同一时段的文件活动。");
            if (ideas.Count == 0)
                ideas.Add("已有读数未达到重复提醒条件。缺测和秒级采样可能漏掉短促的画面停顿，可对照逐帧记录。");
            return ideas;
        }
    }
}
