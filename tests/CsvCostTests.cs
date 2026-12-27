#if TESTING
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;

namespace WinOpt
{
    internal static partial class TestRunner
    {
        private const int CsvSampleRows=4096;

        private static byte[] CsvInput(int rows,int extra,bool alternating=false)
        {
            string headings=string.Concat(Enumerable.Range(0,extra).Select(i=>",Other"+i));
            string padding=string.Concat(Enumerable.Repeat(",\"未采用的列,含\"\"双引号和多行\r\n文本0123456789\"",extra));
            var header=Encoding.UTF8.GetBytes("Application,ProcessID,SwapChainAddress,DisplayedTime,Dropped"+headings+"\n");
            var row=Encoding.UTF8.GetBytes("sample.exe,7,0x10,16.5,0"+padding+"\n");
            var second=alternating?Encoding.UTF8.GetBytes("sample.exe,8,0x10,16.5,0"+padding+"\n"):row;
            using(var stream=new MemoryStream(header.Length+rows*row.Length))
            {
                stream.Write(header,0,header.Length);
                for(int i=0;i<rows;i++) stream.Write((i&1)==0?row:second,0,row.Length);
                return stream.ToArray();
            }
        }

        private static long Allocations(byte[] data,string name,int groups=1)
        {
            using(var stream=new MemoryStream(data,false))
            {
                var wall=Stopwatch.StartNew();
                long initial=GC.GetAllocatedBytesForCurrentThread();
                var frame=FrameReader.Read(stream);
                long cost=GC.GetAllocatedBytesForCurrentThread()-initial;
                wall.Stop();
                Check(frame.Rows==CsvSampleRows && frame.Groups.Count==groups &&
                    frame.Groups.All(g=>g.Valid==CsvSampleRows/groups && g.P95==16.5 &&
                        g.PeakRecord==(g.Pid=="7"?1:2) && g.TimeShare33==0 && g.Missing==0 &&
                        g.Chain=="0x10" && g.App=="sample.exe"),
                    name+"的分组、时长、有效数及首个峰值符合合成输入");
                Console.WriteLine("csv_case={0} rows={1} input_bytes={2} thread_allocated_bytes={3} ms={4}",
                    name,frame.Rows,data.Length,cost,wall.ElapsedMilliseconds);
                return cost;
            }
        }

        private static void VerifyCsvAllocations()
        {
            var small=CsvInput(CsvSampleRows,0);
            var large=CsvInput(CsvSampleRows,24);
            using(var warm=new MemoryStream(CsvInput(12,2),false)) FrameReader.Read(warm);
            long narrow=Allocations(small,"5列");
            long wide=Allocations(large,"29列");
            long changing=Allocations(CsvInput(CsvSampleRows,0,true),"5列交替",2);
            // Includes parsing and output storage, excludes fixture construction.
            // A ratio avoids asserting a particular GC version or a wall-clock speed.
            Check(narrow>0 && wide>0 && wide<=2*narrow,
                "相同有效数据增加 24 个未使用列，解析线程分配量不超过窄表的两倍");
            Check(narrow+16L*CsvSampleRows<changing,
                "连续重复的进程与交换链无需逐行创建新的分组键");
        }

        private static void CsvCost()
        {
            var timer=Stopwatch.StartNew();
            if(!CheckHeadroom("额外列对照前",timer)){ Skip("资源或温度条件无法核对，未进行 CSV 对照。");return; }
            VerifyCsvAllocations();
            Check(CheckHeadroom("额外列对照后",timer),"额外列对照后的资源门槛仍满足");
        }
    }
}
#endif
