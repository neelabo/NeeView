using NeeLaboratory.Generators;
using NeeView.EnhanceFilters;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;

namespace NeeView
{
    /// <summary>
    /// Compiling in the background: the filters of the settings are compiled as soon as they are chosen,
    /// and a page whose filters are not ready yet is made without them (see <see cref="TryRun"/>).
    /// </summary>
    /// <remarks>
    /// A filter is ready when it is compiled and the driver has translated its shaders (the first run of a
    /// large filter otherwise holds up the GPU for seconds). The compilations started together form a batch;
    /// when the last one ends, the pages made without the filters meanwhile are made again.
    /// </remarks>
    public sealed partial class EnhanceFilterService
    {
        private readonly object _compileLock = new();
        private readonly object _requestLock = new();

        // Compilations this service started and waits for (including the driver step).
        private readonly Dictionary<FilterEffect, PendingCompilation> _pending = new(ReferenceEqualityComparer.Instance);
        private List<string> _requestedIds = new();
        private int _requestSequence;
        private int _appliedRequestSequence;
        private bool _batchHasCompiled;
        private bool _batchMadePagesWithoutFilters;


        /// <summary>
        /// How long a page waits for its filters before it is made without them. Filters in the cache are
        /// ready within this time, so that a page is not first shown without them every time.
        /// </summary>
        internal TimeSpan ReadyWaitTime { get; set; } = TimeSpan.FromSeconds(1);


        /// <summary>
        /// Raised when a compilation starts, progresses or ends (on any thread; often).
        /// </summary>
        [Subscribable]
        public event EventHandler? CompileStateChanged;

        /// <summary>
        /// Raised once per batch when a pass has to be compiled, i.e. the user waits (on a compile thread).
        /// Not raised when everything comes from the cache.
        /// </summary>
        [Subscribable]
        public event EventHandler? CompileStarted;

        /// <summary>
        /// Raised when the last compilation of a batch ends, after <see cref="Version"/> was incremented
        /// so that pictures made without the filters are made again (on any thread).
        /// </summary>
        [Subscribable]
        public event EventHandler<EnhanceFilterCompileCompletedEventArgs>? CompileCompleted;

        /// <summary>
        /// Raised when a filter does not compile (on any thread). The failure is remembered until <see cref="Refresh"/>.
        /// </summary>
        [Subscribable]
        public event EventHandler<EnhanceFilterCompileFailedEventArgs>? CompileFailed;


        /// <summary>True while a compilation started by this service runs.</summary>
        public bool IsCompiling
        {
            get { lock (_compileLock) return _pending.Count > 0; }
        }


        /// <summary>
        /// Starts compiling the filters of the enabled layers in the background, and stops compiling the
        /// filters that the settings no longer use. Returns at once; the filters are read on another thread.
        /// </summary>
        /// <returns>A task that ends when the requested filters have compiled, failed or been canceled.</returns>
        public Task RequestCompile(ImageEnhanceFilterConfig config)
        {
            // The settings are read here (the UI thread may change them); parsing a filter can take a while.
            var ids = config.IsEnabled
                ? config.Layers.Where(e => e.IsEnabled && !string.IsNullOrEmpty(e.EffectId)).Select(e => e.EffectId).ToList()
                : new List<string>();
            var sequence = Interlocked.Increment(ref _requestSequence);
            return Task.Run(() => RequestCompileCore(ids, sequence));
        }

        private Task RequestCompileCore(List<string> ids, int sequence)
        {
            lock (_requestLock)
            {
                // A newer request already ran (tasks may start out of order).
                if (_disposed || sequence < _appliedRequestSequence) return Task.CompletedTask;
                _appliedRequestSequence = sequence;
                _requestedIds = ids;

                var effects = new List<FilterEffect>();
                foreach (var id in ids)
                {
                    var effect = _library.Find(id)?.Effect;
                    if (effect is null || _compileErrors.TryGetValue(effect, out _)) continue;
                    if (!effects.Contains(effect)) effects.Add(effect);
                }

                List<Task> ends;
                bool batchCanceled;
                lock (_compileLock)
                {
                    var hadPending = _pending.Count > 0;
                    foreach (var unused in _pending.Values.Select(e => e.Compilation).Where(e => !effects.Contains(e.Effect)).ToList())
                    {
                        Untrack(unused);
                        unused.Cancel();
                    }
                    ends = effects.Select(Track).ToList();
                    // Everything still compiling was canceled: the batch ends without the user having waited for a result.
                    batchCanceled = hadPending && _pending.Count == 0;
                }

                if (batchCanceled)
                {
                    EndBatch(false);
                }
                CompileStateChanged?.Invoke(this, EventArgs.Empty);

                return Task.WhenAll(ends);
            }
        }

