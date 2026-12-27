#if TESTING
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Automation;

namespace WinOpt
{
    // Only address the window of the instance we created. No keystrokes, global
    // shortcuts or coordinates. Never enter the file modification pages here.
    internal static partial class TestRunner
    {
        static partial void TestRelease()
        {
            Exception failed=null;
            var worker=new Thread(() =>
            {
                try { ExerciseRelease(); }
                catch(Exception ex) { failed=ex; }
            });
            worker.IsBackground=true;
            worker.SetApartmentState(ApartmentState.MTA);
            worker.Start();
            if(!worker.Join(45000)) throw new TimeoutException("自动化测试等待超时。");
            if(failed!=null) throw failed;
        }
        private static AutomationElement WaitElement(AutomationElement host,string key,int ms=6500)
        {
            var timer=Stopwatch.StartNew();
            var condition=new PropertyCondition(AutomationElement.AutomationIdProperty,key);
            while(timer.ElapsedMilliseconds<ms)
            {
                var hit=host.FindFirst(TreeScope.Descendants,condition);
                if(hit!=null) return hit;
                Thread.Sleep(90);
            }
            throw new TimeoutException("未找到窗口控件 "+key);
        }
        private static void Press(AutomationElement window,string name)
        {
            RequireIdleDesktop();
            var item=WaitElement(window,name);
            if(item.Current.ProcessId!=window.Current.ProcessId)
                throw new InvalidOperationException("控件不属于测试窗口。");
            if(!item.Current.IsEnabled) throw new InvalidOperationException("按钮尚未就绪 "+name);
            ((InvokePattern)item.GetCurrentPattern(InvokePattern.Pattern)).Invoke();
            Thread.Sleep(130);
        }
        private static int RowCount(AutomationElement window,string name)
        {
            var grid=WaitElement(window,name);
            if(grid.Current.ProcessId!=window.Current.ProcessId)
                throw new InvalidOperationException("表格不属于测试窗口。");
            return ((GridPattern)grid.GetCurrentPattern(GridPattern.Pattern)).Current.RowCount;
        }
        private static int[] ReadOverviewId(AutomationElement window,int[] prior=null)
        {
            var watch=Stopwatch.StartNew();
            var condition=new PropertyCondition(AutomationElement.AutomationIdProperty,"Refresh");
            while(watch.ElapsedMilliseconds<8500)
            {
                var refresh=window.FindFirst(TreeScope.Descendants,condition);
                if(refresh!=null)
                {
                    try
                    {
                        var id=refresh.GetRuntimeId();
                        if(prior==null || !prior.SequenceEqual(id))
                        {
                            if(refresh.Current.ProcessId!=window.Current.ProcessId || refresh.Current.Name!="刷新快照")
                                throw new InvalidOperationException("未出现成功的快照，不能把重试按钮当成已刷新。");
                            var next=WaitElement(window,"ToCapture",1500);
                            if(refresh.Current.IsEnabled && next.Current.IsEnabled && next.Current.ProcessId==window.Current.ProcessId)
                                return id;
                        }
                    }
                    catch(ElementNotAvailableException) { }
                }
                Thread.Sleep(80);
            }
            throw new TimeoutException("未等到新快照控件。");
        }
        private static void ExerciseRelease()
        {
            string exe=Path.Combine(Project,"轻衡.exe");
            using(var p=new Process { StartInfo=new ProcessStartInfo {
                FileName=exe,WorkingDirectory=Project,CreateNoWindow=true,
                UseShellExecute=false,WindowStyle=ProcessWindowStyle.Normal
            }})
            {
                var elapsed=Stopwatch.StartNew();
                RequireIdleDesktop();
                p.Start();
                try
                {
                    p.WaitForInputIdle(5000);
                    IntPtr hwnd=IntPtr.Zero;
                    while(!p.HasExited && elapsed.ElapsedMilliseconds<8000)
                    {
                        p.Refresh();
                        hwnd=p.MainWindowHandle;
                        if(hwnd!=IntPtr.Zero) break;
                        Thread.Sleep(90);
                    }
                    if(hwnd==IntPtr.Zero) throw new TimeoutException("本次启动的程序未出现窗口。");
                    var host=AutomationElement.FromHandle(hwnd);
                    bool ours=host.Current.ProcessId==p.Id && host.Current.Name.Contains("轻衡");
                    Check(ours,"定位刚刚启动的 x64 中文发行版窗口");
                    if(!ours)
                        throw new InvalidOperationException("无法安全定位本次启动的窗口。");
                    var first=ReadOverviewId(host);
                    Check(first.Length>0,"实际首页已生成快照及诊断入口，排除重试按钮");
                    Console.WriteLine("process_start_to_refresh_observed_ms="+elapsed.ElapsedMilliseconds);
                    Press(host,"Refresh");
                    Check(!first.SequenceEqual(ReadOverviewId(host,first)),"普通权限异步刷新产生新快照控件");
                    Press(host,"Nav1"); Press(host,"Record");
                    var mark=WaitElement(host,"Mark");
                    var t=Stopwatch.StartNew();
                    while(!mark.Current.IsEnabled && t.ElapsedMilliseconds<5000) Thread.Sleep(100);
                    Thread.Sleep(1400);
                    Press(host,"Mark");
                    Check(WaitElement(host,"Record").Current.Name.Contains("停止"),"发行版可启动和标记实际采样");
                    Press(host,"Record");
                    int intervals=RowCount(host,"Raw");
                    Check(RowCount(host,"Summary")==6 && intervals>0 && intervals<15 &&
                        RowCount(host,"KernelReadings")==intervals,"提前停止后显示六项统计及对应的两张区间表");
                    var marker=host.FindFirst(TreeScope.Descendants,
                        new PropertyCondition(AutomationElement.NameProperty,"标记附近的读数"));
                    Check(marker!=null && marker.Current.ProcessId==p.Id &&
                        WaitElement(host,"CaptureQuality").Current.Name.Contains("提前停止"),
                        "实际程序已显示标记和提前停止状态");
                    Check(!WaitElement(host,"Mark").Current.IsEnabled && WaitElement(host,"Length").Current.IsEnabled &&
                        WaitElement(host,"Record").Current.Name.Contains("开始"),"实际程序结束采样后恢复控件");
                    Press(host,"Nav2"); Press(host,"ExampleCsv");
                    Check(RowCount(host,"FrameGroups")==3,"发行版可读取内嵌帧时间示例并分为三组");
                    Press(host,"Nav3"); Press(host,"ReadLogin");
                    Check(WaitElement(host,"LoginFilter").Current.IsEnabled,"本机启动诊断及筛选控件就绪");
                    Press(host,"Nav6");Press(host,"Nav0");
                    Check(WaitElement(host,"ToCapture").Current.IsEnabled && p.Responding,"切换使用说明并返回首页后窗口响应");
                }
                finally
                {
                    if(!p.HasExited)
                    {
                        p.CloseMainWindow();
                        p.WaitForExit(5000);
                    }
                    Check(p.HasExited && p.ExitCode==0,"本次启动的窗口正常退出");
                }
            }
        }
    }
}
#endif
