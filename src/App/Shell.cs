using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using static WinOpt.Ui;

namespace WinOpt
{
    internal static class Program
    {
        internal static readonly string Version=typeof(Program).Assembly.GetName().Version.ToString(3);
        internal static Application Init()
        {
            var app = new Application { ShutdownMode = ShutdownMode.OnMainWindowClose };
            using (var resource = Assembly.GetExecutingAssembly().GetManifestResourceStream("WinOpt.Theme.xaml"))
                app.Resources.MergedDictionaries.Add((ResourceDictionary)XamlReader.Load(resource));
            return app;
        }

        [STAThread]
        public static int Main()
        {
            try
            {
                var app = Init();
                var window = new Shell();
                return app.Run(window);
            }
            catch (Exception ex)
            {
                MessageBox.Show("轻衡遇到错误，无法继续。\n请确认 .NET Framework 4.8 可用。\n错误类型  " +
                    ex.GetBaseException().GetType().Name, "轻衡", MessageBoxButton.OK, MessageBoxImage.Error);
                return 1;
            }
        }
    }

    internal sealed partial class Shell : Window
    {
        private static readonly string[] Titles = { "设备概览", "卡顿诊断", "帧时间分析", "启动与加载", "临时文件", "隔离与恢复", "使用说明" };
        private static readonly string[] Icons = { "\uE80F", "\uE9D9", "\uE9F9", "\uE945", "\uE8B7", "\uE81C", "\uE897" };
        private static readonly string[] Info = {
            "检查这台电脑的资源余量，选择下一步检查。",
            "在复现问题时记录资源变化，查找与卡顿同时出现的峰值。",
            "从已有的 PresentMon CSV 读取逐帧数据，全程在本机分析。",
            "核对登录时的登记项目，比较应用从打开到可用的时间。",
            "只检查标准用户临时目录的第一层，逐个确认是否隔离。",
            "检查已隔离文件的状态，选择一个条目恢复或处理。",
            "建议以普通权限运行。各项读数和文件均留在本机。"
        };
        private readonly Button[] nav = new Button[Titles.Length];
        private readonly StackPanel[] pages = new StackPanel[Titles.Length];
        private readonly TextBlock title = Txt("", 26, Ink, true), intro = Sub(""), footer = Sub("");
        private readonly ScrollViewer scroller = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, CanContentScroll = false, Focusable = false };
        private readonly Border statusPill = Pill("本地运行");
        private bool closing, changing = false;
        private Machine machine;
        private readonly Func<Machine> getMachine;
        private readonly Func<StartupReport> getStartup;
        private readonly Func<TempVault> getVault;
        private readonly Func<Sampler, Sample> readInterval;
        private int visiblePage;
        private bool loading;
        internal Shell(Func<Machine> readMachine = null, Func<StartupReport> readStartup = null,
            Func<TempVault> vault = null, Func<Sampler,Sample> readSample = null)
        {
            getMachine = readMachine ?? Machine.Read;
            getStartup = readStartup ?? StartupReader.Read;
            getVault = vault ?? TempVault.ForUser;
            readInterval = readSample ?? (sampler => sampler.Next());
            Title = "轻衡  ·  Windows 优化助手";
            Background = Brush(Back);
            Foreground = Brush(Ink);
            FontFamily = Face;
            FontSize = 14;
            UseLayoutRounding = true;
            SnapsToDevicePixels = true;
            TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            Width = Math.Min(1170, SystemParameters.WorkArea.Width - 12);
            Height = Math.Min(804, SystemParameters.WorkArea.Height - 12);
            MinWidth = Math.Min(920, Width);
            MinHeight = Math.Min(566, Height);
            var left = Sidebar();
            DockPanel.SetDock(left, Dock.Left);
            var header = Sides(Col(title, intro.Space(0,2,8)), statusPill).Space(28,19,28,17);
            DockPanel.SetDock(header, Dock.Top);
            footer.VerticalAlignment = VerticalAlignment.Center;
            footer.Identify("Status", "操作反馈");
            AutomationProperties.SetLiveSetting(footer, AutomationLiveSetting.Polite);
            var bottom = Box(footer, "#E9F0F5", 0, 0, null);
            bottom.Padding = new Thickness(28, 8, 20, 8);
            DockPanel.SetDock(bottom, Dock.Bottom);
            Content = new DockPanel().Add(left, new DockPanel().Add(header,bottom,scroller));
            for (int i=0; i<Titles.Length; ++i)
                pages[i] = Col().Space(28,0,26,24);
            Closing += (s,e) => {
                if (changing) { e.Cancel = true; Feedback("正在核验文件，请等待本次操作完成后再关闭。", true); return; }
                closing = true;
                OnExit();
            };
            Loaded += delegate { ReadOverview(); };
            InitDiagnostics();
            InitFrames();
            InitStartup();
            InitStorage();
            InitHelp();
            Navigate(0);
            Feedback("默认只读  ·  不更改系统设置  ·  不自动保存报告");
        }

