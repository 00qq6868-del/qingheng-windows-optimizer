using System;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using System.Xml;

namespace WinOpt
{
    internal static class StartupTests
    {
        public static void Run(Action<bool, string> check)
        {
            CheckEvents(check);
            CheckSources(check);
            CheckFolders(check);
            StartupStatusTests.Run(check);
        }

        // 模拟 Windows 按选择器顺序返回的值。输入字段刻意打乱，并混入不应选择的私密字段。
        private static object[] Values(int id, string fields)
        {
            var doc = new XmlDocument { XmlResolver = null };
            doc.LoadXml("<Event><EventData>" + fields + "</EventData></Event>");
            return Array.ConvertAll(StartupReader.Paths(id), path => {
                var node = doc.SelectSingleNode(path);
                return node == null ? null : (object)node.InnerText;
            });
        }

        private static void CheckEvents(Action<bool, string> check)
        {
            var report = new StartupReport();
            var boot = Values(100,
                "<Data Name='BootPostBootTime'>40</Data><Data Name='BootTime'>12500</Data>" +
                "<Data Name='UserLogonWaitDuration'>93000</Data><Data Name='MainPathBootTime'>12460</Data>" +
                "<Data Name='BootStartTime'>2025-03-11T12:13:14.0000000Z</Data>");
            var load = Values(101,
                "<Data Name='DegradationTime'>335</Data><Data Name='Path'>private</Data>" +
                "<Data Name='Name'>fixture\\private\\Example App.exe</Data><Data Name='TotalTime'>9273</Data>" +
                "<Data Name='StartTime'>2025-03-11T12:13:15Z</Data><Data Name='CommandLine'>secret</Data>");
            StartupReader.AppendEvent(report, 100, boot);
            StartupReader.AppendEvent(report, 101, load);
            check(report.Boots.Count == 1 && report.Boots[0].TotalSec == 12.5 &&
                report.Boots[0].MainSec == 12.46 && report.Boots[0].PostSec == 0.04,
                "事件 100 按 XML 字段名读取各阶段并将毫秒换为秒");
            check(report.Loads.Count == 1 && report.Loads[0].Name == "Example App.exe" &&
                report.Loads[0].TotalSec == 9.273 && report.Loads[0].ExtraSec == 0.335 && report.Warnings.Count == 0,
                "事件 101 只留文件名、总耗时和额外耗时");
            var stamp = new DateTime(2025, 3, 11, 12, 13, 14, DateTimeKind.Utc);
            check(report.Boots[0].Time == stamp.ToLocalTime() && report.Loads[0].Time == stamp.AddSeconds(1).ToLocalTime(),
                "发生时间由 UTC 转为本地时间");

            var broken = new StartupReport();
            StartupReader.AppendEvent(broken, 100, Values(100, "<Data Name='BootTime'>0</Data>"));
            StartupReader.AppendEvent(broken, 100, new object[] { stamp, 1333u, -1, null });
            StartupReader.AppendEvent(broken, 100, new object[] { "invalid", "NaN", uint.MaxValue, "1e3" });
            StartupReader.AppendEvent(broken, 100, null);
            StartupReader.AppendEvent(broken, 100, new object[3]);
            StartupReader.AppendEvent(broken, 999, boot);
            check(broken.Boots.Count == 2 && broken.Boots[0].Time == null && broken.Boots[0].TotalSec == 0 &&
                broken.Boots[0].MainSec == null && broken.Boots[1].TotalSec == 1.333 &&
                broken.Boots[1].PostSec == null && broken.Boots[1].MainSec == null && broken.Warnings.Count == 1,
                "事件 100 保留有效零值，缺失、负数、溢出、非数和损坏记录安全降级");
            StartupReader.AppendEvent(broken, 101, Values(101,
                "<Data Name='Path'>private.exe</Data><Data Name='DegradationTime'>400</Data>"));
            StartupReader.AppendEvent(broken, 101, new object[] { stamp, "test\u202e.exe", 50, "2,5" });
            check(broken.Loads.Count == 2 && broken.Loads[0].Name == "未知" && !broken.Loads[0].TotalSec.HasValue &&
                broken.Loads[0].ExtraSec == 0.4 && broken.Loads[1].Name == "名称已隐藏" &&
                !broken.Loads[1].ExtraSec.HasValue && broken.Warnings.Count == 2,
                "事件 101 不回退读取路径，不展示双向控制符，不按本地分隔符猜测数值");
            for (int i = 0; i < 8; i++)
            {
                StartupReader.AppendEvent(report, 100, boot);
                StartupReader.AppendEvent(report, 101, load);
            }
            check(report.Boots.Count == 5 && report.Loads.Count == 5, "两种启动事件各自最多五条");
        }

