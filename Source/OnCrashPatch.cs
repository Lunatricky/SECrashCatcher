using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;

namespace SECrashCatcher
{
    /// <summary>Optional prefix on SE's MyInitializer.OnCrash (found by reflection) so crashes SE handles itself still get a report.</summary>
    internal static class OnCrashPatch
    {
        private const string HarmonyId = "SECrashCatcher.OnCrash";
        private static Harmony _harmony;

        public static int TryApply()
        {
            int count = 0;
            try
            {
                var targets = new List<MethodInfo>();
                foreach (Assembly a in AppDomain.CurrentDomain.GetAssemblies())
                {
                    string n = a.GetName().Name;
                    if (!(n == "VRage" || n == "VRage.Game" || n == "Sandbox.Game" || n == "SpaceEngineers" || n == "VRage.Platform.Windows")) continue;
                    Type[] types;
                    try { types = a.GetTypes(); } catch (ReflectionTypeLoadException e) { types = e.Types; }
                    foreach (Type t in types)
                    {
                        if (t == null || t.Name != "MyInitializer") continue;
                        foreach (MethodInfo m in t.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance | BindingFlags.DeclaredOnly))
                            if (m.Name == "OnCrash" && !m.IsAbstract && !m.ContainsGenericParameters) targets.Add(m);
                    }
                }
                if (targets.Count == 0) return 0;
                _harmony = new Harmony(HarmonyId);
                var prefix = new HarmonyMethod(typeof(OnCrashPatch).GetMethod("Prefix", BindingFlags.NonPublic | BindingFlags.Static)) { priority = Priority.First };
                foreach (MethodInfo m in targets)
                {
                    try { _harmony.Patch(m, prefix); count++; Plugin.Log("Patched " + m.DeclaringType.FullName + "." + m.Name); }
                    catch (Exception e) { Plugin.Log("OnCrash patch failed: " + e.Message); }
                }
            }
            catch (Exception e) { Plugin.Log("OnCrash scan failed: " + e.Message); }
            return count;
        }

        public static void Remove()
        {
            try { _harmony?.UnpatchAll(HarmonyId); } catch { }
            _harmony = null;
        }

        private static void Prefix(object[] __args)
        {
            try
            {
                if (__args == null) return;
                foreach (object a in __args)
                {
                    var ex = a as Exception;
                    if (ex == null && a is UnhandledExceptionEventArgs u) ex = u.ExceptionObject as Exception;
                    if (ex != null) { CrashReportWriter.WriteManagedReport(ex, "MyInitializer.OnCrash"); return; }
                }
            }
            catch { }
        }
    }
}
