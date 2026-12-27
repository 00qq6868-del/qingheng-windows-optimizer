using System;
using System.Globalization;
using System.IO;
using System.Text;

namespace WinOpt
{
    internal static class FrameTests
    {
        private const string Header = "Application,ProcessID,SwapChainAddress,DisplayedTime\n";

        public static void Run(Action<bool, string> check)
        {
            FrameShareTests.Run(check);
            CheckProjectedCsv(check);
            string data = "\uFEFF\"Application\",ProcessID,SwapChainAddress,MsBetweenPresents,DisplayedTime,MsBetweenDisplayChange,Other\r\n" +
                "\"synthetic\\演示, \"\"A\"\".exe\",007,0x000A,99,50,99,\"two\r\nlines\"\r\n" +
                "\"演示, \"\"A\"\".exe\",7,0xa,99,\"33.33\",99,\r\n" +
                "<unknown>,7,10,99,50.01,99,\r\n" +
                "<unknown>,7,0xA,99,5,99,\r\n" +
                "<unknown>,7,0xA,99,NA,99,\r\n" +
                "模拟.exe,8,0xA,99,1,99,\r\n" +
                "synthetic/demo.exe,7,0xB,99,2,99,";
            var split = new SplitStream(Encoding.UTF8.GetBytes(data), 1);
            FrameReport report = FrameReader.Read(split);
            check(split.CanRead && report.Rows == 7 && report.Groups.Count == 3, "逐字节 UTF-8、跨行引号、流所有权和分组数");
            FrameGroup first = report.Groups[0];
            check(first.App == "演示, \"A\".exe" && report.Groups[2].App == "demo.exe" &&
                !string.Join("", report.Warnings).Contains("synthetic"), "仅显示程序文件名，支持逗号、双引号及双向路径分隔符");
            check(first.Pid == "7" && first.Chain == "0xA" && first.Metric == "DisplayedTime" &&
                first.Valid == 4 && first.Missing == 1 && first.Max == 50.01, "规范化分组且不跨列补值");
            check(first.Over33 == 2 && first.Over50 == 1 && Near(first.P50, 41.665) &&
                Near(first.P95, 50.0085) && Near(first.P99, 50.0097), "严格大于两个阈值，排序后按相邻秩插值");
            check(report.Groups[1].Pid == "8" && report.Groups[1].P99 == 1 &&
                report.Groups[2].Chain == "0xB" && report.Groups[2].P50 == 2, "同 PID 不同链与同链不同 PID 各自统计");

            var sequence = new StringBuilder(Header);
            for (int i = 101; i > 0; --i)
                sequence.Append("a,1,0x0,").Append(i.ToString(CultureInfo.InvariantCulture)).Append('\n');
            FrameGroup ordered = Parse(sequence.ToString()).Groups[0];
            check(ordered.P50 == 51 && ordered.P95 == 96 && ordered.P99 == 100 && ordered.Max == 101,
                "101 条逆序样本的整数秩与合法零地址");

            FrameReport invalidFlag = Parse("ProcessID,SwapChainAddress,Dropped,DisplayedTime\n7,9,bad,200\n7,9,0,13\n");
            check(invalidFlag.Groups[0].Missing == 1 && invalidFlag.Groups[0].P95 == 13 && Has(invalidFlag, "Dropped 标记无效"),
                "显示指标排除异常 Dropped，不能假定已显示");
            FrameReport previous = Parse("ProcessID,SwapChainAddress,Dropped,msBetweenPresents,msBetweenDisplayChange\r" +
                "1,0X1,0,4,17.5\r1,1,1,5,88");
            check(previous.Groups[0].Metric == "MsBetweenDisplayChange" && previous.Groups[0].P95 == 17.5 &&
                previous.Groups[0].Missing == 1 && Has(previous, "上一帧") && Has(previous, "未显示标记 1"),
                "旧版显示列优先，排除未显示标记");
            FrameReport present = Parse("msBetweenPresents,ProcessID,SwapChainAddress,Dropped\n12.5,2,1,1\n");
            check(present.Groups[0].Metric == "MsBetweenPresents" && present.Groups[0].App == "未知" &&
                present.Groups[0].P50 == 12.5 && Has(present, "应用提交间隔"), "仅提交间隔保留有效提交，注明语义");

            var invalid = new StringBuilder(Header);
            foreach (string value in new[] { "", "na", "N/A", "NaN", "-INF", "Infinity", "invalid", "\"2,500\"", "0", "-2", "600001" })
                invalid.Append("a,1,1,").Append(value).Append('\n');
            FrameReport rejected = Parse(invalid.ToString());
            FrameGroup none = rejected.Groups[0];
            check(none.Valid == 0 && none.Missing == 11 && none.P50 == null && none.P95 == null &&
                none.P99 == null && none.Max == null && none.Over33 == 0 && none.Over50 == 0, "无有效样本时不生成分位数或零毫秒");
            check(Has(rejected, "空白 1") && Has(rejected, "NA 2") && Has(rejected, "非有限 3") &&
                Has(rejected, "格式异常 2") && Has(rejected, "600000 毫秒 3"), "排除原因分别计数且不重复");
            FrameReport badRows = Parse(Header + "\napp,1,1\napp,0,1,2\napp,1,,2\napp,1,bad,2\napp,1,1,600000\n");
            check(badRows.Rows == 5 && badRows.Groups.Count == 1 && badRows.Groups[0].Valid == 1 &&
                badRows.Groups[0].Max == 600000 && Has(badRows, "列数不符跳过 1") && Has(badRows, "交换链无效跳过 3"),
                "空行、结构错误、身份缺失和上界分别处理");
            FrameReport interleaved = Parse(Header + "a,1,0xA,10\nbad,0,0xA,999\na,1,0xA,20\nb,2,0xB,40\na,0001,10,30\nb,2,0xB,60\n");
            check(interleaved.Rows == 6 && interleaved.Groups.Count == 2 &&
                interleaved.Groups[0].Pid == "1" && interleaved.Groups[0].Chain == "0xA" &&
                interleaved.Groups[0].Valid == 3 && interleaved.Groups[0].P50 == 20 &&
                interleaved.Groups[1].Valid == 2 && interleaved.Groups[1].P50 == 50, "交错分组或无效标识不能混样");
            FrameReport reuse = Parse(Header + "unknown,1,1,16\nother,1,1,17\nx\u202Ey,2,1,18");
            check(Has(reuse, "PID 复用") && reuse.Groups[0].App == "名称不一致" && reuse.Groups[1].App == "未知",
                "同一标识下程序名称冲突给出提示，隐藏带方向控制符的名称");
            FrameReport noRows = Parse(Header);
            check(noRows.Rows == 0 && noRows.Groups.Count == 0 && noRows.Warnings.Count != 0, "仅表头时返回空集合与提示");

            check(Reject("") && Reject("ProcessID,DisplayedTime\n") && Reject("ProcessID,SwapChainAddress,CPUStartTime\n") &&
                Reject("ProcessID,SwapChainAddress,DisplayedTime,displayedtime\n") &&
                Reject("ProcessID;SwapChainAddress;DisplayedTime\n"), "拒绝空输入、列不全、重复列和非逗号格式");
            check(Reject(Header + "\"app,1,1,16") && Reject(Header + "a\"pp,1,1,16") &&
                Reject(Header + "\"app\"x,1,1,16") && Reject(Header + "app,1,1,2\0"), "拒绝破损的引号和空字符");
            byte[] partial = Encoding.UTF8.GetBytes(Header + "app,1,1,8\n ");
            partial[partial.Length - 1] = 0xe4;
            check(Reject(new SplitStream(partial, 1)), "严格检查流尾被截断的 UTF-8 序列");

            var groups = new StringBuilder(Header);
            for (int i = 1; i <= 513; ++i)
                groups.Append("app,").Append(i.ToString(CultureInfo.InvariantCulture)).Append(",1,8\n");
            check(Reject(groups.ToString()) && Reject(Header + new string(',', 128)) &&
                Reject(Header + new string('a', 16385)) && Reject(Header + new string('\n', 250001)),
                "组数、列数、单记录长度和记录数超限均拒绝整份文件");
            check(Reject(new SplitStream(Encoding.UTF8.GetBytes(Header + "a,1,1,1\n"), 8192,
                Encoding.UTF8.GetBytes(new string('a', 8191) + "\n"), 4096), "32 MiB"), "不可定位流也执行字节上限");
        }

