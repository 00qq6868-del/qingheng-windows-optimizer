#if TESTING
using System;
using System.Linq;

namespace WinOpt
{
    internal static class TimingTests
    {
        private static string Summary(double[] a, double[] b)
        {
            return Report.Compose(null,null,null,null,false,a.ToList(),b.ToList());
        }

        internal static void Run(Action<bool,string> check)
        {
            var even=Summary(new[]{1d,2,3,4},new[]{1d,1,2,2});
            check(even.Contains("A 组 4 次") && even.Contains("中位数 2.50 秒") && even.Contains("中位数 1.50 秒"),
                "计时摘要逐组列出有效次数和偶数样本中位数");
            check(even.Contains("1.75–3.25") && even.Contains("1.00–2.00"),"按线性插值列出 Q1 至 Q3");
            check(even.Contains("B − A 中位数差值") && even.Contains("-1.00 秒") && even.Contains("不能证明因果"),
                "两组达到门槛后说明手动用时差的方向和局限");

            var odd=Summary(new[]{1d,2,4},new[]{1d,2,4,8,16,32,64});
            check(odd.Contains("1.50–3.00") && odd.Contains("3.00–24.00") &&
                odd.Contains("+6.00 秒") && odd.Contains("1.00–64.00"),"奇数样本分位数、正差值和整体范围");

            var slow=Summary(new[]{8d,2,2,2,2},new[]{2d,2,2,2,2});
            check(slow.Contains("2.00–8.00") && slow.Contains("2.00–2.00") &&
                slow.Contains("8.00  2.00  2.00  2.00  2.00"),"首轮慢值保留在范围和有序原始计时中");
            var missing=Summary(new[]{1d,2,double.NaN,-1,double.PositiveInfinity},new[]{1d,2,3});
            check(missing.Contains("A 组 2 次") && missing.Contains("无效 3 次") &&
                !missing.Contains("NaN") && !missing.Contains("-1.00") && !missing.Contains("中位数差值") &&
                missing.Contains("至少 3 次"),"仅按有效读数执行比较门槛，排除非有限和负用时");
            var zero=Summary(new[]{0d,0,0},new[]{0d,1,2});
            check(zero.Contains("中位数 0.00 秒") && zero.Contains("+1.00 秒"),"全零基线仍可算绝对差，不计算提升率");
            var empty=Summary(new double[0],new double[0]);
            check(!empty.Contains("手动计时"),"未计时时不导出虚构测量");
            var session=new Timing();
            check(session.TryRecord(Timing.Practice,123.45) && session.PracticeCount==1 &&
                session.Baseline.Count==0 && session.Repeat.Count==0,"练习不存用时，不进入 A、B 两组");
            string practice=Report.Compose(null,null,null,null,false,session.Baseline,session.Repeat,session.PracticeCount);
            check(practice.Contains("练习 1 次") && !practice.Contains("123.45") &&
                !practice.Contains("A 组") && !practice.Contains("B 组"),"仅练习时导出次数，不导出练习时长和虚构分组");
            session.Clear();
            for (int i=0;i<2;i++) { session.TryRecord(0,1);session.TryRecord(1,2); }
            session.TryRecord(0,1);
            session.TryRecord(Timing.Practice,123.45);
            string shortRun=Report.Compose(null,null,null,null,false,session.Baseline,session.Repeat,session.PracticeCount);
            check(!shortRun.Contains("123.45") && shortRun.Contains("练习 1 次") &&
                !shortRun.Contains("中位数差值") && shortRun.Contains("B 组 2 次"),"练习不补齐 B 组比较门槛");
            session.Clear();
            bool filled=true;
            for(int i=0;i<10;i++) filled &= session.TryRecord(0,i) && session.TryRecord(Timing.Practice,i);
            check(filled && !session.TryRecord(0,11) && !session.TryRecord(Timing.Practice,11) &&
                session.TryRecord(1,0) && session.Baseline.Count==10 && session.Repeat.Count==1 &&
                session.PracticeCount==10,"练习与正式组分别限十次，拒绝第十一次并允许改组");
            session.Clear();
            check(session.PracticeCount==0 && session.Baseline.Count==0 && session.Repeat.Count==0,
                "清空时同时重置三组记录");
            check(!session.TryRecord(-1,1) && !session.TryRecord(3,1) && !session.TryRecord(0,double.NaN) &&
                !session.TryRecord(1,double.PositiveInfinity) && !session.TryRecord(Timing.Practice,-1) &&
                session.Baseline.Count+session.Repeat.Count+session.PracticeCount==0,
                "拒绝未知组别及非有限或负时长，避免误计入其他组");
        }
    }
}
#endif
