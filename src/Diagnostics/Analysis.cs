using System;
using System.Collections.Generic;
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

    internal sealed class Capture
    {
        public readonly List<Sample> Samples = new List<Sample>();
        public readonly List<double> Marks = new List<double>();
        public string[] Warnings = new string[0];
        public DateTime Began = DateTime.Now;
        public int Planned;
        public double Duration { get { return Samples.Count == 0 ? 0 : Samples.Last().Seconds; } }
        public int Gaps
        {
            get
            {
                int count = 0;
                double prev = 0;
                foreach(var x in Samples)
                {
                    if (x.Seconds - prev > 1.5) count++;
                    prev = x.Seconds;
                }
                return count;
            }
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
            return Samples.Where(s => Math.Abs(s.Seconds - seconds) <= 1.5)
                .OrderBy(s=>Math.Abs(s.Seconds - seconds)).FirstOrDefault();
        }
        public List<string> Insights()
        {
            var ideas = new List<string>();
            if (Samples.Count < 5) { ideas.Add("有效时段较短。建议在相同场景重新采集，至少记录 5 个区间。"); return ideas; }
            if (Gaps > 0) ideas.Add("有 " + Gaps + " 个采样间隔超过 1.5 秒，空缺可能来自程序调度、休眠或采集耗时。");
            int cpu = Samples.Count(x=>x.Cpu>=90), gpu = Samples.Count(x=>x.Gpu>=95),
                commit = Samples.Count(x=>x.Commit>=85), memory = Samples.Count(x=>x.Memory>=90),
                disk = Samples.Count(x=>x.DiskMs>=30 && x.DiskMBs>0);
            if (commit>=3) ideas.Add(commit + " 个采样点的系统提交量达到上限的 85%。核对应用提交大小，保留分页文件。");
            if (memory>=3) ideas.Add(memory + " 个采样点的物理内存占用达到 90%。核对工作集与磁盘活动是否同时升高。");
            if (cpu>=3) ideas.Add(cpu + " 个区间的总 CPU 占用达到 90%。对照下表的活跃进程和标记时刻，不要据此结束进程。");
            int single = Samples.Count(x=>x.BusyLogical>=90 && x.Cpu<65);
            if (single>=3) ideas.Add(single + " 个区间总 CPU 低于 65%，但最忙逻辑处理器达到 90%。可再查线程负载，各次未必是同一处理器。");
            if (gpu>=3) ideas.Add(gpu + " 个区间的最忙 GPU 引擎达到 95%。可在相同场景比较游戏画质和帧率上限的影响。");
            if (disk>=3) ideas.Add(disk + " 个有传输的区间平均磁盘响应达到 30 ms。用资源监视器核对同一时段的文件活动。");
            if (Samples.All(x=>!x.Cpu.HasValue && !x.Memory.HasValue && !x.Gpu.HasValue && !x.DiskMs.HasValue && !x.Commit.HasValue))
                ideas.Add("缺少可用的系统读数，无法分析。");
            else if (ideas.Count == 0)
                ideas.Add("这段采样未达到重复提醒条件。秒级数据可能漏掉单线程瓶颈和短促的画面停顿，可对照逐帧记录。");
            return ideas;
        }
    }
}
