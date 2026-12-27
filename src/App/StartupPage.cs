using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using static WinOpt.Ui;

namespace WinOpt
{
    internal sealed partial class Shell
    {
        private StartupReport login;
        private readonly StackPanel loginList=Col(), timeRows=Col();
        private readonly StackPanel timingResults=Col();
        private readonly Timing timings = new Timing();
        private int activeSeries;
        private readonly TextBlock watch=Txt("0.00 s",22,Accent,true);
        private Button readLogin, timing, clearTime;
        private ComboBox series;
        private DispatcherTimer loadTicker;
        private bool readingLogin;

        partial void InitStartup()
        {
            readLogin=Btn("ReadLogin","读取启动信息",ReadLogin,true,"\uE72C");
            timing=Btn("Stopwatch","开始计时",ToggleTiming,true);
            clearTime=Btn("ResetLap","清空计时",ClearTimes);
            series=Choice("Series","计时组别",0,"A  基线","B  复测","练习（不计入）");
            series.SelectionChanged += delegate {
                if (loadTime.IsRunning) return;
                watch.Text="0.00 s";
                SetTimerLabel(false);
            };
            loadTicker = new DispatcherTimer { Interval=TimeSpan.FromMilliseconds(70) };
            loadTicker.Tick += delegate { watch.Text=Num(loadTime.Elapsed.TotalSeconds," s","0.00"); };
            watch.MinWidth=98;
            timingResults.Add(Row(watch.Identify("Watch","计时结果"),series,timing.Space(10),clearTime.Space(10)),timeRows);
            var timer=Box(Col(Sides(Head("应用加载计时"),Pill("手动计时")),
                Sub("开始后自行打开应用，可用时回到这里停止。切换窗口和反应时间也会计入。每组最多 10 次。").Space(0,5),
                Sub("练习只记次数。正式计时请区分首次和预热后的加载，保留每次读数。").Space(0,3),
                timingResults.Space(0,13)));
            pages[3].Add(Box(Col(Sides(Head("登录启动项与历史耗时"),readLogin),
                Sub("只读 Run、RunOnce、启动目录和已有启动性能事件。不会执行启动项，也不会读取命令行参数。").Space(0,7))),
                loginList, timer.Space(0,14),
                Notice("按 Ctrl + Shift + Esc 打开任务管理器，在「启动应用」核对状态和启动影响。不要停用防护、驱动、更新或不认识的项目。").Space(0,14));
            UpdateTimes();
        }
        private void SetTimerLabel(bool running)
        {
            bool practice=(running?activeSeries:series.SelectedIndex)==Timing.Practice;
            string label=(running?"停止":"开始")+(practice?"练习":"计时");
            timing.Content=label;
            timing.Identify("Stopwatch",label);
        }
        private void ToggleTiming()
        {
            if (!loadTime.IsRunning)
            {
                activeSeries=series.SelectedIndex;
                if (!timings.CanRecord(activeSeries))
                { Feedback("请选择可用组别，每组最多计时 10 次。",true); return; }
                loadTime.Restart();
                loadTicker.Start();
                SetTimerLabel(true);
                series.IsEnabled=clearTime.IsEnabled=false;
                Feedback(activeSeries==Timing.Practice?"练习中，本次不计入 A/B。":"手动计时中，回到「启动与加载」页面停止。");
                return;
            }
            loadTime.Stop();
            loadTicker.Stop();
            double elapsed=loadTime.Elapsed.TotalSeconds;
            bool recorded=timings.TryRecord(activeSeries,elapsed);
            watch.Text=Num(elapsed," s","0.00");
            SetTimerLabel(false);
            series.IsEnabled=true;
            UpdateTimes();
            // A new result may otherwise appear below the fold. Keep the controls
            // and result together without activating a window or moving focus.
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded,new Action(()=>{
                if (!closing && visiblePage==3 && !loadTime.IsRunning && timings.HasRecords)
                    timingResults.BringIntoView();
            }));
            if (!recorded) Feedback("本次读数无效，未计入统计。",true);
            else Feedback(activeSeries==Timing.Practice?"练习结束，只记次数。切换到 A 或 B 后正式计时。":
                "本次计时已保留在内存中，关闭程序后清空。");
        }
        private void ClearTimes()
        {
            if (loadTime.IsRunning) return;
            timings.Clear();
            watch.Text="0.00 s";
            UpdateTimes();
        }
        private void UpdateTimes()
        {
            clearTime.IsEnabled=!loadTime.IsRunning && timings.HasRecords;
            timeRows.Margin=new Thickness(0,0,0,timings.HasRecords?10:0);
            timeRows.Children.Clear();
            foreach (string row in Timing.Describe(timings.Baseline,timings.Repeat,timings.PracticeCount))
                timeRows.Add(Sub(row).Space(0,7));
        }
        private async void ReadLogin()
        {
            if (readingLogin) return;
            readLogin.IsEnabled=false;
            readingLogin=true;
            login=null;
            loginList.Children.Clear();
            loginList.Add(Notice("正在读取启动登记和最近的启动事件…").Space(0,14));
            try
            {
                login=await Task.Run(getStartup);
                if (!closing) DrawLogin();
            }
            catch(Exception ex)
            {
                loginList.Children.Clear();
                loginList.Add(Notice(Reason(ex),true).Space(0,14));
            }
            finally { readLogin.IsEnabled=true;readingLogin=false; }
        }
        private void DrawLogin()
        {
            loginList.Children.Clear();
            if (login.Warnings.Count>0)
                loginList.Add(Notice(string.Join("\n",login.Warnings),true).Space(0,14));
            if(login.Boots.Count>0)
            {
                var t=Table("BootHistory","启动历史",230,"启动时间","Time","-2","总耗时 (s)","Total","-1",
                    "主阶段 (s)","Main","-1","启动后 (s)","Post","-1");
                t.Fill(login.Boots.Select(b=>new { Time=Date(b.Time),Total=Num(b.TotalSec,"","0.###"),
                    Main=Num(b.MainSec,"","0.###"),Post=Num(b.PostSec,"","0.###") }).ToList());
                loginList.Add(Box(Col(Head("启动阶段  ·  事件 100").Space(0,0,0,10),t)).Space(0,14));
            }
            if(login.Loads.Count>0)
            {
                var t=Table("AppHistory","应用加载历史",230,"发生时间","Time","-2","应用","Name","-2",
                    "总计 (s)","Total","-1","额外 (s)","Extra","-1");
                t.Fill(login.Loads.Select(b=>new { Time=Date(b.Time),b.Name,Total=Num(b.TotalSec,"","0.###"),
                    Extra=Num(b.ExtraSec,"","0.###") }).ToList());
                loginList.Add(Box(Col(Head("应用加载延迟  ·  事件 101").Space(0,0,0,10),t,
                    Sub("最近 5 条独立事件，不保证对应上方每次启动。").Space(0,9))).Space(0,14));
            }
            var filter=new TextBox { Width=168, MaxLength=120, ToolTip="按名称或来源筛选" }.Identify("LoginFilter","按名称或来源筛选");
            var status=Sub("");
            var grid=Table("LoginGrid","登录启动登记",240,"名称","Name","-2","来源","Source","-2",
                "启用","State","70","说明","Hint","-3");
            Action filterRows=()=>{
                string term=filter.Text.Trim();
                var rows=login.Items.Where(t=>t.Name.IndexOf(term,StringComparison.OrdinalIgnoreCase)>=0 ||
                    t.Source.IndexOf(term,StringComparison.OrdinalIgnoreCase)>=0).ToList();
                grid.Fill(rows);
                status.Text="显示 "+rows.Count+" / "+login.Items.Count+" 条登记。只读取登记名和文件名，未查询启用开关。「未知」无法判断是否启用或实际运行。";
            };
            filter.TextChanged += delegate { filterRows(); };
            filterRows();
            loginList.Add(Box(Col(Sides(Head("登录启动登记"),Row(Sub("筛选").Space(0,0,9),filter)),
                status.Space(0,6,0,10),grid)).Space(0,14));
            Feedback("已读取启动登记。日志不可用时不会自动更改权限或启用事件记录。");
        }
    }
}
