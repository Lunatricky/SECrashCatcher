using System;
using VRage.Plugins;
using VRage.Utils;

namespace SECrashCatcher
{
    public class Plugin : IPlugin
    {
        public void Init(object gameInstance)
        {
            CrashReportWriter.Install();
            try { NativeCrashHandler.Install(); } catch (Exception e) { Log("Native handler failed: " + e.Message); }
            int n = OnCrashPatch.TryApply();
            Log("Installed. OnCrash patches: " + n + ". Output: " + CrashReportWriter.OutputDirectory);
        }

        public void Update() { }

        public void Dispose()
        {
            OnCrashPatch.Remove();
            NativeCrashHandler.Uninstall();
            CrashReportWriter.Uninstall();
        }

        internal static void Log(string msg)
        {
            try { MyLog.Default?.WriteLine("[SECrashCatcher] " + msg); } catch { }
        }
    }
}
