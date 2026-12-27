using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace WinOpt
{
    // Manual observations stay in start order. Never trim a slow first run.
    internal sealed class Timing
    {
        internal const int Practice=2;
        internal readonly List<double> Baseline=new List<double>();
        internal readonly List<double> Repeat=new List<double>();
        internal int PracticeCount { get; private set; }
        internal bool HasRecords { get { return Baseline.Count+Repeat.Count+PracticeCount>0; } }

        internal bool CanRecord(int group)
        {
            if (group==Practice) return PracticeCount<10;
            return group==0 ? Baseline.Count<10 : group==1 && Repeat.Count<10;
        }

        internal bool TryRecord(int group,double seconds)
        {
            if (!CanRecord(group) || !Valid(seconds)) return false;
            if (group==Practice) PracticeCount++;
            else (group==0?Baseline:Repeat).Add(seconds);
            return true;
        }

        internal void Clear()
        {
            Baseline.Clear();
            Repeat.Clear();
            PracticeCount=0;
        }

        private static bool Valid(double value)
        {
            return value >= 0 && !double.IsInfinity(value) && !double.IsNaN(value);
        }

        private static string Seconds(double? value)
        {
            return value.HasValue ? value.Value.ToString("0.00",CultureInfo.InvariantCulture) : "—";
        }

        private static ReadingSeries AddGroup(List<string> lines,string name,List<double> input)
        {
            var values=input.Where(Valid).ToList();
            var stats=new ReadingSeries(values.Select(x=>(double?)x));
            if (input.Count==0) return stats;
            int excluded=input.Count-stats.Count;
            string summary=name+" 组 "+stats.Count+" 次"+(excluded>0?" 有效，另有无效 "+excluded+" 次":"");
            if (stats.Count>0)
            {
                summary+="    中位数 "+Seconds(stats.At(.5))+" 秒"+
                    "    四分位区间 "+Seconds(stats.At(.25))+"–"+Seconds(stats.At(.75))+" 秒"+
                    "    最短–最长 "+Seconds(stats.At(0))+"–"+Seconds(stats.Max)+" 秒";
            }
            lines.Add(summary);
            if (stats.Count>0)
                lines.Add(name+" 组（秒）  "+string.Join("  ",values.Select(v=>Seconds(v))));
            return stats;
        }

        internal static List<string> Describe(List<double> baseline,List<double> repeat,int practiceCount)
        {
            var lines=new List<string>();
            if (practiceCount>0) lines.Add("练习 "+practiceCount+" 次，未计入 A/B。");
            if (baseline.Count+repeat.Count==0) return lines;
            var a=AddGroup(lines,"A",baseline);
            var b=AddGroup(lines,"B",repeat);
            if (a.Count>=3 && b.Count>=3)
            {
                double delta=b.At(.5).Value-a.At(.5).Value;
                lines.Add("B − A 中位数差值  "+delta.ToString("+0.00;-0.00;0.00",CultureInfo.InvariantCulture)+
                    " 秒。负值表示 B 组手动用时较短，不能证明因果。");
            }
            else lines.Add("相近条件下每组至少 3 次有效计时后再比较。");
            return lines;
        }
    }
}
