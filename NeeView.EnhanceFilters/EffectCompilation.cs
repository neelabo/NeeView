using System;
using System.Threading;
using System.Threading.Tasks;

namespace NeeView.EnhanceFilters
{
    /// <summary>
    /// The compilation of every pass of an effect, running on the compile threads
    /// (see <see cref="ShaderCompiler.BeginCompile"/>).
    /// </summary>
    /// <remarks>
    /// Passes already in the cache are loaded instead of compiled. The first pass that fails stops
    /// the passes that have not started. Thread-safe.
    /// </remarks>
    public sealed class EffectCompilation
    {
        private readonly TaskCompletionSource<byte[][]> _completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly byte[][] _bytecodes;
        private int _remaining;
        private int _completedPassCount;
        private volatile bool _stopped;
        private volatile bool _canceled;
        private volatile bool _isCompiling;
        private string? _error;


        internal EffectCompilation(FilterEffect effect)
        {
            Effect = effect;
            PassCount = effect.Passes.Count;
            _bytecodes = new byte[PassCount][];
            _remaining = PassCount;
        }


        /// <summary>
        /// Raised on a compile thread when a pass starts compiling (not loaded from the cache), after
        /// each pass, and when the compilation ends.
        /// </summary>
        public event EventHandler? ProgressChanged;


        public FilterEffect Effect { get; }

        public int PassCount { get; }

        /// <summary>Passes compiled or loaded so far.</summary>
        public int CompletedPassCount => Volatile.Read(ref _completedPassCount);

        /// <summary>
        /// True once a pass had to be compiled because it was not in the cache, i.e. the compilation takes time.
        /// </summary>
        public bool IsCompiling => _isCompiling;

        /// <summary>
        /// The bytecode of every pass (index = pass number - 1). Faults with <see cref="FilterException"/>
        /// when a pass does not compile; canceled after <see cref="Cancel"/>.
        /// </summary>
        public Task<byte[][]> Task => _completion.Task;

        public bool IsCompletedSuccessfully => _completion.Task.IsCompletedSuccessfully;

        public bool IsFaulted => _completion.Task.IsFaulted;

        public bool IsCanceled => _canceled;

        /// <summary>The compiler output of the pass that failed, or null.</summary>
        public string? Error => Volatile.Read(ref _error);


        /// <summary>
        /// Drops the passes that have not started. A pass being compiled runs to the end (its bytecode
        /// is still cached); the task then ends canceled, unless it already ended.
        /// </summary>
        public void Cancel()
        {
            _canceled = true;
            _stopped = true;
        }

        internal void MarkCompiling()
        {
            if (_isCompiling) return;
            _isCompiling = true;
            ProgressChanged?.Invoke(this, EventArgs.Empty);
        }

        internal void RunPass(int index, Func<byte[]> compile)
        {
            if (!_stopped)
            {
                try
                {
                    _bytecodes[index] = compile();
                    Interlocked.Increment(ref _completedPassCount);
                    ProgressChanged?.Invoke(this, EventArgs.Empty);
                }
                catch (FilterException ex)
                {
                    Interlocked.CompareExchange(ref _error, ex.Message, null);
                    _stopped = true;
                }
                catch (Exception ex)
                {
                    Interlocked.CompareExchange(ref _error, ex.Message, null);
                    _stopped = true;
                }
            }

            if (Interlocked.Decrement(ref _remaining) == 0)
            {
                Finish();
            }
        }

        internal void Finish()
        {
            if (_error is not null)
            {
                _completion.TrySetException(new FilterException(_error));
            }
            else if (_canceled && CompletedPassCount < PassCount)
            {
                _completion.TrySetCanceled();
            }
            else
            {
                _completion.TrySetResult(_bytecodes);
            }
            ProgressChanged?.Invoke(this, EventArgs.Empty);
        }
    }
}
