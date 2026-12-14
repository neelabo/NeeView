using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace NeeView.EnhanceFilters
{
    /// <summary>
    /// Runs filter chains on a dedicated thread that owns the D3D11 device.
    /// </summary>
    /// <remarks>
    /// The device is created on first use and recreated after it is lost. High-priority jobs
    /// (the page on screen) run before low-priority jobs (prefetch). Compile effects with
    /// <see cref="ShaderCompiler.BeginCompile"/> and wait for them before calling <see cref="Run"/>,
    /// so that compilation does not hold up the GPU queue.
    /// </remarks>
    public sealed class FilterWorker : IDisposable
    {
        private readonly ShaderCompiler _compiler;
        private readonly bool _forceWarp;
        private readonly object _lock = new();
        private readonly LinkedList<Job> _high = new();
        private readonly LinkedList<Job> _low = new();
        private readonly Thread _thread;
        private GpuDevice? _device;
        private FilterRunner? _runner;
        private bool _disposed;


        public FilterWorker(ShaderCompiler compiler, bool forceWarp = false)
        {
            _compiler = compiler;
            _forceWarp = forceWarp;
            _thread = new Thread(WorkerLoop)
            {
                Name = "NeeView.EnhanceFilters",
                IsBackground = true,
            };
            _thread.Start();
        }


        /// <summary>Name of the adapter in use, or null before the first job.</summary>
        public string? AdapterName { get; private set; }

        /// <summary>True when the current device is WARP (software).</summary>
        public bool IsWarp { get; private set; }


        /// <summary>
        /// Runs a chain and blocks until it finishes.
        /// </summary>
        /// <returns>The result, or null when no layer ran.</returns>
        /// <exception cref="OperationCanceledException">Canceled before or while running.</exception>
        /// <exception cref="FilterException">The chain failed (the device is recreated for the next job if it was lost).</exception>
        public FilterImage? Run(FilterImage image, int targetWidth, int targetHeight, IReadOnlyList<FilterLayer> layers, bool highPriority, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var job = new Job((runner, t) => runner.Run(image, targetWidth, targetHeight, layers, t), token);
            LinkedListNode<Job> node;
            lock (_lock)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                node = highPriority ? _high.AddLast(job) : _low.AddLast(job);
                Monitor.PulseAll(_lock);
            }

            try
            {
                job.Done.Wait(token);
            }
            catch (OperationCanceledException)
            {
                lock (_lock)
                {
                    if (!job.Started)
                    {
                        node.List?.Remove(node);
                        throw;
                    }
                }
                // Already running: the runner observes the token; wait for it to stop.
                job.Done.Wait(CancellationToken.None);
            }
            finally
            {
                if (job.Done.IsSet) job.Done.Dispose();
            }

            if (job.Error is not null)
            {
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(job.Error).Throw();
            }
            return job.Result;
        }


        /// <summary>
        /// Has the driver translate shaders to the code of the GPU ahead of their first run, as low-priority
        /// jobs (one per shader, so that the page on screen can go in between). The translation can take
        /// seconds for a large filter the first time (the driver keeps its own cache).
        /// </summary>
        /// <returns>A task that ends when every shader is done or failed (a failure shows again when the filter runs).</returns>
        public Task PrepareShaders(IReadOnlyList<byte[]> bytecodes)
        {
            var tasks = new List<Task>();
            lock (_lock)
            {
                if (_disposed) return Task.CompletedTask;
                foreach (var bytecode in bytecodes)
                {
                    var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    var job = new Job((runner, t) => { runner.Device.GetComputeShader(bytecode); return null; }, CancellationToken.None)
                    {
                        Completed = () => completion.TrySetResult(),
                    };
                    _low.AddLast(job);
                    tasks.Add(completion.Task);
                }
                Monitor.PulseAll(_lock);
            }
            return Task.WhenAll(tasks);
        }


        private sealed class Job(Func<FilterRunner, CancellationToken, FilterImage?> work, CancellationToken token)
        {
            public Func<FilterRunner, CancellationToken, FilterImage?> Work { get; } = work;
            public CancellationToken Token { get; } = token;
            public ManualResetEventSlim Done { get; } = new(false);
            public bool Started { get; set; }
            public FilterImage? Result { get; set; }
            public Exception? Error { get; set; }

            /// <summary>Called after <see cref="Done"/> is set, for jobs nobody waits on.</summary>
            public Action? Completed { get; init; }

            public void Finish()
            {
                Done.Set();
                Completed?.Invoke();
            }
        }

        private void WorkerLoop()
        {
            while (true)
            {
                Job job;
                lock (_lock)
                {
                    while (!_disposed && _high.Count == 0 && _low.Count == 0)
                    {
                        Monitor.Wait(_lock);
                    }
                    if (_disposed) break;
                    var list = _high.Count > 0 ? _high : _low;
                    job = list.First!.Value;
                    list.RemoveFirst();
                    job.Started = true;
                }

                try
                {
                    job.Token.ThrowIfCancellationRequested();
                    if (_runner is null)
                    {
                        _device = GpuDevice.Create(_forceWarp);
                        _runner = new FilterRunner(_device, _compiler);
                        AdapterName = _device.AdapterName;
                        IsWarp = _device.IsWarp;
                    }
                    job.Result = job.Work(_runner, job.Token);
                }
                catch (GpuDeviceLostException ex)
                {
                    job.Error = ex;
                    ReleaseDevice();
                }
                catch (Exception ex)
                {
                    job.Error = ex;
                }
                finally
                {
                    job.Finish();
                }
            }

            ReleaseDevice();
        }

        private void ReleaseDevice()
        {
            _runner?.Dispose();
            _runner = null;
            _device?.Dispose();
            _device = null;
        }


        public void Dispose()
        {
            lock (_lock)
            {
                if (_disposed) return;
                _disposed = true;
                foreach (var job in _high) { job.Error = new ObjectDisposedException(nameof(FilterWorker)); job.Finish(); }
                foreach (var job in _low) { job.Error = new ObjectDisposedException(nameof(FilterWorker)); job.Finish(); }
                _high.Clear();
                _low.Clear();
                Monitor.PulseAll(_lock);
            }
            _thread.Join(TimeSpan.FromSeconds(5));
        }
    }
}
