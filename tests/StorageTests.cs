#if TESTING
using System;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;

namespace WinOpt
{
    internal static class StorageTests
    {
        // A leap day falls inside the grace period. No test depends on the wall clock.
        private static readonly DateTime Start = new DateTime(2024, 2, 27, 16, 0, 0, DateTimeKind.Utc);

        private sealed class Sample
        {
            public readonly TempVault Vault;
            public readonly string Home;
            public DateTime Now = Start;

            public Sample(string root, string name)
            {
                Home = Path.Combine(root, name);
                Vault = TempVault.ForFixtures(Home, () => Now);
                if (Directory.Exists(Home) || File.Exists(Home)) throw new IOException("测试目录必须为新目录。");
                using (var pins = new LocalFiles())
                {
                    pins.Pin(Home, true);
                    pins.Pin(Vault.Source, true);
                }
            }

            public string Source(string name) { return Path.Combine(Vault.Source, name); }
            public string Record(Held h) { return Path.Combine(Vault.Store, h.Token + ".record"); }
            public string Payload(Held h) { return Path.Combine(Vault.Store, h.Token + ".hold"); }
            public Candidate Find(string name) { return Vault.Scan(14).Rows.Single(x => x.Name == name); }

            public string Add(string name, string content = "test", int days = 30)
            {
                string path = Source(name);
                File.WriteAllText(path, content);
                File.SetCreationTimeUtc(path, Now.AddDays(-days));
                File.SetLastWriteTimeUtc(path, Now.AddDays(-days));
                return path;
            }

            public Held Hold(string name)
            {
                Held held = Vault.Isolate(Find(name));
                File.SetCreationTimeUtc(Record(held), held.At);
                return Vault.Inventory().Rows.Single(entry => entry.Token == held.Token);
            }
        }

        private static bool Refused(Action action)
        {
            try { action(); return false; }
            catch (IOException) { return true; }
        }

        private static Stamp Inspect(string path)
        {
            Stamp file;
            using (LocalFiles.ReadFile(path, false, out file, true)) return file;
        }

        public static void Run(Action<bool, string> check, string root)
        {
            string scratch = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "scratch");
            string full = Path.GetFullPath(root).TrimEnd('\\');
            Guid id;
            if (!LocalFiles.Same(root.TrimEnd('\\'), full) || !LocalFiles.Same(Path.GetDirectoryName(full), scratch)
                || !Guid.TryParse(Path.GetFileName(full), out id))
                throw new IOException("存储测试仅限本轮 scratch 下的 GUID 目录。");
            using (var pins = new LocalFiles())
            {
                pins.Pin(full);
                NamesAndPaths(check, full);
                PreviewAndLimits(check, new Sample(full, "ages"));
                StaleSelections(check, new Sample(full, "stale"));
                RoundTrip(check, new Sample(full, "restore"));
                Expiry(check, new Sample(full, "expiry"));
                Damage(check, new Sample(full, "damage"));
                LinksAndStreams(check, new Sample(full, "links"));
                Reparse(check, new Sample(full, "redirect"));
            }
        }