        partial void InitDiagnostics();
        partial void InitFrames();
        partial void InitStartup();
        partial void InitStorage();
        partial void InitHelp();
        partial void OnExit();
        partial void WhenNavigated(int page);

        private Border Sidebar()
        {
            var logo = Box(Glyph("\uE9D9", 23, White), "#008E86",0,11,null);
            logo.Width = logo.Height = 40;
            var brand = Row(logo, Col(Txt("轻衡", 22, White, true), Txt("Windows 优化助手", 11, MutedWhite)).Space(11)).Space(18,23,0,22);
            var menu = Col(brand);
            var headings = new List<TextBlock>();
            for (int i=0; i<Titles.Length; ++i)
            {
                if (i == 0 || i == 4 || i == 6)
                {
                    var group = Txt(i == 0 ? "诊断" : i == 4 ? "文件管理" : "帮助", 12, "#99B6C9").Space(22,13,0,7);
                    headings.Add(group);
                    menu.Add(group);
                }
                int p = i;
                var item = Btn("Nav"+i, Titles[i], () => Navigate(p));
                item.Background = Brushes.Transparent;
                item.BorderThickness = new Thickness(0);
                item.HorizontalContentAlignment = HorizontalAlignment.Left;
                item.Height = 44;
                item.Padding = new Thickness(14,3,9,3);
                nav[i] = item;
                menu.Add(item.Space(11,0,11,4));
            }
            var version = Row(Glyph("\uE72E",13,"#81DDCD"),Txt("离线  ·  v"+Program.Version,12,MutedWhite).Space(9)).Space(23,12,6,20);
            DockPanel.SetDock(version, Dock.Bottom);
            var side = Box(new DockPanel().Add(version, new ScrollViewer { Content = menu,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false }), Dark, 0,0,null);
            side.Width = Width < 1000 ? 174 : 194;
            SizeChanged += delegate {
                side.Width = ActualWidth < 1000 ? 174 : 194;
                bool compact = ActualHeight < 650;
                foreach(var h in headings) h.Visibility=compact ? Visibility.Collapsed : Visibility.Visible;
                brand.Margin=compact ? new Thickness(16,16,0,15) : new Thickness(18,23,0,22);
                foreach(var button in nav) button.Height=compact ? 42 : 44;
            };
            return side;
        }

        private void Navigate(int index)
        {
            if (closing || changing) return;
            visiblePage = index;
            title.Text = Titles[index];
            intro.Text = Info[index];
            for (int i=0; i<nav.Length; ++i)
            {
                bool chosen = index == i;
                nav[i].Background = chosen ? Brush("#21465A") : Brushes.Transparent;
                nav[i].Content = Row(Glyph(Icons[i],17,chosen ? "#6AE6CE" : MutedWhite).Space(0,0,13),
                    Txt(Titles[i],14,chosen ? White : "#D4E5F0",chosen));
            }
            scroller.Content = pages[index];
            scroller.ScrollToTop();
            if (stop!=null && (index==4 || index==5))
                Feedback("采样期间已暂停文件操作。请先到「卡顿诊断」停止采样。");
            if(stop==null)
                Feedback(index==4 || index==5 ? "文件管理  ·  每次只处理一个经复核的条目" :
                    "本地诊断  ·  读取数据不会更改系统设置");
            WhenNavigated(index);
        }

        private void Feedback(string text, bool alert = false)
        {
            footer.Text = text;
            footer.Foreground = Brush(alert ? Gold : Muted);
        }
        private void Mode(string text, bool amber = false)
        {
            var label = (TextBlock)statusPill.Child;
            label.Text = text;
            label.Foreground = Brush(amber ? Gold : Accent);
            statusPill.Background = Brush(amber ? "#FFECCF" : Pale);
        }
        private static string Reason(Exception ex)
        {
            // Only classify the error already returned by this operation. No
            // second open, process search or automatic retry on sharing errors.
            if (ex is IOException)
            {
                var native=ex.InnerException as System.ComponentModel.Win32Exception;
                int code=native!=null ? native.NativeErrorCode :
                    ex.HResult==unchecked((int)0x80070020) ? 32 :
                    ex.HResult==unchecked((int)0x80070021) ? 33 : 0;
                if (code==32 || code==33)
                    return (code==32 ? "文件访问发生共享冲突（Windows 32）。" : "部分文件内容被锁定（Windows 33）。")+
                        "无法确定具体进程。请先保存工作，正常关闭可能正在使用该文件的应用，再重新读取。";
            }
            if (ex is InvalidDataException || ex.GetType() == typeof(IOException)) return ex.Message;
            if (ex is UnauthorizedAccessException || ex is System.Security.SecurityException) return "当前账户没有所需的访问权限。";
            if (ex is FileNotFoundException || ex is DirectoryNotFoundException) return "文件或目录不存在。";
            return "无法完成操作（" + ex.GetType().Name + "）。请检查条件并重试。";
        }
        private static Border Detail(string key, string value)
        {
            var left = Sub(key);
            left.Width = 90;
            DockPanel.SetDock(left, Dock.Left);
            return new Border { Child = new DockPanel().Add(left, Txt(value, 13, Ink, true)),
                BorderBrush = Brush("#E9EFF4"), BorderThickness = new Thickness(0,0,0,1), Padding = new Thickness(0,10,0,10) };
        }

