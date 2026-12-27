using System;
using System.Collections.Generic;
using System.Diagnostics.Eventing.Reader;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Security;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace WinOpt
{
    internal sealed class LoginItem
    {
        public string Name { get; set; }
        public string Source { get; set; }
        public string State { get; set; }
        public string Hint { get; set; }
    }

    internal sealed class BootRecord
    {
        public DateTime? Time { get; set; }
        public double? TotalSec { get; set; }
        public double? MainSec { get; set; }
        public double? PostSec { get; set; }
    }

    internal sealed class LoadRecord
    {
        public DateTime? Time { get; set; }
        public string Name { get; set; }
        public double? TotalSec { get; set; }
        public double? ExtraSec { get; set; }
    }

    internal enum HistoryState
    {
        Unknown, Read, NoRecords, Denied, Disabled, TimedOut, Partial, Missing, Busy, Failed
    }

    internal sealed class StartupReport
    {
        public readonly List<LoginItem> Items = new List<LoginItem>();
        public readonly List<BootRecord> Boots = new List<BootRecord>();
        public readonly List<LoadRecord> Loads = new List<LoadRecord>();
        public readonly List<string> Warnings = new List<string>();
        internal HistoryState BootState { get; private set; }
        internal HistoryState LoadState { get; private set; }

        internal void SetState(int id, HistoryState state)
        {
            if (id == 100) BootState = state;
            else if (id == 101) LoadState = state;
            else throw new ArgumentOutOfRangeException("id");
        }

        // Only fixed labels and counts go to the UI and exported summary.
        internal string HistoryLine(int id)
        {
            if (id != 100 && id != 101) throw new ArgumentOutOfRangeException("id");
            HistoryState state = id == 100 ? BootState : LoadState;
            int count = id == 100 ? Boots.Count : Loads.Count;
            string reason;
            switch (state)
            {
                case HistoryState.Read: reason = "已读取"; break;
                case HistoryState.NoRecords: reason = "未找到记录"; break;
                case HistoryState.Denied: reason = "读取权限不足"; break;
                case HistoryState.Disabled: reason = "日志或提供程序已停用"; break;
                case HistoryState.TimedOut: reason = "读取超时"; break;
                case HistoryState.Partial: reason = "字段缺失或无效"; break;
                case HistoryState.Missing: reason = "未找到日志"; break;
                case HistoryState.Busy: reason = "上次读取仍在进行"; break;
                case HistoryState.Failed: reason = "读取失败"; break;
                default: reason = "尚未核实"; break;
            }
            if (count > 0 && state != HistoryState.Read) reason += "，仅保留可用数据";
            return (id == 100 ? "启动事件 100" : "应用加载事件 101") + "  " + reason + "  ·  " + count + " 条可用";
        }

        internal void AddHistoryWarnings()
        {
            if (BootState == HistoryState.Denied && LoadState == HistoryState.Denied &&
                Boots.Count == 0 && Loads.Count == 0)
                Warnings.Add("当前权限无法读取启动事件 100 和 101，历史耗时未知。此限制不影响登记列表。下方可手动测量应用加载时间。");
            else
            {
                if (BootState != HistoryState.Read) Warnings.Add(HistoryLine(100) + "。");
                if (LoadState != HistoryState.Read) Warnings.Add(HistoryLine(101) + "。");
            }
        }
    }

    internal static class StartupReader
    {
        private const string Provider = "Microsoft-Windows-Diagnostics-Performance";
        private const string Channel = Provider + "/Operational";
        private const string RegistryPath = @"Software\Microsoft\Windows\CurrentVersion\";
        private const int HistoryLimit = 5;
        private const int ItemLimit = 512;
        private const string Unknown = "未知";

        // 工作线程独占各自的结果。超时后不再合并该来源，避免后台任务改变已展示的数据。
        internal sealed class Source
        {
            internal readonly string Title;
            internal readonly int EventId;
            private readonly Action<StartupReport> read;
            private int busy;

            internal Source(string title, Action<StartupReport> read)
            {
                Title = title;
                this.read = read;
            }

            internal Source(int id, Action<StartupReport> read) : this("启动性能事件 " + id, read) { EventId = id; }

            internal StartupReport Scan()
            {
                var report = new StartupReport();
                if (Interlocked.Exchange(ref busy, 1) != 0)
                {
                    if (EventId > 0) report.SetState(EventId, HistoryState.Busy);
                    else report.Warnings.Add(Title + "仍在读取，本次跳过。");
                    return report;
                }
                try { read(report); }
                catch (Exception ex)
                {
                    if (EventId > 0) report.SetState(EventId, HistoryFailure(ex));
                    else report.Warnings.Add(Problem(Title, ex));
                }
                finally { Interlocked.Exchange(ref busy, 0); }
                return report;
            }
        }

        private const string UserFolder = "当前用户启动目录";
        private const string SharedFolder = "公共启动目录";
        private static Source EventSource(int id)
        {
            return new Source(id, r => ReadEvents(r, id));
        }
        private static readonly Source[] Sources = {
            new Source("注册表启动项", ReadRegistry),
            new Source(UserFolder, r => ReadFolder(r, Environment.SpecialFolder.Startup, UserFolder)),
            new Source(SharedFolder, r => ReadFolder(r, Environment.SpecialFolder.CommonStartup, SharedFolder)),
            EventSource(100), EventSource(101)
        };
        // 100 与 101 分开交付。所有来源仍共用 3 秒，最多同时读取 4 个来源。
        private static readonly ConcurrentExclusiveSchedulerPair Scheduler =
            new ConcurrentExclusiveSchedulerPair(TaskScheduler.Default, 4);

        public static StartupReport Read()
        {
            return ReadSources(Sources, 3000);
        }

        internal static StartupReport ReadSources(Source[] sources, int timeoutMs)
        {
            var report = new StartupReport();
            using (var stop = new CancellationTokenSource())
            {
                var tasks = Array.ConvertAll(sources, s => Task.Factory.StartNew(s.Scan, stop.Token,
                    TaskCreationOptions.DenyChildAttach, Scheduler.ConcurrentScheduler));
                if (!Task.WaitAll(tasks, timeoutMs)) stop.Cancel(); // 超时后取消尚未启动的工作。
                for (int i = 0; i < tasks.Length; i++)
                    Merge(report, tasks[i], sources[i].Title, sources[i].EventId);
            }
            report.AddHistoryWarnings();
            return report;
        }

        internal static void Merge(StartupReport target, Task<StartupReport> task, string title, int id = 0)
        {
            if (task.Status != TaskStatus.RanToCompletion)
            {
                if (id > 0) target.SetState(id, task.IsFaulted ? HistoryState.Failed : HistoryState.TimedOut);
                else target.Warnings.Add(title + "读取超时，未计入本次结果。");
                return;
            }
            var part = task.Result;
            if (id > 0)
            {
                target.SetState(id, id == 100 ? part.BootState : part.LoadState);
                if (id == 100) target.Boots.AddRange(part.Boots);
                else target.Loads.AddRange(part.Loads);
            }
            else
            {
                target.Items.AddRange(part.Items);
                target.Warnings.AddRange(part.Warnings);
            }
        }

        internal static HistoryState HistoryFailure(Exception ex)
        {
            if (ex is UnauthorizedAccessException || ex is SecurityException || ex.HResult == unchecked((int)0x80070005))
                return HistoryState.Denied;
            if (ex is EventLogNotFoundException) return HistoryState.Missing;
            if (ex is EventLogProviderDisabledException) return HistoryState.Disabled;
            if (ex is TimeoutException) return HistoryState.TimedOut;
            return HistoryState.Failed;
        }

        internal static string Problem(string source, Exception error)
        {
            switch (HistoryFailure(error))
            {
                case HistoryState.Denied: return source + "读取权限不足，结果可能不完整。";
                case HistoryState.Missing: return source + "不可用，系统未找到对应日志。";
                case HistoryState.Disabled: return source + "提供程序已停用，未更改设置。";
                case HistoryState.TimedOut: return source + "读取超时，结果可能不完整。";
                default: return source + "读取失败，结果可能不完整。";
            }
        }

        private static void ReadRegistry(StartupReport report)
        {
            ReadKeys(report, RegistryHive.CurrentUser, RegistryView.Default, "当前用户");
            ReadKeys(report, RegistryHive.LocalMachine, RegistryView.Registry64, "本机 64 位");
            ReadKeys(report, RegistryHive.LocalMachine, RegistryView.Registry32, "本机 32 位");
        }

        private static void ReadKeys(StartupReport report, RegistryHive hive, RegistryView view, string owner)
        {
            foreach (string keyName in new[] { "Run", "RunOnce" })
            {
                string source = owner + " · " + keyName;
                try
                {
                    using (var root = RegistryKey.OpenBaseKey(hive, view))
                    using (var key = root.OpenSubKey(RegistryPath + keyName, false))
                    {
                        if (key == null) continue;
                        // 只枚举值名。值数据可能包含启动参数、用户目录和凭据。
                        AddRegistryNames(report, ValueNames(key), source, keyName == "RunOnce");
                    }
                }
                catch (Exception ex) { report.Warnings.Add(Problem(source, ex)); }
            }
        }

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern int RegEnumValueW(SafeRegistryHandle key, int index, [Out] char[] name,
            ref int length, IntPtr reserved, IntPtr type, IntPtr data, IntPtr dataLength);

        private static IEnumerable<string> ValueNames(RegistryKey key)
        {
            // 即使注册表里存在大量条目也不整批分配。数据指针和数据长度指针始终为 NULL。
            const int NoMoreItems = 259, AccessDenied = 5;
            var buffer = new char[16384];
            for (int i = 0; ; i++)
            {
                int length = buffer.Length;
                int status = RegEnumValueW(key.Handle, i, buffer, ref length, IntPtr.Zero, IntPtr.Zero,
                    IntPtr.Zero, IntPtr.Zero);
                if (status == NoMoreItems) yield break;
                if (status == AccessDenied) throw new UnauthorizedAccessException();
                if (status != 0) throw new IOException();
                yield return new string(buffer, 0, length);
            }
        }

        internal static void AddRegistryNames(StartupReport report, IEnumerable<string> names, string source, bool once)
        {
            int count = 0;
            foreach (string name in names)
            {
                if (++count > ItemLimit)
                {
                    report.Warnings.Add(source + "条目较多，只列出前 " + ItemLimit + " 项。");
                    break;
                }
                report.Items.Add(new LoginItem {
                    Name = Label(name), Source = source, State = Unknown,
                    Hint = once ? "一次性登记，可能用于完成安装或更新。" : "登录时运行的登记项，实际状态可在任务管理器核对。"
                });
            }
        }

        // 值名也可能被写成路径或命令。隐藏可疑内容和会改变界面阅读顺序的控制符。
        private static string Label(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return Unknown;
            if (name.Length > 255 || name.IndexOfAny(new[] { '\\', '/', ':', '"', '=', '<', '>', '|', '?', '*' }) >= 0 ||
                name.IndexOf(".exe ", StringComparison.OrdinalIgnoreCase) >= 0 ||
                name.IndexOf(" --", StringComparison.Ordinal) >= 0)
                return "名称已隐藏";
            foreach (char c in name)
            {
                var category = char.GetUnicodeCategory(c);
                if (char.IsControl(c) || category == UnicodeCategory.Format ||
                    category == UnicodeCategory.LineSeparator || category == UnicodeCategory.ParagraphSeparator)
                    return "名称已隐藏";
            }
            return name.Trim();
        }

        private static void ReadEvents(StartupReport report, int id)
        {
            using (var log = new EventLogConfiguration(Channel))
            {
                if (!log.IsEnabled)
                {
                    report.SetState(id, HistoryState.Disabled);
                    return;
                }
            }
            var query = new EventLogQuery(Channel, PathType.LogName,
                "*[System[Provider[@Name='" + Provider + "'] and EventID=" + id + "]]")
                { ReverseDirection = true };
            using (var reader = new EventLogReader(query) { BatchSize = HistoryLimit })
            using (var selector = new EventLogPropertySelector(Paths(id)))
            {
                for (int i = 0; i < HistoryLimit; i++)
                {
                    using (var record = reader.ReadEvent(TimeSpan.FromMilliseconds(500)))
                    {
                        if (record == null)
                        {
                            if (i == 0) report.SetState(id, HistoryState.NoRecords);
                            break;
                        }
                        var evt = record as EventLogRecord;
                        try { AppendEvent(report, id, evt == null ? null : evt.GetPropertyValues(selector)); }
                        catch (EventLogInvalidDataException) { AppendEvent(report, id, null); }
                    }
                }
            }
        }

        // XPath 按字段名选择，返回值按选择器顺序排列，与原始 XML 中各字段的顺序无关。
        internal static string[] Paths(int id)
        {
            string[] fields;
            if (id == 100) fields = new[] { "BootStartTime", "BootTime", "MainPathBootTime", "BootPostBootTime" };
            else if (id == 101) fields = new[] { "StartTime", "Name", "TotalTime", "DegradationTime" };
            else return new string[0];
            return Array.ConvertAll(fields, name => "Event/EventData/Data[@Name='" + name + "']");
        }

        internal static void AppendEvent(StartupReport report, int id, IList<object> values)
        {
            if (id != 100 && id != 101) return;
            bool partial = true;
            if (values != null && values.Count == 4)
            {
                var time = LocalTime(values[0]);
                if (id == 100 && report.Boots.Count < HistoryLimit)
                {
                    var boot = new BootRecord {
                        Time = time, TotalSec = Seconds(values[1]), MainSec = Seconds(values[2]),
                        PostSec = Seconds(values[3])
                    };
                    if (boot.TotalSec.HasValue || boot.MainSec.HasValue || boot.PostSec.HasValue)
                        report.Boots.Add(boot);
                    partial = !time.HasValue || !boot.TotalSec.HasValue || !boot.MainSec.HasValue || !boot.PostSec.HasValue;
                }
                else if (id == 101 && report.Loads.Count < HistoryLimit)
                {
                    string raw = values[1] as string ?? "";
                    string name = raw.Contains(" /") || raw.Contains("\"") ||
                        raw.IndexOf(".exe ", StringComparison.OrdinalIgnoreCase) >= 0
                        ? "名称已隐藏"
                        : raw.Substring(Math.Max(raw.LastIndexOf('\\'), raw.LastIndexOf('/')) + 1);
                    var load = new LoadRecord {
                        Time = time, Name = Label(name), TotalSec = Seconds(values[2]), ExtraSec = Seconds(values[3])
                    };
                    if (load.TotalSec.HasValue || load.ExtraSec.HasValue) report.Loads.Add(load);
                    partial = !time.HasValue || load.Name == Unknown || !load.TotalSec.HasValue || !load.ExtraSec.HasValue;
                }
                else return;
            }
            HistoryState prior = id == 100 ? report.BootState : report.LoadState;
            report.SetState(id, partial || prior == HistoryState.Partial ? HistoryState.Partial : HistoryState.Read);
            if (partial)
            {
                string warning = "事件 " + id + " 有字段缺失或无法识别，已保留可用耗时。";
                if (!report.Warnings.Contains(warning)) report.Warnings.Add(warning);
            }
        }

        private static double? Seconds(object value)
        {
            uint ms;
            if (!uint.TryParse(Convert.ToString(value, CultureInfo.InvariantCulture), NumberStyles.None,
                CultureInfo.InvariantCulture, out ms) || ms == uint.MaxValue) return null;
            return ms / 1000d;
        }

        private static DateTime? LocalTime(object value)
        {
            if (value is DateTime)
            {
                DateTime stamp = (DateTime)value;
                return stamp.ToLocalTime();
            }
            if (value is DateTimeOffset) return ((DateTimeOffset)value).LocalDateTime;
            var text = value as string;
            DateTimeOffset parsed;
            if (text == null || text.Length < 20 || text.Length > 40 || text[10] != 'T' ||
                !DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal, out parsed)) return null;
            return parsed.LocalDateTime;
        }

        // 先取未验证的已知目录名，不探测 UNC 或映射盘。只接受本地硬盘卷的直接设备名。
        private static void ReadFolder(StartupReport report, Environment.SpecialFolder folder, string source)
        {
            string path = Environment.GetFolderPath(folder, Environment.SpecialFolderOption.DoNotVerify);
            var device = new StringBuilder(1024);
            if (!DirectPath(path) || QueryDosDeviceW(path.Substring(0, 2), device, device.Capacity) == 0 ||
                !LocalVolume(device.ToString()))
            {
                report.Warnings.Add(source + "无法确认为本地直连路径，已跳过。");
                return;
            }
            using (SafeFileHandle handle = OpenFolder(device + path.Substring(2)))
            {
                if (handle == null || handle.IsInvalid)
                {
                    report.Warnings.Add(source + "不存在、无权读取或含有重解析点，已跳过。");
                    return;
                }
                var buffer = new byte[16384];
                int count = 0;
                const int FileFullDirectoryInfo = 14;
                const int ErrorNoMoreFiles = 18;
                while (GetFileInformationByHandleEx(handle, FileFullDirectoryInfo, buffer, buffer.Length))
                {
                    if (!ReadEntries(report, source, buffer, ref count)) return;
                }
                if (Marshal.GetLastWin32Error() != ErrorNoMoreFiles)
                    report.Warnings.Add(source + "未能完整枚举。");
            }
        }

        internal static bool DirectPath(string path)
        {
            if (string.IsNullOrEmpty(path) || path.Length < 4 || path.Length > 32000 ||
                path[1] != ':' || path[2] != '\\' ||
                !(path[0] >= 'A' && path[0] <= 'Z' || path[0] >= 'a' && path[0] <= 'z')) return false;
            foreach (var part in path.Substring(3).Split('\\'))
            {
                if (part.Length == 0 || part.EndsWith(".", StringComparison.Ordinal) ||
                    part.EndsWith(" ", StringComparison.Ordinal) ||
                    part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) return false;
            }
            return true;
        }

        internal static bool LocalVolume(string name)
        {
            const string prefix = @"\Device\HarddiskVolume";
            if (name == null || name.Length <= prefix.Length ||
                !name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return false;
            for (int i = prefix.Length; i < name.Length; i++)
                if (name[i] < '0' || name[i] > '9') return false;
            return true;
        }

        // FILE_FULL_DIR_INFO 固定头字段的字节偏移对应 Windows SDK winbase.h。
        // 只用目录句柄返回的属性和文件名，不再以名称打开任何条目或解析快捷方式。
        internal static bool ReadEntries(StartupReport report, string source, byte[] buffer, ref int count)
        {
            const int AttributesOffset = 56, NameLengthOffset = 60, NameOffset = 68;
            for (int offset = 0; ; )
            {
                int available = buffer.Length - offset;
                if (available < NameOffset) throw new InvalidDataException();
                int next = BitConverter.ToInt32(buffer, offset);
                int bytes = BitConverter.ToInt32(buffer, offset + NameLengthOffset);
                if (bytes <= 0 || (bytes & 1) != 0 || bytes > available - NameOffset ||
                    (next != 0 && (next < NameOffset + bytes || next > available)))
                    throw new InvalidDataException();
                if (++count > ItemLimit)
                {
                    report.Warnings.Add(source + "条目较多，只检查前 " + ItemLimit + " 个目录条目。");
                    return false;
                }
                var flags = (FileAttributes)BitConverter.ToInt32(buffer, offset + AttributesOffset);
                if ((flags & (FileAttributes.Directory | FileAttributes.ReparsePoint)) == 0)
                {
                    var name = Encoding.Unicode.GetString(buffer, offset + NameOffset, bytes);
                    if (!string.Equals(name, "desktop.ini", StringComparison.OrdinalIgnoreCase))
                        report.Items.Add(new LoginItem {
                            Name = Label(name), Source = source, State = Unknown,
                            Hint = "仅列出文件名，未检查目标或运行状态。"
                        });
                }
                if (next == 0) return true;
                offset += next;
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct UnicodeString { public ushort Length, MaximumLength; public IntPtr Buffer; }
        [StructLayout(LayoutKind.Sequential)]
        private struct ObjectAttributes
        {
            public int Length;
            public IntPtr RootDirectory, ObjectName;
            public int Attributes;
            public IntPtr SecurityDescriptor, SecurityQualityOfService;
        }
        [StructLayout(LayoutKind.Sequential)]
        private struct IoStatusBlock { public IntPtr Status, Information; }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern uint QueryDosDeviceW(string name, StringBuilder target, int capacity);
        [DllImport("ntdll.dll", ExactSpelling = true)]
        private static extern int NtOpenFile(out SafeFileHandle handle, int access, ref ObjectAttributes attributes,
            out IoStatusBlock io, int share, int options);
        [DllImport("kernel32.dll", SetLastError = true, ExactSpelling = true)]
        private static extern bool GetFileInformationByHandleEx(SafeFileHandle handle, int infoClass,
            [Out] byte[] buffer, int length);

        // 在一次目录打开操作中拒绝所有中间和末尾重解析，避免逐段检查后路径被替换。
        private static SafeFileHandle OpenFolder(string path)
        {
            const int ObjCaseInsensitive = 0x40, ObjDontReparse = 0x1000;
            const int ListDirectory = 1, Synchronize = 0x100000, ShareReadWriteDelete = 7;
            const int DirectoryFile = 1, SynchronousIoNonAlert = 0x20;
            var us = new UnicodeString {
                Length = checked((ushort)(path.Length * 2)),
                MaximumLength = checked((ushort)(path.Length * 2 + 2))
            };
            var attributes = new ObjectAttributes {
                Length = Marshal.SizeOf(typeof(ObjectAttributes)),
                Attributes = ObjCaseInsensitive | ObjDontReparse
            };
            try
            {
                us.Buffer = Marshal.StringToHGlobalUni(path);
                attributes.ObjectName = Marshal.AllocHGlobal(Marshal.SizeOf(typeof(UnicodeString)));
                Marshal.StructureToPtr(us, attributes.ObjectName, false);
                SafeFileHandle handle;
                IoStatusBlock io;
                int status = NtOpenFile(out handle, ListDirectory | Synchronize, ref attributes,
                    out io, ShareReadWriteDelete, DirectoryFile | SynchronousIoNonAlert);
                if (status == 0) return handle;
                if (handle != null) handle.Dispose();
                return null;
            }
            finally
            {
                Marshal.FreeHGlobal(attributes.ObjectName);
                Marshal.FreeHGlobal(us.Buffer);
            }
        }
    }
}