        /// <summary>
        /// True when every layer is ready. Otherwise starts compiling the missing ones and waits for them a
        /// little (<see cref="ReadyWaitTime"/>); when they are still not ready, the page is made without the
        /// filters and made again when the batch ends. A filter that fails is remembered and left out by ResolveLayers.
        /// </summary>
        private bool IsReady(List<FilterLayer> layers, CancellationToken token)
        {
            var notReady = layers.Select(e => e.Effect).Distinct().Where(e => !IsCompiled(e)).ToList();
            if (notReady.Count == 0) return true;

            List<Task> ends;
            bool wait;
            lock (_compileLock)
            {
                ends = notReady.Select(Track).ToList();
                // No use waiting when a pass is really being compiled (it takes long), or when a page of this
                // batch already waited in vain: then every page turn would wait.
                wait = !_batchMadePagesWithoutFilters && !notReady.Any(e => _pending.TryGetValue(e, out var p) && p.Compilation.IsCompiling);
            }
            CompileStateChanged?.Invoke(this, EventArgs.Empty);

            if (wait && Task.WaitAll(ends.ToArray(), (int)ReadyWaitTime.TotalMilliseconds, token) && notReady.All(IsCompiled))
            {
                return true;
            }

            lock (_compileLock)
            {
                // The batch may have ended meanwhile (a filter failed): then the page is not made again,
                // but it is made without the failed filter the next time anyway.
                if (_pending.Count > 0) _batchMadePagesWithoutFilters = true;
            }
            return false;
        }

        /// <summary>
        /// The compile state of a filter. The driver step after compiling counts as compiling.
        /// </summary>
        public EnhanceFilterCompileState GetCompileState(FilterEffect effect)
        {
            if (_compileErrors.TryGetValue(effect, out _)) return new(EnhanceFilterCompileStatus.Failed, 0, effect.Passes.Count);
            lock (_compileLock)
            {
                if (_pending.TryGetValue(effect, out var pending))
                {
                    return new(EnhanceFilterCompileStatus.Compiling, pending.Compilation.CompletedPassCount, pending.Compilation.PassCount);
                }
            }
            var compilation = _compiler.FindCompilation(effect);
            if (compilation is null || (compilation.IsCanceled && !compilation.IsCompletedSuccessfully)) return new(EnhanceFilterCompileStatus.NotStarted, 0, effect.Passes.Count);
            if (compilation.IsCompletedSuccessfully) return new(EnhanceFilterCompileStatus.Compiled, compilation.PassCount, compilation.PassCount);
            return new(EnhanceFilterCompileStatus.Compiling, compilation.CompletedPassCount, compilation.PassCount);
        }

        /// <summary>
        /// Compiled, and not waiting for the driver step.
        /// </summary>
        private bool IsCompiled(FilterEffect effect)
        {
            lock (_compileLock)
            {
                if (_pending.ContainsKey(effect)) return false;
            }
            return _compiler.FindCompilation(effect)?.IsCompletedSuccessfully == true;
        }