        private async void ReadOverview()
        {
            if (loading || closing) return;
            loading = true;
            machine = null;
            var page = pages[0];
            page.Children.Clear();
            page.Add(Box(Col(Head("正在读取设备信息"), Sub("仅访问本机，只读检查通常需要数秒。").Space(0,5),
                new ProgressBar { IsIndeterminate = true, Height = 4 }.Space(0,15))));
            try
            {
                machine = await Task.Run(getMachine);
                if (!closing) DrawOverview();
            }
            catch (Exception ex)
            {
                page.Children.Clear();
                page.Add(Notice(Reason(ex),true),Btn("Refresh","重试",ReadOverview).Space(0,12));
            }
            finally { loading = false; }
        }

        private void DrawOverview()
        {
            Machine m = machine;
            var page = pages[0];
            page.Children.Clear();
            var tools = Row(Btn("Export","导出摘要",SaveSummary,false,"\uE74E").Space(0,0,9),
                Btn("Refresh","刷新快照",ReadOverview,true,"\uE72C"));
            var when = Row(Pill("只读快照"),Sub("  " + m.At.ToString("HH:mm:ss") + "  ·  " + m.Power));
            var metrics = Columns(12,
                Meter("CPU 占用", Num(m.CpuLoad,"%"), m.CpuLoad, "约 0.6 秒平均", Accent),
                Meter("物理内存", Num(m.MemoryPercent,"%"),m.MemoryPercent, "可用 " + Num(m.Available," GiB"), Blue),
                Meter("系统提交量", Num(m.CommitPercent,"%"),m.CommitPercent,
                    Num(m.Commit) + " / " + Num(m.Limit," GiB"), m.CommitPercent >= 80 ? Gold : Violet),
                Meter("系统盘可用", Num(m.Free," GiB"),100 - m.DiskPercent,
                    m.Drive.TrimEnd('\\') + "  共 " + Num(m.Capacity," GiB"), m.Free < 15 ? Gold : Accent));
            var specs = Col(Head("硬件与系统").Space(0,0,0,3),
                Detail("操作系统",m.Version + "  ·  " + m.Build),
                Detail("处理器",m.Cpu.Replace("12th Gen Intel(R) Core(TM) ","Intel Core ") +
                    (m.Cores > 0 ? "  ·  " + m.Cores + " 核 " : "  ·  ") + m.Threads + " 线程"),
                Detail("物理内存",Num(m.Ram," GiB 系统可见")),
                Detail("显示设备",m.Gpu), Detail("显卡驱动",m.Driver));
            var tips = Col(Head("建议先看").Space(0,0,0,3));
            int n = 0;
            foreach (string s in m.Suggestions().Concat(m.Warnings))
            {
                var index = Txt((++n).ToString("00"),13,Accent,true).Space(0,0,13);
                index.VerticalAlignment = VerticalAlignment.Top;
                DockPanel.SetDock(index, Dock.Left);
                tips.Add(new DockPanel().Add(index,Txt(s, 14,Ink)).Space(0,10));
            }
            tips.Add(Sub("提醒阈值仅用于筛查，单次快照不能确定瓶颈。").Space(0,14));
            var next = Box(Sides(Col(Head("遇到卡顿时").Space(0,0,0,3),
                Sub("先开始采样，再复现问题。可以手动标记出现卡顿的时刻。").Space(0,0,14)),
                Btn("ToCapture","进入卡顿诊断",() => Navigate(1),true,"\uE9D9")), "#E3F4F2",18,12,null);
            page.Add(Sides(when,tools), metrics.Space(0,15), Columns(14, Box(specs),Box(tips)).Space(0,15), next.Space(0,15));
        }
        private void SaveSummary() { WriteReport(); }
        partial void WriteReport();
    }
}
