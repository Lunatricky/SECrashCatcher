using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading.Tasks;

namespace SECrashCatcher
{
    public static class CrashReportWriter
    {
        public const int MaxFiles = 15;
        private const int MaxUnobservedReports = 3;

        public static string OutputDirectory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SpaceEngineers", "CrashReports");

        private static readonly object Sync = new object();
        private static Exception _lastReported;
        private static int _unobservedCount;
        private static bool _installed;

        public static void Install()
        {
            FirstChanceRing.Install();
            if (_installed) return;
            _installed = true;
            AppDomain.CurrentDomain.UnhandledException += OnUnhandled;
            TaskScheduler.UnobservedTaskException += OnUnobserved;
        }

        public static void Uninstall()
        {
            if (_installed)
            {
                _installed = false;
                AppDomain.CurrentDomain.UnhandledException -= OnUnhandled;
                TaskScheduler.UnobservedTaskException -= OnUnobserved;
            }
            FirstChanceRing.Uninstall();
        }

        private static void OnUnhandled(object sender, UnhandledExceptionEventArgs e)
        {
            WriteManagedReport(e.ExceptionObject as Exception, "AppDomain.UnhandledException" + (e.IsTerminating ? " (terminating)" : ""));
        }

        private static void OnUnobserved(object sender, UnobservedTaskExceptionEventArgs e)
        {
            if (++_unobservedCount > MaxUnobservedReports) return;
            WriteManagedReport(e.Exception, "TaskScheduler.UnobservedTaskException");
        }

        /// <summary>Writes CrashReport_stamp.txt. Returns the path, or null if skipped/failed.</summary>
        public static string WriteManagedReport(Exception ex, string source)
        {
            if (ex == null) return null;
            lock (Sync)
            {
                if (ReferenceEquals(ex, _lastReported)) return null;
                _lastReported = ex;
                try
                {
                    var sb = new StringBuilder(16384);
                    AppendHeader(sb, "Managed crash via " + source);
                    sb.AppendLine("=== Exception ===");
                    string text = ex.ToString();
                    sb.AppendLine(text);
                    sb.AppendLine();
                    HarmonyInspector.AppendPatchOwners(sb, ex, text);
                    AppendLoadedPlugins(sb);
                    FirstChanceRing.AppendTo(sb);
                    string path = Path.Combine(EnsureDirectory(), "CrashReport_" + Stamp() + ".txt");
                    File.WriteAllText(path, sb.ToString());
                    Prune();
                    return path;
                }
                catch { return null; }
            }
        }

        internal static void AppendHeader(StringBuilder sb, string kind)
        {
            sb.AppendLine("SECrashCatcher report - " + kind);
            sb.AppendLine("Local time: " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff zzz"));
            try { sb.AppendLine("Process: " + System.Diagnostics.Process.GetCurrentProcess().MainModule.FileName); } catch { }
            sb.AppendLine("CLR: " + Environment.Version + "  OS: " + Environment.OSVersion);
            sb.AppendLine();
        }

        public static void AppendLoadedPlugins(StringBuilder sb)
        {
            sb.AppendLine("=== Loaded non-game assemblies ===");
            try
            {
                foreach (Assembly a in AppDomain.CurrentDomain.GetAssemblies().OrderBy(x => x.FullName))
                {
                    string name;
                    try { name = a.GetName().Name; } catch { continue; }
                    if (IsFramework(name)) continue;
                    string loc = "(dynamic/in-memory)";
                    try { if (!a.IsDynamic && !string.IsNullOrEmpty(a.Location)) loc = a.Location; } catch { }
                    string ver = "?";
                    try { ver = a.GetName().Version.ToString(); } catch { }
                    sb.Append(name).Append(' ').Append(ver).Append("  ").AppendLine(loc);
                }
            }
            catch (Exception e) { sb.AppendLine("(failed: " + e.Message + ")"); }
            sb.AppendLine();
        }

        private static bool IsFramework(string n)
        {
            string[] prefixes = { "System", "Microsoft", "mscorlib", "netstandard", "VRage", "Sandbox", "SpaceEngineers", "SharpDX",
                "Steamworks", "Havok", "HavokWrapper", "ProtoBuf", "protobuf", "Newtonsoft", "Anonymously Hosted", "MonoMod", "Mono.", "EOS", "GameAnalytics", "RecastDetour", "ParallelTasks", "Accessibility", "PresentationFramework", "PresentationCore", "WindowsBase", "SMDiagnostics", "DMD", "HarmonySharedState" };
            foreach (string p in prefixes) if (n.StartsWith(p, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        internal static string EnsureDirectory()
        {
            Directory.CreateDirectory(OutputDirectory);
            return OutputDirectory;
        }

        internal static string Stamp() { return DateTime.Now.ToString("yyyyMMdd_HHmmss_fff"); }

        public static void Prune()
        {
            try
            {
                var files = new DirectoryInfo(OutputDirectory).GetFiles().OrderByDescending(f => f.LastWriteTimeUtc).Skip(MaxFiles).ToList();
                foreach (var f in files) { try { f.Delete(); } catch { } }
            }
            catch { }
        }
    }
}
