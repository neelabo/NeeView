using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Threading;

namespace NeeView.EnhanceFilters
{
    /// <summary>
    /// Threads that compile shader passes in the background.
    /// </summary>
    /// <remarks>
    /// One thread fewer than the logical processors, at below normal priority: compiling a large
    /// filter can take minutes, and it should use the idle processors without slowing down the
    /// application or the rest of the system. Shared by every <see cref="ShaderCompiler"/>.
    /// </remarks>
    internal static class CompilePool
    {
        private static readonly BlockingCollection<Action> s_queue = new();
        private static readonly Lazy<bool> s_started = new(Start, LazyThreadSafetyMode.ExecutionAndPublication);

        public static int ThreadCount { get; } = Math.Max(1, Environment.ProcessorCount - 1);

        /// <summary>
        /// Queues work. The work must handle its own exceptions.
        /// </summary>
        public static void Enqueue(Action work)
        {
            _ = s_started.Value;
            s_queue.Add(work);
        }

        private static bool Start()
        {
            for (int i = 0; i < ThreadCount; i++)
            {
                var thread = new Thread(Loop)
                {
                    Name = "NeeView.EnhanceFilters.Compile",
                    IsBackground = true,
                    Priority = ThreadPriority.BelowNormal,
                };
                thread.Start();
            }
            return true;
        }

        private static void Loop()
        {
            foreach (var work in s_queue.GetConsumingEnumerable())
            {
                try
                {
                    work();
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"CompilePool: {ex}");
                }
            }
        }
    }
}