        /// <summary>
        /// What each layer of the settings does on a page, in the order of the layers. Does not read filter
        /// files (cheap enough for the UI thread): a filter not read yet is reported as compiling.
        /// </summary>
        /// <param name="size">The requested picture size of the page (a zero width or height keeps the aspect ratio; empty = the source size), or empty with an empty <paramref name="sourceSize"/> when there is no page</param>
        /// <param name="sourceSize">The image size, with the EXIF orientation applied, or empty when there is no page</param>
        /// <param name="appliedEffects">The filters the picture on screen was made with (<see cref="GetAppliedEffects"/>),
        /// or null to tell what a picture made now would get: a page gets its filters only when all of them are ready.</param>
        public IReadOnlyList<EnhanceFilterLayerState> GetLayerStates(ImageEnhanceFilterConfig config, Size size, Size sourceSize, IReadOnlyList<FilterEffect>? appliedEffects = null)
        {
            var states = new EnhanceFilterLayerState[config.Layers.Count];
            var usable = new List<(int Index, FilterLayer Layer)>();

            for (int i = 0; i < config.Layers.Count; i++)
            {
                var layer = config.Layers[i];
                if (!config.IsEnabled || !layer.IsEnabled || string.IsNullOrEmpty(layer.EffectId))
                {
                    states[i] = new EnhanceFilterLayerState(layer, EnhanceFilterLayerStatus.None);
                    continue;
                }

                var entry = _library.Find(layer.EffectId);
                if (entry is null)
                {
                    states[i] = new EnhanceFilterLayerState(layer, EnhanceFilterLayerStatus.NotFound);
                    continue;
                }
                if (!entry.IsLoaded)
                {
                    states[i] = entry.Error is not null
                        ? new EnhanceFilterLayerState(layer, EnhanceFilterLayerStatus.Error) { Error = entry.Error }
                        : new EnhanceFilterLayerState(layer, EnhanceFilterLayerStatus.Compiling);
                    continue;
                }

                var effect = entry.Effect;
                var error = GetError(entry);
                if (effect is null || error is not null)
                {
                    states[i] = new EnhanceFilterLayerState(layer, EnhanceFilterLayerStatus.Error) { Error = error ?? entry.Error };
                    continue;
                }

                var compile = GetCompileState(effect);
                states[i] = compile.Status == EnhanceFilterCompileStatus.Compiled
                    ? new EnhanceFilterLayerState(layer, EnhanceFilterLayerStatus.Ready) { PassCount = compile.PassCount }
                    : new EnhanceFilterLayerState(layer, EnhanceFilterLayerStatus.Compiling) { CompiledPassCount = compile.CompiledPassCount, PassCount = compile.PassCount };
                usable.Add((i, new FilterLayer(effect, layer.GetParameterDictionary())));
            }

            // The conditions, as TryRun evaluates them (layers not read yet are left out).
            var sourceWidth = (int)Math.Round(sourceSize.Width);
            var sourceHeight = (int)Math.Round(sourceSize.Height);
            if (usable.Count == 0 || sourceWidth <= 0 || sourceHeight <= 0) return states;

            var tooLarge = (long)sourceWidth * sourceHeight > _maxInputPixels();
            var (targetWidth, targetHeight) = GetTargetSize(size, sourceWidth, sourceHeight);
            var evaluations = FilterRunner.EvaluateLayers(sourceWidth, sourceHeight, targetWidth, targetHeight, usable.Select(e => e.Layer));

            // A page gets its filters all at once: while one that runs on it (or may run: not read yet) is not
            // ready, none is applied.
            var notRunning = Enumerable.Range(0, usable.Count).Where(k => !evaluations[k].Runs).Select(k => usable[k].Index).ToHashSet();
            var chainReady = !states.Where((s, i) => s.Status == EnhanceFilterLayerStatus.Compiling && !notRunning.Contains(i)).Any();
            bool IsApplied(FilterEffect effect) => appliedEffects is null ? chainReady : appliedEffects.Contains(effect);

            // Not on the picture yet: the page waits for compilations when its own filters are not ready, or
            // when it was made without them in this batch (it is made again when the batch ends, even if its
            // own filters are ready by now). Otherwise it is being made with them (e.g. a layer was just turned on).
            bool waitsForCompile;
            lock (_compileLock)
            {
                waitsForCompile = !chainReady || _batchMadePagesWithoutFilters;
            }

            for (int k = 0; k < usable.Count; k++)
            {
                var index = usable[k].Index;
                var evaluation = evaluations[k];
                var state = states[index] with
                {
                    Runs = !tooLarge && evaluation.Runs,
                    Condition = evaluation.Layer.Effect.When?.Text,
                    InputWidth = evaluation.InputWidth,
                    InputHeight = evaluation.InputHeight,
                    TargetWidth = targetWidth,
                    TargetHeight = targetHeight,
                };
                if (state.Status == EnhanceFilterLayerStatus.Ready)
                {
                    state = state with
                    {
                        Status = tooLarge ? EnhanceFilterLayerStatus.TooLarge
                            : !evaluation.Runs ? EnhanceFilterLayerStatus.Skipped
                            : IsApplied(evaluation.Layer.Effect) ? EnhanceFilterLayerStatus.Applied
                            : waitsForCompile ? EnhanceFilterLayerStatus.Waiting
                            : EnhanceFilterLayerStatus.Processing
                    };
                }
                states[index] = state;
            }
            return states;
        }

