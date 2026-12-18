using System;
using System.Collections.Generic;

namespace NeeView
{
    /// <summary>
    /// The enhance filter layers in use, frozen when the settings change (see <see cref="ImageEnhanceFilterConfig.Snapshot"/>).
    /// Pages are made on other threads while the UI changes the settings: they read this, never the settings.
    /// </summary>
    public sealed class EnhanceFilterSnapshot
    {
        private readonly int _hashCode;


        public EnhanceFilterSnapshot(IReadOnlyList<EnhanceFilterLayerSnapshot> layers)
        {
            Layers = layers;
            var hash = new HashCode();
            foreach (var layer in layers)
            {
                hash.Add(layer.EnvironmentHashCode);
            }
            _hashCode = hash.ToHashCode();
        }


        public static EnhanceFilterSnapshot Empty { get; } = new([]);

        /// <summary>
        /// The layers in use (see <see cref="ImageEnhanceFilterConfig.IsUsable"/>), in order
        /// </summary>
        public IReadOnlyList<EnhanceFilterLayerSnapshot> Layers { get; }

        /// <summary>
        /// True when at least one layer is in use
        /// </summary>
        public bool IsActive => Layers.Count > 0;


        public int GetEnvironmentHashCode() => _hashCode;
    }


    /// <summary>
    /// A layer of <see cref="EnhanceFilterSnapshot"/>.
    /// </summary>
    /// <param name="EffectId">Filter ID</param>
    /// <param name="Parameters">Parameter values by variable name (missing values use the filter defaults)</param>
    /// <param name="EnvironmentHashCode">See <see cref="EnhanceFilterLayer.GetEnvironmentHashCode"/></param>
    public sealed record class EnhanceFilterLayerSnapshot(string EffectId, IReadOnlyDictionary<string, double> Parameters, int EnvironmentHashCode);
}
