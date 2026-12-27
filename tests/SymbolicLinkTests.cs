#if TESTING
using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace WinOpt
{
    internal static partial class StorageTests
    {
        [DllImport("kernel32.dll", CharSet=CharSet.Unicode, ExactSpelling=true, SetLastError=true)]
        [return: MarshalAs(UnmanagedType.U1)]
        private static extern bool CreateSymbolicLinkW(string link, string target, uint flags);
        [DllImport("kernel32.dll", EntryPoint="DeviceIoControl", ExactSpelling=true, SetLastError=true)]
        private static extern bool GetReparsePoint(SafeFileHandle file, uint code, IntPtr input, int length,
            [Out] byte[] output, int capacity, out int used, IntPtr overlapped);

        private sealed class LinkCase
        {
            public readonly string Name, Link, Target;
            public readonly bool DirectoryLink;
            public readonly Func<bool> Verify;
            public LinkCase(string name, string link, string target, bool directory, Func<bool> verify)
            {
                Name=name; Link=link; Target=target; DirectoryLink=directory; Verify=verify;
            }

            // Open the link itself. A junction, hard link, relative or redirected target
            // cannot be used as evidence of a successful native symbolic link test.
            public bool Matches()
            {
                using(var h=CreateFileW(Link,0x80,7,IntPtr.Zero,3,0x02200000,IntPtr.Zero))
                {
                    if(h.IsInvalid) return false;
                    var data=new byte[16384];
                    int used;
                    if(!GetReparsePoint(h,0x900A8,IntPtr.Zero,0,data,data.Length,out used,IntPtr.Zero) ||
                        used<20 || BitConverter.ToUInt32(data,0)!=0xA000000C ||
                        BitConverter.ToUInt32(data,16)!=0) return false;
                    int offset=20+BitConverter.ToUInt16(data,8), bytes=BitConverter.ToUInt16(data,10);
                    if((offset|bytes)%2!=0 || offset+bytes>used ||
                        !LocalFiles.Same(Encoding.Unicode.GetString(data,offset,bytes),@"\??\"+Target)) return false;
                    var attr=File.GetAttributes(Link);
                    return (attr&FileAttributes.ReparsePoint)!=0 && ((attr&FileAttributes.Directory)!=0)==DirectoryLink;
                }
            }

            public void Run(Action<bool,string> check, bool manual)
            {
                if(!manual && !CreateSymbolicLinkW(Link,Target,DirectoryLink?3u:2u))
                {
                    int code=Marshal.GetLastWin32Error();
                    if(code!=5 && code!=50 && code!=87 && code!=1314) throw new Win32Exception(code);
                    TestRunner.Skip("符号链接 "+Name+" 创建受限，Windows "+code);
                    return;
                }
                if(!Matches()) { check(false,Name+" 链接缺失或重解析标记、类型、目标不符");return; }
                Console.WriteLine("LINK "+Name+" tag=0xA000000C kind="+(DirectoryLink?"directory":"file")+" target=verified");
                try { check(Verify() && Matches(),Name); }
                finally
                {
                    if(!Matches()) throw new IOException("链接在核验期间被改变。");
                    if(DirectoryLink) Directory.Delete(Link,false);
                    else File.Delete(Link);
                }
            }
        }

        // A random directory owned by this runner only. No paths are accepted
        // from the user. The manual mode never elevates this or another process.
        internal static void SymbolicLinks(Action<bool,string> check,string root,bool manual)
        {
            TempVault.RequireOrdinaryUser();
            Guid id;
            if(!LocalFiles.Same(Path.GetDirectoryName(root),Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"scratch"))
                || !Guid.TryParseExact(Path.GetFileName(root),"N",out id)) throw new IOException("测试根目录不正确。");
            using(var pins=new LocalFiles())
            {
                pins.Pin(root);
                var file=new Sample(root,"link-file");
                var store=new Sample(root,"link-store");
                var source=new Sample(root,"link-source");
                string real=file.Add("real.tmp"), link=file.Source("link.tmp");
                string safe=store.Add("real.tmp");
                string target=Path.Combine(store.Home,"target"), moved=Path.Combine(source.Home,"moved");
                source.Add("real.tmp");
                var original=file.Find("real.tmp");
                var selected=store.Find("real.tmp");
                var before=source.Find("real.tmp");
                var fake=new Candidate { Name="link.tmp",File=original.File,Days=14 };
                Directory.Move(source.Vault.Source,moved);
                pins.Pin(file.Vault.Source);
                pins.Pin(store.Vault.Source);
                pins.Pin(target,true);
                pins.Pin(moved);
                string movedFile=Path.Combine(moved,"real.tmp");
                var cases=new[]{
                    new LinkCase("跳过指向测试树内文件的符号链接",link,real,false,()=>{
                        var rows=file.Vault.Scan(14);
                        return rows.Seen==2 && rows.Excluded==1 && rows.Rows.Single().Name==original.Name &&
                            Refused(()=>file.Vault.Isolate(fake)) && !Directory.Exists(file.Vault.Store) &&
                            File.ReadAllText(real)=="test" && original.File.SameFile(Inspect(real),true);
                    }),
                    new LinkCase("拒绝重定向后的隔离目录，目标保持空白",store.Vault.Store,target,true,()=>
                        Refused(()=>store.Vault.Inventory()) && Refused(()=>store.Vault.Isolate(selected)) &&
                        Directory.GetFileSystemEntries(target).Length==0 && File.ReadAllText(safe)=="test" &&
                        selected.File.SameFile(Inspect(safe),true)),
                    new LinkCase("拒绝重定向后的来源目录",source.Vault.Source,moved,true,()=>
                        Refused(()=>source.Vault.Scan(14)) && Refused(()=>source.Vault.Isolate(before)) &&
                        File.ReadAllText(movedFile)=="test" && before.File.SameFile(Inspect(movedFile),true) &&
                        !Directory.Exists(source.Vault.Store))
                };
                if(manual)
                {
                    // No shell parsing of user-controlled paths. A second terminal can
                    // prepare the three links only while this process pins the parents.
                    if(!System.Text.RegularExpressions.Regex.IsMatch(root,@"\A[A-Za-z]:\\[a-zA-Z0-9_ .\\\-\u4e00-\u9fff]+\z"))
                        throw new IOException("此路径不适用于手动建链，请使用简单的本地测试路径。");
                    Console.WriteLine("LINK_ROOT "+root);
                    foreach(var c in cases)
                        Console.WriteLine("mklink "+(c.DirectoryLink?"/D ":"")+"\""+c.Link+"\" \""+c.Target+"\"");
                    Console.WriteLine("等待手动准备 3 个链接，最长 180 秒。不要以管理员身份运行程序或测试。");
                    Console.Out.Flush();
                    var timer=Stopwatch.StartNew();
                    while(timer.Elapsed.TotalSeconds<180 && !cases.All(c=>c.Matches())) Thread.Sleep(200);
                }
                foreach(var item in cases) item.Run(check,manual);
            }
        }
    }
}
#endif
