using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace WinOpt
{
    internal sealed class Candidate
    {
        public string Name;
        public Stamp File;
        public int Days;
    }

    internal sealed class Held
    {
        public string Token, Name, Digest;
        public Stamp File;
        public DateTime At;
        public DateTime ReceiptAt;
        public DateTime Earliest { get { return (ReceiptAt > At ? ReceiptAt : At).AddDays(TempVault.GraceDays); } }
    }

    internal sealed class Preview<T>
    {
        public readonly List<T> Rows = new List<T>();
        public int Seen, Excluded;
        public bool Limited;
    }

    // This class never accepts a source/destination path from a dialog or a ticket.
    // Both locations are fixed siblings; the test constructor is absent from the release.
    internal sealed class TempVault
    {
        public const int GraceDays = 7, MaxSeen = 4096, MaxRows = 500;
        public const long MaxSize = 128L * 1024 * 1024;
        public const string VaultName = "WinOpt-Vault-v1";
        private static readonly Encoding Utf8 = new UTF8Encoding(false, true);
        private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
        public readonly string Source, Store;
        private readonly Func<DateTime> clock;
        private readonly bool userScope;

        private TempVault(string local, Func<DateTime> utcNow, bool user)
        {
            Source = Path.Combine(local, "Temp");
            Store = Path.Combine(local, VaultName);
            clock = utcNow;
            userScope = user;
        }
        public static TempVault ForUser()
        {
#if TESTING
            throw LocalFiles.Problem("测试程序禁止访问实际清理目录。");
#else
            var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.DoNotVerify);
            string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile, Environment.SpecialFolderOption.DoNotVerify);
            if (string.IsNullOrEmpty(profile) || !LocalFiles.Same(Path.Combine(profile, @"AppData\Local"), local))
                throw LocalFiles.Problem("用户目录已重定向。为保护数据，本功能仅支持标准本地配置。");
            return new TempVault(local, () => DateTime.UtcNow, true);
#endif
        }
#if TESTING
        public static TempVault ForFixtures(string local, Func<DateTime> now)
        {
            string fence = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "scratch") + "\\";
            if (!Path.GetFullPath(local).StartsWith(fence, StringComparison.OrdinalIgnoreCase) ||
                !LocalFiles.Same(Path.GetFullPath(local), local))
                throw LocalFiles.Problem("仅允许项目内的测试目录。");
            return new TempVault(local, now, false);
        }