        private static void CheckProjectedCsv(Action<bool,string> check)
        {
            const string prefix="Ignored,ProcessID,Filler,SwapChainAddress,Dropped,DisplayedTime,MsBetweenPresents\n";
            var data=Parse(prefix+"x,7,\"a,\"\"b\\z\",9,0,20,50\n  \nonly-one-column\n"+
                "y,7,\"多\r\n行\",9,0,NA,88\nz,7,a,9,1,400,90\n");
            check(data.Rows==4 && data.Groups.Count==1 && data.Groups[0].Valid==1 && data.Groups[0].Missing==2 &&
                data.Groups[0].P99==20 && Has(data,"列数不符跳过 1"),"忽略列在首位也能区分空行、坏行与跨行引号，缺测不回填");
            check(Reject(prefix+"a,1,\"bad\"x,1,0,10,20") && Reject(prefix+"a,1,b\"ad,1,0,10,20") &&
                Reject(prefix+"a,1,\"bad,1,0,10,20") && Reject(prefix+"a,1,\0,1,0,10,20"),
                "未统计的列仍须完整检查引号和空字符");
            var broken=Encoding.UTF8.GetBytes(prefix+"a,1,z,1,0,10,20");
            broken[broken.Length-1]=0xC0;
            check(Reject(new SplitStream(broken,1)) && Reject(prefix+new string('x',16385)+",1,x,1,0,10,20") &&
                Reject(prefix+"a,1,m,1,0,10,20"+new string(',',122)),
                "未统计的列同样执行 UTF-8、单条字符数和总列数限制");
            string names="";
            for(int i=0;i<125;i++) names+="x"+i+",";
            var boundary=Parse(names+"ProcessID,SwapChainAddress,DisplayedTime\n"+new string(',',125)+"8,11,42");
            check(boundary.Rows==1 && boundary.Groups[0].P50==42 && boundary.Groups[0].Chain=="0xB",
                "指标在第 128 列时仍正确读出");
            var runs=Parse("Application,ProcessID,SwapChainAddress,Dropped,DisplayedTime\n"+
                "a,7,10,0,1\nb,7,10,0,2\ninvalid,7,X,0,300\nc,7,10,1,100\n"+
                "d,007,0xA,0,3\nz,8,10,0,4\ne,7,0xa,0,5\ne,7,0xa,0,6\n");
            check(runs.Rows==8 && runs.Groups.Count==2 && runs.Groups[0].App=="名称不一致" &&
                runs.Groups[0].Valid==5 && runs.Groups[0].Missing==1 && runs.Groups[0].P50==3 &&
                runs.Groups[0].PeakRecord==8 && runs.Groups[1].P50==4 && Has(runs,"交换链无效跳过 1"),
                "连续同组仍逐行核对名称、Dropped 和时长，换组、坏行和十六进制别名不会串组");
        }

