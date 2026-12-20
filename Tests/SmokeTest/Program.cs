using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;
using HarmonyLib;
using SECrashCatcher;

namespace SmokeTest
{
    public static class Target
    {
        [MethodImpl(MethodImplOptions.NoInlining)]
        public static int Boom(int x) { if (x > 0) throw new InvalidOperationException("smoke boom"); return x; }
    }

    public static class Patches
    {
        public static void Postfix() { }
    }

    internal static class Program
    {
        [DllImport("kernel32.dll")] private static extern IntPtr CreateThread(IntPtr attr, UIntPtr stack, IntPtr start, IntPtr param, uint flags, out uint id);
        [DllImport("kernel32.dll")] private static extern uint SetErrorMode(uint mode);

        private static int Main(string[] args)
        {
            string dir = Path.Combine(Path.GetTempPath(), "SECrashCatcherSmoke");
            CrashReportWriter.OutputDirectory = dir;

            if (args.Length > 0 && args[0] == "native")
            {
                SetErrorMode(0x0002 | 0x0001);
                CrashReportWriter.Install();
                NativeCrashHandler.Install();
                try { throw new FormatException("ring marker"); } catch { }
                uint id;
                CreateThread(IntPtr.Zero, UIntPtr.Zero, IntPtr.Zero, IntPtr.Zero, 0, out id);
                Thread.Sleep(30000);
                return 99;
            }

            if (Directory.Exists(dir)) Directory.Delete(dir, true);
            int fails = 0;

            CrashReportWriter.Install();
            for (int i = 0; i < 30; i++) { try { throw new ArgumentException("noise " + i); } catch { } }

            var h = new Harmony("SmokeTest.Owner");
            h.Patch(typeof(Target).GetMethod("Boom"), postfix: new HarmonyMethod(typeof(Patches).GetMethod("Postfix")));
            Exception caught = null;
            try { Target.Boom(1); } catch (Exception e) { caught = e; }
            string path = CrashReportWriter.WriteManagedReport(caught, "smoke");
            string text = path != null ? File.ReadAllText(path) : "";
            fails += Check("managed report written", path != null);
            fails += Check("patch owner listed", text.Contains("[METHOD IN STACK] SmokeTest.Target.Boom") && text.Contains("owner=SmokeTest.Owner"));
            fails += Check("ring buffer has last 25", text.Contains("noise 29") && !text.Contains("noise 4 "));
            fails += Check("plugin list has SECrashCatcher", text.Contains("SECrashCatcher 0.1.0"));
            fails += Check("duplicate suppressed", CrashReportWriter.WriteManagedReport(caught, "again") == null);

            var psi = new ProcessStartInfo(Process.GetCurrentProcess().MainModule.FileName, "native") { UseShellExecute = false, CreateNoWindow = true };
            using (var p = Process.Start(psi))
            {
                if (!p.WaitForExit(60000)) { p.Kill(); Console.WriteLine("child hung"); }
                Console.WriteLine("child exit code: 0x" + p.ExitCode.ToString("X8"));
            }
            var ntxt = Directory.GetFiles(dir, "NativeCrash_*.txt").FirstOrDefault();
            var ndmp = Directory.GetFiles(dir, "NativeCrash_*.dmp").FirstOrDefault();
            string nt = ntxt != null ? File.ReadAllText(ntxt) : "";
            fails += Check("native txt written", ntxt != null);
            fails += Check("native ACCESS_VIOLATION", nt.Contains("ACCESS_VIOLATION"));
            fails += Check("native ring marker", nt.Contains("ring marker"));
            fails += Check("native dump non-empty", ndmp != null && new FileInfo(ndmp).Length > 0);
            if (ntxt != null) Console.WriteLine(string.Join(Environment.NewLine, nt.Split('\n').Take(14)));

            for (int i = 0; i < 20; i++) File.WriteAllText(Path.Combine(dir, "dummy" + i + ".txt"), "x");
            CrashReportWriter.Prune();
            fails += Check("prune to 15", Directory.GetFiles(dir).Length == 15);

            Console.WriteLine(fails == 0 ? "ALL PASSED" : fails + " FAILED");
            return fails;
        }

        private static int Check(string name, bool ok) { Console.WriteLine((ok ? "PASS " : "FAIL ") + name); return ok ? 0 : 1; }
    }
}
