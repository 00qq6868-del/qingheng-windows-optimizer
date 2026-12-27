using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace WinOpt
{
    internal sealed class FrameGroup
    {
        public string App, Pid, Chain, Metric;
        public int Valid, Missing, Over33, Over50;
        public double? P50, P95, P99, Max;
        public int? PeakRecord;
        public double? TimeShare33, TimeShare50;
    }

    internal sealed class FrameReport
    {
        public List<FrameGroup> Groups = new List<FrameGroup>();
        public List<string> Warnings = new List<string>();
        public int Rows;
    }

    internal static class FrameReader
    {
        private const int MaxBytes = 32 * 1024 * 1024;
        private const int MaxRecords = 250000;
        private const int MaxColumns = 128;
        private const int MaxRecordChars = 16384;
        private const int MaxGroups = 512;
        private const double MaxMs = 600000;
        private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;
        private static readonly char[] PathSeparators = { '\\', '/', ':' };
        private static readonly string[] Metrics = { "DisplayedTime", "MsBetweenDisplayChange", "MsBetweenPresents" };

        // The caller owns the stream. Never seek, reopen it by name, or return a truncated report.
        public static FrameReport Read(Stream input)
        {
            try
            {
                if (input == null || !input.CanRead) throw new InvalidDataException("无法读取帧时间数据流。");
                return Analyze(new Csv(input));
            }
            catch (DecoderFallbackException) { throw new InvalidDataException("CSV 编码无效，请使用 UTF-8。"); }
            catch (IOException) { throw new InvalidDataException("读取帧时间 CSV 失败，请检查文件是否可用。"); }
            catch (ObjectDisposedException) { throw new InvalidDataException("帧时间数据流已关闭。"); }
            catch (NotSupportedException) { throw new InvalidDataException("此数据流不支持读取。"); }
        }

        private static FrameReport Analyze(Csv csv)
        {
            var report = new FrameReport();
            var excluded = new Exclusions();
            var samples = new Dictionary<string, Series>(StringComparer.Ordinal);
            if (!csv.Next()) throw new InvalidDataException("CSV 为空，缺少表头。");
            var columns = new Columns(csv.Fields);
            csv.SelectFields(columns);
            int records = 0;
            // Remember only the last successfully parsed identity in this stream.
            // Names, flags and readings are always evaluated independently.
            string lastPid=null,lastChain=null;
            Series series=null;
            while (csv.Next())
            {
                if (++records > MaxRecords) throw new InvalidDataException("CSV 超过 25 万条记录，请缩短采集时间。");
                var row = csv.Fields;
                if (csv.Blank) continue;
                ++report.Rows;
                if (row.Count != columns.Count) { ++excluded.Width; continue; }

                string rawPid=row[columns.Pid],rawChain=row[columns.Chain];
                if (series==null || lastPid!=rawPid || lastChain!=rawChain)
                {
                    string pid, chain;
                    if (!TryIdentity(rawPid, rawChain, out pid, out chain))
                    {
                        ++excluded.Identity;
                        continue;
                    }
                    string key = pid + "/" + chain;
                    if (!samples.TryGetValue(key, out series))
                    {
                        if (samples.Count == MaxGroups)
                            throw new InvalidDataException("进程与交换链组合超过 512 组，请仅采集目标程序。");
                        var group = new FrameGroup { Pid = pid, Chain = chain, Metric = columns.Metric };
                        series = new Series(group);
                        samples.Add(key, series);
                        report.Groups.Add(group);
                    }
                    lastPid=rawPid;
                    lastChain=rawChain;
                }
                series.ObserveName(columns.App < 0 ? null : FileName(row[columns.App]));
                if (columns.Dropped >= 0 && row[columns.Dropped] != "0" && row[columns.Dropped] != "1")
                {
                    ++excluded.BadFlag;
                    ++series.Group.Missing;
                    continue;
                }
                bool dropped = columns.Dropped >= 0 && row[columns.Dropped] == "1";
                double milliseconds;
                if (excluded.TryValue(row[columns.Value], dropped, out milliseconds))
                    series.Add(milliseconds,report.Rows);
                else
                    ++series.Group.Missing;
            }

            int shortGroups = 0, conflicts = 0, empty = 0;
            foreach (Series groupSeries in samples.Values)
            {
                groupSeries.Finish();
                if (groupSeries.NameConflict) ++conflicts;
                if (groupSeries.Group.Valid == 0) ++empty;
                else if (groupSeries.Group.Valid < 100) ++shortGroups;
            }
            if (columns.Metric == "MsBetweenPresents")
                report.Warnings.Add("仅有应用提交间隔，无法据此判断画面显示时长。");
            if (columns.Metric == "MsBetweenDisplayChange")
                report.Warnings.Add("统计的是本帧显示前，上一帧的显示时长。");
            excluded.Summarize(report.Warnings);
            if (samples.Count == 0) report.Warnings.Add("没有可按进程和交换链分组的数据。");
            if (empty != 0) report.Warnings.Add(empty + " 组没有有效值，统计留空。");
            if (shortGroups != 0) report.Warnings.Add(shortGroups + " 组有效值不足 100 个，P99 易受个别样本影响。");
            if (conflicts != 0) report.Warnings.Add(conflicts + " 组出现多个程序名，可能有 PID 复用，请分段核对。");
            return report;
        }

        private static bool TryIdentity(string process, string address, out string pid, out string chain)
        {
            pid = chain = null;
            uint id;
            ulong swap;
            if (process.Length > 10 || !uint.TryParse(process, NumberStyles.None, Invariant, out id) || id == 0)
                return false;
            bool hex = address.StartsWith("0x", StringComparison.OrdinalIgnoreCase);
            if (address.Length > (hex ? 18 : 20) ||
                !ulong.TryParse(hex ? address.Substring(2) : address,
                    hex ? NumberStyles.AllowHexSpecifier : NumberStyles.None, Invariant, out swap)) return false;
            pid = id.ToString(Invariant);
            chain = "0x" + swap.ToString("X", Invariant);
            return true;
        }

        private static string FileName(string raw)
        {
            if (raw.Length == 0 || raw.Equals("<unknown>", StringComparison.OrdinalIgnoreCase) ||
                raw.Equals("NA", StringComparison.OrdinalIgnoreCase) || raw.Equals("N/A", StringComparison.OrdinalIgnoreCase))
                return null;
            string name = raw.Substring(raw.LastIndexOfAny(PathSeparators) + 1).Trim();
            if (name.Length == 0 || name.Length > 255 || name == "." || name == "..") return null;
            foreach (char ch in name)
            {
                UnicodeCategory kind = char.GetUnicodeCategory(ch);
                if (char.IsControl(ch) || kind == UnicodeCategory.Format ||
                    kind == UnicodeCategory.LineSeparator || kind == UnicodeCategory.ParagraphSeparator) return null;
            }
            return name;
        }

        private sealed class Columns
        {
            public readonly int Count, Pid, Chain, App, Dropped, Value;
            public readonly string Metric;

            public Columns(List<string> names)
            {
                Count = names.Count;
                var map = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                for (int i = 0; i < Count; ++i)
                {
                    if (names[i].Length == 0 || map.ContainsKey(names[i]))
                        throw new InvalidDataException("CSV 表头有空列名或重复列名。");
                    map.Add(names[i], i);
                }
                if (!map.TryGetValue("ProcessID", out Pid) || !map.TryGetValue("SwapChainAddress", out Chain))
                    throw new InvalidDataException("CSV 需要 ProcessID 和 SwapChainAddress 列，请检查原始逗号分隔文件。");
                if (!map.TryGetValue("Application", out App)) App = -1;
                // Choose exactly once per file. A missing display sample must never become a present interval.
                foreach (string metric in Metrics)
                {
                    if (!map.TryGetValue(metric, out Value)) continue;
                    Metric = metric;
                    if (metric == "MsBetweenPresents" || !map.TryGetValue("Dropped", out Dropped)) Dropped = -1;
                    return;
                }
                throw new InvalidDataException("CSV 缺少 DisplayedTime、MsBetweenDisplayChange 或 MsBetweenPresents 帧时间列。");
            }
        }

        private sealed class Series
        {
            public readonly FrameGroup Group;
            public bool NameConflict;
            private readonly List<double> values = new List<double>();
            private double total, above33, above50, peak;

            public Series(FrameGroup group) { Group = group; }

            public void ObserveName(string name)
            {
                if (name == null) return;
                if (Group.App == null) Group.App = name;
                else if (!Group.App.Equals(name, StringComparison.OrdinalIgnoreCase)) NameConflict = true;
            }

            public void Add(double ms,int record)
            {
                // Preserve the first maximum before sorting, using the logical
                // record index across all groups. No names or raw rows retained.
                if (ms>peak) { peak=ms; Group.PeakRecord=record; }
                values.Add(ms);
                total+=ms;
                if (ms > 33.33) { ++Group.Over33; above33+=ms; }
                if (ms > 50) { ++Group.Over50; above50+=ms; }
            }

            public void Finish()
            {
                Group.App = NameConflict ? "名称不一致" : (Group.App ?? "未知");
                Group.Valid = values.Count;
                if (values.Count == 0) return;
                Group.TimeShare33=100*(above33/total);
                Group.TimeShare50=100*(above50/total);
                values.Sort();
                Group.P50 = Percentile(50);
                Group.P95 = Percentile(95);
                Group.P99 = Percentile(99);
                Group.Max = values[values.Count - 1];
            }

            // Linear interpolation at zero-based rank (n - 1) * p. Integer ranks stay exact.
            private double Percentile(int percent)
            {
                int scaled = (values.Count - 1) * percent;
                int i = scaled / 100;
                int remainder = scaled % 100;
                if (remainder == 0) return values[i];
                return values[i] + (values[i + 1] - values[i]) * (remainder / 100.0);
            }
        }

        private sealed class Exclusions
        {
            public int Width, Identity, BadFlag;
            private int blank, na, nonFinite, badNumber, outside, flagged;

            public bool TryValue(string text, bool dropped, out double value)
            {
                value = 0;
                if (text.Length == 0) { ++blank; return false; }
                if (text.Equals("NA", StringComparison.OrdinalIgnoreCase) || text.Equals("N/A", StringComparison.OrdinalIgnoreCase))
                { ++na; return false; }
                if (dropped) { ++flagged; return false; }
                if (text.Length > 64) { ++badNumber; return false; }
                string unsigned = text[0] == '-' || text[0] == '+' ? text.Substring(1) : text;
                if (unsigned.Equals("NaN", StringComparison.OrdinalIgnoreCase) ||
                    unsigned.Equals("Inf", StringComparison.OrdinalIgnoreCase) ||
                    unsigned.Equals("Infinity", StringComparison.OrdinalIgnoreCase))
                { ++nonFinite; return false; }
                if (!double.TryParse(text, NumberStyles.Float, Invariant, out value))
                { ++badNumber; return false; }
                if (double.IsNaN(value) || double.IsInfinity(value)) { ++nonFinite; return false; }
                if (value <= 0 || value > MaxMs) { ++outside; return false; }
                return true;
            }

            public void Summarize(List<string> warnings)
            {
                if (BadFlag > 0) warnings.Add("Dropped 标记无效，已排除 " + BadFlag + " 行。");
                if (Width + Identity > 0)
                    warnings.Add("因列数不符跳过 " + Width + " 行，因 PID 或交换链无效跳过 " + Identity + " 行。");
                if (blank + na + nonFinite + badNumber + outside + flagged > 0)
                    warnings.Add("组内已排除空白 " + blank + "，NA " + na + "，非有限 " + nonFinite +
                        "，格式异常 " + badNumber + "，非正或超过 600000 毫秒 " + outside + "，未显示标记 " + flagged + "。");
            }
        }

        // Decode bounded chunks, including on non-seekable streams. Flush the decoder to detect a cut-off UTF-8 sequence.
        private sealed class Csv
        {
            private enum State { Start, Plain, Quoted, Closed }
            public readonly List<string> Fields = new List<string>();
            private readonly Stream stream;
            private readonly Decoder utf8 = new UTF8Encoding(false, true).GetDecoder();
            private readonly byte[] bytes = new byte[8192];
            private readonly char[] chars = new char[8193];
            private readonly StringBuilder field = new StringBuilder();
            private int read, index, length;
            private bool eof, skipLf, first = true;
            private bool[] selected;
            private bool collect=true, nonBlankFirst;

            public Csv(Stream input) { stream = input; }

            // Parse every byte and delimiter. Only construct data strings for the
            // chosen columns; an omitted first column still distinguishes bad rows
            // from whitespace-only rows, including a quoted empty value.
            public void SelectFields(Columns columns)
            {
                selected=new bool[MaxColumns];
                foreach(int col in new[]{columns.Pid,columns.Chain,columns.App,columns.Dropped,columns.Value})
                    if(col>=0) selected[col]=true;
            }
            public bool Blank
            {
                get { return Fields.Count==1 && (Fields[0]==null ? !nonBlankFirst : Fields[0].Length==0); }
            }
            private void Append(char value)
            {
                if(collect) field.Append(value);
                else if(Fields.Count==0 && !char.IsWhiteSpace(value)) nonBlankFirst=true;
            }

            private int ReadChar()
            {
                while (index == length)
                {
                    if (eof) return -1;
                    int n = stream.Read(bytes, 0, Math.Min(bytes.Length, MaxBytes - read + 1));
                    read += n;
                    if (read > MaxBytes) throw new InvalidDataException("CSV 超过 32 MiB，请缩短采集时间。");
                    eof = n == 0;
                    length = utf8.GetChars(bytes, 0, n, chars, 0, eof);
                    index = 0;
                }
                return chars[index++];
            }

            private void EndField()
            {
                if (Fields.Count == MaxColumns) throw new InvalidDataException("CSV 记录超过 128 列。");
                Fields.Add(collect ? field.ToString().Trim() : null);
                field.Clear();
                collect=selected==null || (Fields.Count<MaxColumns && selected[Fields.Count]);
            }

            public bool Next()
            {
                Fields.Clear();
                collect=selected==null || selected[0];
                nonBlankFirst=false;
                State state = State.Start;
                int size = 0;
                while (true)
                {
                    int c = ReadChar();
                    if (first) { first = false; if (c == 0xFEFF) continue; }
                    if (skipLf) { skipLf = false; if (c == '\n') continue; }
                    if (c < 0)
                    {
                        if (state == State.Quoted) throw new InvalidDataException("CSV 引号未闭合。");
                        if (size == 0) return false;
                        EndField();
                        return true;
                    }
                    if (c == 0) throw new InvalidDataException("CSV 含空字符，请检查 UTF-8 编码。");
                    if (state != State.Quoted && (c == '\n' || c == '\r'))
                    {
                        skipLf = c == '\r';
                        EndField();
                        return true;
                    }
                    if (++size > MaxRecordChars) throw new InvalidDataException("CSV 单条记录超过 16384 个字符。");
                    if (state == State.Quoted)
                    {
                        if (c == '"') state = State.Closed;
                        else Append((char)c);
                    }
                    else if (c == ',')
                    {
                        EndField();
                        state = State.Start;
                    }
                    else if (c == '"')
                    {
                        if (state == State.Plain) throw new InvalidDataException("CSV 字段内有未转义的引号。");
                        if (state == State.Closed) Append('"');
                        state = State.Quoted;
                    }
                    else
                    {
                        if (state == State.Closed) throw new InvalidDataException("CSV 闭合引号后有多余字符。");
                        Append((char)c);
                        state = State.Plain;
                    }
                }
            }
        }
    }
}
