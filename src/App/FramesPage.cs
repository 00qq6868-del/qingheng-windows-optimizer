using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using static WinOpt.Ui;

namespace WinOpt
{
    internal sealed partial class Shell
    {
        private FrameReport frames;
        private bool exampleFrames, readingFrames;
        private readonly StackPanel frameResults = Col(), frameStats = Col();
        private Button openCsv, exampleCsv;
        partial void InitFrames()
        {
            openCsv = Btn("OpenCsv","选择 CSV 文件",PickFrameFile,true,"\uE8E5");
            exampleCsv = Btn("ExampleCsv","试用示例",() => ReadCsv(null));
            pages[2].Add(Box(Col(Sides(Head("读取帧时间"), Row(exampleCsv.Space(0,0,10),openCsv)),
                Sub("支持本地固定磁盘上的 UTF-8 逗号分隔文件，最大 32 MiB、25 万条记录。无需安装采集工具即可试用。").Space(0,10))),
                frameResults.Space(0,14),
                Notice("请在同一场景、供电方式、帧率限制和帧生成设置下对比。P99 对少量极端值敏感，特别是有效记录不足 100 条时。").Space(0,14));
            frameResults.Add(Box(Col(Head("如何解读"),
                Detail("所需列","ProcessID、SwapChainAddress，以及下列至少一列。"),
                Detail("第一选择","DisplayedTime  ·  当前帧在屏幕上显示的时间"),
                Detail("第二选择","MsBetweenDisplayChange  ·  上一帧在屏幕上显示的时间"),
                Detail("第三选择","MsBetweenPresents  ·  相邻两次应用提交的间隔"),
                Sub("按进程和交换链分别统计。整份文件只用一种指标，缺失或异常的记录不补零。").Space(0,12))));
        }
        private void PickFrameFile()
        {
            if (readingFrames) return;
            try
            {
                var open = new OpenFileDialog { Title="选择本地帧时间记录", Multiselect=false, CheckFileExists=true,
                    DereferenceLinks=false, RestoreDirectory=true, Filter="帧时间记录 (*.csv)|*.csv" };
                if (open.ShowDialog(this)==true) ReadCsv(open.FileName);
            }
            catch (Exception ex) { Feedback(Reason(ex),true); }
        }
        internal static FrameReport ParseCsv(string path)
        {
            if (path==null)
            {
                using (var data = Assembly.GetExecutingAssembly().GetManifestResourceStream("WinOpt.Example.csv"))
                    return FrameReader.Read(data);
            }
            LocalFiles.CheckLocalPath(path);
            if (!LocalFiles.Same(Path.GetExtension(path),".csv")) throw new InvalidDataException("请选择 .csv 文件。");
            using (var pins=new LocalFiles())
            {
                pins.Pin(Path.GetDirectoryName(path));
                Stamp stamp;
                using (var h=LocalFiles.ReadFile(path,false,out stamp))
                using (var stream=new FileStream(h,FileAccess.Read))
                {
                    if (stamp.Size>32*1024*1024) throw new InvalidDataException("文件超过 32 MiB，请缩短采集时长。");
                    return FrameReader.Read(stream);
                }
            }
        }
        private async void ReadCsv(string path)
        {
            if (readingFrames) return;
            readingFrames=true;
            openCsv.IsEnabled=exampleCsv.IsEnabled=false;
            frames=null;
            exampleFrames=path==null;
            frameResults.Children.Clear();
            frameResults.Add(Notice("正在分析帧时间…"));
            try
            {
                frames=await Task.Run(()=>ParseCsv(path));
                if (!closing) DrawFrames();
            }
            catch(Exception ex)
            {
                frames=null;
                frameResults.Children.Clear();
                frameResults.Add(Notice(Reason(ex),true));
            }
            finally
            {
                readingFrames=false;
                openCsv.IsEnabled=exampleCsv.IsEnabled=true;
            }
        }
        private void DrawFrames()
        {
            frameResults.Children.Clear();
            if (frames.Groups.Count==0)
            {
                frameResults.Add(Notice("没有可识别的分组。"+string.Join(" ",frames.Warnings),true));
                return;
            }
            var groups=Table("FrameGroups","进程与交换链",200,"应用","Name","-2","PID","Pid","90",
                "交换链","Chain","-2","有效","Valid","84","排除","Excluded","84","P95 (ms)","P95","98");
            groups.Fill(frames.Groups.Select(g=>new { Name=g.App,g.Pid,g.Chain,g.Valid,Excluded=g.Missing,
                P95=Num(g.P95,"","0.##") }).ToList());
            frameStats.Children.Clear();
            var summary=Sides(Head("进程与交换链  ·  " + frames.Groups.Count + " 组"),
                exampleFrames?Pill("示例数据  ·  非实测",Gold,"#FFF3E1"):Pill("本地文件"));
            frameResults.Add(Box(Col(summary, Sub("共 " + frames.Rows + " 条数据，选择一行查看分位数和长间隔计数。").Space(0,4,0,12),groups)),
                frameStats.Space(0,14));
            if (frames.Warnings.Count>0)
                frameResults.Add(Notice(string.Join("  ",frames.Warnings),true).Space(0,14));
            groups.SelectionChanged += delegate {
                int i=groups.SelectedIndex;
                frameStats.Children.Clear();
                if (i<0 || i>=frames.Groups.Count) return;
                var g=frames.Groups[i];
                string kind = g.Metric=="DisplayedTime"?"本帧显示时长":g.Metric=="MsBetweenDisplayChange"?"上帧显示时长":"应用提交间隔";
                Func<string,double?,StackPanel> tile=(label,value)=>Col(Sub(label),Txt(Num(value," ms","0.##"),21,Ink,true));
                Func<string,int,double?,StackPanel> interval=(label,count,percent)=>
                    Col(Sub("超过 "+label+" ms"),Txt(count+" / "+g.Valid+" 条    时长占比 "+
                        IntervalShare(percent,count,g.Valid),14,Accent,true).Space(0,3));
                frameStats.Add(Box(Col(Sides(Head(kind+"  ·  "+g.Metric),Pill("PID "+g.Pid+"  /  "+g.Chain)),
                    Columns(10,tile("P50  中位数",g.P50),tile("P95",g.P95),tile("P99",g.P99),tile("最大值",g.Max)).Space(0,14,0,12),
                    g.Valid==0 ? Sub("本组没有有效间隔，分位数和占比均留空。") :
                        (FrameworkElement)Columns(10,interval("33.33",g.Over33,g.TimeShare33),
                            interval("50",g.Over50,g.TimeShare50)),
                    g.PeakRecord.HasValue ? Sub("最大值首次出现在第 "+g.PeakRecord.Value+
                        " 条数据记录（全表从 1 起，不含表头和空行）。").Space(0,8) : null,
                    Sub("时长占比按本组有效间隔的总时长计算。两档有重叠，不能相加或当作掉帧数。").Space(0,4))));
            };
            groups.SelectedIndex=0;
            Feedback(exampleFrames ? "当前为合成示例，仅演示分组和分位数计算。" : "帧时间已读取，原始文件未更改。");
        }
    }
}
