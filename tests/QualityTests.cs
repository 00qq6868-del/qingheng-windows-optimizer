#if TESTING
using System;
using System.Collections.Generic;
using System.Linq;

namespace WinOpt
{
    internal static partial class TestRunner
    {
        private static string ResourceText(Capture run)
        {
            return Report.Compose(null,run,null,null,false,new List<double>(),new List<double>());
        }

        private static void TestQuality()
        {
            var brief=new Capture { Planned=15 };
            foreach(var t in new[]{1,2.5,4.25}) brief.Samples.Add(new Sample { Seconds=t,Cpu=12 });
            var insights=brief.Insights();
            string text=ResourceText(brief);
            Check(brief.Gaps==1 && insights.Any(s=>s.Contains("间隔超过 1.5 秒")) &&
                insights.Any(s=>s.Contains("至少记录 5")), "短轮同时说明长间隔与样本不足，恰好 1.5 秒不算缺口");
            Check(text.Contains("计划 15 秒") && text.Contains("记录 3 个区间") &&
                text.Contains("最长间隔 1.750 秒") && !text.Contains("丢失 12"),
                "计划时长、实际区间和最长间隔分开，计划减区间数不是丢样数");
            var first=new Capture { Planned=30 };
            first.Samples.Add(new Sample { Seconds=2.625,Cpu=0 });
            first.Samples.Add(new Sample { Seconds=3.625,Cpu=0 });
            Check(first.Gaps==1 && ResourceText(first).Contains("最长间隔 2.625 秒"),
                "基线到首条读数也计入最长间隔");
            var invalid=new Capture { Planned=15 };
            for(int i=0;i<5;i++) invalid.Samples.Add(new Sample {
                Seconds=i+1, Cpu=i<3 ? double.PositiveInfinity : (double?)null });
            insights=invalid.Insights();
            Check(insights.Any(s=>s.Contains("缺少可用")) && !insights.Any(s=>s.Contains("占用达到")),
                "非有限 CPU 数据不能触发重复高占用提醒");
            var sparse=new Capture { Planned=15 };
            for(int i=0;i<5;i++) sparse.Samples.Add(new Sample { Seconds=i+1 });
            sparse.Samples[2].Cpu=20;
            insights=sparse.Insights();
            Check(insights.Any(s=>s.Contains("不足")) && !insights.Any(s=>s.Contains("未达到")),
                "只有一个有效读数时不把证据不足写成未达到重复条件");
            double?[] readings={0,null,double.NaN,double.PositiveInfinity,40};
            for(int i=0;i<readings.Length;i++) sparse.Samples[i].Cpu=readings[i];
            var cpu=sparse.Series(x=>x.Cpu);
            text=ResourceText(sparse);
            Check(cpu.Count==2 && cpu.At(.5)==20 && cpu.At(.95)==38 && cpu.Max==40,
                "零值有效，缺测和非有限读数不参与分位数");
            Check(sparse.Gaps==0 && text.Contains("CPU 2/5") && text.Contains("GPU 0/5") &&
                text.Contains("缺页读取 0/5") && !text.Contains("NaN") && !text.Contains("Infinity"),
                "按已记录区间统计每项读数，区分按时采样与指标缺测");
            var malformed=new Capture { Planned=15 };
            for(int i=1;i<=5;i++) malformed.Samples.Add(new Sample { Seconds=i,Cpu=-1,BusyLogical=110,
                Gpu=101,Commit=double.PositiveInfinity,Memory=double.PositiveInfinity,
                DiskMs=100,DiskMBs=double.PositiveInfinity });
            Check(!malformed.Insights().Any(s=>s.Contains("达到") || s.Contains("处理器")),
                "无效百分比和非有限吞吐量不参与单项或组合提醒");
            var good=new Capture { Planned=15 };
            for(int i=1;i<=5;i++) good.Samples.Add(new Sample { Seconds=i,Cpu=i<=3 ? 90 : 20,
                Gpu=i<=3 ? 95 : 5,Memory=90,Commit=85,DiskMs=30,DiskMBs=0.1 });
            insights=good.Insights();
            Check(insights.Count==5 && insights.Any(s=>s.Contains("3 个区间的总 CPU")) &&
                insights.Any(s=>s.Contains("3 个区间的最忙 GPU")) &&
                insights.Any(s=>s.Contains("5 个有传输的区间")),
                "达到原有阈值的 CPU、GPU、内存、提交量、磁盘提示仍然生效");
            const string secret="PRIVATE_QUALITY_SENTINEL";
            good.Warnings=new[]{secret};
            good.Samples[0].TopProcess=secret;
            text=ResourceText(good);
            Check(text.Contains("采集提示 1 条") && !text.Contains(secret),
                "导出只给采集提示数量，省略可识别信息和原始警告");
            var empty=new Capture { Planned=60,Warnings=new[]{secret} };
            text=ResourceText(empty);
            Check(text.Contains("记录 0 个区间") && !text.Contains("最长间隔 0") && !text.Contains(secret),
                "空轮不虚构零秒间隔且保留采样状态");
            Check(Capture.Connected(1,2.5) && !Capture.Connected(1,2.5000001) &&
                !Capture.Connected(2,1) && !Capture.Connected(1,double.NaN) && !Capture.Connected(1,1),
                "同一间隔边界允许恰好 1.5 秒连线，越界、回退、非有限和重复时刻断线");
            var nearBoundary=new Capture { Planned=15 };
            nearBoundary.Samples.Add(new Sample { Seconds=1.5000001,Cpu=100,TopCpu=10 });
            Check(nearBoundary.Gaps==1 && !ResourceText(nearBoundary).Contains("最长间隔 1.500 秒"),
                "刚超过 1.5 秒的长间隔不能显示成恰好 1.500 秒");
            Check(!ResourceText(nearBoundary).Contains("提前停止"),"区间少于计划时长不自动认定为手动停止");
            nearBoundary.StoppedEarly=true;
            Check(ResourceText(nearBoundary).Contains("提前停止"),"只在用户有明确停止操作时标注提前停止");
            Check(nearBoundary.Coverage(true).Contains("GPU 0/1") && !nearBoundary.Coverage(true).Contains("CPU 1/1") &&
                ResourceText(nearBoundary).Contains("活跃进程占比 1/1"),
                "界面附加说明只列缺测项，导出含活跃进程占比有效数但不列名称");
            var invalidRow=ResourceText(malformed).Split('\n').First(s=>s.StartsWith("1.000\t")).TrimEnd('\r').Split('\t');
            Check(invalidRow.Length==11 && invalidRow[1]=="—" && invalidRow[2]=="—" && invalidRow[5]=="100.000" &&
                invalidRow[6]=="—" && invalidRow[7]=="—", "摘要保留有效磁盘响应，越界占比和非有限吞吐量用横线标缺");
            var pairs=new Capture {Planned=15};
            for(int i=0;i<6;i++) pairs.Samples.Add(new Sample {
                Seconds=i+1, DiskMs=i<3 ? 50 : (double?)null, DiskMBs=i<3 ? (double?)null : 1 });
            Check(!pairs.Insights().Any(s=>s.Contains("有传输的区间")),"磁盘响应和吞吐必须来自同一区间，不跨缺测拼接");
        }
    }
}
#endif
