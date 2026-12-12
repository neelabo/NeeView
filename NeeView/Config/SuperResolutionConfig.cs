using CommunityToolkit.Mvvm.ComponentModel;
using Generator.Equals;
using NeeView.Windows.Property;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Linq;
using System.Text.Json.Serialization;

namespace NeeView
{
    /// <summary>
    /// Super-resolution filter settings of the effect panel (GPU HLSL effect chain applied when an image is upscaled).
    /// Stored per effect profile; application-wide settings are in <see cref="ShaderConfig"/>.
    /// </summary>
    [Equatable(Explicit = true, IgnoreInheritedMembers = true)]
    public partial class SuperResolutionConfig : ObservableObject
    {
        [DefaultEquality] private bool _isEnabled;
        [OrderedEquality] private ObservableCollection<SuperResolutionLayer> _layers = new();


        public SuperResolutionConfig()
        {
            _layers.CollectionChanged += Layers_CollectionChanged;
        }


        /// <summary>
        /// Super-resolution enabled
        /// </summary>
        [PropertyMember]
        public bool IsEnabled
        {
            get { return _isEnabled; }
            set { SetProperty(ref _isEnabled, value); }
        }

        /// <summary>
        /// Filter layers, applied in order
        /// </summary>
        [PropertyMapIgnore]
        public ObservableCollection<SuperResolutionLayer> Layers
        {
            get { return _layers; }
            set
            {
                if (_layers != value)
                {
                    _layers.CollectionChanged -= Layers_CollectionChanged;
                    foreach (var layer in _layers) layer.PropertyChanged -= Layer_PropertyChanged;
                    _layers = value;
                    _layers.CollectionChanged += Layers_CollectionChanged;
                    foreach (var layer in _layers) layer.PropertyChanged += Layer_PropertyChanged;
                    OnPropertyChanged();
                }
            }
        }

        /// <summary>
        /// True when enabled and at least one layer is enabled
        /// </summary>
        [JsonIgnore]
        public bool IsActive => _isEnabled && _layers.Any(e => e.IsEnabled && !string.IsNullOrEmpty(e.EffectId));


        public int GetEnvironmentHashCode()
        {
            var hash = new HashCode();
            hash.Add(IsActive);
            if (IsActive)
            {
                foreach (var layer in _layers.Where(e => e.IsEnabled))
                {
                    hash.Add(layer.GetEnvironmentHashCode());
                }
            }
            return hash.ToHashCode();
        }

        private void Layers_CollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
        {
            if (e.OldItems is not null)
            {
                foreach (SuperResolutionLayer layer in e.OldItems) layer.PropertyChanged -= Layer_PropertyChanged;
            }
            if (e.NewItems is not null)
            {
                foreach (SuperResolutionLayer layer in e.NewItems) layer.PropertyChanged += Layer_PropertyChanged;
            }
            if (e.Action == NotifyCollectionChangedAction.Reset)
            {
                foreach (var layer in _layers)
                {
                    layer.PropertyChanged -= Layer_PropertyChanged;
                    layer.PropertyChanged += Layer_PropertyChanged;
                }
            }
            OnPropertyChanged(nameof(Layers));
        }

        private void Layer_PropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            OnPropertyChanged(nameof(Layers));
        }
    }


    /// <summary>
    /// One super-resolution filter layer
    /// </summary>
    [Equatable(Explicit = true, IgnoreInheritedMembers = true)]
    public partial class SuperResolutionLayer : ObservableObject
    {
        [DefaultEquality] private bool _isEnabled = true;
        [DefaultEquality] private string _effectId = "";
        [UnorderedEquality] private Dictionary<string, double> _parameters = new();

        /// <summary>
        /// Layer enabled
        /// </summary>
        public bool IsEnabled
        {
            get { return _isEnabled; }
            set { SetProperty(ref _isEnabled, value); }
        }

        /// <summary>
        /// Filter ID: path relative to the filter folder without extension, e.g. "Anime4K/Anime4K_Upscale_CNN_x2_M"
        /// </summary>
        public string EffectId
        {
            get { return _effectId; }
            set { SetProperty(ref _effectId, value ?? ""); }
        }

        /// <summary>
        /// Parameter values by //!PARAMETER variable name (missing values use the filter defaults)
        /// </summary>
        public Dictionary<string, double> Parameters
        {
            get { return _parameters; }
            set { SetProperty(ref _parameters, value ?? new()); }
        }

        public int GetEnvironmentHashCode()
        {
            var hash = new HashCode();
            hash.Add(_effectId, StringComparer.OrdinalIgnoreCase);
            foreach (var pair in _parameters.OrderBy(e => e.Key, StringComparer.Ordinal))
            {
                hash.Add(pair.Key);
                hash.Add(pair.Value);
            }
            return hash.ToHashCode();
        }
    }
}
