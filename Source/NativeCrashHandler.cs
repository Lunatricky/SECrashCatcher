using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace SECrashCatcher
{
    /// <summary>Top-level native SEH filter: writes NativeCrash_*.txt + .dmp, then chains to the previous filter.</summary>
    public static class NativeCrashHandler
    {
        [UnmanagedFunctionPointer(CallingConvention.Winapi)]
        private delegate int TopLevelFilter(IntPtr exceptionPointers);

        [StructLayout(LayoutKind.Sequential, Pack = 4)]
        private struct MINIDUMP_EXCEPTION_INFORMATION
        {
            public uint ThreadId;
            public IntPtr ExceptionPointers;
            public int ClientPointers;
        }

        [DllImport("kernel32.dll")] private static extern IntPtr SetUnhandledExceptionFilter(IntPtr filter);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern bool GetModuleHandleEx(uint flags, IntPtr address, out IntPtr module);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern uint GetModuleFileName(IntPtr module, StringBuilder name, uint size);
        [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
        [DllImport("kernel32.dll")] private static extern IntPtr GetCurrentProcess();
        [DllImport("dbghelp.dll", SetLastError = true)]
        private static extern bool MiniDumpWriteDump(IntPtr process, uint processId, SafeFileHandle file, uint dumpType,
            ref MINIDUMP_EXCEPTION_INFORMATION exceptionParam, IntPtr userStreamParam, IntPtr callbackParam);

        private const uint GET_MODULE_HANDLE_EX_FLAG_UNCHANGED_REFCOUNT = 0x2;
        private const uint GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS = 0x4;
        private const uint MiniDumpNormal = 0x0;
        private const uint MiniDumpWithThreadInfo = 0x1000;

        private static TopLevelFilter _filter;   // kept alive forever so the native pointer stays valid
        private static IntPtr _filterPtr;
        private static IntPtr _previous;
        private static bool _installed;
        private static int _handling;

        public static void Install()
        {
            if (_installed) return;
            if (_filter == null)
            {
                _filter = OnNativeCrash;
                _filterPtr = Marshal.GetFunctionPointerForDelegate(_filter);
            }
            _previous = SetUnhandledExceptionFilter(_filterPtr);
            _installed = true;
        }

        public static void Uninstall()
        {
            if (!_installed) return;
            _installed = false;
            IntPtr current = SetUnhandledExceptionFilter(_previous);
            if (current != _filterPtr) SetUnhandledExceptionFilter(current); // someone replaced us later; leave theirs
        }

        private static int OnNativeCrash(IntPtr exceptionPointers)
        {
            if (Interlocked.Exchange(ref _handling, 1) == 0)
            {
                try { Write(exceptionPointers); } catch { }
            }
            if (_previous != IntPtr.Zero)
            {
                try
                {
                    var prev = (TopLevelFilter)Marshal.GetDelegateForFunctionPointer(_previous, typeof(TopLevelFilter));
                    return prev(exceptionPointers);
                }
                catch { }
            }
            return 0; // EXCEPTION_CONTINUE_SEARCH: let Windows/WER finish normally
        }

        private static void Write(IntPtr ep)
        {
            string dir = CrashReportWriter.EnsureDirectory();
            string stamp = CrashReportWriter.Stamp();
            string txtPath = Path.Combine(dir, "NativeCrash_" + stamp + ".txt");
            string dmpPath = Path.Combine(dir, "NativeCrash_" + stamp + ".dmp");

            var sb = new StringBuilder(8192);
            CrashReportWriter.AppendHeader(sb, "Native crash (unhandled SEH exception)");
            sb.AppendLine("=== Native exception ===");
            if (ep != IntPtr.Zero)
            {
                IntPtr rec = Marshal.ReadIntPtr(ep, 0);
                if (rec != IntPtr.Zero)
                {
                    uint code = unchecked((uint)Marshal.ReadInt32(rec, 0));
                    IntPtr addr = Marshal.ReadIntPtr(rec, 16);
                    int nParams = Marshal.ReadInt32(rec, 24);
                    sb.AppendLine("Code: 0x" + code.ToString("X8") + " (" + CodeName(code) + ")");
                    sb.AppendLine("Faulting address: 0x" + addr.ToInt64().ToString("X16"));
                    IntPtr module;
                    if (GetModuleHandleEx(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS | GET_MODULE_HANDLE_EX_FLAG_UNCHANGED_REFCOUNT, addr, out module) && module != IntPtr.Zero)
                    {
                        var name = new StringBuilder(1024);
                        GetModuleFileName(module, name, (uint)name.Capacity);
                        sb.AppendLine("Faulting module: " + name + " + 0x" + (addr.ToInt64() - module.ToInt64()).ToString("X"));
                    }
                    else sb.AppendLine("Faulting module: (unknown - address not in any loaded module)");
                    if (code == 0xC0000005 && nParams >= 2)
                    {
                        long op = Marshal.ReadInt64(rec, 32);
                        long target = Marshal.ReadInt64(rec, 40);
                        string opName = op == 0 ? "read" : op == 1 ? "write" : op == 8 ? "execute (DEP)" : "op " + op;
                        sb.AppendLine("Access violation: " + opName + " of 0x" + target.ToString("X16"));
                    }
                }
            }
            sb.AppendLine("Thread: " + GetCurrentThreadId());
            sb.AppendLine("Minidump: " + dmpPath);
            sb.AppendLine();
            CrashReportWriter.AppendLoadedPlugins(sb);
            FirstChanceRing.AppendTo(sb);
            File.WriteAllText(txtPath, sb.ToString());

            try
            {
                using (var fs = new FileStream(dmpPath, FileMode.Create, FileAccess.ReadWrite, FileShare.None))
                {
                    var info = new MINIDUMP_EXCEPTION_INFORMATION { ThreadId = GetCurrentThreadId(), ExceptionPointers = ep, ClientPointers = 0 };
                    if (!MiniDumpWriteDump(GetCurrentProcess(), (uint)Process.GetCurrentProcess().Id, fs.SafeFileHandle,
                        MiniDumpNormal | MiniDumpWithThreadInfo, ref info, IntPtr.Zero, IntPtr.Zero))
                        File.AppendAllText(txtPath, "MiniDumpWriteDump failed, Win32 error " + Marshal.GetLastWin32Error() + Environment.NewLine);
                }
            }
            catch (Exception e) { File.AppendAllText(txtPath, "Dump failed: " + e.Message + Environment.NewLine); }
            CrashReportWriter.Prune();
        }

        public static string CodeName(uint code)
        {
            switch (code)
            {
                case 0xC0000005: return "ACCESS_VIOLATION";
                case 0xC0000006: return "IN_PAGE_ERROR";
                case 0xC000001D: return "ILLEGAL_INSTRUCTION";
                case 0xC0000094: return "INT_DIVIDE_BY_ZERO";
                case 0xC0000096: return "PRIV_INSTRUCTION";
                case 0xC00000FD: return "STACK_OVERFLOW";
                case 0xC0000374: return "HEAP_CORRUPTION";
                case 0xC0000409: return "STACK_BUFFER_OVERRUN";
                case 0xC0000420: return "ASSERTION_FAILURE";
                case 0x80000003: return "BREAKPOINT";
                case 0xE0434352: return "CLR_EXCEPTION";
                case 0x887A0005: return "DXGI_ERROR_DEVICE_REMOVED";
                case 0x887A0006: return "DXGI_ERROR_DEVICE_HUNG";
                default: return "UNKNOWN";
            }
        }
    }
}
