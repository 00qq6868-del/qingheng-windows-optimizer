#if TESTING
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace WinOpt
{
    internal sealed partial class Shell
    {
        internal bool Scanning { get { return readingFiles || changing; } }
        internal bool HasLoaded { get { return machine!=null && !loading; } }
        internal bool IsSampling { get { return stop!=null; } }
        internal bool HasFrames { get { return !readingFrames && frames!=null; } }
        internal bool HasStartup { get { return !readingLogin && login!=null; } }
        internal bool ScreenActive { get { return visiblePage==1; } }
        internal bool Marked { get { return trace!=null && trace.Marks.Count>0; } }
        internal bool IsTiming { get { return loadTime.IsRunning; } }
        internal bool MarksWithinPlot { get { return trace.Marks.All(x=>x<=chart.TimeSpanSeconds); } }
        internal int Records { get { return trace==null?0:trace.Samples.Count; } }
        internal void SetTrace(Capture value)
        {
            previousTrace=null;
            trace=value;
            chart.Run=value;
            chart.InvalidateVisual();
            runState.Text="示例 · 15 个区间";
            DrawTrace();
        }
        internal void SetExampleBadge() { Mode("合成示例"); }
        internal string FeedbackText { get { return footer.Text; } }
    }

    internal static partial class TestRunner
    {
        private static Machine FakeMachine()
        {
            return new Machine { Version="Windows 11 示例版",Build="示例构建",
                Cpu="示例处理器",Threads=8,Cores=4,Gpu="示例图形处理器",
                Driver="示例驱动",Power="交流电源",Drive="示例卷",Ram=16,Available=7.2,Commit=12.5,
                Limit=24,Free=90,Capacity=256,CpuLoad=25,At=new DateTime(2025,1,1,12,0,0) };
        }
        private static StartupReport FakeLogin()
        {
            var report=new StartupReport();
            StartupReader.AddRegistryNames(report,new[]{"示例同步工具","演示音乐播放器"},"当前用户 · Run",false);
            StartupReader.AddRegistryNames(report,new[]{"演示安装程序"},"本机 64 位 · RunOnce",true);
            report.Items.Add(new LoginItem { Name="演示启动器.lnk",Source="公共启动目录",State="未知",Hint="仅列出文件名，未检查目标或运行状态。" });
            report.Warnings.Add("启动性能事件 100读取权限不足，结果可能不完整。");
            report.Warnings.Add("启动性能事件 101读取权限不足，结果可能不完整。");
            return report;
        }
        private static Capture FakeTrace()
        {
            var trace=new Capture { Planned=15 };
            double[] cpu={21,27,19,26,38,45,39,60,48,36,63,33,21,25,20};
            double[] gpu={32,50,42,64,52,51,78,96,98,96,77,66,58,40,36};
            for(int i=0;i<15;++i)
                trace.Samples.Add(new Sample { Seconds=i+1,Cpu=cpu[i],Gpu=gpu[i],Memory=54+i*0.2,
                    Commit=69+i*0.5,DiskMBs=0.8+i,DiskMs=0.2+i*0.25,TopCpu=cpu[i]*0.7,TopProcess="示例程序",
                    BusyLogical=cpu[i]+10,Dpc=0.5,Interrupt=0.6,PageReads=1 });
            trace.Mark(8.5);
            return trace;
        }
        private static IEnumerable<DependencyObject> Visuals(DependencyObject parent)
        {
            yield return parent;
            for(int i=0;i<VisualTreeHelper.GetChildrenCount(parent);i++)
                foreach(var child in Visuals(VisualTreeHelper.GetChild(parent,i))) yield return child;
        }
        private static T Find<T>(Window w,string key) where T:FrameworkElement
        {
            w.UpdateLayout();
            var ctrl=Visuals(w).OfType<T>().FirstOrDefault(c=>AutomationProperties.GetAutomationId(c)==key);
            if(ctrl==null) throw new InvalidOperationException("未找到控件 "+key);
            return ctrl;
        }
        private static void Tap(Window w,string key)
        {
            var btn=Find<Button>(w,key);
            if(!btn.IsEnabled) throw new InvalidOperationException("控件未启用 "+key);
            btn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,btn));
            w.UpdateLayout();
        }
        private static void Pump(int ms)
        {
            var frame=new DispatcherFrame();
            var t=new DispatcherTimer(DispatcherPriority.Background) { Interval=TimeSpan.FromMilliseconds(ms) };
            t.Tick += delegate { t.Stop();frame.Continue=false; };
            t.Start();
            Dispatcher.PushFrame(frame);
        }
        private static void Until(Func<bool> ready,int timeout=5000)
        {
            var timer=Stopwatch.StartNew();
            while(!ready() && timer.ElapsedMilliseconds<timeout) Pump(30);
            if(!ready()) throw new TimeoutException("窗口状态等待超时。");
            Pump(30);
        }
        private static void Shot(Window w,string name)
        {
            w.UpdateLayout();
            var elem=(FrameworkElement)w.Content;
            int width=(int)Math.Ceiling(elem.ActualWidth);
            int height=(int)Math.Ceiling(elem.ActualHeight);
            if(width<200 || height<100) throw new InvalidOperationException("窗口尺寸无效");
            var visual=new DrawingVisual();
            using(var ctx=visual.RenderOpen())
            {
                ctx.DrawRectangle(w.Background,null,new Rect(0,0,width,height));
                var brush=new VisualBrush(elem) { Stretch=Stretch.Fill, ViewboxUnits=BrushMappingMode.Absolute,
                    Viewbox=new Rect(0,0,width,height) };
                ctx.DrawRectangle(brush,null,new Rect(0,0,width,height));
            }
            var bmp=new RenderTargetBitmap(width,height,96,96,PixelFormats.Pbgra32);
            bmp.Render(visual);
            var png=new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(bmp));
            using(var f=File.Create(Path.Combine(Results,name+".png"))) png.Save(f);
            Console.WriteLine("rendered {0} {1}x{2}",name,width,height);
        }
        private static void ConfirmFile(Shell w,string action,bool accept,string code=null)
        {
            bool handled=false;
            Exception unexpected=null;
            w.Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle,new Action(()=>
            {
                var box=Application.Current.Windows.OfType<Confirmation>().FirstOrDefault();
                if(box==null) return;
                try
                {
                    handled=true;
                    if(action=="Purge")
                    {
                        var btn=Find<Button>(box,"Accept");
                        var input=Find<TextBox>(box,"Challenge");
                        Check(!btn.IsEnabled, "永久删除确认初始不可用");
                        input.Text="删除 sample";
                        Check(!btn.IsEnabled,"确认文字不匹配时继续阻止删除");
                        input.Text=code;
                        Check(btn.IsEnabled, "本条目确认文字匹配才可提交");
                    }
                    Tap(box,accept?"Accept":"Cancel");
                }
                catch(Exception ex) { unexpected=ex;box.Close(); }
            }));
            Tap(w,action);
            if(unexpected!=null) throw unexpected;
            Check(handled,"单文件操作经过复核窗口 "+action);
            Until(()=>!w.Scanning);
        }

        static partial void TestInterface()
        {
            var app=Program.Init();
            System.Threading.SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(app.Dispatcher));
            app.ShutdownMode=ShutdownMode.OnExplicitShutdown;
            string home=Path.Combine(Root,"界面测试");
            DateTime now=DateTime.UtcNow;
            var vault=TempVault.ForFixtures(home,()=>now);
            Directory.CreateDirectory(vault.Source);
            string path=Path.Combine(vault.Source,"示例缓存.tmp");
            string untouched=Path.Combine(vault.Source,"保留文件.txt");
            File.WriteAllText(path,"isolated-ui-sample");
            File.SetCreationTimeUtc(path,now.AddDays(-46));
            File.SetLastWriteTimeUtc(path,now.AddDays(-46));
            File.WriteAllText(untouched,"do not touch");
            var window=new Shell(FakeMachine,FakeLogin,()=>vault) {
                ShowInTaskbar=false,ShowActivated=false,WindowStartupLocation=WindowStartupLocation.Manual,
                Top=-12000,Left=-12000,Width=1170,Height=804
            };
            try
            {
                window.Show();
                Until(()=>window.HasLoaded);
                window.SetExampleBadge();
                Check(Find<Button>(window,"Refresh").IsEnabled && !Directory.Exists(vault.Store),"主页加载不创建隔离区");
                Shot(window,"overview");
                Tap(window,"Refresh");Until(()=>window.HasLoaded);
                Tap(window,"ToCapture");
                Check(window.ScreenActive && !Find<Button>(window,"Mark").IsEnabled,"导航至采样页，启动前禁用标记");
                Tap(window,"Record");
                Until(()=>window.Records>=1 && Find<Button>(window,"Mark").IsEnabled,8000);
                Tap(window,"Nav4");
                Check(!Find<Button>(window,"Preview").IsEnabled && !Find<Button>(window,"Isolate").IsEnabled,"采样时暂停文件管理");
                Tap(window,"Nav5");
                Check(!Find<Button>(window,"Inventory").IsEnabled && !Find<Button>(window,"Purge").IsEnabled,"采样时暂停隔离操作");
                Tap(window,"Nav1");
                Tap(window,"Mark");
                Tap(window,"Record");
                Until(()=>!window.IsSampling);
                Check(window.Marked && window.Records>=1 && window.Records<15,"本机界面只读采样、标记和提前停止");
                Check(window.MarksWithinPlot,"提前停止时横轴仍覆盖最后一次标记");
                window.SetTrace(FakeTrace());
                window.SetExampleBadge();
                Pump(60);
                Shot(window,"capture");
                Check(Find<DataGrid>(window,"Summary").Items.Count==6,"六项资源指标");
                Check(Find<DataGrid>(window,"KernelReadings").Items.Count==15,"按时间顺序显示逻辑处理器与缺页数据");
                Tap(window,"Nav2");
                Tap(window,"ExampleCsv");
                Until(()=>window.HasFrames);
                var frames=Find<DataGrid>(window,"FrameGroups");
                Check(frames.Items.Count==3,"示例分成三组");
                Check(Visuals(window).OfType<TextBlock>().Any(t=>t.Text=="57 ms"), "示例第一组 P95 为 57 ms");
                Shot(window,"frames");
                frames.SelectedIndex=1;
                window.UpdateLayout();
                Check(Visuals(window).OfType<TextBlock>().Any(t=>t.Text=="11.8 ms"), "切换交换链刷新统计值");
                Tap(window,"Nav3");Tap(window,"ReadLogin");
                Until(()=>window.HasStartup);
                var grid=Find<DataGrid>(window,"LoginGrid");
                var filter=Find<TextBox>(window,"LoginFilter");
                Check(grid.Items.Count==4,"模拟启动登记列表");
                Check(Visuals(window).OfType<TextBlock>().Any(t=>t.Text.Contains("未查询启用开关")) &&
                    Visuals(window).OfType<TextBlock>().Any(t=>t.Text.Contains("当前权限无法读取启动事件")),
                    "分别说明启用开关未查询和历史事件权限不足");
                Shot(window,"startup");
                filter.Text="runonce";Check(grid.Items.Count==1,"按来源筛选");
                filter.Text="没有匹配";Check(grid.Items.Count==0,"空筛选结果");
                filter.Text="";Check(grid.Items.Count==4,"清除筛选");
                for(int i=0;i<6;i++)
                {
                    Find<ComboBox>(window,"Series").SelectedIndex=i/3;
                    Tap(window,"Stopwatch");
                    if(i==0)
                    {
                        Check(window.IsTiming && !Find<Button>(window,"ResetLap").IsEnabled,"计时期间不能清空");
                        Tap(window,"Nav0");Tap(window,"Export");
                        Check(window.FeedbackText.Contains("停止计时"),"手动计时中不导出不完整记录");
                        Tap(window,"Nav3");
                    }
                    Pump(50);Tap(window,"Stopwatch");
                }
                Check(Visuals(window).OfType<TextBlock>().Any(t=>t.Text.Contains("中位数差值")), "A、B 各 3 次后才展示差值");
                Tap(window,"ResetLap");Check(!window.IsTiming && !Find<Button>(window,"ResetLap").IsEnabled,"清空计时后状态一致");
                Tap(window,"Nav4");
                Check(!Find<Button>(window,"Isolate").IsEnabled && !Directory.Exists(vault.Store),"进入临时文件页不自动扫描和隔离");
                Tap(window,"Preview");Until(()=>!window.Scanning);
                var list=Find<DataGrid>(window,"CandidateList");
                Check(list.Items.Count==1 && list.SelectedIndex==-1 && !Find<Button>(window,"Isolate").IsEnabled,"只读预览无默认选择");
                Shot(window,"cleanup");
                list.SelectedIndex=0;
                Find<ComboBox>(window,"Age").SelectedIndex=0;
                Check(list.Items.Count==0 && !Find<Button>(window,"Isolate").IsEnabled,"修改期限使已有预览失效");
                Tap(window,"Preview");Until(()=>!window.Scanning);
                list.SelectedIndex=0;ConfirmFile(window,"Isolate",false);
                Check(File.Exists(path) && !Directory.Exists(vault.Store),"取消复核未移动也未创建目录");
                ConfirmFile(window,"Isolate",true);
                Check(!File.Exists(path) && vault.Inventory().Rows.Count==1,"仅隔离一项并使选择失效");
                Tap(window,"Nav5");Tap(window,"Inventory");Until(()=>!window.Scanning);
                var items=Find<DataGrid>(window,"HeldList");
                Check(items.SelectedIndex==-1 && !Find<Button>(window,"Restore").IsEnabled,"隔离区不预选");
                items.SelectedIndex=0;
                Check(!Find<Button>(window,"Purge").IsEnabled && Find<Button>(window,"Restore").IsEnabled,"保护期内可恢复、不可永久删除");
                File.WriteAllText(path,"new");
                ConfirmFile(window,"Restore",true);
                Check(File.ReadAllText(path)=="new" && vault.Inventory().Rows.Count==1,"界面遇到同名冲突保留双方");
                File.Move(path,Path.Combine(home,"conflict-kept.txt"));
                Tap(window,"Inventory");Until(()=>!window.Scanning);
                items.SelectedIndex=0;ConfirmFile(window,"Restore",true);
                Check(File.ReadAllText(path)=="isolated-ui-sample" && vault.Inventory().Seen==0,"复核恢复成功且内容一致");
                now=DateTime.UtcNow.AddDays(-8);
                var held=vault.Isolate(vault.Scan(14).Rows.Single());
                File.SetCreationTimeUtc(Path.Combine(vault.Store,held.Token+".record"),now);
                now=DateTime.UtcNow;
                Tap(window,"Inventory");Until(()=>!window.Scanning);
                items.SelectedIndex=0;
                ConfirmFile(window,"Purge",true,TempVault.Challenge(held));
                Check(vault.Inventory().Seen==0 && File.ReadAllText(untouched)=="do not touch","只有模拟到期且确认的样本被删除");
                Tap(window,"Nav6");Shot(window,"help");
                window.Width=920;window.Height=566;
                for(int i=0;i<7;i++)
                {
                    Tap(window,"Nav"+i);
                    Pump(45);
                    string[][] expected = {
                        new[]{"Refresh","Export","ToCapture"},new[]{"Record","Mark","TraceExport"},
                        new[]{"OpenCsv","ExampleCsv"},new[]{"Stopwatch","ResetLap","ReadLogin"},
                        new[]{"Preview","Isolate"},new[]{"Inventory","Restore","Purge"},new string[0]
                    };
                    var ids=expected[i].Concat(Enumerable.Range(0,7).Select(p=>"Nav"+p));
                    bool all=true;
                    foreach(var key in ids)
                    {
                        var button=Find<Button>(window,key);
                        button.BringIntoView();
                        Pump(10);
                        var pos=button.TranslatePoint(new Point(0,0),window);
                        if(!button.IsVisible || button.ActualWidth<32 || button.ActualHeight<32 ||
                            pos.X<0 || pos.Y<0 || pos.X+button.ActualWidth>window.ActualWidth ||
                            pos.Y+button.ActualHeight>window.ActualHeight)
                        {
                            all=false;
                            Console.WriteLine("out of bounds "+key+" "+pos+" "+button.RenderSize);
                        }
                    }
                    Check(all,"紧凑窗口的全部导航和操作按钮可见或可滚动至窗口内 第 "+(i+1)+" 页");
                    Tap(window,"Nav"+i); Pump(24);
                    if(i==0 || i==1 || i==3) Shot(window,"compact-"+i);
                }
            }
            finally { window.Close();app.Shutdown(); }
        }
    }
}
#endif
