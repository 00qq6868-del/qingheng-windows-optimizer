#if TESTING
using System;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace WinOpt
{
    internal sealed partial class Shell
    {
        internal Capture CurrentRecording { get { return trace; } }
        internal bool TrendActive { get { return chart.Active; } }
    }

    internal static partial class TestRunner
    {
        private static string Column(object item,string name)
        {
            return (string)item.GetType().GetProperty(name).GetValue(item,null);
        }

        private static double? InRange(double? value,bool percent=true)
        {
            if(!value.HasValue || double.IsNaN(value.Value) || double.IsInfinity(value.Value) ||
                value.Value<0 || (percent && value.Value>100)) return null;
            return value;
        }

        // Independent order-statistic check; no use of the UI's percentile routine.
        private static string ExpectedP95(Capture recording,Func<Sample,double?> select)
        {
            var points=recording.Samples.Select(select).Where(x=>x.HasValue)
                .Select(x=>x.Value).OrderBy(x=>x).ToArray();
            if(points.Length==0) return "—";
            int rank=19*(points.Length-1);
            int lower=rank/20,rem=rank%20;
            double v=rem==0 ? points[lower] : ((20-rem)*points[lower]+rem*points[lower+1])/20.0;
            return v.ToString("0.##",CultureInfo.InvariantCulture);
        }

        private static void TestCapture(int seconds)
        {
            var app=Program.Init();
            app.ShutdownMode=ShutdownMode.OnExplicitShutdown;
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(app.Dispatcher));
            int fileRequests=0;
            var window=new Shell(null,null,()=>{Interlocked.Increment(ref fileRequests);
                throw new InvalidOperationException("只读采样不应请求文件管理。");}) {
                ShowInTaskbar=false,ShowActivated=false,WindowStartupLocation=WindowStartupLocation.Manual,
                Top=-12000,Left=-12000,Width=970,Height=640
            };
            try
            {
                window.Show();
                Until(()=>window.HasLoaded,9000);
                Tap(window,"ToCapture");
                var duration=Find<ComboBox>(window,"Length");
                var mark=Find<Button>(window,"Mark");
                var start=Find<Button>(window,"Record");
                Check(duration.SelectedIndex==0 && !mark.IsEnabled && start.IsEnabled,"实采默认 15 秒，尚不能打标");
                Tap(window,"Record");
                Tap(window,"Record");
                Until(()=>!window.IsSampling,8000);
                Check(window.Records==0 && !mark.IsEnabled && start.IsEnabled && duration.IsEnabled &&
                    Visuals(window).OfType<TextBlock>().Any(t=>t.Text.Contains("没有完整采样区间")),
                    "准备阶段取消不会伪造区间，控件可再次使用");

                Tap(window,"Record");
                Until(()=>window.Records>=1 && mark.IsEnabled,8000);
                Tap(window,"Mark");
                Tap(window,"Record");
                Until(()=>!window.IsSampling,8000);
                var last=window.CurrentRecording;
                Check(last.StoppedEarly && Find<TextBlock>(window,"CaptureQuality").Text.Contains("提前停止") &&
                    ResourceText(last).Contains("提前停止"),"提前停止在界面和脱敏摘要标注一致");
                Check(last.Samples.Count>0 && last.Samples.Count<15 && last.Marks.Count==1 && window.MarksWithinPlot,
                    "提前停止保留已完成的真实区间和标记");
                Check(Find<DataGrid>(window,"Raw").Items.Count==last.Samples.Count &&
                    Find<DataGrid>(window,"KernelReadings").Items.Count==last.Samples.Count,
                    "提前停止后两张明细表与实采记录数相同");
                duration.SelectedIndex=seconds==60?2:seconds==30?1:0;
                var timer=Stopwatch.StartNew();
                Tap(window,"Record");
                Until(()=>mark.IsEnabled && window.Records>=2,8500);
                Check(window.TrendActive && !duration.IsEnabled && window.CurrentRecording.Planned==seconds &&
                    !window.Marked && !ReferenceEquals(last,window.CurrentRecording),"重采是独立的一轮，不继承标记或变更时长");
                Tap(window,"Nav4");
                Check(!Find<Button>(window,"Preview").IsEnabled && !Find<Button>(window,"Isolate").IsEnabled,
                    "实采时文件预览与隔离保持禁用");
                Tap(window,"Nav1");
                var key=new KeyEventArgs(Keyboard.PrimaryDevice,PresentationSource.FromVisual(window),
                    Environment.TickCount,Key.F8){ RoutedEvent=Keyboard.PreviewKeyDownEvent };
                window.RaiseEvent(key);
                Check(key.Handled && window.Marked,"在测试窗口内部路由 F8 可标记当前采样");
                Until(()=>!window.IsSampling,(seconds+10)*1000);
                timer.Stop();
                var run=window.CurrentRecording;
                var samples=run.Samples;
                int n=samples.Count;
                Console.WriteLine("wpf planned_s={0} samples={1} elapsed_ms={2} duration_s={3:0.000} gaps={4} marks={5} warnings={6}",
                    seconds,n,timer.ElapsedMilliseconds,run.Duration,run.Gaps,run.Marks.Count,run.Warnings.Length);
                Console.WriteLine("valid cpu={0} memory={1} commit={2} gpu={3} latency={4} throughput={5} logical={6} dpc={7} irq={8} page_reads={9}",
                    samples.Count(x=>x.Cpu.HasValue),samples.Count(x=>x.Memory.HasValue),samples.Count(x=>x.Commit.HasValue),
                    samples.Count(x=>x.Gpu.HasValue),samples.Count(x=>x.DiskMs.HasValue),samples.Count(x=>x.DiskMBs.HasValue),
                    samples.Count(x=>x.BusyLogical.HasValue),samples.Count(x=>x.Dpc.HasValue),samples.Count(x=>x.Interrupt.HasValue),
                    samples.Count(x=>x.PageReads.HasValue));
                Check(n==seconds && run.Duration>=seconds-0.5 && run.Duration<=seconds+2 &&
                    timer.Elapsed.TotalSeconds>=seconds-0.5,"真实 WPF 采样自然结束且区间数和经过时间符合所选时长");
                var quality=Find<TextBlock>(window,"CaptureQuality").Text;
                Check(!run.StoppedEarly && !quality.Contains("提前停止") && quality.Contains("计划 "+seconds+" 秒") &&
                    quality.Contains("记录 "+n+" 个区间") && quality.Contains("最长间隔") && ResourceText(run).Contains(quality),
                    "真实采样自然结束时界面与摘要共用计划、实录区间及最长间隔");
                Check(n>0 && samples[0].Seconds>0 && samples.Zip(samples.Skip(1),(a,b)=>a.Seconds<b.Seconds).All(x=>x),
                    "实采时间单调递增");
                Check(n>0 && samples.All(s=>s.Cpu>=0 && s.Cpu<=100 && s.Memory>=0 && s.Memory<=100 &&
                    s.Commit>=0 && s.Commit<=100),"三个核心指标连续有效，不将缺测计作零值");
                Check(run.Marks.Count==1 && window.MarksWithinPlot &&
                    samples.Any(x=>Math.Abs(x.Seconds-run.Marks[0])<=1.5) &&
                    Visuals(window).OfType<TextBlock>().Any(t=>t.Text.Contains("活跃进程") && t.Text.Contains("取 ")),
                    "实采曲线包含标记且界面显示附近读数");
                Check(!window.TrendActive && !mark.IsEnabled && duration.IsEnabled && start.IsEnabled &&
                    Find<TextBlock>(window,"CaptureState").Text.Contains(n+" 个区间"),"自然结束后恢复按钮、图表及实际区间计数");
                var grid=Find<DataGrid>(window,"Summary");
                var raw=Find<DataGrid>(window,"Raw");
                var kernels=Find<DataGrid>(window,"KernelReadings");
                Check(grid.Items.Count==6 && raw.Items.Count==n && kernels.Items.Count==n,
                    "统计表和两张明细表与真实采样逐轮一致");
                var selectors=new Func<Sample,double?>[]{s=>InRange(s.Cpu),s=>InRange(s.Gpu),
                    s=>InRange(s.Memory),s=>InRange(s.Commit),s=>InRange(s.DiskMs,false),s=>InRange(s.DiskMBs,false)};
                bool counts=true,current=true,previous=true;
                for(int i=0;i<selectors.Length;i++)
                {
                    var f=selectors[i];
                    var row=grid.Items[i];
                    counts&=Column(row,"Count")==samples.Count(x=>f(x).HasValue)+" / "+n;
                    current&=Column(row,"P95")==ExpectedP95(run,f);
                    previous&=Column(row,"Before")==ExpectedP95(last,f);
                }
                Check(counts,"六项统计有效区间数与逐行计数相同");
                Check(current,"六项实采 P95 与独立排序插值结果相同");
                Check(previous,"上轮 P95 来自上轮已完成区间");
                Check(Enumerable.Range(0,n).All(i=>Column(raw.Items[i],"Sec")==samples[i].Seconds.ToString("0.0",CultureInfo.InvariantCulture) &&
                    Column(kernels.Items[i],"Sec")==Column(raw.Items[i],"Sec") &&
                    Column(raw.Items[i],"Cpu")== (InRange(samples[i].Cpu)?.ToString("0.0",CultureInfo.InvariantCulture)??"—")),
                    "两张表的时间和 CPU 显示按采样顺序逐行核对");
                Tap(window,"Nav4");
                Check(Find<Button>(window,"Preview").IsEnabled && !Find<Button>(window,"Isolate").IsEnabled &&
                    fileRequests==0,"采样结束恢复预览，未调用文件管理入口");
            }
            finally { window.Close();app.Shutdown(); }
        }
    }
}
#endif
