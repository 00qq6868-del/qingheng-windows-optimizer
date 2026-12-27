using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using static WinOpt.Ui;
using R = WinOpt.ResourceValues;

namespace WinOpt
{
    internal sealed partial class Shell
    {
        private Capture trace, previousTrace;
        private Stopwatch runTime = new Stopwatch();
        private readonly Stopwatch loadTime = new Stopwatch();
        private readonly Trend chart = new Trend();
        private CancellationTokenSource stop;
        private Button captureButton, markButton;
        private ComboBox length;
        private readonly TextBlock runState = Sub("尚未采样");
        private readonly StackPanel runInfo = Col(), runDetails = Col();

        partial void InitDiagnostics()
        {
            captureButton = Btn("Record","开始采样",ToggleCapture,true);
            markButton = Btn("Mark","标记卡顿  F8",MarkMoment);
            markButton.IsEnabled = false;
            length = Choice("Length","采样时长",0,"15 秒","30 秒","60 秒");
            var toolbar = Row(length, captureButton.Space(9), markButton.Space(9));
            var legend = Row(Txt("●  CPU",13,Accent,true),
                Txt("●  最忙 GPU 引擎",13,Blue,true).Space(18),
                Txt("●  系统提交量",13,Violet,true).Space(18), Txt("┊  标记",13,Gold).Space(18));
            pages[1].Add(
                Box(Col(Sides(toolbar, runState.Identify("CaptureState","采样状态")),
                    legend.Space(0,17,0,5), chart.Identify("Chart","CPU、最忙 GPU 引擎和提交比例趋势"),runInfo)),
                runDetails.Space(0,14),
                Notice("约每秒采样一次，未测量游戏帧时间。F8 仅在此窗口有焦点时有效，切换应用后可返回标记。缺测显示为横线。").Space(0,14));
            PreviewKeyDown += (s,e) => {
                if (visiblePage==1 && e.Key==Key.F8 && !e.IsRepeat && markButton.IsEnabled)
                { MarkMoment(); e.Handled=true; }
            };
        }
        partial void OnExit()
        {
            if (stop!=null) stop.Cancel();
            loadTime.Stop();
            if (loadTicker!=null) loadTicker.Stop();
        }
        private void MarkMoment()
        {
            if (stop!=null && !stop.IsCancellationRequested && runTime.IsRunning && trace.Mark(runTime.Elapsed.TotalSeconds))
            {
                chart.InvalidateVisual();
                Feedback("已标记 " + Num(trace.Marks.Last()," 秒") + "，采样结束后显示附近读数。");
            }
            else Feedback("每轮最多 12 个标记，间隔至少 0.5 秒。",true);
        }
        private async void ToggleCapture()
        {
            if (stop!=null)
            {
                captureButton.IsEnabled=false;
                markButton.IsEnabled=false;
                runState.Text="正在停止";
                stop.Cancel();
                return;
            }
            if (changing || readingFiles) { Feedback("请先等待本次文件操作完成。",true); return; }
            if (trace!=null && trace.Samples.Count>0) previousTrace=trace;
            int duration = new[]{15,30,60}[Math.Max(0,length.SelectedIndex)];
            trace = new Capture { Planned=duration };
            stop = new CancellationTokenSource();
            var token = stop.Token;
            UpdateSelection();
            length.IsEnabled=false;
            captureButton.Content="停止采样";
            captureButton.Identify("Record","停止采样");
            runState.Text="正在准备";
            chart.Run=trace;
            chart.Active=true;
            chart.InvalidateVisual();
            runDetails.Children.Clear();
            runInfo.Children.Clear();
            Mode("只读采样中");
            Feedback("正在采集。可切换到需要观察的应用，再回到本窗口。");
            try
            {
                using (var sampler = new Sampler())
                {
                    await Task.Run(sampler.Start);
                    token.ThrowIfCancellationRequested();
                    runTime=sampler.Clock;
                    trace.Began=DateTime.Now-runTime.Elapsed;
                    markButton.IsEnabled=true;
                    double next=1;
                    while (trace.Samples.Count<duration)
                    {
                        int delay=(int)Math.Round((next-runTime.Elapsed.TotalSeconds)*1000);
                        await Task.Delay(Math.Max(1,delay),token);
                        if (runTime.Elapsed.TotalSeconds>duration+2) break;
                        var sample=await Task.Run(()=>readInterval(sampler),token);
                        // Do not commit data or warnings from a read still in flight at Stop.
                        token.ThrowIfCancellationRequested();
                        if (closing) break;
                        trace.Samples.Add(sample);
                        trace.Warnings=sampler.Warnings;
                        next=Math.Max(next+1,runTime.Elapsed.TotalSeconds+0.65);
                        chart.InvalidateVisual();
                        runState.Text=Num(sample.Seconds," 秒") + "   /   " + duration + " 秒";
                        runInfo.Children.Clear();
                        runInfo.Add(Columns(8, Sub("CPU  " + Num(R.Cpu(sample),"%")), Sub("GPU  " + Num(R.Gpu(sample),"%")),
                            Sub("内存  " + Num(R.Memory(sample),"%")), Sub("磁盘  " + Num(R.DiskMs(sample)," ms","0.00"))));
                        if (next>duration+0.5) break;
                    }
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { trace.Warnings = trace.Warnings.Concat(new[]{Reason(ex)}).ToArray(); }
            finally
            {
                trace.StoppedEarly=token.IsCancellationRequested && trace.Samples.Count<trace.Planned;
                runTime.Stop();
                stop.Dispose();
                stop=null;
                if (!closing)
                {
                    UpdateSelection();
                    chart.Active=false;
                    chart.InvalidateVisual();
                    captureButton.Content="开始采样";
                    captureButton.Identify("Record","开始采样");
                    captureButton.IsEnabled=true;
                    markButton.IsEnabled=false;
                    length.IsEnabled=true;
                    runState.Text="已记录 " + trace.Samples.Count + " 个区间";
                    Mode("本地运行");
                    Feedback("采样结束，数据只保留在本次会话。");
                    DrawTrace();
                }
            }
        }
        private void DrawTrace()
        {
            runInfo.Children.Clear();
            runDetails.Children.Clear();
            string quality=trace.QualityLine();
            runInfo.Add(Sub(quality).Identify("CaptureQuality",quality).Space(0,5));
            if (trace.Samples.Count==0)
            {
                runDetails.Add(Notice("没有完整采样区间，请等待首次读数后再停止。" + string.Join(" ",trace.Warnings),true));
                return;
            }
            var rows = new List<object>();
            Action<string,Func<Sample,double?>> stat = (name,select) =>
            {
                var series=trace.Series(select);
                rows.Add(new { Metric=name, Count=series.Count + " / " + trace.Samples.Count, Median=Num(series.At(0.5),"","0.##"),
                    P95=Num(series.At(0.95),"","0.##"), Peak=Num(series.Max,"","0.##"),
                    Before=previousTrace==null ? "—" : Num(previousTrace.Series(select).At(0.95),"","0.##") });
            };
            stat("CPU  %",R.Cpu); stat("最忙 GPU 引擎  %",R.Gpu); stat("物理内存  %",R.Memory);
            stat("系统提交量  %",R.Commit); stat("平均磁盘响应  ms",R.DiskMs); stat("磁盘吞吐  MiB/s",R.DiskMBs);
            var table=Table("Summary","本轮资源统计",286,"指标","Metric","-2","有效区间","Count","-1",
                "中位数","Median","-1","P95","P95","-1","峰值","Peak","-1","上轮 P95","Before","-1");
            table.Fill(rows);
            string missing=trace.Coverage(true);
            runDetails.Add(Box(Col(Sides(Head("采样统计"),Btn("TraceExport","导出摘要",SaveSummary)),
                Sub("P95 为区间读数的第 95 百分位。仅在场景、供电和时长相近时对比上轮。").Space(0,4,0,12),table,
                missing.Length==0 ? null : Sub(missing).Space(0,8))));
            if (trace.Marks.Count>0)
            {
                var marks=Col(Head("标记附近的读数"));
                foreach(double mark in trace.Marks)
                {
                    var x=trace.Nearest(mark);
                    marks.Add(Sub(Num(mark," s") + "    " + (x==null ? "附近缺少有效区间" :
                        "取 " + Num(x.Seconds," s") + "    CPU " + Num(R.Cpu(x),"%") + "    GPU " + Num(R.Gpu(x),"%") +
                        "    磁盘 " + Num(R.DiskMs(x)," ms","0.00") + "    活跃进程 " + (x.TopProcess??"—"))).Space(0,8));
                }
                runDetails.Add(Box(marks).Space(0,14));
            }
            runDetails.Add(Notice(string.Join("\n",trace.Insights().Concat(trace.Warnings)),trace.Warnings.Length>0).Space(0,14));
            var raw = Table("Raw","逐个区间",272,"秒","Sec","62","CPU%","Cpu","70","GPU%","Gpu","70","内存%","Mem","72",
                "提交%","Com","72","磁盘 ms","Disk","85","MiB/s","Rate","73","CPU 最高进程","Proc","-2","占比","Pct","70");
            raw.Fill(trace.Samples.Select(x=>new { Sec=Num(x.Seconds),Cpu=Num(R.Cpu(x)), Gpu=Num(R.Gpu(x)),Mem=Num(R.Memory(x)),
                Com=Num(R.Commit(x)),Disk=Num(R.DiskMs(x),"","0.00"),Rate=Num(R.DiskMBs(x),"","0.00"),Proc=x.TopProcess??"—",Pct=Num(R.TopCpu(x),"%") }).ToArray());
            runDetails.Add(Box(Col(Head("区间明细"), Sub("进程只在可读样本中比较，占比按整机 CPU 时间计算。导出时省略进程名。").Space(0,4,0,10), raw)).Space(0,14));
            var more=Table("KernelReadings","逻辑处理器、中断与缺页读取",240,"秒","Sec","68","最忙逻辑处理器 %","Peak","-2",
                "DPC %","Dpc","-1","中断 %","Irq","-1","缺页读取 / 秒","Reads","-1.6");
            more.Fill(trace.Samples.Select(x=>new { Sec=Num(x.Seconds),Peak=Num(R.BusyLogical(x)),
                Dpc=Num(R.Dpc(x),"","0.00"),Irq=Num(R.Interrupt(x),"","0.00"),Reads=Num(R.PageReads(x)) }).ToArray());
            runDetails.Add(Box(Col(Head("逻辑处理器、中断与缺页读取"),
                Sub("每个区间取最忙的逻辑处理器。DPC 和中断列为整机 CPU 时间占比，不能换算成单次延迟或定位具体驱动。").Space(0,5,0,10),
                more,Sub("缺页读取也可能来自程序和映射文件，需结合磁盘响应与内存余量判断。").Space(0,9))).Space(0,14));
        }
    }
}