        private static FrameReport Parse(string csv)
        {
            using (var stream = new MemoryStream(Encoding.UTF8.GetBytes(csv), false)) return FrameReader.Read(stream);
        }

        private static bool Near(double? actual, double expected)
        {
            return actual.HasValue && Math.Abs(actual.Value - expected) < 0.00000001;
        }

        private static bool Has(FrameReport report, string phrase)
        {
            return report.Warnings.Exists(warning => warning.Contains(phrase));
        }

        private static bool Reject(string text) { return Reject(new MemoryStream(Encoding.UTF8.GetBytes(text), false)); }
        private static bool Reject(Stream data, string phrase = "")
        {
            using (data)
            {
                try { FrameReader.Read(data); }
                catch (InvalidDataException ex) { return ex.Message.Length > 0 && ex.Message.Contains(phrase); }
                return false;
            }
        }

        // No files, seeks or large test fixtures. Reuse a single block to cross the byte limit.
        private sealed class SplitStream : Stream
        {
            private byte[] block;
            private readonly byte[] repeat;
            private readonly int chunk;
            private int position, remaining;
            private bool closed;

            public SplitStream(byte[] start, int chunk, byte[] repeat = null, int copies = 0)
            {
                block = start;
                this.chunk = chunk;
                this.repeat = repeat;
                remaining = copies;
            }
            public override int Read(byte[] buffer, int offset, int count)
            {
                if (position == block.Length)
                {
                    if (remaining == 0) return 0;
                    --remaining;
                    block = repeat;
                    position = 0;
                }
                int size = Math.Min(Math.Min(chunk, count), block.Length - position);
                Buffer.BlockCopy(block, position, buffer, offset, size);
                position += size;
                return size;
            }
            protected override void Dispose(bool disposing) { closed = true; base.Dispose(disposing); }
            public override bool CanRead { get { return !closed; } }
            public override bool CanWrite { get { return false; } }
            public override bool CanSeek { get { return false; } }
            public override long Length { get { throw new NotSupportedException(); } }
            public override long Position { get { throw new NotSupportedException(); } set { throw new NotSupportedException(); } }
            public override void Flush() { }
            public override long Seek(long offset, SeekOrigin origin) { throw new NotSupportedException(); }
            public override void SetLength(long value) { throw new NotSupportedException(); }
            public override void Write(byte[] buffer, int offset, int count) { throw new NotSupportedException(); }
        }
    }
}
