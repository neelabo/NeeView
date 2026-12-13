using System;
using System.Collections.Generic;
using System.Threading;

namespace NeeView.EnhanceFilters
{
    /// <summary>
    /// Runs filter chains on a dedicated thread that owns the D3D11 device (DESIGN.md §4.4).
    /// </summary>
    /// <remarks>
    /// The device is created on first use and recreated after it is lost. High-priority jobs
    /// (the page on screen) run before low-priority jobs (prefetch). Compile effects with
    /// <see cref="ShaderCompiler.CompileEffect"/> before calling <see cref="Run"/> so that
    /// compilation does not hold up the GPU queue.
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
            var job = new Job(image, targetWidth, targetHeight, layers, token);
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


        private sealed class Job(FilterImage image, int targetWidth, int targetHeight, IReadOnlyList<FilterLayer> layers, CancellationToken token)
        {
            public FilterImage Image { get; } = image;
            public int TargetWidth { get; } = targetWidth;
            public int TargetHeight { get; } = targetHeight;
            public IReadOnlyList<FilterLayer> Layers { get; } = layers;
            public CancellationToken Token { get; } = token;
            public ManualResetEventSlim Done { get; } = new(false);
            public bool Started { get; set; }
            public FilterImage? Result { get; set; }
            public Exception? Error { get; set; }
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
                    job.Result = _runner.Run(job.Image, job.TargetWidth, job.TargetHeight, job.Layers, job.Token);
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
                    job.Done.Set();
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
                foreach (var job in _high) { job.Error = new ObjectDisposedException(nameof(FilterWorker)); job.Done.Set(); }
                foreach (var job in _low) { job.Error = new ObjectDisposedException(nameof(FilterWorker)); job.Done.Set(); }
                _high.Clear();
                _low.Clear();
                Monitor.PulseAll(_lock);
            }
            _thread.Join(TimeSpan.FromSeconds(5));
        }
    }
}