        private static void NamesAndPaths(Action<bool, string> check, string root)
        {
            check(Refused(() => TempVault.ForUser()), "测试构建禁用真实用户入口");
            string indirect = Path.Combine(root, "a", "..", "b");
            check(Refused(() => TempVault.ForFixtures(indirect, () => Start)) &&
                Refused(() => LocalFiles.CheckLocalPath(indirect)), "拒绝非规范测试目录和路径回退");
            check(Refused(() => LocalFiles.CheckLocalPath(root + ":stream")) &&
                Refused(() => LocalFiles.CheckLocalPath(@"\\?\" + root)), "拒绝数据流和设备路径");
            string[] denied = { null, "", ".tmp", "a.tmp.", "a.tmp ", "a.tmp.txt", " .tmp", ".a.tmp",
                @"..\x.tmp", "a/x.tmp", "a:b.tmp", "a\tb.tmp", "a\u202Eb.tmp", "a\u2028b.tmp",
                "a\u2029b.tmp", "a\uD800b.tmp", "NUL.tmp", "con .tmp", "AUX.x.tmp", "PRN.tmp",
                "CONOUT$.tmp", "CONIN$.tmp", "lPt0.tmp", "com9.tmp", "COM¹.tmp", "LPT².tmp",
                new string('a', 117) + ".tmp" };
            check(denied.All(n => !TempVault.AllowedName(n)), "拒绝路径、伪装扩展名、控制符和保留设备名");
            check(TempVault.AllowedName("a.tmp") && TempVault.AllowedName("测试 项.TmP") &&
                TempVault.AllowedName(new string('a', 116) + ".tmp"), "允许普通中文名及 120 字符边界");
        }

        private static void PreviewAndLimits(Action<bool, string> check, Sample s)
        {
            var v = s.Vault;
            int[] ages = { 14, 30, 60, 90 };
            for (int i = 0; i < ages.Length; i++)
                s.Add(ages[i] + ".tmp", new string('x', i + 1), ages[i]);
            string empty = s.Add("空.TMP", "", 90);
            DateTime recent = s.Now.AddDays(-14).AddTicks(1);
            File.SetCreationTimeUtc(s.Add("created.tmp"), recent);
            File.SetLastWriteTimeUtc(s.Add("written.tmp"), recent);
            s.Add("future.tmp", "x", -1);
            s.Add(".dot.tmp");
            File.SetAttributes(s.Add("hidden.tmp"), FileAttributes.Hidden);
            Directory.CreateDirectory(s.Source("dir.tmp"));
            s.Add(@"dir.tmp\child.tmp");

            Stamp before = Inspect(empty);
            string[] entries = Directory.GetFileSystemEntries(v.Source);
            var preview = v.Scan(14);
            check(preview.Rows.Select(x => x.Name).SequenceEqual(new[] {
                "90.tmp", "60.tmp", "30.tmp", "14.tmp", "空.TMP" }), "预览按大小降序，仅收录本层合格文件");
            check(!preview.Limited && preview.Seen == entries.Length && preview.Excluded == entries.Length - 5,
                "预览统计包含目录、隐藏文件、过新及未来时间文件");
            for (int i = 0; i < ages.Length; i++)
            {
                int days = ages[i];
                var rows = v.Scan(days).Rows;
                check(rows.Count == ages.Length - i + 1 && rows.All(x => x.Days == days) &&
                    rows.Any(x => x.Name == days + ".tmp"), days + " 天边界含等号");
            }
            check(new[] { int.MinValue, 0, 13, 15, 91, int.MaxValue }.All(d => v.Scan(d).Rows.Count == 0),
                "拒绝非白名单天数");
            check(v.Inventory().Rows.Count == 0 && !Directory.Exists(v.Store) &&
                before.SameFile(Inspect(empty), true) && entries.OrderBy(x => x).SequenceEqual(
                    Directory.GetFileSystemEntries(v.Source).OrderBy(x => x)), "反复预览未建隔离区或改变样本");

            Candidate edge = s.Find("14.tmp");
            s.Now = Start.AddTicks(-1);
            check(Refused(() => v.Isolate(edge)) && File.Exists(s.Source(edge.Name)), "时钟回退后重新核对年龄");
            s.Now = Start.AddTicks(1);
            check(v.Scan(14).Rows.Count == 7, "创建与写入时间均须到达阈值，精度为 100 纳秒");
            s.Now = Start;

            // Test the production predicate without allocating a 128 MiB fixture.
            var method = typeof(TempVault).GetMethod("Eligible", BindingFlags.Instance | BindingFlags.NonPublic);
            var eligible = (Func<Stamp, int, bool>)Delegate.CreateDelegate(typeof(Func<Stamp, int, bool>), v, method);
            Stamp fake = Inspect(empty);
            fake.Size = -1;
            check(!eligible(fake, 14), "负大小不合格");
            fake.Size = 128L * 1024 * 1024;
            check(eligible(fake, 14), "允许恰好 128 MiB");
            fake.Size++;
            check(!eligible(fake, 14), "拒绝超过 128 MiB 一字节");
            Held h = s.Hold("空.TMP");
            v.Restore(h);
            check(before.SameFile(Inspect(empty), false) && new FileInfo(empty).Length == 0,
                "空文件可隔离并按原标识恢复");
        }

        private static void StaleSelections(Action<bool, string> check, Sample s)
        {
            var v = s.Vault;
            string path = s.Add("a.tmp");
            Candidate old = s.Find("a.tmp");
            string guard = Path.Combine(s.Home, "guard.tmp");
            File.Move(s.Add("guard.tmp"), guard);
            var forged = new Candidate { Name = @"..\guard.tmp", File = Inspect(guard), Days = 14 };
            check(Refused(() => v.Isolate(forged)) && File.ReadAllText(guard) == "test",
                "即使属性匹配也拒绝越过来源目录");
            check(Refused(() => v.Isolate(null)) && Refused(() => v.Isolate(new Candidate())) &&
                Refused(() => v.Isolate(new Candidate { Name = old.Name, File = old.File, Days = 1 })),
                "无效选择和伪造扫描期限不能隔离");
            using (File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                check(Refused(() => v.Isolate(old)), "独占中的文件不能隔离");
            old.File.Changed++;
            check(Refused(() => v.Isolate(old)), "预览的变更时间必须匹配");
            old = s.Find("a.tmp");
            File.Move(path, Path.Combine(s.Home, "original.tmp"));
            s.Add("a.tmp");
            Candidate fresh = s.Find("a.tmp");
            check(fresh.File.Id != old.File.Id && fresh.File.Size == old.File.Size &&
                fresh.File.Created == old.File.Created && fresh.File.Written == old.File.Written &&
                Refused(() => v.Isolate(old)) && !Directory.Exists(v.Store), "同名同大小同时间替换后拒绝旧选择");
            v.Restore(v.Isolate(fresh));
            check(fresh.File.SameFile(Inspect(path), false), "刷新后可操作新文件");
        }

        private static void RoundTrip(Action<bool, string> check, Sample s)
        {
            var v = s.Vault;
            string original = s.Add("测试 项.TmP", "original");
            string other = s.Add("other.tmp", "other");
            Stamp before = Inspect(original);
            Held h = s.Hold("测试 项.TmP");
            string record = s.Record(h), payload = s.Payload(h);
            check(!File.Exists(original) && File.ReadAllText(payload) == "original" &&
                File.ReadAllText(other) == "other" && File.Exists(record), "单项隔离保留相邻文件及隔离记录");
            using (File.Open(record, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                check(v.Inventory().Rows.Count == 0 && Refused(() => v.Restore(h)), "记录被占用时不恢复");
            using (File.Open(payload, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                check(Refused(() => v.Restore(h)), "隔离文件被占用时不恢复");
            Held refreshed = v.Inventory().Rows.Single();
            check(refreshed.Token == h.Token && refreshed.Name == h.Name && refreshed.At == Start &&
                refreshed.Digest == h.Digest && refreshed.File.SameFile(before, false), "刷新隔离区后记录完整");
            s.Add(h.Name, "replacement");
            check(Refused(() => v.Restore(refreshed)) && File.ReadAllText(original) == "replacement" &&
                File.ReadAllText(payload) == "original" && File.Exists(record), "恢复冲突保留双方原件");
            File.Move(original, Path.Combine(s.Home, "replacement.tmp"));
            v.Restore(refreshed);
            check(File.ReadAllText(original) == "original" && before.SameFile(Inspect(original), false) &&
                !File.Exists(record) && !File.Exists(payload) && v.Inventory().Seen == 0 &&
                Refused(() => v.Restore(h)), "恢复保留内容、时间及标识，旧操作不能重放");
        }

        private static void Expiry(Action<bool, string> check, Sample s)
        {
            var v = s.Vault;
            s.Add("first.tmp", "first");
            s.Add("second.tmp", "second");
            Held first = s.Hold("first.tmp");
            s.Now = Start.AddMinutes(1);
            Held second = s.Hold("second.tmp");
            check(v.Inventory().Rows.Select(x => x.Token).SequenceEqual(new[] { second.Token, first.Token }),
                "隔离列表按时间降序");
            string proof = TempVault.Challenge(first);
            DateTime boundary = new DateTime(2024, 3, 5, 16, 0, 0, DateTimeKind.Utc);
            check(first.Earliest == boundary && proof == "删除 " + first.Token.Substring(0, 6),
                "跨闰日满七天，确认文字绑定条目");
            File.SetCreationTimeUtc(s.Record(first), Start.AddDays(-1));
            s.Now = boundary.AddTicks(-1);
            check(Refused(() => v.Purge(first, proof)), "记录较旧也须等隔离满七天");
            s.Now = boundary;
            File.SetCreationTimeUtc(s.Record(first), Start.AddTicks(1));
            check(v.Inventory().Rows.Single(x => x.Token == first.Token).Earliest == boundary.AddTicks(1),
                "界面清单按较晚的记录创建时间计算保护期");
            check(Refused(() => v.Purge(first, proof)), "隔离已满七天仍须核对记录创建时间");
            File.SetCreationTimeUtc(s.Record(first), Start);
            string wrong = proof.Substring(0, proof.Length - 1) + (proof.EndsWith("0") ? "1" : "0");
            foreach (string bad in new[] { null, "", wrong, proof + " ", " " + proof, first.Token })
                check(Refused(() => v.Purge(first, bad)), "确认文字须完整且精确匹配");
            check(File.ReadAllText(s.Payload(first)) == "first" && File.Exists(s.Record(first)),
                "未通过删除确认时保留原件与记录");
            v.Purge(first, proof);
            check(!File.Exists(s.Record(first)) && !File.Exists(s.Payload(first)) && !File.Exists(s.Source(first.Name))
                && Refused(() => v.Purge(first, proof)) && v.Inventory().Rows.Single().Token == second.Token &&
                File.ReadAllText(s.Payload(second)) == "second", "恰满七天只删除选中条目，拒绝重复删除");
            v.Restore(second);
            check(File.ReadAllText(s.Source(second.Name)) == "second", "其余条目仍可恢复");
        }

        private static void Damage(Action<bool, string> check, Sample s)
        {
            var v = s.Vault;
            s.Add("item.tmp");
            Held h = s.Hold("item.tmp");
            s.Now = h.Earliest;
            string proof = TempVault.Challenge(h);
            string record = s.Record(h), payload = s.Payload(h);
            string stash = Path.Combine(s.Home, "saved.tmp");
            foreach (Action<Held> alter in new Action<Held>[] {
                x => x.Token = @"..\saved", x => x.Name = "other.tmp", x => x.At = x.At.AddTicks(-1),
                x => x.File.Id = "invalid", x => x.File.Size++, x => x.Digest = "invalid" })
            {
                Held fake = v.Inventory().Rows.Single();
                alter(fake);
                check(Refused(() => v.Restore(fake)) && Refused(() => v.Purge(fake, proof)),
                    "伪造的条目标识、属性、日期或摘要不能用于恢复和删除");
            }
            foreach (string part in new[] { record, payload })
            {
                File.Move(part, stash);
                var orphan = v.Inventory();
                check(orphan.Seen == 1 && orphan.Excluded == 1 && orphan.Rows.Count == 0 &&
                    Refused(() => v.Restore(h)) && Refused(() => v.Purge(h, proof)), "缺少记录或原件时拒绝操作");
                File.Move(stash, part);
            }
            byte[] valid = File.ReadAllBytes(record);
            byte[] damaged = (byte[])valid.Clone();
            damaged[damaged.Length - 1] ^= 1;
            foreach (byte[] bad in new[] { new byte[0], damaged, new byte[2049] })
            {
                File.WriteAllBytes(record, bad);
                File.SetCreationTimeUtc(record, h.At);
                var inventory = v.Inventory();
                check(inventory.Rows.Count == 0 && inventory.Excluded > 0 && Refused(() => v.Restore(h)) &&
                    Refused(() => v.Purge(h, proof)) && File.ReadAllText(payload) == "test",
                    "记录被截断、改动或超长时原件仍在");
            }
            File.WriteAllBytes(record, valid);
            File.SetCreationTimeUtc(record, h.At);
            File.Move(payload, stash);
            File.Copy(stash, payload);
            SetTimes(payload, h.File);
            check(Inspect(payload).Id != h.File.Id && v.Inventory().Rows.Count == 0 &&
                Refused(() => v.Restore(h)) && Refused(() => v.Purge(h, proof)), "隔离文件被同内容副本替换时拒绝操作");
            File.Move(payload, Path.Combine(s.Home, "copy.tmp"));
            File.Move(stash, payload);
            File.WriteAllText(payload, "EDIT");
            SetTimes(payload, h.File);
            check(h.File.SameFile(Inspect(payload), false) && Refused(() => v.Restore(h)) &&
                Refused(() => v.Purge(h, proof)) && File.ReadAllText(payload) == "EDIT" && File.Exists(record) &&
                !File.Exists(s.Source(h.Name)), "同标识、同大小和时间的内容篡改由摘要拦截");
        }

        private static void SetTimes(string path, Stamp file)
        {
            File.SetCreationTimeUtc(path, DateTime.FromFileTimeUtc(file.Created));
            File.SetLastWriteTimeUtc(path, DateTime.FromFileTimeUtc(file.Written));
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
        private static extern bool CreateHardLinkW(string link, string existing, IntPtr security);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
        private static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr security,
            uint creation, uint flags, IntPtr template);

        private static void LinksAndStreams(Action<bool, string> check, Sample s)
        {
            var v = s.Vault;
            string path = s.Add("item.tmp");
            string alias = Path.Combine(s.Home, "alias.tmp");
            Candidate item = s.Find("item.tmp");
            if (!CreateHardLinkW(alias, path, IntPtr.Zero)) throw new Win32Exception(Marshal.GetLastWin32Error());
            try
            {
                check(v.Scan(14).Rows.Count == 0 && Refused(() => v.Isolate(item)) &&
                    File.ReadAllText(alias) == "test" && File.Exists(path), "预览后增加硬链接会阻止扫描和隔离");
            }
            finally { File.Delete(alias); }
            Held h = s.Hold("item.tmp");
            s.Now = h.Earliest;
            foreach (string target in new[] { s.Record(h), s.Payload(h) })
            {
                if (!CreateHardLinkW(alias, target, IntPtr.Zero)) throw new Win32Exception(Marshal.GetLastWin32Error());
                try
                {
                    check(v.Inventory().Rows.Count == 0 && Refused(() => v.Restore(h)) &&
                        Refused(() => v.Purge(h, TempVault.Challenge(h))) && File.Exists(target),
                        "隔离记录或原件存在多个硬链接时拒绝操作");
                }
                finally { File.Delete(alias); }
            }
            v.Restore(h);
            // Add one byte to a named NTFS stream on this sample only.
            using (var handle = CreateFileW(path + ":sample", 0x40000000, 0, IntPtr.Zero, 1, 0, IntPtr.Zero))
            {
                if (handle.IsInvalid) throw new Win32Exception(Marshal.GetLastWin32Error());
                using (var stream = new FileStream(handle, FileAccess.Write)) stream.WriteByte(1);
            }
            SetTimes(path, item.File);
            item.File = Inspect(path);
            check(v.Scan(14).Rows.Count == 0, "预览已排除含命名数据流的临时文件");
            check(Refused(() => v.Isolate(item)) && File.ReadAllText(path) == "test" && v.Inventory().Seen == 0,
                "附带命名数据流的文件不能隔离");
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.U1)]
        private static extern bool CreateSymbolicLinkW(string link, string target, uint flags);

        private static bool TryLink(string link, string target, bool directory)
        {
            // SYMBOLIC_LINK_FLAG_ALLOW_UNPRIVILEGED_CREATE. Never request elevation or change policies.
            if (CreateSymbolicLinkW(link, target, directory ? 3u : 2u)) return true;
            int error = Marshal.GetLastWin32Error();
            if (error != 5 && error != 50 && error != 87 && error != 1314) throw new Win32Exception(error);
            Console.WriteLine("[SKIP] 当前普通权限无法创建测试符号链接，Windows " + error);
            return false;
        }

        private static void Reparse(Action<bool, string> check, Sample s)
        {
            using (var identity = WindowsIdentity.GetCurrent())
                if (new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator))
                {
                    Console.WriteLine("[SKIP] 重解析点用例仅在普通权限下执行。");
                    return;
                }
            var v = s.Vault;
            string path = s.Add("real.tmp");
            Candidate original = s.Find("real.tmp");
            string link = s.Source("link.tmp");
            if (!TryLink(link, path, false)) return;
            try
            {
                var fake = new Candidate { Name = "link.tmp", File = original.File, Days = 14 };
                check(v.Scan(14).Rows.Single().Name == original.Name && Refused(() => v.Isolate(fake)) &&
                    File.ReadAllText(path) == "test", "跳过指向测试树内文件的符号链接");
            }
            finally { File.Delete(link); }
            string target = Directory.CreateDirectory(Path.Combine(s.Home, "target")).FullName;
            if (!TryLink(v.Store, target, true)) return;
            try
            {
                check(Refused(() => v.Inventory()) && Refused(() => v.Isolate(original)) &&
                    Directory.GetFileSystemEntries(target).Length == 0 && File.Exists(path),
                    "拒绝重定向后的隔离目录，目标保持空白");
            }
            finally { Directory.Delete(v.Store, false); }
            string moved = Path.Combine(s.Home, "moved");
            Directory.Move(v.Source, moved);
            if (!TryLink(v.Source, moved, true)) return;
            try
            {
                check(Refused(() => v.Scan(14)) && Refused(() => v.Isolate(original)) &&
                    File.ReadAllText(Path.Combine(moved, original.Name)) == "test", "拒绝重定向后的来源目录");
            }
            finally { Directory.Delete(v.Source, false); }
        }
    }
}
#endif
