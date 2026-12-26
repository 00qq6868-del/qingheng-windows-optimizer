using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace WinOpt
{
    // Each opened component is kept open without FILE_SHARE_DELETE until the operation
    // completes. No following symlinks, junctions, alternate streams or remote names.
    internal sealed class LocalFiles : IDisposable
    {
        private readonly List<SafeFileHandle> directories = new List<SafeFileHandle>();
        private const uint ReadAttributes = 0x80, ReadData = 0x80000000, Delete = 0x10000;
        private const uint OpenLink = 0x00200000, BackupSemantics = 0x02000000;
        private const uint Archive = 0x20, Normal = 0x80, Temporary = 0x100, NoIndex = 0x2000;
        private const uint ForbiddenDir = 0x400 | 0x1000 | 0x40000 | 0x400000;
        private const uint AllowedFile = Normal | Archive | Temporary | NoIndex;

        [StructLayout(LayoutKind.Sequential)]
        private struct Info
        {
            public uint Attributes, CreatedLow, CreatedHigh, AccessLow, AccessHigh,
                WriteLow, WriteHigh, Volume, SizeHigh, SizeLow, Links, IndexHigh, IndexLow;
        }
        [StructLayout(LayoutKind.Sequential)]
        private struct Basic
        {
            public long Created, Access, Write, Change;
            public uint Attributes;
        }
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr security,
            uint creation, uint flags, IntPtr template);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetFileInformationByHandle(SafeFileHandle file, out Info info);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetFileInformationByHandleEx(SafeFileHandle file, int kind, out Basic info, int length);
        [DllImport("kernel32.dll", SetLastError = true, EntryPoint = "GetFileInformationByHandleEx")]
        private static extern bool ReadStreams(SafeFileHandle file, int kind, [Out] byte[] data, int length);
        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern uint GetFinalPathNameByHandleW(SafeFileHandle file, StringBuilder path, uint chars, uint flags);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool SetFileInformationByHandle(SafeFileHandle file, int kind, byte[] data, int length);
        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool CreateDirectoryW(string directory, IntPtr security);
        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern uint GetDriveTypeW(string root);
        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern uint QueryDosDeviceW(string device, StringBuilder target, uint count);

        public static IOException Problem(string description) { return new IOException(description); }
        private static IOException LastError()
        {
            int code = Marshal.GetLastWin32Error();
            string why = code == 2 || code == 3 ? "路径已失效" :
                code == 32 || code == 33 ? "文件被占用" :
                code == 80 || code == 183 ? "同名文件已存在，未覆盖" :
                code == 5 ? "当前账户无权访问或目标有冲突" : "无法完成文件操作";
            return new IOException(why + "（Windows " + code + "）。", new Win32Exception(code));
        }
        public static bool Missing(IOException e)
        {
            var native = e.InnerException as Win32Exception;
            return native != null && (native.NativeErrorCode == 2 || native.NativeErrorCode == 3);
        }
        public static bool OrdinaryError(Exception e)
        {
            return e is IOException || e is UnauthorizedAccessException || e is System.Security.SecurityException ||
                e is NotSupportedException || e is ArgumentException || e is FormatException ||
                e is OverflowException || e is System.Security.Cryptography.CryptographicException;
        }
        public static bool Same(string a, string b)
        {
            return string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
        }

        public static void CheckLocalPath(string path)
        {
            if (string.IsNullOrWhiteSpace(path) || path.Length < 3 || path.Length >= 248 ||
                !((path[0] >= 'A' && path[0] <= 'Z') || (path[0] >= 'a' && path[0] <= 'z')) ||
                path[1] != ':' || path[2] != '\\' || path.IndexOf(':', 2) >= 0 ||
                path.IndexOf('/') >= 0 || !Same(path, Path.GetFullPath(path)))
                throw Problem("仅支持规范的本地绝对路径，不接受网络路径、长路径或数据流。");
            var device = new StringBuilder(1024);
            if (QueryDosDeviceW(path.Substring(0, 2), device, 1024) == 0 ||
                !StartupReader.LocalVolume(device.ToString()) ||
                GetDriveTypeW(path.Substring(0, 3)) != 3)
                throw Problem("仅支持本地固定磁盘，不接受映射或替代盘符。");
        }

        // Validate by handle, including final DOS spelling. The path is never used to
        // delete or move a file after verification. Only the verified handle is used.
        private static SafeFileHandle Open(string path, uint access, uint share, bool directory, out Info info)
        {
            if (path.Length >= 248) throw Problem("路径过长，已跳过。");
            SafeFileHandle h = CreateFileW(path, access, share, IntPtr.Zero, 3,
                OpenLink | (directory ? BackupSemantics : 0), IntPtr.Zero);
            try
            {
                if (h.IsInvalid || !GetFileInformationByHandle(h, out info)) throw LastError();
                if (directory)
                {
                    if ((info.Attributes & 16) == 0 || (info.Attributes & ForbiddenDir) != 0)
                        throw Problem("目录包含链接、装入点或脱机文件，操作已拒绝。");
                }
                else if ((info.Attributes & ~AllowedFile) != 0 || info.Links != 1)
                    throw Problem("文件具有特殊属性或多个硬链接，操作已拒绝。");
                var full = new StringBuilder(512);
                uint n = GetFinalPathNameByHandleW(h, full, 512, 0);
                if (n == 0 || n >= 512 || !Same(full.ToString(), @"\\?\" + path))
                    throw Problem("无法核实文件的实际路径。");
                return h;
            }
            catch { h.Dispose(); throw; }
        }

        public void Pin(string folder, bool createLast = false)
        {
            CheckLocalPath(folder);
            string part = folder.Substring(0, 3);
            Info info;
            directories.Add(Open(part, ReadAttributes, 3, true, out info));
            if (folder.Length == 3) return;
            foreach (string component in folder.Substring(3).Split('\\'))
            {
                if (string.IsNullOrEmpty(component) || component.EndsWith(" ", StringComparison.Ordinal) ||
                    component.EndsWith(".", StringComparison.Ordinal))
                    throw Problem("目录名称不规范。");
                part = Path.Combine(part, component);
                if (createLast && Same(folder, part))
                {
                    if (!CreateDirectoryW(part, IntPtr.Zero) && Marshal.GetLastWin32Error() != 183)
                        throw LastError();
                }
                directories.Add(Open(part, ReadAttributes, 3, true, out info));
            }
        }

        public static SafeFileHandle ReadFile(string path, bool forChange, out Stamp stamp, bool attributesOnly = false,
            bool checkStreams = false)
        {
            Info info;
            uint access = (attributesOnly ? ReadAttributes : ReadData) | (forChange ? Delete : 0);
            var h = Open(path, access, forChange ? 0u : (attributesOnly ? 7u : 1u), false, out info);
            try
            {
                Basic basic;
                if (!GetFileInformationByHandleEx(h, 0, out basic, Marshal.SizeOf(typeof(Basic)))) throw LastError();
                if (forChange || checkStreams)
                {
                    // Refuse even a single named stream (e.g. attached download metadata).
                    var data = new byte[256];
                    if (!ReadStreams(h, 7, data, data.Length) || BitConverter.ToUInt32(data, 0) != 0 ||
                        BitConverter.ToUInt32(data, 4) != 14 || Encoding.Unicode.GetString(data, 24, 14) != "::$DATA")
                        throw Problem("含有其他数据流或无法核对数据流，已保留原件。");
                }
                stamp = new Stamp
                {
                    Id = info.Volume.ToString("X8") + info.IndexHigh.ToString("X8") + info.IndexLow.ToString("X8"),
                    Size = ((long)info.SizeHigh << 32) | info.SizeLow,
                    Created = basic.Created, Written = basic.Write, Changed = basic.Change
                };
                return h;
            }
            catch { h.Dispose(); throw; }
        }

        // x64 FILE_RENAME_INFO. Flags zero = no replace. RootDirectory null = absolute path.
        public static void Rename(SafeFileHandle file, string destination)
        {
            CheckLocalPath(destination);
            if (IntPtr.Size != 8) throw Problem("仅支持 64 位进程。");
            byte[] name = Encoding.Unicode.GetBytes(destination);
            byte[] data = new byte[Math.Max(24, 20 + name.Length + 2)];
            Buffer.BlockCopy(BitConverter.GetBytes(name.Length), 0, data, 16, 4);
            Buffer.BlockCopy(name, 0, data, 20, name.Length);
            if (!SetFileInformationByHandle(file, 3, data, data.Length)) throw LastError();
        }

        public static void MarkDeleted(SafeFileHandle file)
        {
            if (!SetFileInformationByHandle(file, 4, new byte[] { 1 }, 1)) throw LastError();
        }

        public void Dispose()
        {
            for (int i = directories.Count - 1; i >= 0; --i) directories[i].Dispose();
            directories.Clear();
        }
    }

    internal sealed class Stamp
    {
        public long Created, Written, Changed, Size;
        public string Id;
        public DateTime LastWrite { get { return DateTime.FromFileTimeUtc(Written); } }
        public bool SameFile(Stamp other, bool checkChange)
        {
            return other != null && other.Id == Id && other.Size == Size && other.Written == Written &&
                other.Created == Created && (!checkChange || other.Changed == Changed);
        }
    }
}
