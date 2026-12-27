#if TESTING
using System;
using System.Collections.Generic;
using System.Diagnostics.Eventing.Reader;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace WinOpt
{
    internal static class StartupStatusTests
    {
        private const string PrivateName = "PRIVATE_FIXTURE_NEVER_EXPORT";
        private static readonly DateTime Stamp = new DateTime(2025,3,12,13,14,15,DateTimeKind.Utc);

        private static string Summary(StartupReport data)
        {
            return Report.Compose(null,null,data,null,false,new List<double>(),new List<double>());
        }

        public static void Run(Action<bool,string> check)
        {
            var partial=new StartupReport();
            StartupReader.AppendEvent(partial,100,new object[]{Stamp,12500,null,100});
            StartupReader.AppendEvent(partial,101,new object[]{Stamp,PrivateName,9273,335});
            partial.Warnings.Add(PrivateName);
            string summary=Summary(partial);
            check(summary.Contains("事件 100") && summary.Contains("字段缺失") &&
                summary.Contains("事件 101") && summary.Contains("已读取"),
                "摘要分别说明启动事件字段缺失与应用事件成功读取");
            check(summary.Contains("9.273") && summary.Contains("0.335") && !summary.Contains(PrivateName),
                "应用加载只导出总秒数和额外秒数，省略名称与原始提示");
            var waiting=new TaskCompletionSource<StartupReport>();
            var report=new StartupReport();
            StartupReader.Merge(report,Task.FromResult(partial),"启动性能事件 100",100);
            StartupReader.Merge(report,waiting.Task,"启动性能事件 101",101);
            waiting.SetResult(partial);
            check(report.Loads.Count==0 && Summary(report).Contains("读取超时"),
                "已超时的事件读取在摘要有独立状态，迟到数据不回填");
            check(report.Boots.Single().TotalSec==12.5 && report.BootState==HistoryState.Partial &&
                report.LoadState==HistoryState.TimedOut && !Summary(report).Contains("9.273"),
                "101 超时保留已完成的 100 及其状态，不把另一来源的值混入");
            var other=new StartupReport();
            StartupReader.Merge(other,new TaskCompletionSource<StartupReport>().Task,"启动性能事件 100",100);
            StartupReader.Merge(other,Task.FromResult(partial),"启动性能事件 101",101);
            check(other.BootState==HistoryState.TimedOut && other.LoadState==HistoryState.Read &&
                other.Boots.Count==0 && other.Loads.Single().ExtraSec==0.335 &&
                Summary(other).Contains("9.273") && !Summary(other).Contains(PrivateName),
                "100 超时仍保留 101 的可用秒数，不输出应用名");
            CheckStates(check);
            CheckCoordinator(check);
            CheckConcurrency(check);
        }

        private static void CheckConcurrency(Action<bool,string> check)
        {
            var release = new ManualResetEventSlim();
            int started = 0, completed = 0;
            Action<StartupReport> block = r => {
                Interlocked.Increment(ref started);
                release.Wait(4000);
                Interlocked.Increment(ref completed);
            };
            var sources = new[] {
                new StartupReader.Source("登记",block), new StartupReader.Source("目录一",block),
                new StartupReader.Source("目录二",block), new StartupReader.Source(100,block),
                new StartupReader.Source(101,block)
            };
            int active;
            try
            {
                var result = StartupReader.ReadSources(sources,400);
                active = Volatile.Read(ref started);
                check(active > 0 && active <= 4 && result.BootState == HistoryState.TimedOut &&
                    result.LoadState == HistoryState.TimedOut, "五个来源并发时保持原四路上限，等待超时明确降级");
            }
            finally { release.Set(); }
            check(SpinWait.SpinUntil(()=> Volatile.Read(ref completed)==active,2000) &&
                Volatile.Read(ref started)==active, "读取截止时仍在排队的来源不再启动");
        }

        private static void CheckCoordinator(Action<bool,string> check)
        {
            // Only synthetic sources. Nothing reads the host registry, folders or log.
            var access=new[]{
                new StartupReader.Source(100,r=>{throw new UnauthorizedAccessException(PrivateName);}),
                new StartupReader.Source(101,r=>StartupReader.AppendEvent(r,101,new object[]{Stamp,PrivateName,75,6})),
                new StartupReader.Source("登记",r=>StartupReader.AddRegistryNames(r,new[]{PrivateName},"Run",false))
            };
            var mixed=StartupReader.ReadSources(access,2000);
            check(mixed.BootState==HistoryState.Denied && mixed.LoadState==HistoryState.Read &&
                mixed.Items.Count==1 && mixed.Loads.Single().TotalSec==0.075 &&
                mixed.Warnings.Single().Contains("事件 100") && !Summary(mixed).Contains(PrivateName),
                "单一事件拒绝时仍完成另一项与登记项，仅提示对应来源");

            var started=new ManualResetEventSlim();
            var release=new ManualResetEventSlim();
            var returned=new ManualResetEventSlim();
            int calls=0;
            var sources=new[]{
                new StartupReader.Source(100,r=>StartupReader.AppendEvent(r,100,new object[]{Stamp,15,10,5})),
                new StartupReader.Source(101,r=>{
                    Interlocked.Increment(ref calls);
                    started.Set();
                    release.Wait(5000);
                    StartupReader.AppendEvent(r,101,new object[]{Stamp,PrivateName,26,5});
                    returned.Set();
                })
            };
            StartupReport first,second;
            try
            {
                first=StartupReader.ReadSources(sources,650);
                second=StartupReader.ReadSources(sources,2000);
                check(started.IsSet && first.BootState==HistoryState.Read &&
                    first.Boots.Single().TotalSec==0.015 && first.LoadState==HistoryState.TimedOut,
                    "独立任务共用等待时限，慢事件 101 不吞掉已完成的 100");
                check(calls==1 && second.Boots.Count==1 && second.LoadState==HistoryState.Busy,
                    "前次读取未结束时不重复启动同一事件查询");
            }
            finally { release.Set(); }
            check(returned.Wait(2000) && first.Loads.Count==0 && second.Loads.Count==0,
                "迟到的事件记录不改变两次已交付报告");
        }

        private static void CheckStates(Action<bool,string> check)
        {
            var denied=new StartupReport();
            denied.Warnings.Add("其他来源异常");
            denied.SetState(100,StartupReader.HistoryFailure(new UnauthorizedAccessException(PrivateName)));
            denied.SetState(101,StartupReader.HistoryFailure(new System.Security.SecurityException(PrivateName)));
            denied.AddHistoryWarnings();
            check(denied.Warnings.Count==2 && denied.Warnings[0]=="其他来源异常" &&
                denied.Warnings[1].Contains("当前权限无法读取启动事件 100 和 101") &&
                denied.HistoryLine(100).Contains("权限不足") && denied.HistoryLine(101).Contains("权限不足") &&
                !Summary(denied).Contains(PrivateName) && !Summary(denied).Contains("其他来源异常"),
                "双权限拒绝合并一次提示，保留其他来源的警告但不导出原文");
            var empty=new StartupReport();
            empty.SetState(100,HistoryState.NoRecords);
            empty.SetState(101,StartupReader.HistoryFailure(new EventLogProviderDisabledException(PrivateName)));
            empty.AddHistoryWarnings();
            check(empty.HistoryLine(100).Contains("未找到记录") && empty.HistoryLine(101).Contains("已停用") &&
                empty.Warnings.Count==2 && !Summary(empty).Contains(PrivateName) && !Summary(empty).Contains("权限不足"),
                "查无记录与事件提供程序停用区分展示，不错误推断权限不足");
            var errors=new StartupReport();
            errors.SetState(100,StartupReader.HistoryFailure(new EventLogNotFoundException(PrivateName)));
            errors.SetState(101,StartupReader.HistoryFailure(new IOException(PrivateName)));
            errors.AddHistoryWarnings();
            check(errors.HistoryLine(100).Contains("未找到日志") && errors.HistoryLine(101).Contains("读取失败") &&
                !Summary(errors).Contains(PrivateName) && errors.Warnings.All(w=>!w.Contains(PrivateName)),
                "日志不存在与其他错误分别提示，不泄露异常原文");
            var zero=new StartupReport();
            StartupReader.AppendEvent(zero,100,new object[]{Stamp,null,0,null});
            StartupReader.AppendEvent(zero,101,new object[]{Stamp,PrivateName,0,1});
            zero.SetState(101,StartupReader.HistoryFailure(new TimeoutException(PrivateName)));
            check(Summary(zero).Contains("0 / 0.001") && Summary(zero).Contains("读取超时") &&
                Summary(zero).Contains("总耗时未知") && !Summary(zero).Contains(PrivateName),
                "仅有分阶段耗时不能推断启动总耗时，保留有效零值和超时前的毫秒值");
            StartupReader.AppendEvent(zero,100,new object[]{Stamp,12500,12499,1});
            check(zero.BootState==HistoryState.Partial && !Summary(zero).Contains("总耗时未知") &&
                Summary(zero).Contains("12.5 / 12.499 / 0.001"),
                "部分记录后又读到完整记录仍明确缺项，摘要保留毫秒精度");
            var success=new StartupReport();
            StartupReader.AppendEvent(success,100,new object[]{Stamp,12500,12499,1});
            StartupReader.AppendEvent(success,101,new object[]{Stamp,PrivateName,0,1});
            success.AddHistoryWarnings();
            check(success.Warnings.Count==0 && !Summary(success).Contains("总耗时未知") &&
                !Summary(success).Contains("启动耗时未知") && Summary(success).Contains("实际启用状态未知") &&
                !Summary(success).Contains(PrivateName) && !Summary(success).Contains("2025-03-12"),
                "两个事件均成功时不误报警，摘要不写事件时间或应用名");
        }
    }
}
#endif
