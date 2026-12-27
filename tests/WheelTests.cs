#if TESTING
using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace WinOpt
{
    internal static partial class TestRunner
    {
        private static ScrollViewer ParentViewer(DependencyObject node)
        {
            while ((node=VisualTreeHelper.GetParent(node))!=null)
                if (node is ScrollViewer) return (ScrollViewer)node;
            throw new InvalidOperationException("找不到外层页面");
        }

        // Route the same preview/bubble pair as WPF wheel input without synthesizing
        // system input, moving the cursor or interacting with another window.
        private static void Wheel(DataGrid grid, int delta)
        {
            var cell=Visuals(grid).OfType<DataGridCell>().First(c=>c.IsVisible && c.ActualWidth>0);
            var args=new MouseWheelEventArgs(Mouse.PrimaryDevice,Environment.TickCount,delta)
                { RoutedEvent=Mouse.PreviewMouseWheelEvent };
            cell.RaiseEvent(args);
            if (!args.Handled)
            {
                args.RoutedEvent=Mouse.MouseWheelEvent;
                cell.RaiseEvent(args);
            }
            Pump(65);
        }
        private static void TestWheel()
        {
            var app=Program.Init();
            app.ShutdownMode=ShutdownMode.OnExplicitShutdown;
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(app.Dispatcher));
            var vault=TempVault.ForFixtures(Path.Combine(Root,"wheel"),()=>DateTime.UtcNow.AddDays(45));
            Directory.CreateDirectory(vault.Source);
            File.WriteAllText(Path.Combine(vault.Source,"first.tmp"),"preview");
            var w=new Shell(FakeMachine,FakeLogin,()=>vault) { Width=920, Height=566, Top=-12000, Left=-12000,
                WindowStartupLocation=WindowStartupLocation.Manual,ShowInTaskbar=false,ShowActivated=false };
            try
            {
                w.Show(); Until(()=>w.HasLoaded);
                Tap(w,"Nav4"); Tap(w,"Preview"); Until(()=>!w.Scanning);
                var table=Find<DataGrid>(w,"CandidateList");
                var outer=ParentViewer(table);
                var inner=Visuals(table).OfType<ScrollViewer>().First();
                outer.ScrollToTop();Pump(60);
                Console.WriteLine("short: rows={0} inner_range={1} outer_range={2}",table.Items.Count,inner.ScrollableHeight,outer.ScrollableHeight);
                Check(table.Items.Count==1 && inner.ScrollableHeight==0 && outer.ScrollableHeight>0,"短表不溢出，外层页面可滚动");
                Wheel(table,-120);
                Console.WriteLine("short down: outer={0} inner={1}",outer.VerticalOffset,inner.VerticalOffset);
                Check(outer.VerticalOffset>0 && inner.VerticalOffset==0,"短表向下滚动外层页面");
                outer.ScrollToBottom();Pump(60);
                double end=outer.VerticalOffset;
                Wheel(table,120);
                Console.WriteLine("short up: outer={0} before={1}",outer.VerticalOffset,end);
                Check(outer.VerticalOffset<end,"短表向上滚动外层页面");
                Check(table.SelectedIndex==-1 && !Find<Button>(w,"Isolate").IsEnabled,"滚动不选择文件，不启用隔离");
                for(int n=0;n<32;n++) File.WriteAllText(Path.Combine(vault.Source,n+".tmp"),"row");
                Tap(w,"Preview");Until(()=>!w.Scanning);
                outer.ScrollToVerticalOffset(60);inner.ScrollToTop();Pump(65);
                Console.WriteLine("long: rows={0} inner_range={1} outer_range={2}",table.Items.Count,inner.ScrollableHeight,outer.ScrollableHeight);
                Check(table.Items.Count==33 && inner.ScrollableHeight>3 && outer.ScrollableHeight>60,"长表与外层页面均可滚动");
                double prior=outer.VerticalOffset;
                Wheel(table,-120);
                double advanced=inner.VerticalOffset;
                Check(advanced>0 && outer.VerticalOffset==prior,"长表向下优先滚动表格");
                Wheel(table,120);
                Check(inner.VerticalOffset<advanced && outer.VerticalOffset==prior,"长表向上优先滚动表格");
                inner.ScrollToTop();outer.ScrollToBottom();Pump(60);
                prior=outer.VerticalOffset;
                Wheel(table,120);
                Console.WriteLine("top/up: outer={0} before={1} inner={2}",outer.VerticalOffset,prior,inner.VerticalOffset);
                Check(outer.VerticalOffset<prior && inner.VerticalOffset==0,"长表顶部继续上滚交给页面");
                inner.ScrollToBottom();outer.ScrollToTop();Pump(60);
                prior=outer.VerticalOffset;
                Wheel(table,-120);
                Console.WriteLine("bottom/down: outer={0} before={1} inner={2}",outer.VerticalOffset,prior,inner.VerticalOffset);
                Check(outer.VerticalOffset>prior && inner.VerticalOffset==inner.ScrollableHeight,"长表底部继续下滚交给页面");
                Check(table.SelectedIndex==-1 && !Directory.Exists(vault.Store) && Directory.GetFiles(vault.Source).Length==33,
                    "滚轮路由无默认选择、无文件副作用");
                inner.ScrollToTop();outer.ScrollToVerticalOffset(80);Pump(60);
                var first=table.Items[0];
                table.CurrentCell=new DataGridCellInfo(first,table.Columns[0]);
                table.SelectedIndex=0;
                Pump(50);
                var cell=Visuals(table).OfType<DataGridCell>().First(c=>c.IsVisible && c.IsSelected);
                RequireIdleDesktop();
                Keyboard.Focus(cell);
                Pump(50);
                Console.WriteLine("grid tab={0} cell tab={1} focusable={2} focus={3} active={4} tabnav={5}",
                    table.IsTabStop,cell.IsTabStop,cell.Focusable,cell.IsKeyboardFocused,w.IsActive,KeyboardNavigation.GetTabNavigation(table));
                Check(cell.IsTabStop && cell.Focusable && cell.IsKeyboardFocused && table.IsEnabled,"表格单元格可接受键盘焦点并保留 Tab 导航");
                var key=new KeyEventArgs(Keyboard.PrimaryDevice,PresentationSource.FromVisual(w),Environment.TickCount,Key.Down)
                    { RoutedEvent=Keyboard.KeyDownEvent };
                cell.RaiseEvent(key);Pump(75);
                Console.WriteLine("keyboard: handled={0} current={1} selected={2}",key.Handled,table.Items.IndexOf(table.CurrentItem),table.SelectedIndex);
                Check(key.Handled && table.Items.IndexOf(table.CurrentItem)==1,"下方向键仍可将当前单元格移动到下一行");
                var current=table.CurrentItem;
                int selected=table.SelectedIndex;
                Wheel(table,-120);
                Check(table.SelectedIndex==selected && table.CurrentItem==current,
                    "滚轮不修改已有的选择或当前单元格");
            }
            finally { w.Close();app.Shutdown(); }
        }
    }
}
#endif