#endif
        private void CheckScope(bool change, bool checkTemp)
        {
            LocalFiles.CheckLocalPath(Source);
            if (new DriveInfo(Source.Substring(0, 3)).DriveFormat != "NTFS")
                throw LocalFiles.Problem("只允许在本地 NTFS 卷上操作。");
            if (!userScope) return;
            if (checkTemp && !LocalFiles.Same(Path.GetTempPath().TrimEnd('\\'), Source))
                throw LocalFiles.Problem("临时目录已重定向。不会扫描或写入非标准位置。");
            if (change) RequireOrdinaryUser();
        }

        internal static void RequireOrdinaryUser()
        {
            using (var id = WindowsIdentity.GetCurrent())
                if (new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator))
                    throw LocalFiles.Problem("为降低误操作风险，请用普通权限重新运行。");
        }

        internal static bool AllowedName(string name)
        {
            if (string.IsNullOrWhiteSpace(name) || name.Length < 5 || name.Length > 120 ||
                !name.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase) ||
                name[0] == '.' || name[0] == ' ' || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                return false;
            foreach (char c in name)
                if (char.IsControl(c) || char.IsSurrogate(c) || char.GetUnicodeCategory(c) == UnicodeCategory.Format ||
                    char.GetUnicodeCategory(c) == UnicodeCategory.LineSeparator ||
                    char.GetUnicodeCategory(c) == UnicodeCategory.ParagraphSeparator)
                    return false;
            string stem = name.Split('.')[0].TrimEnd().ToUpperInvariant();
            return stem != "CON" && stem != "AUX" && stem != "NUL" && stem != "PRN" &&
                stem != "CONIN$" && stem != "CONOUT$" &&
                !(stem.Length == 4 && (stem.StartsWith("COM", StringComparison.Ordinal) ||
                  stem.StartsWith("LPT", StringComparison.Ordinal)) && "0123456789¹²³".Contains(stem[3]));
        }

        private bool Eligible(Stamp s, int days)
        {
            if (days != 14 && days != 30 && days != 60 && days != 90) return false;
            long cutoff = clock().AddDays(-days).ToFileTimeUtc();
            return s.Size >= 0 && s.Size <= MaxSize && s.Written > 0 && s.Written <= cutoff &&
                s.Created > 0 && s.Created <= cutoff;
        }

        public Preview<Candidate> Scan(int days)
        {
            CheckScope(false, true);
            var preview = new Preview<Candidate>();
            using (var pins = new LocalFiles())
            {
                pins.Pin(Source);
                foreach (string path in Directory.EnumerateFileSystemEntries(Source))
                {
                    if (preview.Seen >= MaxSeen || preview.Rows.Count >= MaxRows)
                    { preview.Limited = true; break; }
                    ++preview.Seen;
                    try
                    {
                        string name = Path.GetFileName(path);
                        if (!AllowedName(name)) { ++preview.Excluded; continue; }
                        Stamp file;
                        using (LocalFiles.ReadFile(path, false, out file, true, true))
                        {
                            if (!Eligible(file, days)) { ++preview.Excluded; continue; }
                            preview.Rows.Add(new Candidate { Name = name, File = file, Days = days });
                        }
                    }
                    catch (Exception e) when (LocalFiles.OrdinaryError(e)) { ++preview.Excluded; }
                }
            }
            preview.Rows.Sort((a,b) => b.File.Size.CompareTo(a.File.Size));
            return preview;
        }

        private static string Hash(Stream stream)
        {
            using (var sha = SHA256.Create())
                return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "");
        }
        private static string TicketKey(byte[] bytes)
        {
            using (var input = new MemoryStream(bytes)) return Hash(input).Substring(0, 32);
        }
        private static bool ValidHex(string s, int length)
        {
            return s != null && s.Length == length && s.All(c => "0123456789ABCDEF".IndexOf(c) >= 0);
        }
        private string Payload(string token) { return Path.Combine(Store, token + ".hold"); }
        private string Ticket(string token) { return Path.Combine(Store, token + ".record"); }

        // The immutable ticket is flushed before renaming. The payload name contains
        // a checksum of the ticket. This detects damage, not hostile same-user edits.
        private static byte[] Encode(Held held)
        {
            return Utf8.GetBytes(string.Join("\n", "WinOpt 1", held.Name, held.At.Ticks.ToString(Inv),
                held.File.Id, held.File.Created.ToString(Inv), held.File.Written.ToString(Inv),
                held.File.Size.ToString(Inv), held.Digest, Guid.NewGuid().ToString("N")));
        }
        private static Held Decode(string token, FileStream stream)
        {
            if (!ValidHex(token, 32) || stream.Length < 100 || stream.Length > 2048)
                throw LocalFiles.Problem("隔离记录长度或编号异常。");
            byte[] raw = new byte[(int)stream.Length];
            int pos = 0;
            while (pos < raw.Length)
            {
                int n = stream.Read(raw, pos, raw.Length - pos);
                if (n == 0) throw LocalFiles.Problem("隔离记录不完整。");
                pos += n;
            }
            if (TicketKey(raw) != token) throw LocalFiles.Problem("隔离记录校验失败。");
            string[] parts = Utf8.GetString(raw).Split('\n');
            if (parts.Length != 9 || parts[0] != "WinOpt 1" || !AllowedName(parts[1]) ||
                !ValidHex(parts[3], 24) || !ValidHex(parts[7], 64))
                throw LocalFiles.Problem("隔离记录格式无效。");
            var item = new Held
            {
                Token = token, Name = parts[1], At = new DateTime(long.Parse(parts[2], Inv), DateTimeKind.Utc),
                File = new Stamp { Id = parts[3], Created = long.Parse(parts[4], Inv),
                    Written = long.Parse(parts[5], Inv), Size = long.Parse(parts[6], Inv) },
                Digest = parts[7]
            };
            if (item.File.Size < 0 || item.File.Size > MaxSize || item.At.Year < 2000 || item.At.Year > 9900 ||
                item.File.Created <= 0 || item.File.Written <= 0 ||
                Math.Max(item.File.Created, item.File.Written) > item.At.AddDays(-14).ToFileTimeUtc())
                throw LocalFiles.Problem("隔离记录中的文件属性不符合范围。");
            return item;
        }

        // A ticket left without a payload is inert, including after failure or a crash.
        public Held Isolate(Candidate approved)
        {
            if (approved == null || approved.File == null || !AllowedName(approved.Name))
                throw LocalFiles.Problem("请重新预览并选择一个临时文件。");
            CheckScope(true, true);
            using (var pins = new LocalFiles())
            {
                pins.Pin(Source);
                Stamp now;
                using (var h = LocalFiles.ReadFile(Path.Combine(Source, approved.Name), true, out now))
                using (var source = new FileStream(h, FileAccess.Read))
                {
                    if (!approved.File.SameFile(now, true) || !Eligible(now, approved.Days))
                        throw LocalFiles.Problem("预览后文件发生变化或不再符合条件。请重新扫描。");
                    var entry = new Held { Name = approved.Name, File = now, At = clock(), Digest = Hash(source) };
                    byte[] raw = Encode(entry);
                    entry.Token = TicketKey(raw);
                    string recordPath = Ticket(entry.Token), destination = Payload(entry.Token);
                    LocalFiles.CheckLocalPath(recordPath);
                    LocalFiles.CheckLocalPath(destination);
                    pins.Pin(Store, true);
                    // CREATE_NEW never reuses a pre-existing marker. DeleteOnClose is limited
                    // to our own empty lock file, including if the process exits unexpectedly.
                    using (var acquire = new FileStream(Path.Combine(Store, "session.lock"), FileMode.CreateNew,
                        FileAccess.Write, FileShare.None, 4096, FileOptions.DeleteOnClose))
                    {
                        // Reserve two slots plus the lock. Every new pair must fit into a
                        // subsequent inventory, even if other entries are orphaned records.
                        if (Directory.EnumerateFileSystemEntries(Store).Take(2*MaxRows).Count() >= 2*MaxRows)
                            throw LocalFiles.Problem("隔离区已达到容量保护线。请先检查已有条目，原件未移动。");
                        using (var record = new FileStream(recordPath, FileMode.CreateNew, FileAccess.Write,
                            FileShare.None, 4096, FileOptions.WriteThrough))
                        {
                            record.Write(raw, 0, raw.Length);
                            record.Flush(true);
                        }
                        // Confirm restoration will be able to read the ticket *before* the move.
                        Stamp meta;
                        using (var receipt = LocalFiles.ReadFile(recordPath, true, out meta))
                        using (var input = new FileStream(receipt, FileAccess.Read))
                        {
                            Held verified = Decode(entry.Token, input);
                            if (!verified.File.SameFile(now, false) || verified.Name != entry.Name ||
                                verified.Digest != entry.Digest || verified.At != entry.At)
                                throw LocalFiles.Problem("新建记录无法核对，原件未移动。");
                            entry.ReceiptAt = DateTime.FromFileTimeUtc(meta.Created);
                            LocalFiles.Rename(h, destination);
                        }
                    }
                    return entry;
                }
            }
        }

        public Preview<Held> Inventory()
        {
            CheckScope(false, false);
            var items = new Preview<Held>();
            using (var pins = new LocalFiles())
            {
                pins.Pin(Path.GetDirectoryName(Store));
                try { pins.Pin(Store); }
                catch (IOException ex) when (LocalFiles.Missing(ex)) { return items; }
                foreach (string path in Directory.EnumerateFileSystemEntries(Store))
                {
                    if (items.Seen >= MaxSeen)
                    { items.Limited = true; break; }
                    ++items.Seen;
                    try
                    {
                        string token = Path.GetFileNameWithoutExtension(path);
                        if (!ValidHex(token, 32)) { ++items.Excluded; continue; }
                        if (LocalFiles.Same(path, Ticket(token)) && File.Exists(Payload(token))) continue;
                        if (!LocalFiles.Same(path, Payload(token))) { ++items.Excluded; continue; }
                        Stamp meta, payload;
                        using (var rec = LocalFiles.ReadFile(Ticket(token), false, out meta, false, true))
                        using (var ticket = new FileStream(rec, FileAccess.Read))
                        using (LocalFiles.ReadFile(path, false, out payload, true, true))
                        {
                            Held entry = Decode(token, ticket);
                            entry.ReceiptAt = DateTime.FromFileTimeUtc(meta.Created);
                            if (entry.ReceiptAt.Year > 9900) { ++items.Excluded; continue; }
                            if (!entry.File.SameFile(payload, false)) { ++items.Excluded; continue; }
                            items.Rows.Add(entry);
                        }
                    }
                    catch (Exception e) when (LocalFiles.OrdinaryError(e)) { ++items.Excluded; }
                }
            }
            items.Rows.Sort((a,b) => b.At.CompareTo(a.At));
            return items;
        }

        public static string Challenge(Held h) { return "删除 " + h.Token.Substring(0, 6); }
        public bool Restore(Held h) { return Complete(h, false, ""); }
        public bool Purge(Held h, string proof) { return Complete(h, true, proof); }

        // A false return is a completed action with a stale receipt. The payload
        // operation itself throws on failure and must never be silently retried.
        private bool Complete(Held approved, bool purge, string proof)
        {
            if (approved == null || approved.File == null || !ValidHex(approved.Token, 32))
                throw LocalFiles.Problem("请重新选择隔离条目。");
            CheckScope(true, !purge);
            using (var pins = new LocalFiles())
            {
                pins.Pin(Store);
                if (!purge) pins.Pin(Source);
                Stamp meta, payload;
                using (SafeFileHandle rec = LocalFiles.ReadFile(Ticket(approved.Token), true, out meta))
                using (var ticket = new FileStream(rec, FileAccess.Read))
                {
                    Held current = Decode(approved.Token, ticket);
                    if (current.Name != approved.Name || current.Digest != approved.Digest ||
                        current.At != approved.At || !current.File.SameFile(approved.File, false))
                        throw LocalFiles.Problem("隔离信息发生变化。请刷新后重试。");
                    current.ReceiptAt = DateTime.FromFileTimeUtc(meta.Created);
                    if (purge && (proof != Challenge(current) || current.ReceiptAt.Year > 9900 || clock() < current.Earliest))
                        throw LocalFiles.Problem("隔离须满 7 天，且需完整输入本条目的删除确认文字。");
                    using (SafeFileHandle h = LocalFiles.ReadFile(Payload(current.Token), true, out payload))
                    using (var file = new FileStream(h, FileAccess.Read))
                    {
                        if (!current.File.SameFile(payload, false) || Hash(file) != current.Digest)
                            throw LocalFiles.Problem("文件标识、大小、时间或内容校验不一致。已停止操作。");
                        if (purge) LocalFiles.MarkDeleted(h);
                        else LocalFiles.Rename(h, Path.Combine(Source, current.Name));
                    }
                    // Only retire the matching receipt after the payload leaves the vault.
                    try { LocalFiles.MarkDeleted(rec); return true; }
                    catch (IOException) { return false; }
                }
            }
        }
    }
}
