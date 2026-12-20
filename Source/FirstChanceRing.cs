using System;
using System.Runtime.ExceptionServices;
using System.Text;
using System.Threading;

namespace SECrashCatcher
{
    /// <summary>Ultra-light ring of the last 25 first-chance exceptions. No disk I/O, no stack walks at capture time.</summary>
    public static class FirstChanceRing
    {
        public const int Capacity = 25;

        private sealed class Entry
        {
            public DateTime Utc;
            public int ThreadId;
            public Exception Ex;
        }

        private static readonly Entry[] Buffer = new Entry[Capacity];
        private static int _next = -1;
        private static bool _installed;

        [ThreadStatic] private static bool _inHandler;

        public static void Install()
        {
            if (_installed) return;
            _installed = true;
            AppDomain.CurrentDomain.FirstChanceException += OnFirstChance;
        }

        public static void Uninstall()
        {
            if (!_installed) return;
            _installed = false;
            AppDomain.CurrentDomain.FirstChanceException -= OnFirstChance;
        }

        private static void OnFirstChance(object sender, FirstChanceExceptionEventArgs e)
        {
            if (_inHandler) return;
            _inHandler = true;
            try
            {
                Exception ex = e.Exception;
                if (ex == null || ex is ThreadAbortException) return;
                int i = Interlocked.Increment(ref _next) & int.MaxValue;
                Volatile.Write(ref Buffer[i % Capacity], new Entry { Utc = DateTime.UtcNow, ThreadId = Thread.CurrentThread.ManagedThreadId, Ex = ex });
            }
            catch { }
            finally { _inHandler = false; }
        }

        public static void AppendTo(StringBuilder sb)
        {
            sb.AppendLine("=== Last " + Capacity + " first-chance exceptions (oldest first) ===");
            int last = Volatile.Read(ref _next);
            if (last < 0) { sb.AppendLine("(none)"); sb.AppendLine(); return; }
            int first = Math.Max(0, last - Capacity + 1);
            for (int k = first; k <= last; k++)
            {
                Entry en = Volatile.Read(ref Buffer[(k & int.MaxValue) % Capacity]);
                if (en == null) continue;
                string type = "?", msg = "?", site = "?";
                try { type = en.Ex.GetType().FullName; } catch { }
                try { msg = en.Ex.Message; } catch { }
                try { var t = en.Ex.TargetSite; if (t != null) site = (t.DeclaringType != null ? t.DeclaringType.FullName + "." : "") + t.Name; } catch { }
                try { if (en.Ex.Source != null) site += " [" + en.Ex.Source + "]"; } catch { }
                sb.Append(en.Utc.ToString("HH:mm:ss.fff")).Append("Z T").Append(en.ThreadId).Append(' ')
                  .Append(type).Append(": ").Append(msg).Append(" @ ").AppendLine(site);
            }
            sb.AppendLine();
        }
    }
}