        /// <summary>
        /// Starts (or finds) the compilation of a filter and waits for it, unless it is already done.
        /// Call with <see cref="_compileLock"/> held.
        /// </summary>
        /// <returns>A task that ends after this service has handled the end of the compilation.</returns>
        private Task Track(FilterEffect effect)
        {
            var compilation = _compiler.BeginCompile(effect);
            if (_pending.TryGetValue(effect, out var tracked))
            {
                // Also while the driver translates the shaders of a compiled filter.
                if (ReferenceEquals(tracked.Compilation, compilation)) return tracked.Ended;
                Untrack(tracked.Compilation);
            }
            if (compilation.IsCompletedSuccessfully) return Task.CompletedTask;

            compilation.ProgressChanged += Compilation_ProgressChanged;
            // Runs after this lock is released, even when the compilation has already ended.
            var ended = compilation.Task.ContinueWith(_ => PrepareShaders(compilation), TaskScheduler.Default).Unwrap();
            _pending[effect] = new PendingCompilation(compilation, ended);
            return ended;
        }

        /// <summary>
        /// After compiling: the driver step, then the end of the compilation.
        /// </summary>
        private Task PrepareShaders(EffectCompilation compilation)
        {
            bool prepare;
            lock (_compileLock)
            {
                prepare = compilation.IsCompletedSuccessfully && IsTracked(compilation) && !_disposed;
            }
            if (!prepare)
            {
                Compilation_Ended(compilation);
                return Task.CompletedTask;
            }
            return _worker.Value.PrepareShaders(compilation.Task.Result).ContinueWith(_ => Compilation_Ended(compilation), TaskScheduler.Default);
        }

        /// <summary>
        /// Call with <see cref="_compileLock"/> held.
        /// </summary>
        private void Untrack(EffectCompilation compilation)
        {
            compilation.ProgressChanged -= Compilation_ProgressChanged;
            if (IsTracked(compilation))
            {
                _pending.Remove(compilation.Effect);
            }
        }

        /// <summary>
        /// Call with <see cref="_compileLock"/> held.
        /// </summary>
        private bool IsTracked(EffectCompilation compilation)
        {
            return _pending.TryGetValue(compilation.Effect, out var tracked) && ReferenceEquals(tracked.Compilation, compilation);
        }

        private void Compilation_ProgressChanged(object? sender, EventArgs e)
        {
            if (sender is not EffectCompilation compilation) return;

            bool started = false;
            lock (_compileLock)
            {
                if (!IsTracked(compilation)) return;
                if (compilation.IsCompiling && !_batchHasCompiled)
                {
                    _batchHasCompiled = true;
                    started = true;
                }
            }

            if (started) CompileStarted?.Invoke(this, EventArgs.Empty);
            CompileStateChanged?.Invoke(this, EventArgs.Empty);
        }

        private void Compilation_Ended(EffectCompilation compilation)
        {
            string? error = null;
            bool batchEnded = false;
            lock (_compileLock)
            {
                // Canceled because the settings no longer use it: already let go.
                if (!IsTracked(compilation)) return;
                Untrack(compilation);

                if (compilation.IsFaulted)
                {
                    error = compilation.Error ?? "Compilation failed.";
                    _compileErrors.AddOrUpdate(compilation.Effect, error);
                }
                // The progress event may have been raised before this service subscribed to it.
                if (compilation.IsCompiling) _batchHasCompiled = true;
                batchEnded = _pending.Count == 0;
            }

            if (error is not null)
            {
                System.Diagnostics.Debug.WriteLine($"ImageEnhanceFilter: {error}");
                CompileErrorsChanged?.Invoke(this, EventArgs.Empty);
                CompileFailed?.Invoke(this, new EnhanceFilterCompileFailedEventArgs(compilation.Effect, error));
            }
            if (batchEnded)
            {
                EndBatch(true);
            }
            CompileStateChanged?.Invoke(this, EventArgs.Empty);
        }

        /// <param name="finished">False when the batch ends because its compilations were canceled.</param>
        private void EndBatch(bool finished)
        {
            bool hasCompiled;
            bool remakesPages;
            lock (_compileLock)
            {
                hasCompiled = finished && _batchHasCompiled;
                remakesPages = _batchMadePagesWithoutFilters;
                _batchHasCompiled = false;
                _batchMadePagesWithoutFilters = false;
            }
            if (remakesPages)
            {
                Interlocked.Increment(ref _version);
            }
            CompileCompleted?.Invoke(this, new EnhanceFilterCompileCompletedEventArgs(hasCompiled, remakesPages));
        }

        private void CancelCompiles()
        {
            lock (_compileLock)
            {
                foreach (var compilation in _pending.Values.Select(e => e.Compilation).ToList())
                {
                    Untrack(compilation);
                    compilation.Cancel();
                }
                _batchHasCompiled = false;
                _batchMadePagesWithoutFilters = false;
            }
        }


        private sealed record class PendingCompilation(EffectCompilation Compilation, Task Ended);
    }
}
