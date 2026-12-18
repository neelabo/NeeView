using NeeView.EnhanceFilters;
using System.Collections.Generic;

namespace NeeView
{
    /// <summary>
    /// What a layer does on a page (see <see cref="EnhanceFilterService.GetLayerStates"/>).
    /// </summary>
    public enum EnhanceFilterLayerStatus
    {
        /// <summary>The layer is off or has no filter, or the filters are off.</summary>
        None,

        /// <summary>The filter file does not exist.</summary>
        NotFound,

        /// <summary>The filter file is broken or does not compile.</summary>
        Error,

        /// <summary>The filter is being compiled. Pages are shown without the filters until every layer that runs on them is ready.</summary>
        Compiling,

        /// <summary>Compiled, but there is no page to evaluate the condition on.</summary>
        Ready,

        /// <summary>The image has more pixels than the limit (<see cref="EnhanceFilterSettingConfig.MaxInputPixels"/>): no layer runs.</summary>
        TooLarge,

        /// <summary>The filter's //!WHEN is false at the size of this page.</summary>
        Skipped,

        /// <summary>
        /// The filter is ready and runs on this page, but the picture on screen was made without it: the page
        /// is made again when the other filters being compiled are ready.
        /// </summary>
        Waiting,

        /// <summary>
        /// The filter is ready and runs on this page, and nothing it waits for is being compiled, but the
        /// picture on screen was made without it (e.g. the settings just changed): the page is being made again.
        /// </summary>
        Processing,

        /// <summary>
        /// The filter is ready and runs on this page, but running the filters on it failed: the picture on screen was
        /// made without them (<see cref="EnhanceFilterLayerState.Error"/> tells why).
        /// </summary>
        RunFailed,

        /// <summary>The filter runs on this page.</summary>
        Applied,
    }


    /// <summary>
    /// The output of the filters (see <see cref="EnhanceFilterService.TryRun"/>).
    /// </summary>
    /// <param name="Effects">The filters that ran, in order.</param>
    public sealed record class EnhanceFilterResult(FilterImage Image, IReadOnlyList<FilterEffect> Effects);


    /// <summary>
    /// The state of one layer of the settings on a page.
    /// </summary>
    public sealed record class EnhanceFilterLayerState(EnhanceFilterLayer Layer, EnhanceFilterLayerStatus Status)
    {
        /// <summary>Error text (<see cref="EnhanceFilterLayerStatus.Error"/>, <see cref="EnhanceFilterLayerStatus.RunFailed"/>), or null.</summary>
        public string? Error { get; init; }

        /// <summary>Passes compiled or loaded so far (<see cref="EnhanceFilterLayerStatus.Compiling"/>).</summary>
        public int CompiledPassCount { get; init; }

        /// <summary>Pass count of the filter; 0 while the filter file has not been read yet.</summary>
        public int PassCount { get; init; }

        /// <summary>Whether the layer runs on this page, when it could be evaluated (also while compiling); otherwise null.</summary>
        public bool? Runs { get; init; }

        /// <summary>The filter's //!WHEN, or null when it has none.</summary>
        public string? Condition { get; init; }

        /// <summary>INPUT_WIDTH the layer was evaluated with (0 when not evaluated).</summary>
        public int InputWidth { get; init; }

        public int InputHeight { get; init; }

        /// <summary>TARGET_WIDTH the layer was evaluated with (0 when not evaluated).</summary>
        public int TargetWidth { get; init; }

        public int TargetHeight { get; init; }
    }
}
