using System;
using System.Diagnostics;
using System.IO;

namespace WinAgent.Core.Services
{
    /// <summary>Debug timing logger. Writes to %AppData%\WinAgent\perf.log.
    /// Call PerfLogger.Enabled = true to activate.</summary>
    public static class PerfLogger
    {
        public static bool Enabled { get; set; }

        private static readonly string LogPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "WinAgent", "perf.log");

        private static readonly object _lock = new object();
        private static int _indent;

        static PerfLogger()
        {
            try { Directory.CreateDirectory(Path.GetDirectoryName(LogPath)); } catch { }
        }

        public static IDisposable Scope(string label)
        {
            if (!Enabled) return NullDisposer.Instance;
            Write($"{new string(' ', _indent * 2)}{label} ...");
            _indent++;
            var sw = Stopwatch.StartNew();
            return new ScopeDisposer(() =>
            {
                sw.Stop();
                _indent--;
                Write($"{new string(' ', _indent * 2)}  done in {sw.Elapsed.TotalMilliseconds:F2}ms");
            });
        }

        public static void Write(string msg)
        {
            if (!Enabled) return;
            try
            {
                lock (_lock)
                {
                    File.AppendAllText(LogPath,
                        $"{DateTime.Now:HH:mm:ss.fff}  {msg}\n");
                }
            }
            catch { }
        }

        public static void Reset()
        {
            if (!Enabled) return;
            try
            {
                lock (_lock)
                {
                    File.WriteAllText(LogPath, $"=== {DateTime.Now:yyyy-MM-dd HH:mm:ss} ===\n");
                }
                _indent = 0;
            }
            catch { }
        }

        private class ScopeDisposer : IDisposable
        {
            private readonly Action _onDispose;
            public ScopeDisposer(Action onDispose) { _onDispose = onDispose; }
            public void Dispose() { _onDispose?.Invoke(); }
        }

        private class NullDisposer : IDisposable
        {
            public static readonly NullDisposer Instance = new NullDisposer();
            public void Dispose() { }
        }
    }
}
