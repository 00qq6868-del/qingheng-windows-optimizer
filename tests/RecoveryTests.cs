#if TESTING
using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;

namespace WinOpt
{
    internal sealed partial class Shell
    {
        internal static string IssueForTest(Exception ex) { return Reason(ex); }
    }

    internal static partial class TestRunner
    {
        // Child role is confined to a GUID under this runner's own tests\scratch.
        // No path, process ID, arbitrary command, or real user location is accepted.
        private static int FixturePeer(string mode,string root)
        {
            try
            {
                TempVault.RequireOrdinaryUser();
                if(!Console.IsInputRedirected || !Console.IsOutputRedirected ||
                    !LocalFiles.Same(Environment.GetEnvironmentVariable("TEMP"),root) ||
                    !LocalFiles.Same(Environment.GetEnvironmentVariable("TMP"),root)) return 2;
                using(var dirs=new LocalFiles())
                {
                    dirs.Pin(root);
                    if(mode=="--peer-hold")
                    {
                        var sample=TempVault.ForFixtures(Path.Combine(root,"peer"),()=>DateTime.UtcNow);
                        dirs.Pin(sample.Source);
                        Stamp stamp;
                        using(LocalFiles.ReadFile(Path.Combine(sample.Source,"selected.tmp"),false,out stamp,false,true))
                        {
                            Console.WriteLine("HOLD");
                            Console.Out.Flush();
                            var release=Console.In.ReadLineAsync();
                            return release.Wait(10000) && release.Result=="release" ? 0 : 2;
                        }
                    }
                    if(mode=="--peer-write")
                    {
                        string home=Path.Combine(root,"restart");
                        if(Directory.Exists(home) || File.Exists(home)) return 2;
                        dirs.Pin(home,true);
                        var v=TempVault.ForFixtures(home,()=>DateTime.UtcNow.AddDays(45));
                        dirs.Pin(v.Source,true);
                        string path=Path.Combine(v.Source,"restart.tmp");
                        using(var f=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                        using(var w=new StreamWriter(f,new UTF8Encoding(false))) w.Write("restart-sample");
                        var h=v.Isolate(v.Scan(30).Rows.Single());
                        return h.Name=="restart.tmp" && !File.Exists(path) ? 0 : 1;
                    }
                    if(mode=="--peer-orphan")
                    {
                        var v=TempVault.ForFixtures(Path.Combine(root,"restart"),()=>DateTime.UtcNow);
                        var listing=v.Inventory();
                        return listing.Rows.Count==0 && listing.Seen==1 && listing.Excluded==1 ? 0 : 1;
                    }
                }
            }
            catch(Exception ex) { Console.WriteLine("PEER "+ex.GetType().Name); return 1; }
            return 2;
        }

        private static Process StartPeer(string mode)
        {
            var info=new ProcessStartInfo {
                FileName=typeof(TestRunner).Assembly.Location,
                Arguments="--peer-"+mode+" "+Path.GetFileName(Root),
                WorkingDirectory=Root, UseShellExecute=false, CreateNoWindow=true,
                RedirectStandardInput=true, RedirectStandardOutput=true, StandardOutputEncoding=Encoding.UTF8
            };
            return Process.Start(info);
        }

        private static void TestPeer()
        {
            var now=DateTime.UtcNow.AddDays(45);
            var v=TempVault.ForFixtures(Path.Combine(Root,"peer"),()=>now);
            Directory.CreateDirectory(v.Source);
            string path=Path.Combine(v.Source,"selected.tmp");
            string neighbor=Path.Combine(v.Source,"other.tmp");
            File.WriteAllText(path,"original");
            File.WriteAllText(neighbor,"neighbor");
            var approved=v.Scan(30).Rows.Single(x=>x.Name=="selected.tmp");
            using(var child=StartPeer("hold"))
            {
                try
                {
                    var ready=child.StandardOutput.ReadLineAsync();
                    if(!ready.Wait(5000) || ready.Result!="HOLD") throw new IOException("测试读句柄未能按时就绪。");
                    IOException problem=null;
                    try { v.Isolate(approved); }
                    catch(IOException e) { problem=e; }
                    var native=problem==null?null:problem.InnerException as Win32Exception;
                    Check(native!=null && native.NativeErrorCode==32 && !Directory.Exists(v.Store) &&
                        File.ReadAllText(path)=="original" && File.ReadAllText(neighbor)=="neighbor",
                        "自建进程持有读句柄时真实共享冲突为 32，未创建隔离区或移动任何样本");
                    string message=problem==null?"":Shell.IssueForTest(problem);
                    Check(message.Contains("共享冲突") && message.Contains("无法确定") && message.Contains("重新") &&
                        !message.Contains(path) && !message.Contains("强制结束"),
                        "占用提示不推断进程归属，提供正常关闭和重新读取建议，不泄露路径");
                    Check(!child.HasExited,"检测冲突后保持持有句柄的测试进程运行");
                }
                finally
                {
                    if(!child.HasExited) child.StandardInput.WriteLine("release");
                    Check(child.WaitForExit(12000) && child.ExitCode==0,"测试进程自行释放句柄并正常退出");
                }
            }
            string denied=Shell.IssueForTest(new IOException("拒绝",new Win32Exception(5)));
            Check(!denied.Contains("共享冲突") && !denied.Contains("占用"),"拒绝访问不冒充文件被占用");
            string locked=Shell.IssueForTest(new IOException("private-path",new Win32Exception(33)));
            Check(locked.Contains("锁定") && locked.Contains("无法确定") && !locked.Contains("private-path"),
                "范围锁错误与共享冲突分开说明，屏蔽原始消息");
            var item=v.Isolate(v.Scan(30).Rows.Single(x=>x.Name=="selected.tmp"));
            Check(v.Restore(item) && File.ReadAllText(path)=="original" && File.ReadAllText(neighbor)=="neighbor",
                "释放后重新读取并恢复同一测试样本，邻项未变");

            using(var child=StartPeer("write"))
                Check(child.WaitForExit(8000) && child.ExitCode==0,"独立进程创建全新隔离对后正常退出");
            var fresh=TempVault.ForFixtures(Path.Combine(Root,"restart"),()=>now);
            var listing=fresh.Inventory();
            var entry=listing.Rows.Single();
            string original=Path.Combine(fresh.Source,"restart.tmp");
            string receipt=Path.Combine(fresh.Store,entry.Token+".record");
            string payload=Path.Combine(fresh.Store,entry.Token+".hold");
            string side=Path.Combine(Root,"offline.fixture");
            Check(entry.Name=="restart.tmp" && listing.Seen==2 && !File.Exists(original) &&
                File.ReadAllText(payload)=="restart-sample" && File.Exists(receipt),
                "写入进程退出后，另一进程仅凭磁盘记录识别完整隔离对");
            File.Move(payload,side);
            using(var child=StartPeer("orphan"))
                Check(child.WaitForExit(8000) && child.ExitCode==0 && File.Exists(receipt) && !File.Exists(original) &&
                    File.ReadAllText(side)=="restart-sample","模拟只剩记录，新进程拒绝孤立项，不重放移动");
            File.Move(side,payload);
            File.WriteAllText(original,"conflict");
            Check(Blocked(()=>fresh.Restore(entry)) && File.ReadAllText(original)=="conflict" &&
                File.ReadAllText(payload)=="restart-sample" && File.Exists(receipt),"跨进程恢复遇到同名文件仍保留双方");
            File.Move(original,Path.Combine(Root,"conflict.fixture"));
            var reopened=TempVault.ForFixtures(Path.Combine(Root,"restart"),()=>now);
            Check(reopened.Restore(reopened.Inventory().Rows.Single()) && File.ReadAllText(original)=="restart-sample" &&
                reopened.Inventory().Seen==0 && File.ReadAllText(Path.Combine(Root,"conflict.fixture"))=="conflict",
                "冲突解除后复核、恢复、清除对应记录并保留同名样本");
        }
    }
}
#endif
