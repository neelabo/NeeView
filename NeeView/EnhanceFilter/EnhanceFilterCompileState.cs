using NeeView.EnhanceFilters;
using System;

namespace NeeView
{
    public enum EnhanceFilterCompileStatus
    {
        NotStarted,
        Compiling,
        Compiled,
        Failed,
    }


    /// <summary>
    /// The compile state of a filter (see <see cref="EnhanceFilterService.GetCompileState"/>).
    /// </summary>
    public readonly record struct EnhanceFilterCompileState(EnhanceFilterCompileStatus Status, int CompiledPassCount, int PassCount);


    public sealed class EnhanceFilterCompileCompletedEventArgs : EventArgs
    {
        public EnhanceFilterCompileCompletedEventArgs(bool hasCompiled, bool remakesPages)
        {
            HasCompiled = hasCompiled;
            RemakesPages = remakesPages;
        }

        /// <summary>
        /// True when a pass had to be compiled (not loaded from the cache) and the compilation was not
        /// canceled: the user waited for it.
        /// </summary>
        public bool HasCompiled { get; }

        /// <summary>
        /// True when pages were made without the filters while they compiled: they must be made again
        /// (<see cref="EnhanceFilterService.Version"/> was incremented).
        /// </summary>
        public bool RemakesPages { get; }
    }


    public sealed class EnhanceFilterCompileFailedEventArgs : EventArgs
    {
        public EnhanceFilterCompileFailedEventArgs(FilterEffect effect, string message)
        {
            Effect = effect;
            Message = message;
        }

        public FilterEffect Effect { get; }

        /// <summary>The compiler output.</summary>
        public string Message { get; }

        /// <summary>Name of the filter as the filter menu shows it.</summary>
        public string DisplayName => Effect.Description ?? System.IO.Path.GetFileNameWithoutExtension(Effect.Path);
    }


    public sealed class EnhanceFilterRunFailedEventArgs : EventArgs
    {
        public EnhanceFilterRunFailedEventArgs(string message)
        {
            Message = message;
        }

        /// <summary>Why the filters failed to run.</summary>
        public string Message { get; }
    }
}
