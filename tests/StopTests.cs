#if TESTING
using System;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace WinOpt
{
    internal static partial class TestRunner
    {
        // Hold the second read until the UI has accepted Stop. No sleeps for
        // synchronization, simulated system counters, or system input injection.
        private static void TestMidIntervalStop()
        {
            var app=Program.Init();
            app.ShutdownMode=ShutdownMode.OnExplicitShutdown;
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(app.Dispatcher));
            int reads=0;
            using(var started=new ManualResetEventSlim())
            using(var release=new ManualResetEventSlim())
            {
                var w=new Shell(FakeMachine,FakeLogin,null,sampler=>{
                    if(Interlocked.Increment(ref reads)==2)
                    {
                        started.Set();
                        if(!release.Wait(6000)) throw new TimeoutException("未能及时解除测试读取等待。");
                    }
                    return sampler.Next();
                }) {
                    ShowInTaskbar=false,ShowActivated=false,WindowStartupLocation=WindowStartupLocation.Manual,
                    Top=-12000,Left=-12000,Width=970,Height=640
                };
                try
                {
                    w.Show();
                    Until(()=>w.HasLoaded);
                    Tap(w,"ToCapture");
                    Tap(w,"Record");
                    Until(()=>started.IsSet,9000);
                    var first=w.CurrentRecording.Samples[0];
                    Check(w.Records==1 && w.IsSampling && Find<Button>(w,"Mark").IsEnabled,
                        "第二次读取在途，界面只有一个已完成区间");
                    Tap(w,"Record");
                    Check(!Find<Button>(w,"Record").IsEnabled && !Find<Button>(w,"Mark").IsEnabled,
                        "收到停止后立即禁用重复停止和标记");
                    var key=new KeyEventArgs(Keyboard.PrimaryDevice,PresentationSource.FromVisual(w),Environment.TickCount,Key.F8)
                        {RoutedEvent=Keyboard.PreviewKeyDownEvent};
                    w.RaiseEvent(key);
                    Check(!w.Marked && !key.Handled,"停止到收尾之间不再接受 F8 标记");
                    release.Set();
                    Until(()=>!w.IsSampling,8000);
                    Check(w.Records==1 && ReferenceEquals(w.CurrentRecording.Samples[0],first) &&
                        Find<DataGrid>(w,"Raw").Items.Count==1 && w.CurrentRecording.StoppedEarly,
                        "停止后才返回的读数不追加，保留已完成区间");
                    Check(Find<Button>(w,"Record").IsEnabled && !Find<Button>(w,"Mark").IsEnabled &&
                        Find<ComboBox>(w,"Length").IsEnabled,"采样收尾后可再次选择时长和开始采样");
                }
                finally
                {
                    release.Set();
                    w.Close();
                    app.Shutdown();
                }
            }
        }
    }
}
#endif
