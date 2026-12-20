using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using HarmonyLib;

namespace SECrashCatcher
{
    /// <summary>Lists every Harmony patch owner on methods (and their declaring types) that appear in a crash stack.</summary>
    public static class HarmonyInspector
    {
        private static readonly Regex FrameRx = new Regex(@"^\s*at\s+(.+?)\s*\(", RegexOptions.Multiline);
        private static readonly Regex PatchSuffix = new Regex(@"_Patch\d+$");

        public static void AppendPatchOwners(StringBuilder sb, Exception ex, string stackText)
        {
            sb.AppendLine("=== Harmony patches on stack methods / types ===");
            try
            {
                var methods = new HashSet<string>(StringComparer.Ordinal);
                var types = new HashSet<string>(StringComparer.Ordinal);
                CollectFromText(stackText ?? "", methods, types);
                for (Exception e = ex; e != null; e = e.InnerException) CollectFromFrames(e, methods, types);

                int hits = 0;
                foreach (MethodBase m in Harmony.GetAllPatchedMethods())
                {
                    string t = Norm(m.DeclaringType);
                    if (t == null) continue;
                    bool methodHit = methods.Contains(t + "." + m.Name);
                    if (!methodHit && !types.Contains(t)) continue;
                    Patches info = Harmony.GetPatchInfo(m);
                    if (info == null) continue;
                    hits++;
                    sb.Append(methodHit ? "[METHOD IN STACK] " : "[same type]       ").Append(t).Append('.').AppendLine(m.Name);
                    Dump(sb, "Prefix", info.Prefixes);
                    Dump(sb, "Postfix", info.Postfixes);
                    Dump(sb, "Transpiler", info.Transpilers);
                    Dump(sb, "Finalizer", info.Finalizers);
                }
                if (hits == 0) sb.AppendLine("(no Harmony patches on any stack method or type)");
            }
            catch (Exception e) { sb.AppendLine("(inspection failed: " + e.GetType().Name + ": " + e.Message + ")"); }
            sb.AppendLine();
        }

        private static void Dump(StringBuilder sb, string kind, IEnumerable<Patch> patches)
        {
            if (patches == null) return;
            foreach (Patch p in patches)
            {
                string asm = "?", pm = "?";
                try { asm = p.PatchMethod.DeclaringType.Assembly.GetName().Name; } catch { }
                try { pm = Norm(p.PatchMethod.DeclaringType) + "." + p.PatchMethod.Name; } catch { }
                sb.Append("    ").Append(kind).Append(": owner=").Append(p.owner).Append(" assembly=").Append(asm)
                  .Append(" method=").Append(pm).Append(" priority=").AppendLine(p.priority.ToString());
            }
        }

        private static void CollectFromText(string text, HashSet<string> methods, HashSet<string> types)
        {
            foreach (Match mt in FrameRx.Matches(text))
            {
                string q = mt.Groups[1].Value.Trim();
                if (q.StartsWith("DMD<", StringComparison.Ordinal)) q = q.Substring(4);
                int gt = q.IndexOf('>');
                if (gt >= 0 && q.IndexOf("::", StringComparison.Ordinal) >= 0) q = q.Substring(0, gt);
                int qm = q.IndexOf('?');
                if (qm >= 0) q = q.Substring(0, qm);
                q = q.Replace("::", ".").Replace('+', '.');
                int lt = q.IndexOf('[');
                if (lt >= 0) q = q.Substring(0, lt);
                Add(q, methods, types);
            }
        }

        private static void CollectFromFrames(Exception ex, HashSet<string> methods, HashSet<string> types)
        {
            StackFrame[] frames;
            try { frames = new StackTrace(ex, false).GetFrames(); } catch { return; }
            if (frames == null) return;
            foreach (StackFrame f in frames)
            {
                MethodBase m;
                try { m = f.GetMethod(); } catch { continue; }
                if (m == null) continue;
                string t = Norm(m.DeclaringType);
                if (t != null) Add(t + "." + m.Name, methods, types);
                else Add(m.Name.Replace("::", "."), methods, types);
            }
        }

        private static void Add(string qualified, HashSet<string> methods, HashSet<string> types)
        {
            int dot = qualified.LastIndexOf('.');
            if (dot <= 0) return;
            string type = qualified.Substring(0, dot);
            string method = PatchSuffix.Replace(qualified.Substring(dot + 1), "");
            types.Add(type);
            methods.Add(type + "." + method);
        }

        private static string Norm(Type t)
        {
            if (t == null) return null;
            string n = t.FullName ?? t.Name;
            int b = n.IndexOf('[');
            if (b >= 0) n = n.Substring(0, b);
            return n.Replace('+', '.');
        }
    }
}
