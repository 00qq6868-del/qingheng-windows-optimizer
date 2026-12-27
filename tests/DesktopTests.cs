#if TESTING
using System;
using System.Runtime.InteropServices;

namespace WinOpt
{
    internal static partial class TestRunner
    {
        private sealed class DesktopBusyException : Exception { }
        private static bool idleOnly;
        [StructLayout(LayoutKind.Sequential)]
        private struct InputStamp { public uint Size, Time; }

        [DllImport("user32.dll",ExactSpelling=true)]
        private static extern bool GetLastInputInfo(ref InputStamp stamp);

        // Opt in only. No input content, no other applications' identities,
        // no global input hooks. Never keep waiting if idle state is unknown.
        private static void RequireIdleDesktop()
        {
            if(!idleOnly) return;
            var stamp=new InputStamp { Size=(uint)Marshal.SizeOf(typeof(InputStamp)) };
            if(!GetLastInputInfo(ref stamp) || unchecked(Environment.TickCount-(int)stamp.Time)<60000)
                throw new DesktopBusyException();
        }

        private static void RunDesktop(string name,Action test)
        {
            RunCase(name,()=>{RequireIdleDesktop();test();});
        }
    }
}
#endif