        private static void CheckSources(Action<bool, string> check)
        {
            var report = new StartupReport();
            StartupReader.AddRegistryNames(report, new[] { "Example", "tool.exe --id=private", null, "a\nb" }, "Run", false);
            StartupReader.AddRegistryNames(report, new[] { "Example" }, "RunOnce", true);
            check(report.Items.Count == 5 && report.Items[0].Name == report.Items[4].Name &&
                report.Items[0].Source != report.Items[4].Source && report.Items[0].State == "未知" &&
                report.Items[4].Hint.Contains("一次性") && report.Items[1].Name == "名称已隐藏" &&
                report.Items[2].Name == "未知" && report.Items[3].Name == "名称已隐藏",
                "同名登录项按来源区分，隐藏异常名称，不推断是否启用");
            var pending = new TaskCompletionSource<StartupReport>();
            var merged = new StartupReport();
            StartupReader.Merge(merged, pending.Task, "启动目录");
            pending.SetResult(report);
            check(merged.Items.Count == 0 && merged.Warnings.Count == 1 && merged.Warnings[0].Contains("超时"),
                "超时任务迟到的结果不改变已返回的启动报告");
            StartupReader.Merge(merged, pending.Task, "启动目录");
            report.Items.Clear();
            check(merged.Items.Count == 5 && merged.Boots.Count == 0 && merged.Loads.Count == 0,
                "已完成来源独立复制到报告，缺少日志仍能列出登录项");
            var error = StartupReader.Problem("日志", new UnauthorizedAccessException(@"fixture\private"));
            check(error.Contains("权限不足") && !error.Contains("private") &&
                !StartupReader.Problem("目录", new IOException("private")).Contains("private"),
                "读取失败时隐藏异常原文和路径，明确权限不足");
            StartupReader.AddRegistryNames(report, new string[513], "Run", false);
            check(report.Items.Count == 512 && report.Warnings.Count == 1, "过多的登录登记项截断并明确提醒");
        }

        private static void CheckFolders(Action<bool, string> check)
        {
            // Construct synthetic path shapes only. No real volume or user name is used.
            string root = "Q:" + Path.DirectorySeparatorChar;
            string unc = new string(Path.DirectorySeparatorChar, 2);
            check(StartupReader.DirectPath(root + @"fixture\Startup") &&
                !StartupReader.DirectPath(unc + @"example.invalid\share\Startup") &&
                !StartupReader.DirectPath(unc + @"?\" + root + "Startup") && !StartupReader.DirectPath(root) &&
                !StartupReader.DirectPath(root + @"a\..\Startup") && !StartupReader.DirectPath(root + "a:b") &&
                !StartupReader.DirectPath("Q:Startup") && !StartupReader.DirectPath(null),
                "启动目录在访问前拒绝网络、设备、回退、驱动器相对路径和数据流");
            check(StartupReader.LocalVolume(@"\Device\HarddiskVolume12") &&
                !StartupReader.LocalVolume(@"\Device\HarddiskVolume12\sub") &&
                !StartupReader.LocalVolume(@"\Device\Mup\server\share") &&
                !StartupReader.LocalVolume(@"\Device\LanmanRedirector") &&
                !StartupReader.LocalVolume(@"\??\" + root + "sub") && !StartupReader.LocalVolume(null),
                "映射盘、替代盘和非直接卷不通过本地卷检查");
            var report = new StartupReport();
            var buffer = new byte[512];
            SetEntry(buffer, 0, 128, "desktop.ini", FileAttributes.Hidden);
            SetEntry(buffer, 128, 128, "directory", FileAttributes.Directory);
            SetEntry(buffer, 256, 128, "reparse", FileAttributes.ReparsePoint);
            SetEntry(buffer, 384, 0, "示例.lnk", FileAttributes.Normal);
            int count = 0;
            check(StartupReader.ReadEntries(report, "目录", buffer, ref count) && report.Items.Count == 1 &&
                report.Items[0].Name == "示例.lnk" && report.Items[0].State == "未知" && count == 4,
                "目录仅列普通文件名，跳过目录元数据、子目录和重解析点");
            count = 512;
            check(!StartupReader.ReadEntries(report, "目录", buffer, ref count) && report.Warnings.Count == 1,
                "目录枚举设置工作量上限");
            count = 0;
            bool rejected = false;
            try
            {
                BitConverter.GetBytes(-1).CopyTo(buffer, 0);
                StartupReader.ReadEntries(report, "目录", buffer, ref count);
            }
            catch (InvalidDataException) { rejected = true; }
            check(rejected && count == 0, "损坏的目录记录偏移不会越界或循环");
        }

        private static void SetEntry(byte[] buffer, int offset, int next, string name, FileAttributes flags)
        {
            BitConverter.GetBytes(next).CopyTo(buffer, offset);
            BitConverter.GetBytes((int)flags).CopyTo(buffer, offset + 56);
            BitConverter.GetBytes(name.Length * 2).CopyTo(buffer, offset + 60);
            Encoding.Unicode.GetBytes(name).CopyTo(buffer, offset + 68);
        }
    }
}
